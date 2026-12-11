using System.IO;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectWorkspaceThreadingContractsTests
{
    [Fact]
    public void ProjectWorkspacePublishesChangesWithoutOwningWpfDispatcher()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "ProjectWorkspaceService.cs"));

        Assert.Contains("CurrentChanged?.Invoke(this, EventArgs.Empty)", source);
        Assert.DoesNotContain("using System.Windows;", source);
        Assert.DoesNotContain("System.Windows.Application", source);
        Assert.DoesNotContain("Dispatcher", source);
    }

    [Fact]
    public void EngineeringPresentationMarshalsWorkspaceChangesToItsDispatcher()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "MainWindowViewModel.cs"));

        Assert.Contains("_workspace.CurrentChanged += OnWorkspaceChanged;", source);
        Assert.Contains("Application.Current?.Dispatcher", source);
        Assert.Contains("dispatcher.BeginInvoke(new Action(HandleWorkspaceChanged))", source);
        Assert.Contains("dispatcher.HasShutdownStarted", source);
        Assert.Contains("private void HandleWorkspaceChanged()", source);
    }
}
