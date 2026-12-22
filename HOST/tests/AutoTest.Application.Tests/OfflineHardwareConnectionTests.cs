using AutoTest.Application.Production;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class OfflineHardwareConnectionTests
{
    [Fact]
    public async Task DefaultHardwareConnectionServiceKeepsNormalPhysicalAccessEnabled()
    {
        await using var hardware = new HardwareConnectionService();

        Assert.True(hardware.PhysicalHardwareAccessAllowed);
        Assert.False(hardware.HasSession);
    }

    [Fact]
    public async Task DisabledHardwareConnectionFailsBeforeCreatingUsbSession()
    {
        await using var hardware = new HardwareConnectionService(
            physicalHardwareAccessAllowed: false);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => hardware.ConnectAsync());

        Assert.Contains("离线 UI 验收模式", error.Message, StringComparison.Ordinal);
        Assert.False(hardware.HasSession);
        Assert.False(hardware.IsConnected);
    }
}
