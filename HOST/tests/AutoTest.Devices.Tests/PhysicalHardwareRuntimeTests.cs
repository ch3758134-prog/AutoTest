using AutoTest.Devices.Station;
using Xunit;

namespace AutoTest.Devices.Tests;

public sealed class PhysicalHardwareRuntimeTests
{
    [Theory]
    [InlineData("--offline-ui-review", true)]
    [InlineData("--OFFLINE-UI-REVIEW", true)]
    [InlineData("--offline-ui-reviewing", false)]
    [InlineData("--ui-review", false)]
    public void OfflineReviewSwitchRequiresExactArgument(string argument, bool expected)
    {
        Assert.Equal(expected, PhysicalHardwareRuntime.IsOfflineUiReview([argument]));
    }

    [Fact]
    public void OfflineReviewModeRejectsPhysicalAccessWithOperationContext()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            PhysicalHardwareRuntime.RequirePhysicalAccess("test CAN", [
                "AutoTest.Desktop.exe", PhysicalHardwareRuntime.OfflineUiReviewArgument]));

        Assert.Contains("离线 UI 验收模式", error.Message, StringComparison.Ordinal);
        Assert.Contains("test CAN", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NormalArgumentsKeepPhysicalAccessEnabled()
    {
        var exception = Record.Exception(() =>
            PhysicalHardwareRuntime.RequirePhysicalAccess("test CAN", ["AutoTest.Desktop.exe"]));

        Assert.Null(exception);
    }
}
