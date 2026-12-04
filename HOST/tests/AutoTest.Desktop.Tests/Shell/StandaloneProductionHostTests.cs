using System.Runtime.ExceptionServices;
using System.Threading;
using AutoTest.Desktop.Shell;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Application-boundary contract, without starting a real USB link, scanner,
/// or attempting a production scan in unit tests.
/// </summary>
public sealed class StandaloneProductionHostTests
{
    [Fact]
    public void ProductionHostConstructsWithoutEngineeringShellOrEditor()
    {
        var constructor = Assert.Single(typeof(ProductionStationHostViewModel).GetConstructors());
        var parameters = constructor.GetParameters().Select(p => p.ParameterType).ToArray();
        Assert.DoesNotContain(typeof(MainWindowViewModel), parameters);
        Assert.DoesNotContain(typeof(MainWindow), parameters);
        Assert.Contains(typeof(HardwareConnectionService), parameters);
        Assert.Contains(typeof(RealTestWorkbenchService), parameters);
        Assert.Contains(typeof(ProjectWorkspaceService), parameters);
    }

    [Fact]
    public void InstalledEcuProjectWindowCanLoadItsCompiledWpfMarkup()
    {
        // Reproduces the real production "工程" button's window creation.
        // The actual compiled BAML must match the generated Connect(...) code.
        // A stale TextBox/Button connection ID fails at InitializeComponent().
        Exception? failure = null;
        var initialized = false;
        var thread = new Thread(() =>
        {
            try
            {
                var registry = new StationEcuProjectRegistry(
                    Path.Combine(Path.GetTempPath(),
                        "autotest-window-smoke-" + Guid.NewGuid().ToString("N") + ".json"));
                var window = new StationBarcodeBindingsWindow(registry, () => true, () => { });
                initialized = window.Content is not null;
                window.Close();
            }
            catch (Exception error)
            {
                failure = error;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "ECU 工程窗口初始化超时。");
        if (failure is not null)
            ExceptionDispatchInfo.Capture(failure).Throw();
        Assert.True(initialized, "ECU 工程窗口未创建完整的 WPF 内容。");
    }

    [Fact]
    public void SeparateStationRetainsOneRealOperatorExecutionType()
    {
        var property = typeof(ProductionStationHostViewModel)
            .GetProperty(nameof(ProductionStationHostViewModel.Operator));
        Assert.NotNull(property);
        Assert.Equal(typeof(AutomaticTestHomeViewModel), property!.PropertyType);
        // Existing physical execution and production Inspection logic remains
        // one path; no alternative simulator or separate production recipe.
        Assert.NotNull(typeof(AutomaticTestHomeViewModel)
            .GetMethod(nameof(AutomaticTestHomeViewModel.StopOperatorForShutdownAsync)));
    }
}
