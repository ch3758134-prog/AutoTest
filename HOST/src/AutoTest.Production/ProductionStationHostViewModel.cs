using System.IO;
using System.Windows;
using System.Windows.Threading;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Shell;
using AutoTest.Projects.Project;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;

using AutoTest.Application.Production;
using AutoTest.Application.WebUi;
using AutoTest.OperatorUI.WebUi;
namespace AutoTest.Production;

/// <summary>
/// Composition root for the SEPARATE production executable.
/// This is not MainWindowViewModel, has no authoring menus or TEST editor,
/// and never switches the user's IDE workspace. The production operator
/// reads the same saved project and uses the SAME physical execution engine.
/// </summary>
public sealed class ProductionStationHostViewModel : BindableBase
{
    private readonly HardwareConnectionService _hardware;
    private readonly RealTestWorkbenchService _realTest;
    // Production alone requires a true functional verdict across ordered TEST.
    // Engineering action-only diagnostics remain a supported authoring mode.
    private readonly AutomaticTestPlanService _plans = new(formalProduction: true);
    private readonly StationEcuProjectRegistry _projects = new();
    private readonly ProductionStationProjectActivationService _projectActivation;
    private readonly SerialScannerWorkbenchViewModel _scanner;
    private readonly SemaphoreSlim _usbGate = new(1, 1);
    private readonly DispatcherTimer _usbRetry = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(3)
    };
    private SerialScannerWindow? _scannerWindow;
    private StationEcuProjectsWindow? _bindingsWindow;
    private ProductionInspectionHistoryWindow? _historyWindow;
    private ProductionHidScanner? _hidScanner;
    private bool _closing;
    private bool _shutdownCompleted;
    private bool _operatorDisposed;
    private bool _scannerDisposed;
    private bool _hardwareDisposed;
    private bool _importing;
    private bool _activatingProject;
    private bool _started;
    private Task? _startupRestoreTask;
    private TaskCompletionSource? _importCompletion;
    private TaskCompletionSource? _activationCompletion;
    private DateTimeOffset _nextConnectAttempt = DateTimeOffset.MinValue;
    private string _status = "准备生产工位";

    public ProductionStationHostViewModel(HardwareConnectionService hardware,
        ProjectWorkspaceService projectWorkspace, RealTestWorkbenchService realTest)
    {
        _hardware = hardware;
        _realTest = realTest;
        _projectActivation = new(hardware, _plans, _projects);
        _scanner = new SerialScannerWorkbenchViewModel(SetStatusOnUi,
            physicalConnectionsAllowed: hardware.PhysicalHardwareAccessAllowed,
            canRouteBarcode: () => _started && !_closing &&
                _startupRestoreTask is { IsCompletedSuccessfully: true });
        Operator = new AutomaticTestHomeViewModel(_plans, hardware, _scanner,
            projectWorkspace, realTest,
            () => { }, // Production has no engineering workspace to open.
            OpenScannerSettings, () => true, _projects, ActivateProjectAsync,
            OpenBarcodeBindings, ImportProjectAsync);
        ImportProjectCommand = Operator.ImportProductionProjectCommand;
        OpenScannerSettingsCommand = new DelegateCommand(OpenScannerSettings);
        OpenBarcodeBindingsCommand = new DelegateCommand(OpenBarcodeBindings);
        OpenHistoryCommand = new DelegateCommand(OpenHistory);
        OpenStorageCommand = new DelegateCommand(OpenStorage);
        _usbRetry.Tick += async (_, _) => await MaintainUsbAsync();
    }

    // Production window owns the Win32 Raw Input listener; the same station
    // scanner model also receives the already-configured virtual COM source.
    // Attaching a listener is observation only, never physical TEST authority.
    public SerialScannerWorkbenchViewModel PhysicalScanner => _scanner;
    public bool CanObservePhysicalScanner =>
        _hardware.PhysicalHardwareAccessAllowed && _started && !_closing &&
        _startupRestoreTask is { IsCompletedSuccessfully: true };

    public AutomaticTestHomeViewModel Operator { get; }
    public DelegateCommand ImportProjectCommand { get; }
    public DelegateCommand OpenScannerSettingsCommand { get; }
    public DelegateCommand OpenBarcodeBindingsCommand { get; }
    public DelegateCommand OpenHistoryCommand { get; }
    public DelegateCommand OpenStorageCommand { get; }

    // The web surface receives only the same operator projections used by
    // the station window. All actions remain on the existing native owner.
    public ProductionWebHost CreateWebHost() => new(StartAsync, ShutdownAsync,
        () => new ProductionUiSnapshot(Operator.ProductionHeadline, Operator.ProductionGuidance,
            Operator.ProductionDisplayStage, Operator.CurrentInspectionBarcode, Operator.DeviceStatus,
            Operator.ScannerDetail, Operator.ProductionResultLabel, Operator.ProductionFixtureState,
            Operator.ProductionFlashState, Operator.ProductionTestState, Operator.ProductionRecordState,
            Operator.ProductionCurrentCase, Operator.ProductionCurrentStep, Operator.ProductionMeasuredValue,
            Operator.ProductionExpectedValue, Operator.ProductionFailure, Operator.IsOperatorRunning,
            Operator.Cases.Select(c => new ProductionUiCase(c.Index, c.Name, c.State)).ToArray(),
            Operator.ProductionStepTimeline.TakeLast(1000).Select(s =>
                new ProductionUiStep(s.CaseIndex.ToString(), s.Time, s.Name, s.State, s.IsCase)).ToArray()),
        Operator.RequestSoftwareStartCommand,
        () => _hardware.PhysicalHardwareAccessAllowed && Operator.CanRequestSoftwareStart,
        Operator.StopOperatorVerificationCommand, ImportProjectCommand, OpenScannerSettingsCommand,
        OpenBarcodeBindingsCommand, Operator.PauseOperatorCommand, Operator.ResetEmergencyStopCommand,
        OpenStorageCommand, OpenHistoryCommand, AttachScanner, DetachScanner);

    private void AttachScanner(Window window)
    {
        if (!CanObservePhysicalScanner || _hidScanner is not null) return;
        _hidScanner = new ProductionHidScanner(_scanner, () => CanObservePhysicalScanner);
        try { _hidScanner.Attach(window); }
        catch (Exception error) when (error is not OutOfMemoryException and not AccessViolationException)
        {
            DetachScanner();
            _scanner.ReportHidError("USB HID 扫码未启用；COM 扫码仍可使用：" + error.Message);
        }
    }

    private void DetachScanner()
    {
        _hidScanner?.Dispose();
        _hidScanner = null;
    }

    private void OpenStorage()
    {
        if (StationIsBusy)
        {
            MessageBox.Show("请先结束本台检测，再调整保存位置。", "数据存储");
            return;
        }
        try
        {
            var dialog = new InspectionStorageSettingsWindow { Owner = global::System.Windows.Application.Current?.MainWindow };
            dialog.ShowDialog();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        { MessageBox.Show(error.Message, "数据存储", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private void SetStatusOnUi(string message)
    {
        var dispatcher = global::System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.BeginInvoke(new Action(() => Status = message));
        else Status = message;
    }

    public async Task StartAsync()
    {
        if (_started || _closing) return;
        _started = true;
        if (_hardware.PhysicalHardwareAccessAllowed)
        {
            // USB is a device connection, not a project resource. Start it now,
            // without waiting for the last project's TEST/FLASH files to load.
            _usbRetry.Start();
            _ = MaintainUsbAsync();
        }
        else
            Status = "离线 UI 验收模式 · USB、COM、HID 与实体命令已禁用";
        // The owner must await this restoration before disposing the operator
        // during a fast window close. It never authorizes a scan or START.
        _startupRestoreTask = RestoreStartupProjectAsync();
        await _startupRestoreTask;
    }

    private async Task RestoreStartupProjectAsync()
    {
        try
        {
            await Operator.RestoreAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (!_closing)
                Status = "生产工程读取失败：" + error.Message;
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Restore station project on production startup", error);
        }
    }

    private bool PhysicalStationIsBusy =>
        _closing || _realTest.IsRunning || Operator.IsOperatorRunning ||
        _hardware.IsTestRunApproved || _hardware.HasManualCanRowLeases ||
        _hardware.IsFlashSecuritySensitive || _hardware.IsManualCanBatchApproved ||
        _hardware.IsManualKeyActionApproved;

    private bool StationIsBusy => PhysicalStationIsBusy || _importing || _activatingProject;
    public bool IsStationBusyForStorage => StationIsBusy;

    /// <summary>
    /// No engineer's Current project, no copied TEST or approval marker.
    /// A saved station project is read atomically; FLASH bitrate is applied
    /// only when the real controller is connected and not executing.
    /// </summary>
    private async Task<bool> ActivateProjectAsync(StationEcuProject selected)
    {
        if (StationIsBusy)
            throw new InvalidOperationException("当前工位正在执行真实任务，不能切换 ECU 工程。");

        // Reserve the whole activation, including time spent waiting for USB.
        // A second scan, import or reconnect must not overlap model loading.
        _activatingProject = true;
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        _activationCompletion = completion;
        try
        {
            await _usbGate.WaitAsync();
            try
            {
                // The operator could have started or shutdown could have
                // begun while this activation was waiting for the USB gate.
                if (PhysicalStationIsBusy || _importing)
                    throw new InvalidOperationException("工位状态已改变，不能切换 ECU 工程。");
                var exact = await _projectActivation.ActivateAsync(selected);
                if (!_closing)
                    Status = "当前 ECU 工程：" + exact.ProjectName + " · 等待扫码";
                return true;
            }
            finally { _usbGate.Release(); }
        }
        finally
        {
            _activatingProject = false;
            completion.TrySetResult();
            _activationCompletion = null;
        }
    }

    private async Task ImportProjectAsync()
    {
        if (StationIsBusy)
        {
            Operator.ReportProductionImportError("工位正在运行或处理其他工程，请完成本台后再导入。");
            return;
        }

        _importing = true;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _importCompletion = completion;
        try
        {
            Operator.SetProductionImportInProgress(true);
            var dialog = new OpenFileDialog
            {
                Title = "选择 ECU 工程",
                Filter = "ECU 工程 (*.autotest)|*.autotest|" +
                    "完整 ECU 工程包 (*.atpkg)|*.atpkg",
                Multiselect = false,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(global::System.Windows.Application.Current?.MainWindow) != true) return;
            var project = await _projects.ImportFileAsync(dialog.FileName);
            // 仅登记工程。真正的 FLASH/TEST 资源加载由下一次扫码触发；
            // 初次添加时即使资源尚未完整，也允许先编辑工程型号与客户。
            await _projects.AddAsync(project);
            Operator.SelectProductionProjectAfterImport(project);
            if (!_closing)
                Status = "工程已加入：" + project.ProjectName +
                    " · 核对型号和客户后即可扫码。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Operator.ReportProductionImportError(error.Message);
            Status = "工程导入失败：" + error.Message;
        }
        finally
        {
            _importing = false;
            try
            {
                Operator.SetProductionImportInProgress(false);
            }
            finally
            {
                // Window shutdown may already be awaiting this import. Always
                // complete the signal, even if UI command refresh throws.
                completion.TrySetResult();
                _importCompletion = null;
            }
        }
    }

    private void OpenScannerSettings()
    {
        if (_scannerWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var window = new SerialScannerWindow(_scanner)
        {
            Owner = global::System.Windows.Application.Current?.MainWindow
        };
        _scannerWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_scannerWindow, window)) _scannerWindow = null;
        };
        window.Show();
    }

    private void OpenBarcodeBindings()
    {
        if (_bindingsWindow is { IsVisible: true } current)
        {
            current.Activate();
            return;
        }
        var window = new StationEcuProjectsWindow(_projects,
            () => !StationIsBusy,
            Operator.OnPublishedConfigurationChanged)
        {
            Owner = global::System.Windows.Application.Current?.MainWindow
        };
        _bindingsWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_bindingsWindow, window)) _bindingsWindow = null;
        };
        window.Show();
    }

    private void OpenHistory()
    {
        if (_historyWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var window = new ProductionInspectionHistoryWindow
        {
            Owner = global::System.Windows.Application.Current?.MainWindow
        };
        _historyWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_historyWindow, window)) _historyWindow = null;
        };
        window.Show();
    }

    private async Task MaintainUsbAsync()
    {
        if (!_started || StationIsBusy || _hardware.IsConnected &&
            _hardware.IsEcuCanBitrateApplied ||
            DateTimeOffset.UtcNow < _nextConnectAttempt) return;
        if (!await _usbGate.WaitAsync(0)) return;
        try
        {
            if (StationIsBusy || _hardware.IsConnected &&
                _hardware.IsEcuCanBitrateApplied) return;
            await StationCanConnectionService.EnsureConnectedAsync(
                _hardware, _plans.Current?.Project?.RootDirectory);
            _nextConnectAttempt = DateTimeOffset.MinValue;
            Operator.PublishUsbAutoStatus("主控 USB 已连接");
            Status = "主控已连接 · " + _hardware.EcuCanBitrateStatus;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // A temporary USB timeout must not make the operator wait 30s.
            _nextConnectAttempt = DateTimeOffset.UtcNow.AddSeconds(3);
            Operator.PublishUsbAutoStatus("主控连接失败，自动重试");
            Status = "主控连接失败：" + error.Message;
        }
        finally { _usbGate.Release(); }
    }

    public async Task ShutdownAsync()
    {
        if (_shutdownCompleted) return;
        // A previous failed cleanup remains retryable; never return early
        // simply because the closing flag was set on the first attempt.
        _closing = true;
        _usbRetry.Stop();
        // Do not dispose the selected plan, scanner subscriptions or hardware
        // while startup is still restoring a project on the same owner.
        if (_startupRestoreTask is { } restoring)
            await restoring;
        // The import dialog and registry write can still be in progress when
        // the user closes the window. Do not dispose the operator underneath it.
        if (_importCompletion is { } importing)
            await importing.Task;
        // Waiting only for the USB semaphore is insufficient: an activation
        // may itself be waiting on the semaphore and resume after shutdown.
        // Join the whole activation task before disposing the operator.
        if (_activationCompletion is { } activating)
            await activating.Task;
        // Activation shares this gate with USB retries. Drain any ongoing
        // activation before disposing its TEST plan and operator callbacks.
        await _usbGate.WaitAsync();
        _usbGate.Release();
        // Stop and await the real station's controlled fixture/IGN cleanup.
        // Never terminate its USB owner on a timeout or feign a PASS receipt.
        await Operator.StopOperatorForShutdownAsync();
        _scannerWindow?.Close();
        _bindingsWindow?.Close();
        _historyWindow?.Close();
        if (!_operatorDisposed) { Operator.Dispose(); _operatorDisposed = true; }
        if (!_scannerDisposed) { await _scanner.DisposeAsync(); _scannerDisposed = true; }
        await _usbGate.WaitAsync();
        try
        {
            if (!_hardwareDisposed)
            {
                await _hardware.DisposeAsync();
                _hardwareDisposed = true;
            }
        }
        finally { _usbGate.Release(); }
        _shutdownCompleted = true;
    }
}
