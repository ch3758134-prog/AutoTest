using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using AutoTest.Application.Production;
using AutoTest.Application.TestAuthoring;
using AutoTest.Core;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Dbc;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using AutoTest.Desktop.Testing;
using AutoTest.Production;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

// WPF permits one Application per process. Run this after parallel collections
// have finished so other STA resource checks cannot observe its lifetime.
[CollectionDefinition("Compiled WPF resources", DisableParallelization = true)]
public sealed class CompiledWpfResourcesCollection;

[Collection("Compiled WPF resources")]
public sealed class CompiledWpfResourceTests
{
    [Fact]
    public void DesktopResourceGraphAndPrimaryEditorViewsInitializeWithoutHardware()
    {
        var folder = Path.Combine(Path.GetTempPath(), "autotest-wpf-resource-" +
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = new AutoTest.Desktop.App();
                try
                {
                    // Load the actual compiled Application resources and BAML.
                    // Do not call Run/OnStartup, show windows or attach hardware.
                    app.InitializeComponent();
                    _ = new AutomaticTestHomeView();
                    _ = new EngineeringCanMonitorView();
                    _ = new SerialScannerSetupView();

                    foreach (var type in new[] { "Wait", "If", "Write", "Expect", "WaveStart" })
                        _ = new TestStepInspector([], [], StepNode.Create(type));

                    // Exercise the same persisted project and TEST session used
                    // by OpenSelectedTestProgramAsync. File I/O runs off this
                    // STA thread; no window is shown and no device is opened.
                    var (workspace, session) = Task.Run(async () =>
                    {
                        var project = new ProjectWorkspaceService();
                        await project.CreateAsync("Resource smoke", folder);
                        var asset = await project.CreateTestProgramAsync("Measured editor");
                        var edit = await project.OpenTestEditorAsync(asset.Id);
                        var tx = new StepEditTransaction(edit.Document);
                        tx.Insert(TestPhase.Test, null, null, 0, StepUiCatalog.NewNode("Wait"));
                        await project.SaveTestEditorAsync(edit, tx.Current);
                        return (project, await project.OpenTestEditorAsync(asset.Id));
                    }).GetAwaiter().GetResult();
                    var hardware = new HardwareConnectionService(physicalHardwareAccessAllowed: false);
                    using var signals = new LiveDbcSignalService(hardware, workspace);
                    var authoring = new TestAuthoringUseCases();
                    var realTest = new RealTestWorkbenchService(hardware, workspace, signals, authoring);
                    using var editor = new TestEditorViewModel(workspace,
                        new TestEditorDialogs(), session, realTest, authoring);
                    // Exercise the actual editor's immutable document cache,
                    // dirty state and undo/redo without showing a window.
                    var serializeCurrent = typeof(TestEditorViewModel).GetMethod(
                        "SerializeCurrentDocument", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic)!;
                    var originalJson = serializeCurrent.Invoke(editor, null);
                    Assert.Same(originalJson, serializeCurrent.Invoke(editor, null));
                    Assert.False(editor.IsDirty);
                    var waitRow = Assert.Single(editor.StepRows,
                        row => row.Item.Step?.Type == "Wait");
                    waitRow.QuickValue = "250";
                    Assert.True(editor.TryCommitQuickValue(waitRow));
                    Assert.True(editor.IsDirty);
                    var editedJson = serializeCurrent.Invoke(editor, null);
                    Assert.NotEqual(originalJson, editedJson);
                    Assert.Same(editedJson, serializeCurrent.Invoke(editor, null));
                    editor.UndoCommand.Execute();
                    Assert.False(editor.IsDirty);
                    editor.RedoCommand.Execute();
                    Assert.True(editor.IsDirty);
                    editor.UndoCommand.Execute();
                    Assert.False(editor.IsDirty);
                    var editorView = new TestEditorView(editor);
                    var step = Assert.Single(StepTreeItem.Walk(editor.StepRoots),
                        item => item.Step?.Type == "Wait");
                    editor.SelectItem(step);
                    Assert.True(editor.EditParametersCommand.CanExecute());
                    editor.EditParametersCommand.Execute();
                    Assert.True(editorView.IsPropertyEditorOpen);
                    Assert.IsType<TestStepInspector>(
                        ((System.Windows.Controls.ContentControl)editorView.FindName("StepPropertyHost")).Content);
                    // Force layout of the populated compiled view and its
                    // inspector, including deferred templates and resources.
                    editorView.Measure(new Size(1200, 800));
                    editorView.Arrange(new Rect(0, 0, 1200, 800));
                    editorView.UpdateLayout();

                    // The shared-flow editor can use the same pinned flow
                    // picker as TEST. Inspect the real control without showing
                    // a window; the current flow must never select itself.
                    var (parentFlow, childFlow) = Task.Run(async () =>
                    {
                        var parent = await workspace.CreatePublicFlowAsync("Parent flow");
                        var child = await workspace.CreatePublicFlowAsync("Child flow");
                        return (await workspace.OpenPublicFlowEditorAsync(parent.Id), child);
                    }).GetAwaiter().GetResult();
                    var flowEditor = new PublicFlowEditorView(workspace, parentFlow);
                    var showFlowInspector = typeof(PublicFlowEditorView).GetMethod(
                        "ShowInspectorAsync", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic)!;
                    ((Task)showFlowInspector.Invoke(flowEditor,
                        [StepNode.Create("CallPublicFlow"), "call-public-flow"])!)
                        .GetAwaiter().GetResult();
                    var flowInspector = Assert.IsType<TestStepInspector>(
                        flowEditor.InspectorHost.Content);
                    Assert.Contains(flowInspector.AvailableFlowChoices,
                        choice => choice.AssetId == childFlow.Id.Value);
                    Assert.DoesNotContain(flowInspector.AvailableFlowChoices,
                        choice => choice.AssetId == parentFlow.AssetId.Value);

                    // Construct both actual shell BAML graphs with the same
                    // offline composition used by their application roots.
                    // A temporary preferences path keeps the user's settings
                    // outside this test. Neither window is shown or loaded.
                    var recent = new RecentProjectStore(Path.Combine(Path.GetTempPath(),
                        Guid.NewGuid().ToString("N"), "settings.json"));
                    var shell = new MainWindowViewModel(workspace,
                        new NewProjectDialogService(workspace, recent),
                        new ProjectFileDialogService(recent), new DbcEditorDialogs(),
                        new TestEditorDialogs(), recent, hardware, realTest, signals, authoring);
                    var engineeringWindow = new MainWindow(shell);
                    Assert.NotNull(engineeringWindow.Content);
                    _ = new ProjectOverviewView(shell);
                    _ = new EngineeringResourcesView { DataContext = shell };
                    shell.ShutdownAsync().GetAwaiter().GetResult();

                    var productionHardware = new HardwareConnectionService(
                        physicalHardwareAccessAllowed: false);
                    using var productionSignals = new LiveDbcSignalService(
                        productionHardware, workspace);
                    var productionTest = new RealTestWorkbenchService(
                        productionHardware, workspace, productionSignals, authoring);
                    var host = new ProductionStationHostViewModel(
                        productionHardware, workspace, productionTest);
                    var productionWindow = new ProductionStationWindow(host);
                    Assert.NotNull(productionWindow.Content);
                    host.ShutdownAsync().GetAwaiter().GetResult();
                }
                finally
                {
                    app.Shutdown();
                }
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try
        {
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "WPF 资源初始化超时。");
            if (failure is not null)
                ExceptionDispatchInfo.Capture(failure).Throw();
        }
        finally
        {
            if (!thread.IsAlive) Directory.Delete(folder, recursive: true);
        }
    }
}
