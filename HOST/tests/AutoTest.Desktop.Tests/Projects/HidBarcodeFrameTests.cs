using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>真实 HID 扫码字节组帧规则；不使用伪造的 USB/主控设备。</summary>
public sealed class HidBarcodeFrameTests
{
    [Fact]
    public void PendingTextTracksOnlyTheCurrentUnfinishedFrame()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        decoder.Push(0x31, false, now);
        decoder.Push(0x32, false, now.AddMilliseconds(5));
        Assert.Equal("12", decoder.PendingText);
        Assert.Equal("12", decoder.Push(0x0D, false, now.AddMilliseconds(10)));
        Assert.Empty(decoder.PendingText);
        decoder.Push(0x33, false, now.AddMilliseconds(20));
        Assert.Equal("3", decoder.PendingText);
    }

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
    public void OversizedHidFrameCannotPublishTrailingValidLookingEcuBarcode()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 520; i++)
            decoder.Push(0x41, false, now.AddMilliseconds(i));
        var tailAt = now.AddMilliseconds(530);
        const string tail = "HYDEPB-LvTong-20261130-00001";
        foreach (var character in tail)
        {
            decoder.Push((ushort)char.ToUpperInvariant(character),
                false, tailAt);
            tailAt = tailAt.AddMilliseconds(1);
        }
        Assert.Null(decoder.Flush(tailAt.AddMilliseconds(600)));
        Assert.Null(decoder.Push(0x0D, false, tailAt.AddMilliseconds(650)));
        // The next independent physical scan may still succeed.
        decoder.Push(0x31, false, tailAt.AddMilliseconds(660));
        Assert.Equal("1", decoder.Push(0x0D, false,
            tailAt.AddMilliseconds(670)));
    }

    [Theory]
    [InlineData(0x08)]
    [InlineData(0x25)]
    [InlineData(0x70)]
    public void UnsupportedKeyInsideHidBarcodeRejectsTheWholeFrame(int key)
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        decoder.Push(0x31, false, now);
        decoder.Push((ushort)key, false, now.AddMilliseconds(10));
        Assert.Equal("HID_FRAME_UNSUPPORTED_KEY", decoder.TakeRejection());
        Assert.Null(decoder.TakeRejection());
        decoder.Push(0x32, false, now.AddMilliseconds(20));
        Assert.Null(decoder.Push(0x0D, false, now.AddMilliseconds(30)));
        decoder.Push(0x33, false, now.AddMilliseconds(40));
        Assert.Equal("3", decoder.Push(0x0D, false, now.AddMilliseconds(50)));
    }

    [Fact]
    public void ModifiedInputInsideBarcodeCannotBeSilentlyRemoved()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        decoder.Push(0x31, false, now);
        decoder.Push(0x11, false, now.AddMilliseconds(10));
        decoder.Push(0x32, false, now.AddMilliseconds(20));
        Assert.Equal("HID_FRAME_MODIFIED", decoder.TakeRejection());
        decoder.Push(0x11, true, now.AddMilliseconds(30));
        decoder.Push(0x33, false, now.AddMilliseconds(40));
        Assert.Null(decoder.Push(0x0D, false, now.AddMilliseconds(50)));
    }

    [Fact]
    public void NewShiftAfterAbandonedFramePreservesUppercaseFirstCharacter()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        decoder.Push(0x61, false, now); // Unrecognized stale scan key.
        decoder.Push(0x42, false, now.AddMilliseconds(20));
        decoder.Push(0x10, false, now.AddSeconds(3));
        decoder.Push(0x41, false, now.AddSeconds(3.01));
        decoder.Push(0x10, true, now.AddSeconds(3.02));
        Assert.Equal("A", decoder.Push(0x0D, false, now.AddSeconds(3.03)));
    }

    [Fact]
    public void DelayedEnterCannotPublishAnAbandonedHidPartialBarcode()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        decoder.Push(0x41, false, now);
        decoder.Push(0x42, false, now.AddMilliseconds(12));
        Assert.Null(decoder.Push(0x0D, false, now.AddSeconds(4)));
        decoder.Push(0x31, false, now.AddSeconds(4.1));
        Assert.Equal("1", decoder.Push(0x0D, false, now.AddSeconds(4.2)));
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
    public void LostModifierKeyUpCannotChangeTheNextEcuBarcode()
    {
        var assembler = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        assembler.Push(0x10, false, now); // Shift down
        assembler.Push(0x41, false, now.AddMilliseconds(5));
        Assert.Equal("A", assembler.Push(0x0D, false, now.AddMilliseconds(15)));

        // A new barcode must not inherit Shift if that key-up was dropped.
        assembler.Push(0x41, false, now.AddMilliseconds(30));
        Assert.Equal("a", assembler.Push(0x0D, false, now.AddMilliseconds(40)));
    }

    [Fact]
    public void LostCtrlKeyUpDoesNotDiscardTheNextBarcode()
    {
        var assembler = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        assembler.Push(0x11, false, now);
        Assert.Null(assembler.Push(0x0D, false, now.AddMilliseconds(10)));
        assembler.Push(0x41, false, now.AddMilliseconds(30));
        Assert.Equal("a", assembler.Push(0x0D, false, now.AddMilliseconds(40)));
    }

    [Fact]
    public void FirstShortBarcodeCompletesWithEnter()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        foreach (var key in "123456")
            decoder.Push((ushort)key, false, now);
        Assert.Equal("123456", decoder.Push(0x0D, false, now.AddMilliseconds(100)));
    }

    [Fact]
    public void ShortBarcodeWithoutSuffixCompletesAfterIdle()
    {
        var decoder = new HidBarcodeFrameAssembler();
        var now = DateTimeOffset.UtcNow;
        foreach (var key in "123456")
            decoder.Push((ushort)key, false, now);
        Assert.Null(decoder.Flush(now.AddMilliseconds(200)));
        Assert.Equal("123456", decoder.Flush(now.AddMilliseconds(600)));
    }
}
