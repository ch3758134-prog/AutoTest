using System.Windows;
using AutoTest.Application.TestAuthoring;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using AutoTest.Desktop.Testing;
using Prism.DryIoc;
using Prism.Ioc;

namespace AutoTest.Production;

/// <summary>
/// Independent production entry point; never resolves the engineer's
/// MainWindow / MainWindowViewModel or any editing tools.
/// </summary>
public partial class App : PrismApplication
{
    private StationProcessLease? _stationLease;

    protected override void OnStartup(StartupEventArgs e)
    {
        _stationLease = StationProcessLease.TryAcquire();
        if (_stationLease is null)
        {
            MessageBox.Show(
                "另一 AutoTest 工程开发或生产检测程序正在使用本工位。\n" +
                "请在原程序停止真实任务并正常退出，再启动本程序。\n" +
                "软件不会强制关闭另一进程或抢占主控 USB。",
                "工位正由另一程序使用", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(-1);
            return;
        }
        base.OnStartup(e);
    }

    protected override void RegisterTypes(IContainerRegistry registry)
    {
        registry.RegisterSingleton<HardwareConnectionService>();
        registry.RegisterSingleton<ProjectWorkspaceService>();
        registry.RegisterSingleton<LiveDbcSignalService>();
        registry.RegisterSingleton<TestAuthoringUseCases>();
        registry.RegisterSingleton<RealTestWorkbenchService>();
        registry.RegisterSingleton<ProductionStationHostViewModel>();
        registry.Register<ProductionStationWindow>();
    }

    protected override Window CreateShell() => Container.Resolve<ProductionStationWindow>();

    protected override void OnExit(ExitEventArgs e)
    {
        _stationLease?.Dispose();
        _stationLease = null;
        base.OnExit(e);
    }
}
