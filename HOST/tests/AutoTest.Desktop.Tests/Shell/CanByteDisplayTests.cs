using AutoTest.Desktop.Shell;
using AutoTest.Contracts;
using AutoTest.Devices.Can;
using System.Buffers.Binary;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class CanByteDisplayTests
{
    [Fact]
    public void HardwareRxPayloadShowsExactEightBytesInPhysicalOrder()
    {
        // TestCtr USB 0x41: physical port, IDE, LE ID, DLC, eight MCAL bytes.
        var usbPayload = new byte[CanFrameCodec.PayloadLength];
        usbPayload[0] = StationCanWiring.DutPort;
        usbPayload[1] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(usbPayload.AsSpan(2), 0x321);
        usbPayload[6] = 8;
        byte[] actual = [0x01, 0xA0, 0x00, 0xFE, 0x11, 0x80, 0x7F, 0xFF];
        actual.CopyTo(usbPayload, 7);

        Assert.True(CanFrameCodec.FromUsbPayload(
            usbPayload, StationCanWiring.Current, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal(BusRole.DutCan, decoded.Role);
        Assert.Equal(actual, decoded.Data.ToArray());
        Assert.Equal(8, decoded.Dlc);
        var observed = new MainWindowViewModel.CanMonitorRow(
            "12:34:56.789", StationCanWiring.DutDisplayName,
            "0x321", "标准", decoded.Dlc,
            Convert.ToHexString(decoded.Data.AsSpan()), 0);
        var row = new MainWindowViewModel.CanIdMonitorRow(observed, 1);
        Assert.Equal("01 A0 00 FE 11 80 7F FF", row.SpacedData);
        Assert.Equal("01A000FE11807FFF", row.CompactData);
    }

    [Fact]
    public void ShortDlcNeverShowsUsbPaddingAndNewDlcReformatsWithoutStaleTail()
    {
        var usbPayload = new byte[CanFrameCodec.PayloadLength];
        usbPayload[0] = StationCanWiring.DutPort;
        BinaryPrimitives.WriteUInt32LittleEndian(usbPayload.AsSpan(2), 0x200);
        usbPayload[6] = 3;
        byte[] raw = [0x00, 0xBE, 0xEF, 0xDE, 0xAD, 0x99, 0x88, 0x77];
        raw.CopyTo(usbPayload, 7);
        Assert.True(CanFrameCodec.FromUsbPayload(
            usbPayload, StationCanWiring.Current, out var decoded));
        Assert.Equal(new byte[] { 0x00, 0xBE, 0xEF }, decoded!.Data.ToArray());
        var three = new MainWindowViewModel.CanMonitorRow(
            "12:34:56.789", "ECU CAN", "0x200", "标准", decoded.Dlc,
            Convert.ToHexString(decoded.Data.AsSpan()), 0);
        var row = new MainWindowViewModel.CanIdMonitorRow(three, 1);
        Assert.Equal("00 BE EF", row.SpacedData);
        Assert.Equal("00BEEF", row.CompactData);
        Assert.DoesNotContain("DE AD", row.SpacedData);
        Assert.Equal("—", CanByteDisplay.At(three.Data, 3, 3));
        var snapshot = row.Snapshot();
        Assert.Equal(row.SpacedData, snapshot.SpacedData);
    }

    [Fact]
    public void EightByteFrameUsesExactlyEightHexSlots()
    {
        var data = "01 02 0a ff 00 11 22 33";
        Assert.Equal(new[] { "01", "02", "0A", "FF", "00", "11", "22", "33" },
            Enumerable.Range(0, 8).Select(i => CanByteDisplay.At(data, 8, i)).ToArray());
        Assert.Equal("01 02 0A FF 00 11 22 33",
            CanByteDisplay.Spaced("01020aff00112233", 8));
    }

    [Fact]
    public void ShortDlcNeverFakesEightReceivedBytes()
    {
        Assert.Equal("03", CanByteDisplay.At("01 02 03", 3, 2));
        Assert.Equal("—", CanByteDisplay.At("01 02 03", 3, 3));
        Assert.Equal("01 02 03", CanByteDisplay.Spaced("01 02 03", 3));
        Assert.Equal("010203", CanByteDisplay.Compact("01 02 03", 3));
        Assert.Equal("010203", CanByteDisplay.Compact("01 02 03 FF FF", 3));
    }

    [Fact]
    public void LiveMonitorRowDisplaysCompleteCanPayloadAsOneHexField()
    {
        var data = new MainWindowViewModel.CanMonitorRow(
            "17:22:23.456", "ECU CAN", "0x123", "标准", 8,
            "0001020304050607", 0);
        var row = new MainWindowViewModel.CanIdMonitorRow(data, 1);
        Assert.Equal("00 01 02 03 04 05 06 07", row.SpacedData);
        Assert.Equal("0001020304050607", row.CompactData);
        Assert.Equal("17:22:23", row.MonitorTime);
        Assert.Equal("23.456", row.Time[^6..]);
        Assert.Equal("17:22:23.456", row.Time);
    }

    [Fact]
    public void PauseSnapshotKeepsPayloadTimeAndCountWhileLiveRowChanges()
    {
        var first = new MainWindowViewModel.CanMonitorRow(
            "17:22:23.456", "ECU CAN", "0x123", "标准", 8,
            "0001020304050607", 0);
        var row = new MainWindowViewModel.CanIdMonitorRow(first, 1, 5);
        var snapshot = row.Snapshot();
        Assert.NotSame(row, snapshot);
        Assert.Equal("17:22:23", snapshot.MonitorTime);
        Assert.Equal("0001020304050607", snapshot.CompactData);
        Assert.Equal("5", snapshot.CountDisplay);
        Assert.Equal(row.Time, snapshot.Time);
        Assert.Equal(row.Dlc, snapshot.Dlc);
    }
}
