using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class EngineeringWorkspaceLayoutTests
{
    [Fact]
    public void LayoutClampsInvalidDimensionsWithoutChangingVisibility()
    {
        var layout = new EngineeringWorkspaceLayout(-1, 5000, false).Normalize();
        Assert.Equal(210, layout.TreeWidth);
        Assert.Equal(600, layout.CanWidth);
        Assert.False(layout.CanVisible);
    }

    [Fact]
    public void ProjectChangesHaveOneUiDispatchedResourceAndNavigationOwner()
    {
        static string Source(string name) => File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "SourceContracts", name));

        var main = Source("MainWindowViewModel.cs");
        var resources = Source("MainWindowViewModel.Resources.cs");
        var navigation = Source("MainWindowViewModel.EngineeringNavigation.cs");
        Assert.Contains("_workspace.CurrentChanged += OnWorkspaceChanged;", main);
        Assert.Contains("dispatcher.BeginInvoke(new Action(HandleWorkspaceChanged))", main);
        var start = main.IndexOf("private void HandleWorkspaceChanged()",
            StringComparison.Ordinal);
        var end = main.IndexOf("public sealed record CanMonitorRow", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var handler = main[start..end];
        Assert.Contains("RefreshEngineeringResourceWorkspaceState();", handler);
        Assert.Contains("OpenEngineeringHomeCommand.RaiseCanExecuteChanged();", handler);
        Assert.Contains("private void RefreshEngineeringResourceWorkspaceState()", resources);
        Assert.DoesNotContain("_workspace.CurrentChanged +=", resources);
        Assert.DoesNotContain("_workspace.CurrentChanged +=", navigation);
    }

    [Fact]
    public void CompactCanTimeRetainsMillisecondResolution()
    {
        var sample = new MainWindowViewModel.CanMonitorRow(
            "17:35:42.386", "CAN1", "0x160", "标准", 8,
            "00 01 02 03 04 05 06 07", 0);
        var row = new MainWindowViewModel.CanIdMonitorRow(sample, 1);
        Assert.Equal("35:42.386", row.CompactTime);
        Assert.Equal("17:35:42.386", row.Time);
        Assert.Equal(sample.Data, row.Data);
        Assert.Equal("35:42.386", sample.CompactTime);
        var decoded = new MainWindowViewModel.DecodedCanRow(
            "17:35:42.386", "Speed", "0", "km/h", "Valid");
        Assert.Equal("35:42.386", decoded.CompactTime);
    }
}
