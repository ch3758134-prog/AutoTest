using System.IO;
using AutoTest.Application.Production;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Threading;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.FlashLab.Programming;
using AutoTest.Projects.Project;
using Microsoft.Win32;
using Prism.Commands;
using Prism.Mvvm;

namespace AutoTest.Desktop.Shell;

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
    private readonly AutomaticTestPlanService _plans = new();
    private readonly StationEcuProjectRegistry _projects = new();
    private readonly SerialScannerWorkbenchViewModel _scanner;
    private readonly SemaphoreSlim _usbGate = new(1, 1);
    private readonly DispatcherTimer _usbRetry = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromSeconds(3)
    };
    private SerialScannerWindow? _scannerWindow;
    private StationBarcodeBindingsWindow? _bindingsWindow;
    private ProductionInspectionHistoryWindow? _historyWindow;
    private bool _closing;
    private bool _shutdownCompleted;
    private bool _operatorDisposed;
    private bool _scannerDisposed;
    private bool _hardwareDisposed;
    private bool _importing;
    private bool _activatingImportedProject;
    private bool _started;
    private int _connectionFailures;
    private DateTimeOffset _nextConnectAttempt = DateTimeOffset.MinValue;
    private string _status = "准备生产工位";

    public ProductionStationHostViewModel(HardwareConnectionService hardware,
        ProjectWorkspaceService projectWorkspace, RealTestWorkbenchService realTest)
    {
        _hardware = hardware;
        _realTest = realTest;
        _scanner = new SerialScannerWorkbenchViewModel(
            SetStatusOnUi, () => !_closing && !_importing &&
                !_realTest.IsRunning && !(Operator?.IsOperatorRunning ?? false));
        Operator = new AutomaticTestHomeViewModel(_plans, hardware, _scanner,
            projectWorkspace, realTest,
            () => { }, // Production has no engineering workspace to open.
            OpenScannerSettings, () => true, _projects, ActivateProjectAsync,
            OpenBarcodeBindings, ImportProjectAsync);
        ImportProjectCommand = Operator.ImportProductionProjectCommand;
        OpenScannerSettingsCommand = new DelegateCommand(OpenScannerSettings);
        OpenBarcodeBindingsCommand = new DelegateCommand(OpenBarcodeBindings);
        OpenHistoryCommand = new DelegateCommand(OpenHistory);
        _usbRetry.Tick += async (_, _) => await MaintainUsbAsync();
    }

    public AutomaticTestHomeViewModel Operator { get; }
    public DelegateCommand ImportProjectCommand { get; }
    public DelegateCommand OpenScannerSettingsCommand { get; }
    public DelegateCommand OpenBarcodeBindingsCommand { get; }
    public DelegateCommand OpenHistoryCommand { get; }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string BuildLabel =>
        "生产端构建 " + (System.Reflection.Assembly.GetEntryAssembly() ??
            typeof(ProductionStationHostViewModel).Assembly)
            .ManifestModule.ModuleVersionId.ToString("N")[..10];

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
        // USB is a device connection, not a project resource. Start it now,
        // without waiting for the last project's TEST/FLASH files to load.
        _usbRetry.Start();
        _ = MaintainUsbAsync();
        // Restoring a project does NOT fabricate a scan or a physical START.
        try { await Operator.RestoreAsync(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Status = "生产工程读取失败：" + error.Message;
        }
    }

    private bool PhysicalStationIsBusy =>
        _closing || _realTest.IsRunning || Operator.IsOperatorRunning ||
        _hardware.IsTestRunApproved || _hardware.HasManualCanRowLeases ||
        _hardware.IsFlashSecuritySensitive || _hardware.IsManualCanBatchApproved ||
        _hardware.IsManualKeyActionApproved;

    private bool StationIsBusy => PhysicalStationIsBusy || _importing;

    /// <summary>
    /// No engineer's Current project, no copied TEST or approval marker.
    /// A saved station project is read atomically; FLASH bitrate is applied
    /// only when the real controller is connected and not executing.
    /// </summary>
    private async Task<bool> ActivateProjectAsync(StationEcuProject selected)
    {
        if (PhysicalStationIsBusy || _importing && !_activatingImportedProject)
            throw new InvalidOperationException("当前工位正在执行真实任务，不能切换 ECU 工程。");

        var exact = await StationEcuProjectRegistry.OpenProjectAsync(selected.ManifestPath);
        if (exact.ProjectId != selected.ProjectId)
            throw new InvalidDataException("路径对应的 ECU 工程已经改变，请重新定位工程。");
        var manifest = await File.ReadAllBytesAsync(exact.ManifestPath);
        var definition = await ProjectRepository.OpenDefinitionAsync(exact.ManifestPath);
        var context = new OpenProjectContext(definition, exact.ManifestPath,
            Convert.ToHexString(SHA256.HashData(manifest)));
        var flash = await NativeFlashProfileStore.LoadAsync(context.RootDirectory);
        if (flash is not null)
        {
            // Initial USB discovery may be running in parallel with project
            // restoration. Use the existing USB gate before touching its CAN
            // configuration, so a project switch cannot race the connection.
            await _usbGate.WaitAsync();
            try
            {
                if (_hardware.IsConnected)
                {
                    _hardware.SelectRequestedEcuCanBitrate(flash.Profile.EcuCanKbps);
                    if (!_hardware.IsEcuCanBitrateApplied)
                    {
                        var actual = await _hardware.ApplyRequestedEcuCanBitrateAsync();
                        if (actual != flash.Profile.EcuCanKbps)
                            throw new IOException("真实主控 ECU CAN 波特率配置失败，不能开始检测。");
                    }
                }
            }
            finally { _usbGate.Release(); }
        }

        var prior = _plans.Current?.Project;
        try
        {
            // Scanning another ECU of the SAME saved revision must not rebuild
            // the TEST tree or invalidate an already displayed scan. Resource
            // bytes are still verified by PrepareAsync and again before START.
            var sameProject = _plans.Current is { ResourceReady: true } current &&
                current.Project.Definition.Id.Value == exact.ProjectId &&
                string.Equals(current.Project.ManifestPath, exact.ManifestPath,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(current.Project.ManifestSha256, context.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase);
            if (!sameProject)
            {
                await _plans.RestoreAsync(context);
                if (_plans.Current?.Project.Definition.Id.Value != selected.ProjectId)
                    throw new InvalidDataException("工程 TEST 无法读取：" + _plans.Issue);
            }
            await _projects.SelectAsync(exact);
        }
        catch
        {
            if (prior is not null) await _plans.RestoreAsync(prior);
            else _plans.ClearForProductionScan();
            throw;
        }

        Status = "当前 ECU 工程：" + exact.ProjectName + " · 等待扫码";
        return true;
    }

    private async Task ImportProjectAsync()
    {
        if (StationIsBusy)
        {
            Operator.ReportProductionImportError("工位正在运行或处理其他工程，请完成本台后再导入。");
            return;
        }

        _importing = true;
        Operator.SetProductionImportInProgress(true);
        try
        {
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
            // Installation is a station setup action. Establish the route HERE
            // instead of interrupting the operator's first physical scan.
            var linked = (await _projects.ListAsync())
                .Where(x => x.Project.ProjectId == project.ProjectId).ToArray();
            string? newMarker = null;
            if (linked.Length == 0)
            {
                var definition = await ProjectRepository.OpenDefinitionAsync(
                    project.ManifestPath);
                var suggestion = "";
                try { suggestion = FixedMarkerBarcode.NormalizeMarker(
                    definition.EcuModelCode); }
                catch (InvalidDataException) { /* The operator names the real barcode marker. */ }
                var markerDialog = new ResourceNameDialog(
                    "设置此 ECU 工程的扫码识别标记", suggestion)
                {
                    Owner = global::System.Windows.Application.Current?.MainWindow
                };
                if (markerDialog.ShowDialog() != true)
                {
                    Operator.ReportProductionImportError(
                        "未设置型号标记。工程未加入扫码对应关系。");
                    return;
                }
                newMarker = FixedMarkerBarcode.NormalizeMarker(
                    markerDialog.ResourceName);
            }
            // The import gate belongs to this method: no physical START or
            // competing scan may run during activation and association.
            await ActivateImportedProjectAsync(project);
            if (newMarker is not null)
                await _projects.BindAsync(newMarker, project);
            Operator.SelectProductionProjectAfterImport(project);
            Status = "工程已加入：" + project.ProjectName +
                " · 扫描本台 ECU 即可匹配。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Operator.ReportProductionImportError(error.Message);
            Status = "工程导入失败：" + error.Message;
        }
        finally
        {
            _importing = false;
            Operator.SetProductionImportInProgress(false);
        }
    }

    private async Task ActivateImportedProjectAsync(StationEcuProject project)
    {
        // Permit only this project activation while the import gate remains
        // CLOSED to physical scanner input and START. No transient scanning.
        _activatingImportedProject = true;
        try
        {
            if (!await ActivateProjectAsync(project))
                throw new InvalidOperationException("无法选择当前 ECU 工程。");
        }
        finally { _activatingImportedProject = false; }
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
        var window = new StationBarcodeBindingsWindow(_projects,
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
            if (_hardware.HasSession && !_hardware.IsConnected)
                await _hardware.DisconnectAsync();

            var project = _plans.Current?.Project;
            if (project is not null)
            {
                var native = await NativeFlashProfileStore.LoadAsync(project.RootDirectory);
                if (native is not null)
                    _hardware.SelectRequestedEcuCanBitrate(native.Profile.EcuCanKbps);
            }
            if (!_hardware.IsConnected) await _hardware.ConnectAsync();
            if (!_hardware.IsEcuCanBitrateApplied)
                await _hardware.ApplyRequestedEcuCanBitrateAsync();
            _connectionFailures = 0;
            _nextConnectAttempt = DateTimeOffset.MinValue;
            Operator.PublishUsbAutoStatus("主控 USB 已连接");
            Status = "真实主控已连接 · " + _hardware.EcuCanBitrateStatus;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _connectionFailures++;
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
