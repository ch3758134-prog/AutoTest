using AutoTest.Devices.Usb;
using Xunit;

namespace AutoTest.Devices.Tests;

/// <summary>Pure byte-contract tests only; hardware lamp voltage still needs bench verification.</summary>
public sealed class ProductionIndicatorFenceTests
{
    private const long Epoch = 19;
    private static byte[] Lamp(byte mask) =>
        UsbWireCodec.EncodeRequest(12, MainControllerCodec.SetLeds, [mask]);

    [Fact]
    public void OnlyExactOneShotFirstRgbGroupIsAllowed()
    {
        var fence = new PhysicalCommandFence();
        Assert.Throws<UnauthorizedAccessException>(
            () => fence.AssertAllowedAndConsume(Lamp(4), Epoch));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => fence.AuthorizeStationIndicator(8, Epoch));
        fence.AuthorizeStationIndicator(4, Epoch);
        Assert.Throws<UnauthorizedAccessException>(
            () => fence.AssertAllowedAndConsume(Lamp(1), Epoch));
        Assert.Throws<UnauthorizedAccessException>(
            () => fence.AssertAllowedAndConsume(Lamp(4), Epoch + 1));
        fence.AssertAllowedAndConsume(Lamp(4), Epoch);
        Assert.Throws<UnauthorizedAccessException>(
            () => fence.AssertAllowedAndConsume(Lamp(4), Epoch));
    }

    [Fact]
    public void IndicatorDoesNotAuthorizeFixtureOrCanWhileFlashIsActive()
    {
        var fence = new PhysicalCommandFence();
        var digest = new string('A', 64);
        var token = fence.AuthorizeProgrammingJob(digest,
            PhysicalCommandFence.FlashConfirmation(digest),
            0x747, 0x18DA50F1, Epoch, 2);
        fence.AuthorizeStationIndicator(2, Epoch);
        fence.AssertAllowedAndConsume(Lamp(2), Epoch);
        Assert.Throws<UnauthorizedAccessException>(
            () => fence.AssertAllowedAndConsume(
                UsbWireCodec.EncodeRequest(13, MainControllerCodec.SetIgn, [1]), Epoch));
        fence.RevokeProgrammingJob(token);
        fence.AuthorizeStationIndicator(0, Epoch);
        fence.Reset();
        Assert.Throws<UnauthorizedAccessException>(
            () => fence.AssertAllowedAndConsume(Lamp(0), Epoch));
    }
}
