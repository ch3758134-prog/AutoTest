using System.IO;
using AutoTest.Contracts;
using AutoTest.Devices.Usb;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// The MCU, not Windows, schedules ECU CAN periodic frames. Persistent
/// broadcasts belong to the connected station, NOT a TEST case lifecycle.
/// 0x54 readback is required: older MCU firmware cannot be silently treated
/// as supporting the new atomic update contract.
/// </summary>
public sealed partial class HardwareConnectionService
{
    public sealed record McuBroadcastSnapshot(
        bool Running, IReadOnlyList<StationBroadcastProtocol.Entry> Frames);

    private async Task<McuBroadcastSnapshot> ReadMcuBroadcastLockedAsync(
        CancellationToken ct)
    {
        if (_usb is null || !IsConnected)
            throw new IOException("主控 USB 未连接，不能读取周期 CAN 状态。");
        var statusFrame = await _usb.RequestAsync(StationBroadcastProtocol.Status,
            ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
            .ConfigureAwait(false);
        var tableFrame = await _usb.RequestAsync(StationBroadcastProtocol.ReadTable,
            ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
            .ConfigureAwait(false);
        var status = StationBroadcastProtocol.ParseStatus(statusFrame.Payload);
        var table = StationBroadcastProtocol.Decode(tableFrame.Payload);
        if (table.Count != status.Count)
            throw new IOException("主控周期 CAN 状态与帧表回读不一致，不能继续 TEST。");
        return new McuBroadcastSnapshot(status.Running, table);
    }

    public async Task<McuBroadcastSnapshot> ReadMcuBroadcastAsync(
        CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    private void RequireApprovedMcuBroadcast(string fingerprint)
    {
        if (!_testRunApproved || _approvedPlan != fingerprint ||
            _link is null || !IsConnected)
            throw new UnauthorizedAccessException("只有正在执行的真实 TEST 可以新增/修改主控周期 CAN。");
        RequireConfiguredEcuCanBitrate();
    }

    /// <summary>Add or replace ONE ID. All other MCU tasks continue with
    /// unchanged timers, including those started in an earlier TEST case.
    /// The firmware 0x50 handler must be the NEW atomic implementation.</summary>
    public async Task<McuBroadcastSnapshot> UpsertMcuBroadcastAsync(
        CanFrame frame, int periodMs, string fingerprint,
        CancellationToken ct = default)
    {
        if (frame.Role != BusRole.DutCan)
            throw new ArgumentException("周期报文仅允许从 ECU CAN 发送。");
        var target = StationBroadcastProtocol.Entry.FromFrame(frame, periodMs);
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            RequireApprovedMcuBroadcast(fingerprint);
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            var table = before.Running ? before.Frames.ToList() :
                new List<StationBroadcastProtocol.Entry>();
            var index = table.FindIndex(x =>
                x.Extended == target.Extended && x.Id == target.Id);
            if (index >= 0) table[index] = target;
            else table.Add(target);
            // Encode validates frame count and duplicate IDs BEFORE any write.
            var payload = StationBroadcastProtocol.Encode(table);
            _link!.AuthorizePhysicalBroadcast(fingerprint,
                StationBroadcastProtocol.SetTable, payload,
                (target.Extended, target.Id));
            await _usb!.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            if (!before.Running)
            {
                _link.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty);
                await _usb.RequestAsync(StationBroadcastProtocol.Start,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
            }
            var actual = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (!actual.Running || !StationBroadcastProtocol.SameTable(table, actual.Frames))
                throw new IOException("主控 0x50/0x51 已返回，但实际周期表未保持运行或 DATA 不符。");
            Record("MCU ECU CAN 周期任务已配置/回读：0x" +
                frame.Id.ToString("X") + " / " + periodMs +
                "ms；其他 CAN ID 不停止。");
            return actual;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Only an authored CanStopPeriodic All or explicit station STOP
    /// calls this. A normal TEST case ending MUST NOT call this method.</summary>
    public async Task<McuBroadcastSnapshot> StopMcuBroadcastAllAsync(
        string? fingerprint = null, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_link is null || _usb is null || !IsConnected)
                throw new IOException("USB 已断开，无法确认 MCU 广播是否停止。");
            if (fingerprint is not null)
            {
                RequireApprovedMcuBroadcast(fingerprint);
                _link.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.Stop, ReadOnlySpan<byte>.Empty);
            }
            else _link.AuthorizeOneBroadcastStop();
            await _usb.RequestAsync(StationBroadcastProtocol.Stop,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                .ConfigureAwait(false);
            var result = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (result.Running || result.Frames.Count != 0)
                throw new IOException("MCU STOP 已应答，但周期表未清空；状态不可信。");
            Record("收到显式 MCU 周期 CAN STOP，所有广播已确认停止。");
            return result;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Remove ONE exact ID using an atomic 0x50 table update.
    /// Other IDs MUST remain running. Not the same as 0x52 STOP_ALL.</summary>
    public async Task<McuBroadcastSnapshot> StopMcuBroadcastOneAsync(
        bool extended, uint id, string fingerprint, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            RequireApprovedMcuBroadcast(fingerprint);
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (!before.Running || !before.Frames.Any(x =>
                x.Extended == extended && x.Id == id))
                throw new InvalidOperationException("主控当前没有活动的周期 CAN 0x" +
                    id.ToString("X"));
            var table = before.Frames.Where(x =>
                x.Extended != extended || x.Id != id).ToArray();
            var payload = StationBroadcastProtocol.Encode(table);
            _link!.AuthorizePhysicalBroadcast(fingerprint,
                StationBroadcastProtocol.SetTable, payload);
            await _usb!.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            var result = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (result.Running != (table.Length > 0) ||
                !StationBroadcastProtocol.SameTable(table, result.Frames))
                throw new IOException("主控删除指定周期 CAN 后，其他广播未保持预期状态。");
            Record("显式停止 MCU 周期 CAN：0x" + id.ToString("X") +
                "；其他报文持续发送。");
            return result;
        }
        finally { _lifecycle.Release(); }
    }
}
