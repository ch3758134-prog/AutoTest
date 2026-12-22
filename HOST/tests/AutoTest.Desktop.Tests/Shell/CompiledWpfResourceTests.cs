using System.Runtime.ExceptionServices;
using System.Threading;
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

                    var workspace = new ProjectWorkspaceService();
                    var hardware = new HardwareConnectionService(physicalHardwareAccessAllowed: false);
                    using var signals = new LiveDbcSignalService(hardware, workspace);
                    var authoring = new TestAuthoringUseCases();
                    var realTest = new RealTestWorkbenchService(hardware, workspace, signals, authoring);
                    var session = new TestEditorSession(ProjectId.New(), "", AssetId.New(),
                        1, "Resource smoke", "", "", TestDocument.Create("Resource smoke"));
                    using var editor = new TestEditorViewModel(workspace,
                        new TestEditorDialogs(), session, realTest, authoring);
                    _ = new TestEditorView(editor);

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
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "WPF 资源初始化超时。");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
