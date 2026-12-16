using AutoTest.Specialists.Scan;
using Xunit;

namespace AutoTest.Specialists.Tests;

public sealed class SerialBarcodeFrameDecoderTests
{
    private static List<SerialBarcodeFrame> Feed(SerialBarcodeFrameDecoder decoder,
        string text, DateTimeOffset? started = null, TimeSpan? gap = null)
    {
        var frames = new List<SerialBarcodeFrame>();
        var time = started ?? DateTimeOffset.UtcNow;
        foreach (var b in System.Text.Encoding.ASCII.GetBytes(text))
        {
            var completed = decoder.Push(b, time);
            if (completed is not null) frames.Add(completed);
            time += gap ?? TimeSpan.FromMilliseconds(2);
        }
        return frames;
    }

    [Fact]
    public void TwoConsecutiveCrLfScansProduceExactlyTwoFramesAndPreserveLeadingZeros()
    {
        var decoder = new SerialBarcodeFrameDecoder();
        var frames = Feed(decoder, "UT1-EPBA-H02-000000123456-4372\r\nUT1-EPBA-H02-000000123457-5373\r\n");
        Assert.Equal(2, frames.Count);
        Assert.All(frames, f => Assert.True(f.Accepted));
        Assert.Equal("UT1-EPBA-H02-000000123456-4372", frames[0].Text);
        Assert.Equal("UT1-EPBA-H02-000000123457-5373", frames[1].Text);
    }

    [Fact]
    public void ReadChunksAreNotFramesAndCrOnlyIsAValidTerminator()
    {
        var decoder = new SerialBarcodeFrameDecoder();
        Assert.Empty(Feed(decoder, "UT1-EPBA-"));
        Assert.Empty(Feed(decoder, "H02-000000123456-4372\r"));
        Assert.Equal("UT1-EPBA-H02-000000123456-4372",
            decoder.FlushIdle()!.Text);
    }

    [Fact]
    public void ScannerWithoutSuffixCompletesOnceAfterQuietPeriod()
    {
        var decoder = new SerialBarcodeFrameDecoder();
        var start = DateTimeOffset.UtcNow;
        Assert.Empty(Feed(decoder, "EPB000128", start));
        Assert.Null(decoder.FlushIdle(start.AddMilliseconds(300)));
        var frame = decoder.FlushIdle(start.AddSeconds(1));
        Assert.NotNull(frame);
        Assert.True(frame.Accepted);
        Assert.Equal("EPB000128", frame.Text);
        Assert.Equal("455042303030313238", frame.RawHex);
        Assert.Null(decoder.FlushIdle(start.AddSeconds(2)));
        Assert.Equal("EPB000129",
            Assert.Single(Feed(decoder, "EPB000129\r\n", start.AddSeconds(3))).Text);
    }

    [Fact]
    public void OversizeAndNonAsciiAreDiscardedUntilNextTerminator()
    {
        var decoder = new SerialBarcodeFrameDecoder(8);
        Assert.Empty(Feed(decoder, "0123456789\r"));
        Assert.Equal("SERIAL_FRAME_TOO_LONG", decoder.FlushIdle()!.Code);
        Assert.True(Assert.Single(Feed(decoder, "0000001\n")).Accepted);
        decoder.Push(0xff, DateTimeOffset.UtcNow);
        Assert.Equal("SERIAL_FRAME_NON_ASCII", Assert.Single(Feed(decoder, "123\n")).Code);
    }

    [Fact]
    public void RawHexIncludesActualCrLfAndCrOnlyWithoutDuplicateScan()
    {
        var decoder = new SerialBarcodeFrameDecoder();
        var frame = Assert.Single(Feed(decoder, "00001234\r\n"));
        Assert.True(frame.Accepted);
        Assert.Equal("30303030313233340D0A", frame.RawHex);
        Assert.Null(decoder.FlushIdle());
        Assert.Empty(Feed(decoder, "00001234\r"));
        Assert.Equal("30303030313233340D", decoder.FlushIdle()!.RawHex);
    }

    [Fact]
    public void CrWithoutLfAndImmediateNextBarcodeNeverMergeOrLoseAByte()
    {
        var decoder = new SerialBarcodeFrameDecoder();
        Assert.Empty(Feed(decoder, "FIRST\r"));
        var frames = Feed(decoder, "SECOND\n");
        Assert.Equal(2, frames.Count);
        Assert.Equal("FIRST", frames[0].Text);
        Assert.Equal("SECOND", frames[1].Text);
        Assert.Equal("46495253540D", frames[0].RawHex);
    }

    [Theory]
    [InlineData('\r')]
    [InlineData('\n')]
    public void DelayedDelimiterCannotCompleteAnAbandonedPartialFrame(char delimiter)
    {
        var decoder = new SerialBarcodeFrameDecoder();
        var now = DateTimeOffset.UtcNow;
        Assert.Empty(Feed(decoder, "OLD", now));
        var result = decoder.Push((byte)delimiter, now.AddSeconds(3));
        if (delimiter == '\r') result = decoder.FlushIdle();
        Assert.NotNull(result);
        Assert.False(result.Accepted);
        Assert.Equal("SERIAL_FRAME_GAP", result.Code);
        Assert.Equal("NEW", Assert.Single(Feed(decoder, "NEW\n", now.AddSeconds(4))).Text);
    }

    [Theory]
    [InlineData(false, "SERIAL_FRAME_TOO_LONG")]
    [InlineData(true, "SERIAL_FRAME_NON_ASCII")]
    public void RejectedSuffixlessFrameEventuallyReleasesDecoderWithoutPublishingItsTail(
        bool nonAscii, string expectedCode)
    {
        var decoder = new SerialBarcodeFrameDecoder(8);
        var now = DateTimeOffset.UtcNow;
        if (nonAscii) decoder.Push(0xff, now);
        else Assert.Empty(Feed(decoder, "123456789", now));
        Assert.Empty(Feed(decoder, "TAIL", now.AddMilliseconds(100)));
        Assert.Null(decoder.FlushIdle(now.AddMilliseconds(700)));
        var rejected = decoder.FlushIdle(now.AddSeconds(3));
        Assert.NotNull(rejected);
        Assert.False(rejected.Accepted);
        Assert.Equal(expectedCode, rejected.Code);
        Assert.Null(decoder.FlushIdle(now.AddSeconds(4)));
        Assert.Equal("NEW", Assert.Single(Feed(decoder, "NEW\n", now.AddSeconds(5))).Text);
    }

    [Fact]
    public void InterByteGapNeverReinterpretsTrailingSuffixAsBarcode()
    {
        var decoder = new SerialBarcodeFrameDecoder(512, TimeSpan.FromMilliseconds(50));
        var time = DateTimeOffset.UtcNow;
        decoder.Push((byte)'A', time);
        decoder.Push((byte)'B', time.AddMilliseconds(200));
        var result = decoder.Push((byte)'\n', time.AddMilliseconds(210));
        Assert.Equal("SERIAL_FRAME_GAP", result!.Code);
        Assert.Empty(Feed(decoder, "OK\r"));
        Assert.Equal("OK", decoder.FlushIdle()!.Text);
    }
}
