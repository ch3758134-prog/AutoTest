using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class CanByteDisplayTests
{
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
    }

    [Fact]
    public void LiveMonitorRowHasStableEightByteProjection()
    {
        var data = new MainWindowViewModel.CanMonitorRow(
            "17:22:23.456", "ECU CAN", "0x123", "标准", 8,
            "0001020304050607", 0);
        var row = new MainWindowViewModel.CanIdMonitorRow(data, 1);
        Assert.Equal("00", row.Byte0);
        Assert.Equal("07", row.Byte7);
        Assert.Equal("23.456", row.ShortTime);
        Assert.Equal("17:22:23.456", row.Time);
    }
}
