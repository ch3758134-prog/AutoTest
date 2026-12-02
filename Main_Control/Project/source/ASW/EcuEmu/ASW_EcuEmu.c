/**
 * @file    ASW_EcuEmu.c
 * @brief   ECU 整车环境模拟 — 实现
 *
 * 关键决策（grill 2026-08-10）：
 *   - 不引合作式调度器；每个广播帧自己持有 last_tick,Task 轮询对比
 *   - START/STOP 幂等：已在 running 时再 START 不破坏状态；已停时再 STOP 也回 OK
 *   - SET_BROADCAST 是 MCU 主循环内的原子帧表更新；运行中增加、修改
 *     或停止指定 ID 不会停止其它广播；新帧表不自动启动空闲调度器
 *   - USB 断开（enum=0）→ 静默 STOP（避免无人监控的持续输出）
 *   - 0x54/0x55 只读帧表与 EAL CAN 驱动发送计数（非总线 TX 证明）
 */

#include "ASW_EcuEmu.h"
#include "EAL_CAN.h"
#include "EAL_TIME.h"
#include "EAL_USB.h"     /* EAL_USB_IsEnumReady —— USB 断开检测 */
#include <stddef.h>      /* NULL */

#define ECU_EMU_MAX_FRAMES   8U       /* count > 8 → ERR_FMT */

typedef struct {
    uint32_t id;
    uint16_t period_ms;
    uint8_t  dlc;
    uint8_t  ide;
    uint8_t  data[8];
    uint32_t last_tick;       /* EAL_TIME ticks */
    uint32_t tx_ok;           /* EAL_CAN_Send accepted, NOT bus TX complete */
    uint32_t tx_busy;
    uint32_t tx_error;
} EcuEmuFrame;

static EcuEmuFrame g_table[ECU_EMU_MAX_FRAMES];
static uint8_t     g_count   = 0;    /* 帧表大小 */
static uint8_t     g_running = 0;    /* 1=正在广播 */

uint8_t ASW_EcuEmu_IsRunning(void)
{
    return g_running;
}

/* ============================================
 * SET_BROADCAST: 装填帧表
 * payload = {count, frame×N}, frame={ide,id(4LE),period_ms(2LE),dlc,data[8]} = 16B
 * ============================================ */
static void on_set_broadcast(uint16_t seq, const uint8_t *p, uint8_t len)
{
    uint8_t count, i, j, k;
    uint32_t now = EAL_TIME_GetTicks();
    EcuEmuFrame next[ECU_EMU_MAX_FRAMES];

    /* count=0 explicitly empties the configured table. This is used by
     * STOP_ONE when the last CAN ID has been removed. */
    if (len < 1U || p == NULL) goto err_fmt;
    count = p[0];
    if (count > ECU_EMU_MAX_FRAMES ||
        len != (uint8_t)(1U + (uint16_t)count * 16U))
        goto err_fmt;

    /* Validate ALL frames before changing the live table. An invalid
     * update must never stop or alter existing periodic transmission. */
    for (i = 0U; i < count; i++)
    {
        const uint8_t *ff = &p[1U + (uint16_t)i * 16U];
        uint32_t id = (uint32_t)ff[1] | ((uint32_t)ff[2] << 8) |
                      ((uint32_t)ff[3] << 16) | ((uint32_t)ff[4] << 24);
        uint16_t period = (uint16_t)(ff[5] | ((uint16_t)ff[6] << 8));
        if (ff[0] > 1U || ff[7] > 8U ||
            id > ((ff[0] != 0U) ? 0x1FFFFFFFUL : 0x7FFUL) ||
            period < 5U || period > 60000U)
            goto err_fmt;
        for (j = 0U; j < i; j++)
            if (next[j].id == id && next[j].ide == ff[0])
                goto err_fmt; /* duplicate task identity */

        next[i].ide = ff[0];
        next[i].id = id;
        next[i].period_ms = period;
        next[i].dlc = ff[7];
        for (k = 0U; k < 8U; k++) next[i].data[k] = ff[8U + k];
        next[i].last_tick = now;
        next[i].tx_ok = 0U;
        next[i].tx_busy = 0U;
        next[i].tx_error = 0U;

        /* Preserved tasks keep their original timer. Reconfiguring
         * another ID must neither stop nor reset their schedule. */
        for (j = 0U; j < g_count; j++)
            if (g_table[j].ide == next[i].ide &&
                g_table[j].id == next[i].id &&
                g_table[j].period_ms == next[i].period_ms)
            {
                next[i].last_tick = g_table[j].last_tick;
                /* Preserve counters for unchanged frames, but don't
                 * attribute the previous DATA's history to a replacement. */
                if (next[i].dlc == g_table[j].dlc)
                {
                    uint8_t same = 1U;
                    for (k = 0U; k < next[i].dlc; k++)
                        if (next[i].data[k] != g_table[j].data[k])
                            same = 0U;
                    if (same != 0U)
                    {
                        next[i].tx_ok = g_table[j].tx_ok;
                        next[i].tx_busy = g_table[j].tx_busy;
                        next[i].tx_error = g_table[j].tx_error;
                    }
                }
                break;
            }
    }

    /* Entire operation is in the MCU main-loop USB callback; the CAN
     * scheduler cannot interleave with this update. Preserve g_running
     * whenever at least one frame remains. Do not auto-start idle tables. */
    for (i = 0U; i < count; i++) g_table[i] = next[i];
    g_count = count;
    if (count == 0U) g_running = 0U;
    CDD_USB_SendFrame(seq, CDD_USB_CMD_SET_BROADCAST,
                      CDD_USB_STS_OK, NULL, 0U);
    return;

err_fmt:
    CDD_USB_SendFrame(seq, CDD_USB_CMD_SET_BROADCAST,
                      CDD_USB_STS_ERR_FMT, NULL, 0U);
}

