using System.Windows;
using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using AutoTest.Desktop.Diagnostics;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Bootstrap;
using AutoTest.Desktop.Shell;
using AutoTest.Devices.Station;
using Prism.DryIoc;
using Prism.Ioc;

namespace AutoTest.Desktop;

public partial class App : PrismApplication
{
    private StationProcessLease? _stationLease;
    private string? _productionExecutableAfterExit;
    private bool _offlineUiReview;
    private bool _webUiReview;

    public void StartProductionAfterExit(string executablePath) =>
        _productionExecutableAfterExit = executablePath;
    private static int _uiErrorDialogActive;
    private static long _nextUiErrorDialogAt;

    public App()
    {
        // Runtime WPF faults may be raised after an editor has been attached to
        // the visual tree, outside its command's local try/catch.
        DispatcherUnhandledException += OnUiDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnClrUnhandledException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _offlineUiReview = PhysicalHardwareRuntime.IsOfflineUiReview(e.Args);
        _webUiReview = (_offlineUiReview && e.Args.Contains("--web-ui-review", StringComparer.Ordinal)) ||
            (!_offlineUiReview && e.Args.Contains("--web-ui", StringComparer.Ordinal));
        if (!_offlineUiReview)
        {
            _stationLease = StationProcessLease.TryAcquire();
            if (_stationLease is null)
            {
                MessageBox.Show(
                    "独立生产检测程序或另一工程开发程序正在使用当前工位。\n" +
                    "请先停止真实任务并正常退出另一个 AutoTest 程序。\n" +
                    "不会抢占 USB 或强制结束检测。",
                    "工位正在使用", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(-1);
                return;
            }
        }
        // 工程编辑中的封闭下拉框只能通过明确的点击或键盘选择改变值；
        // 鼠标滚轮应滚动属性表单，不应误改 KEY、波形或诊断参数。
        AutoTest.OperatorUI.Controls.ComboBoxWheelGuard.Install();
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stationLease?.Dispose();
        _stationLease = null;
        base.OnExit(e);

        // Never launch while Desktop owns the station: Production will reject
        // the mutex, and no second process may take over an active USB session.
        if (_productionExecutableAfterExit is not { } target) return;
        _productionExecutableAfterExit = null;
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = target,
                WorkingDirectory = Path.GetDirectoryName(target)!,
                UseShellExecute = true
            };
            if (_offlineUiReview)
                startInfo.ArgumentList.Add(PhysicalHardwareRuntime.OfflineUiReviewArgument);
            Process.Start(startInfo);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            UiExceptionReporter.Record("Open independent production EXE", error);
            MessageBox.Show(
                "工程开发已退出，但启动生产检测失败：\n" +
                UiExceptionReporter.Describe(error) + "\n程序：" + target,
                "生产检测启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static void OnUiDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var log = UiExceptionReporter.Record("WPF dispatcher (unhandled)", e.Exception);
        var fatal = e.Exception is OutOfMemoryException or AccessViolationException;
        e.Handled = !fatal;
        if (fatal) return;

        // During a failing data-binding/update storm, nested modal dialogs can
        // themselves lock the dispatcher. Show at most one diagnostic per 30 s;
        // always retain the full error stack in the on-disk log.
        if (Environment.TickCount64 < Interlocked.Read(ref _nextUiErrorDialogAt) ||
            Interlocked.CompareExchange(ref _uiErrorDialogActive, 1, 0) != 0)
            return;
        Interlocked.Exchange(ref _nextUiErrorDialogAt, Environment.TickCount64 + 30_000);
        try
        {
            // A global dispatcher exception does NOT establish that the
            // engineer forgot to save. Display the actual underlying error
            // and the diagnostic location without claiming a completed action.
            // Full context and stack remain in ui-errors.log.
            var cause = UiExceptionReporter.Describe(e.Exception);
            var location = log is null
                ? "错误日志无法写入；请保留以上错误信息。"
                : "详细日志：" + log;
            MessageBox.Show(
                "本次操作未成功，软件已记录原始异常。\n\n" +
                "实际错误：" + cause + "\n\n" + location +
                "\n\n如果发生在夹具或烧录操作期间，请先检查真实工位状态。",
                "AutoTest · 操作异常", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception displayError)
        {
            UiExceptionReporter.Record("Failed to show dispatcher error", displayError);
        }
        finally
        {
            Interlocked.Exchange(ref _uiErrorDialogActive, 0);
        }
    }

    private static void OnClrUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
            UiExceptionReporter.Record("CLR unhandled (fatal)", exception);
    }

    protected override void RegisterTypes(IContainerRegistry registry) =>
        PrismRegistration.RegisterTypes(registry,
            physicalHardwareAccessAllowed: !_offlineUiReview);

    protected override Window CreateShell()
    {
        if (!_webUiReview) return Container.Resolve<MainWindow>();
        // Mounting the web workspace does not connect USB. The native
        // connection command remains under operator control.
        var vm = _offlineUiReview ? null : Container.Resolve<MainWindowViewModel>();
        var desktop = vm is null ? null : new AutoTest.OperatorUI.WebUi.DesktopWebHost(
            vm.ConnectHardwareCommand, vm,
            () => vm.PrepareToolWindowsForCloseAsync(exitingApplication: true),
            vm.ShutdownAsync, vm.BeginUsbShutdownPreparation, vm.CancelUsbShutdownPreparation);
        return new AutoTest.OperatorUI.WebUi.WebWorkspaceWindow(
            Container.Resolve<AutoTest.Desktop.Projects.ProjectWorkspaceService>(), "desktop",
            () => Container.Resolve<AutoTest.Application.Production.HardwareConnectionService>().ConnectedCanHub,
            createWaveSignals: () => Container.Resolve<AutoTest.Desktop.Hardware.LiveDbcSignalService>().Fork(),
            desktop: desktop, realTest: _offlineUiReview ? null :
                Container.Resolve<AutoTest.Desktop.Testing.RealTestWorkbenchService>());
    }
}
