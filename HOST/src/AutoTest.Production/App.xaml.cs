using System.Windows;
using System.Windows.Threading;
using AutoTest.Desktop.Diagnostics;
using AutoTest.Application.TestAuthoring;
using AutoTest.Application.Production;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using AutoTest.Desktop.Testing;
using AutoTest.OperatorUI.Controls;
using AutoTest.Devices.Station;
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
    private bool _offlineUiReview;
    private bool _webUiReview;
    private static int _errorDialogOpen;
    private static long _nextErrorDialogTick;

    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnClrUnhandledException;
    }

    private static void OnDispatcherUnhandledException(object sender,
        DispatcherUnhandledExceptionEventArgs e)
    {
        var log = UiExceptionReporter.Record("Production WPF dispatcher", e.Exception);
        if (e.Exception is OutOfMemoryException or AccessViolationException) return;
        e.Handled = true;
        if (Environment.TickCount64 < Interlocked.Read(ref _nextErrorDialogTick) ||
            Interlocked.CompareExchange(ref _errorDialogOpen, 1, 0) != 0)
            return;
        Interlocked.Exchange(ref _nextErrorDialogTick, Environment.TickCount64 + 30_000);
        try
        {
            MessageBox.Show(
                "本次生产界面操作发生异常，不能据此认定检测完成。\n" +
                "实际原因：" + UiExceptionReporter.Describe(e.Exception) + "\n" +
                "日志：" + (log ?? "无法写入错误日志") + "\n" +
                "如已启动真实检测，请核对夹具、IGN、FLASH 和工位状态。",
                "生产检测异常", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception displayError)
        {
            UiExceptionReporter.Record("Production dispatcher error dialog", displayError);
        }
        finally { Interlocked.Exchange(ref _errorDialogOpen, 0); }
    }

    private static void OnClrUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception error)
            UiExceptionReporter.Record("Production fatal CLR exception", error);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _offlineUiReview = PhysicalHardwareRuntime.IsOfflineUiReview(e.Args);
        _webUiReview = (_offlineUiReview && e.Args.Contains("--web-ui-review", StringComparer.Ordinal)) ||
            (!_offlineUiReview && e.Args.Contains("--web-ui", StringComparer.Ordinal));
        // The production shell uses WPF-UI and native WPF controls only.
        if (!_offlineUiReview)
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
        }
        // Avoid changing station setup selections by merely scrolling over
        // an unopened combo box; the same interaction rule as Engineering.
        ComboBoxWheelGuard.Install();
        base.OnStartup(e);
    }

    protected override void RegisterTypes(IContainerRegistry registry)
    {
        registry.RegisterInstance(new HardwareConnectionService(
            physicalHardwareAccessAllowed: !_offlineUiReview));
        registry.RegisterSingleton<ProjectWorkspaceService>();
        registry.RegisterSingleton<LiveDbcSignalService>();
        registry.RegisterSingleton<TestAuthoringUseCases>();
        registry.RegisterSingleton<RealTestWorkbenchService>();
        registry.RegisterSingleton<ProductionStationHostViewModel>();
        registry.Register<ProductionStationWindow>();
    }

    protected override Window CreateShell() => _webUiReview
        ? new AutoTest.OperatorUI.WebUi.WebWorkspaceWindow(
            Container.Resolve<ProjectWorkspaceService>(), "production",
            production: Container.Resolve<ProductionStationHostViewModel>().CreateWebHost())
        : Container.Resolve<ProductionStationWindow>();

    protected override void OnExit(ExitEventArgs e)
    {
        _stationLease?.Dispose();
        _stationLease = null;
        base.OnExit(e);
    }
}