/* ============================================
 * BROADCAST_START: 幂等启动
 * ============================================ */
static void on_start(uint16_t seq)
{
    uint8_t   i;
    if (g_count == 0U)
    {
        CDD_USB_SendFrame(seq, CDD_USB_CMD_BROADCAST_START,
                          CDD_USB_STS_ERR_FMT, NULL, 0U);
        return;
    }
    /* START is idempotent while already running: do not reset timers. */
    if (g_running != 0U)
    {
        CDD_USB_SendFrame(seq, CDD_USB_CMD_BROADCAST_START,
                          CDD_USB_STS_OK, NULL, 0U);
        return;
    }
    uint32_t now = EAL_TIME_GetTicks();
    for (i = 0; i < g_count; i++) g_table[i].last_tick = now;
    g_running = 1;
    CDD_USB_SendFrame(seq, CDD_USB_CMD_BROADCAST_START,
                      CDD_USB_STS_OK, NULL, 0);
}

/* ============================================
 * BROADCAST_STOP: 幂等停止（保留帧表）
 * ============================================ */
static void on_stop(uint16_t seq)
{
    g_running = 0;
    g_count = 0U; /* explicit STOP_ALL also clears stale scheduled frames */
    CDD_USB_SendFrame(seq, CDD_USB_CMD_BROADCAST_STOP,
                      CDD_USB_STS_OK, NULL, 0);
}

/* ============================================
 * BROADCAST_STATUS: 查询 (running, count)
 * ============================================ */
static void on_status(uint16_t seq)
{
    uint8_t st[2] = { g_running, g_count };
    CDD_USB_SendFrame(seq, CDD_USB_CMD_BROADCAST_STATUS,
                      CDD_USB_STS_OK, st, 2);
}

/* ============================================
 * BROADCAST_TABLE (0x54): read-only authoritative MCU task snapshot.
 * payload: {count, frame×N}, same 16-byte layout as SET_BROADCAST.
 * HOST must verify this after each update; 0x53 reports running/count.
 * ============================================ */
static void on_get_broadcast(uint16_t seq)
{
    uint8_t out[1U + ECU_EMU_MAX_FRAMES * 16U];
    uint8_t i, k;
    out[0] = g_count;
    for (i = 0U; i < g_count; i++)
    {
        uint8_t *ff = &out[1U + (uint16_t)i * 16U];
        const EcuEmuFrame *f = &g_table[i];
        ff[0] = f->ide;
        ff[1] = (uint8_t)f->id;
        ff[2] = (uint8_t)(f->id >> 8);
        ff[3] = (uint8_t)(f->id >> 16);
        ff[4] = (uint8_t)(f->id >> 24);
        ff[5] = (uint8_t)f->period_ms;
        ff[6] = (uint8_t)(f->period_ms >> 8);
        ff[7] = f->dlc;
        for (k = 0U; k < 8U; k++) ff[8U + k] = f->data[k];
    }
    CDD_USB_SendFrame(seq, CDD_USB_CMD_BROADCAST_TABLE,
                      CDD_USB_STS_OK, out, (uint8_t)(1U + g_count * 16U));
}

