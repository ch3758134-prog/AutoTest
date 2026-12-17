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

    [Theory]
    [InlineData("TestEditorViewModel.cs")]
    [InlineData("TestProjectWorkbenchViewModel.cs")]
    public void EditorCloseAwaitsItsOwnSaveRatherThanDiscardingOrBlockingTheFirstClick(
        string sourceName)
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", sourceName));
        var close = source.Substring(source.IndexOf(
            "public async Task<bool> SaveForCloseAsync()", StringComparison.Ordinal));
        Assert.Contains("var saving = _saveCompletion?.Task;", close);
        Assert.Contains("if (saving is null || !await saving || IsBusy) return false;", close);
        Assert.Contains("completion.TrySetResult(saved)", source);
        Assert.Contains("return !IsBusy && !IsDirty;", close);
        if (sourceName == "TestProjectWorkbenchViewModel.cs")
            Assert.Contains("if (!saved) _autosaveTimer.Stop();", source);
    }

    [Fact]
    public void ClosedTestEditorsStopTimersAndSharedSelectionSubscriptions()
    {
        var shell = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "MainWindowViewModel.cs"));
        var project = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestProjectWorkbenchViewModel.cs"));
        var test = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        Assert.Contains("DisposeClosedEditor(tab);", shell);
        Assert.Contains("foreach (var tab in closed) DisposeClosedEditor(tab);", shell);
        Assert.Contains("_selection.Changed -= OnNavigationSelectionChanged;", project);
        Assert.Contains("_periodicStatusTimer.Stop();", project);
        Assert.Contains("_autosaveTimer.Stop();", project.Substring(
            project.IndexOf("public void Dispose()", StringComparison.Ordinal)));
        Assert.Contains("_autosaveTimer.Stop();", test.Substring(
            test.IndexOf("public void Dispose()", StringComparison.Ordinal)));
    }

    [Fact]
    public void ResourceRefreshUsesCurrentGenerationAndIndependentFailureBoundaries()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "MainWindowViewModel.Resources.cs"));
        Assert.Contains("generation == _engineeringResourcesRefreshGeneration", source);
        Assert.Contains("EngineeringResourcesFingerprint(_workspace.Current)", source);
        Assert.Equal(4, source.Split("if (!IsCurrentRefresh()) return;",
            StringSplitOptions.None).Length - 1);
        var flashLoad = source.IndexOf("await NativeFlashProfileStore.LoadAsync(root)",
            StringComparison.Ordinal);
        Assert.True(flashLoad > 0);
        Assert.Contains("标准波形读取失败", source[..flashLoad]);
        Assert.DoesNotContain("EngineeringWaveStandards.Clear()", source[flashLoad..]);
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
