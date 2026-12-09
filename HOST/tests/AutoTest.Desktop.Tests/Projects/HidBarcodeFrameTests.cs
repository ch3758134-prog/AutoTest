using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>真实 HID 扫码字节组帧规则；不使用伪造的 USB/主控设备。</summary>
public sealed class HidBarcodeFrameTests
{
    [Fact]
    public void HoneywellKeyboardWedgePreservesMixedCaseAndHyphen()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        var expected = "HYDEPB-LvTong-20261130-00001";
        string? completed = null;
        foreach (var character in expected)
        {
            var uppercase = character is >= 'A' and <= 'Z';
            if (uppercase)
                decoder.Push(0x10, false, now);
            var key = character switch
            {
                '-' => (ushort)0xBD,
                _ => (ushort)char.ToUpperInvariant(character)
            };
            completed = decoder.Push(key, false, now.AddMilliseconds(12));
            decoder.Push(key, true, now.AddMilliseconds(14));
            if (uppercase)
                decoder.Push(0x10, true, now.AddMilliseconds(16));
            now = now.AddMilliseconds(20);
        }
        Assert.Null(completed);
        Assert.Equal(expected, decoder.Push(0x0D, false, now));
        Assert.Null(decoder.Push(0x0D, true, now));
        Assert.Null(decoder.Flush(now.AddSeconds(1)));
    }

    [Fact]
    public void ScannerWithoutTerminatorCompletesAfterIdle()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        decoder.Push(0x31, false, now);
        decoder.Push(0x32, false, now.AddMilliseconds(10));
        Assert.Null(decoder.Flush(now.AddMilliseconds(200)));
        Assert.Equal("12", decoder.Flush(now.AddMilliseconds(550)));
        Assert.Null(decoder.Flush(now.AddSeconds(1)));
    }

    [Fact]
    public void SlowIncompleteInputIsNotCombinedWithNextFrame()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        decoder.Push(0x41, false, now);
        decoder.Push(0x42, false, now.AddSeconds(3));
        Assert.Equal("b", decoder.Push(0x0D, false, now.AddSeconds(3.1)));
    }
    [Fact]
    public void FastPhysicalScanCanIdentifyUnknownHidVendor()
    {
        var at = DateTimeOffset.UtcNow;
        Assert.True(HidScannerRecognition.LooksLikeFastScan(
            "HYDEPB-LvTong-20261130-00001",
            at, at.AddMilliseconds(900)));
    }

    [Theory]
    [InlineData("SHORT123", 200)]
    [InlineData("HYDEPB-LvTong-20261130-00001", 5000)]
    [InlineData("abcdefghijklmnopqrstuvwx", 300)]
    public void IncompleteOrSlowHumanLikeInputDoesNotAutoBind(
        string text, int elapsedMs)
    {
        var at = DateTimeOffset.UtcNow;
        Assert.False(HidScannerRecognition.LooksLikeFastScan(
            text, at, at.AddMilliseconds(elapsedMs)));
    }

    [Fact]
    public void WpfKeyboardFallbackAcceptsRapidBarcodeAndEnter()
    {
        var capture = new ProductionKeyboardWedgeCapture();
        var began = DateTimeOffset.UtcNow;
        var barcode = "HYDEPB-LvTong-20261130-00001";
        for (var i = 0; i < barcode.Length; i++)
            capture.PushText(barcode[i].ToString(), began.AddMilliseconds(i * 12));
        Assert.Equal(barcode, capture.Terminate(began.AddMilliseconds(400)));
        Assert.Null(capture.Flush(began.AddSeconds(2)));
    }

    [Fact]
    public void WpfKeyboardFallbackWorksWithoutEnterSuffix()
    {
        var capture = new ProductionKeyboardWedgeCapture();
        var began = DateTimeOffset.UtcNow;
        var barcode = "HYDEPB-LvTong-20261130-00001";
        for (var i = 0; i < barcode.Length; i++)
            capture.PushText(barcode[i].ToString(), began.AddMilliseconds(i * 12));
        Assert.Null(capture.Flush(began.AddMilliseconds(500)));
        Assert.Equal(barcode, capture.Flush(began.AddMilliseconds(800)));
    }

    [Fact]
    public void ShortBarcodeWithoutSuffixRemainsValidAfterIdle()
    {
        var capture = new ProductionKeyboardWedgeCapture();
        var began = DateTimeOffset.UtcNow;
        for (var i = 0; i < 6; i++)
            capture.PushText((i + 1).ToString(), began.AddMilliseconds(i * 20));
        Assert.Null(capture.Flush(began.AddMilliseconds(400)));
        Assert.Equal("123456", capture.Flush(began.AddMilliseconds(700)));
    }

    [Fact]
    public void WpfKeyboardFallbackRejectsPasteAndSlowTyping()
    {
        var capture = new ProductionKeyboardWedgeCapture();
        var began = DateTimeOffset.UtcNow;
        capture.PushText("HYDEPB-LvTong-20261130-00001", began);
        Assert.Null(capture.Terminate(began.AddMilliseconds(10)));
        for (var i = 0; i < 16; i++)
            capture.PushText("1", began.AddMilliseconds(i * 400));
        Assert.Null(capture.Terminate(began.AddMilliseconds(6500)));
    }

    [Fact]
    public void MissingStartTimestampNeverBecomesTrustedScanner()
    {
        Assert.False(HidScannerRecognition.LooksLikeFastScan(
            "HYDEPB-LvTong-20261130-00001", null, DateTimeOffset.UtcNow));
    }

}