/* ============================================
 * READ_COUNTERS 0x55: {count, each tx_ok4LE, busy4LE, error4LE}.
 * Counters are the results of EAL_CAN_Send, NOT CAN controller
 * transmit-complete interrupts or actual ECU acceptance.
 * Main-loop execution guarantees the order matches 0x54 table.
 * ============================================ */
static void on_get_counters(uint16_t seq)
{
    uint8_t out[1U + ECU_EMU_MAX_FRAMES * 12U];
    uint8_t i, k;
    out[0] = g_count;
    for (i = 0U; i < g_count; i++)
    {
        uint8_t *b = &out[1U + (uint16_t)i * 12U];
        const uint32_t counts[3] = {
            g_table[i].tx_ok, g_table[i].tx_busy, g_table[i].tx_error
        };
        for (k = 0U; k < 3U; k++)
        {
            b[4U * k] = (uint8_t)counts[k];
            b[4U * k + 1U] = (uint8_t)(counts[k] >> 8);
            b[4U * k + 2U] = (uint8_t)(counts[k] >> 16);
            b[4U * k + 3U] = (uint8_t)(counts[k] >> 24);
        }
    }
    CDD_USB_SendFrame(seq, CDD_USB_CMD_BROADCAST_COUNTERS,
                      CDD_USB_STS_OK, out, (uint8_t)(1U + g_count * 12U));
}

/* ============================================
 * 接口:命令分派
 * ============================================ */
void ASW_EcuEmu_HandleCmd(uint16_t seq, uint8_t cmd,
                          const uint8_t *payload, uint8_t len)
{
    switch (cmd)
    {
        case CDD_USB_CMD_SET_BROADCAST:    on_set_broadcast(seq, payload, len); break;
        case CDD_USB_CMD_BROADCAST_START:  on_start(seq);                       break;
        case CDD_USB_CMD_BROADCAST_STOP:   on_stop(seq);                        break;
        case CDD_USB_CMD_BROADCAST_STATUS: on_status(seq);                      break;
        case CDD_USB_CMD_BROADCAST_TABLE:  on_get_broadcast(seq);               break;
        case CDD_USB_CMD_BROADCAST_COUNTERS: on_get_counters(seq);             break;
        default:
            CDD_USB_SendFrame(seq, cmd, CDD_USB_STS_ERR_CMD, NULL, 0);
            break;
    }
}

/* ============================================
 * 接口:周期任务
 *   1. USB 断开（enum=0）→ 静默 STOP（firmware-requirements.md §7.2）
 *   2. 各帧 now-last_tick >= period_ms → 发 ECU_CAN_PORT,更新 last_tick
 * ============================================ */
void ASW_EcuEmu_Task(void)
{
    uint8_t i, k;
    uint32_t now;

    if (g_count == 0U || g_running == 0U) return;

    /* USB 断开:直接停,不发任何响应（上位机已不在） */
    if (!EAL_USB_IsEnumReady())
    {
        g_running = 0;
        return;
    }

    now = EAL_TIME_GetTicks();
    for (i = 0; i < g_count; i++)
    {
        EAL_CAN_FrameType f;
        EAL_CAN_RetType result;
        if ((now - g_table[i].last_tick) >= EAL_TIME_MS_TO_TICKS(g_table[i].period_ms))
        {
            f.id  = g_table[i].id;
            f.dlc = g_table[i].dlc;
            f.ide = g_table[i].ide;
            f.rtr = 0;
            for (k = 0; k < 8; k++) f.data[k] = g_table[i].data[k];
            /* 调度计数记录 EAL 接收发送请求的结果，USB 和真实
             * CAN 控制器状态不可被解释为 ECU 已收到报文。 */
            result = EAL_CAN_Send(ECU_CAN_PORT, &f);
            if (result == EAL_CAN_OK)
            {
                g_table[i].tx_ok++;
                g_table[i].last_tick = now;
            }
            else if (result == EAL_CAN_BUSY) g_table[i].tx_busy++;
            else g_table[i].tx_error++;
        }
    }
}
