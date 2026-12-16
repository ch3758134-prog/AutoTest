using System.IO;
using AutoTest.Devices.Usb;

namespace AutoTest.Application.Production;

public sealed partial class HardwareConnectionService
{
    /// <summary>
    /// Fixed single ECU station: LED1=red, LED2=yellow, LED3=green.
    /// LED4..6 are reserved, always OFF in production. One 0x1C write is
    /// transport-authorized for the exact mask, then read back via 0x1B.
    /// Readback proves MCU GPIO, not lamp voltage or lamp illumination.
    /// </summary>
    public async Task SetProductionIndicatorAsync(
        byte mask, CancellationToken ct = default, long expectedStationEpoch = 0)
    {
        if (mask is not (0 or 1 or 2 or 4))
            throw new ArgumentOutOfRangeException(nameof(mask),
                "单工位指示只允许关闭、红、黄、绿之一。");
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            var link = _link;
            var epoch = CurrentStationEpoch;
            if (session is null || link is null || !IsConnected || epoch <= 0)
                throw new IOException("主控 USB 未连接，工位状态灯未更新。");
            if (expectedStationEpoch > 0 && epoch != expectedStationEpoch)
                throw new IOException(
                    "工位状态灯请求属于旧 USB 会话，未向新的主控发送输出。");

            // Probe capability from the real firmware before writing anything.
            var current = await session.RequestAsync(MainControllerCodec.GetLeds,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct);
            if (current.Payload.Length != 1 || (current.Payload[0] & 0xC0) != 0)
                throw new InvalidDataException("主控 LED GPIO 0x1B 回读格式不正确。");
            if (epoch != CurrentStationEpoch || !ReferenceEquals(_usb, session))
                throw new IOException("工位灯发送前 USB 会话已更换。");

            link.AuthorizeStationIndicator(mask);
            await session.RequestAsync(MainControllerCodec.SetLeds,
                new byte[] { mask }, TimeSpan.FromSeconds(3), ct);
            var actual = await session.RequestAsync(MainControllerCodec.GetLeds,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct);
            if (actual.Payload.Length != 1 || actual.Payload[0] != mask)
                throw new IOException("主控 LED GPIO 写入后读回与目标状态不一致。");
            if (epoch != CurrentStationEpoch || !ReferenceEquals(_usb, session))
                throw new IOException("工位灯读回时 USB 会话已更换。");
            Record("单工位 LED GPIO 0x" + mask.ToString("X2") +
                " 已读回；仅代表 MCU 电平，不是实际灯亮证明。");
        }
        finally { _lifecycle.Release(); }
    }
}
