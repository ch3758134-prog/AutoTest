using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests;

public sealed class SerialScannerOfflineModeTests
{
    [Fact]
    public async Task OfflineReviewDoesNotEnumerateOrConnectScannerPorts()
    {
        await using var scanner = new SerialScannerWorkbenchViewModel(
            _ => { }, physicalConnectionsAllowed: false);

        Assert.Empty(scanner.AvailablePorts);
        Assert.False(scanner.RefreshPortsCommand.CanExecute());
        Assert.False(scanner.ConnectCommand.CanExecute());

        scanner.RefreshPorts();
        await scanner.RetryAutoConnectAsync();

        Assert.Empty(scanner.AvailablePorts);
        Assert.False(scanner.IsConnected);
        Assert.Contains("离线 UI 验收模式", scanner.DeviceStatus, StringComparison.Ordinal);
    }
}
