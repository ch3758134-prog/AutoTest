using System.IO;
using AutoTest.FlashLab.Programming;
using System.Windows;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using Prism.Commands;
using Microsoft.Win32;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// One saved ECU project supplies both engineering and automatic inspection.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private AutomaticTestPlanService _automaticTestPlans = null!;
    private AutomaticTestHomeViewModel _automaticTestHome = null!;
    // Engineering is an independent executable; production has its own shell.
    private AutoTestWorkspaceKind _activeWorkspace = AutoTestWorkspaceKind.Engineering;
    private bool _compactShell;
    /// <summary>
    /// Desktop chrome density only. Does not change the active ECU project,
    /// TEST program, scanner selection or device state.
    /// </summary>
    public bool IsCompactShell => _compactShell;
    public void SetCompactShell(bool compact)
    {
        if (_compactShell == compact) return;
        _compactShell = compact;
        RaisePropertyChanged(nameof(IsCompactShell));
    }
    private bool _developerRestored;
    private EngineeringVerificationWindow? _engineeringVerificationWindow;

    public AutomaticTestHomeView AutomaticTestView { get; private set; } = null!;
    public bool IsProductionWorkspace => _activeWorkspace == AutoTestWorkspaceKind.Production;
    public bool IsEngineerWorkspace => _activeWorkspace == AutoTestWorkspaceKind.Engineering;
    public bool IsEngineeringHomeSpace => IsEngineerWorkspace;
    public bool IsWorkbenchWorkspace => !IsProductionWorkspace;
    public string WindowTitle => IsProductionWorkspace
        ? "AutoTest · 生产检测" : "AutoTest · 工程开发";
    public DelegateCommand ShowProductionWorkspaceCommand { get; private set; } = null!;
    public DelegateCommand ShowEngineerWorkspaceCommand { get; private set; } = null!;
    public DelegateCommand ConfigureAutomaticTestCommand { get; private set; } = null!;
    public DelegateCommand ArmEngineeringFullRunCommand { get; private set; } = null!;
    /// <summary>Single obvious engineering verification entry. Never grants USB writes or START by itself.</summary>
    public DelegateCommand EnterEngineeringVerificationCommand { get; private set; } = null!;
    public DelegateCommand RunEngineeringFullRunCommand { get; private set; } = null!;
    public DelegateCommand StopEngineeringFullRunCommand { get; private set; } = null!;
    public DelegateCommand ShowEngineeringFullRunMonitorCommand { get; private set; } = null!;
    public DelegateCommand ConfirmProductionConfigurationCommand { get; private set; } = null!;
    public DelegateCommand OpenProductionPreparationCommand { get; private set; } = null!;
    /// <summary>The first-level task entry stays available even when starting
    /// in production. It first goes through the existing safe mode transition,
    /// then opens the single preparation workbench; it never creates a recipe.</summary>
    public DelegateCommand NavigateProductionPreparationCommand { get; private set; } = null!;
    private ProductionPreparationWindow? _productionPreparationWindow;
    private StationBarcodeBindingsWindow? _barcodeBindingsWindow;
    private readonly StationEcuProjectRegistry _stationProjects = new();
    private bool _operatorProjectImportBusy;
    public DelegateCommand OpenProductionProjectLibraryCommand { get; private set; } = null!;

    private void InitializeProductionWorkspace()
    {
        OpenProductionProjectLibraryCommand =
            new DelegateCommand(OpenProductionProjectLibrary);
        OpenProductionPreparationCommand = new DelegateCommand(
            OpenProductionPreparationWindow,
            () => !_realTest.IsRunning &&
                  (_automaticTestHome is null || !_automaticTestHome.IsOperatorRunning));
        _automaticTestPlans = new AutomaticTestPlanService();
        _automaticTestHome = new AutomaticTestHomeViewModel(_automaticTestPlans, _hardware,
            _scannerWorkbench, _workspace, _realTest,
            () => { _ = ShowDeveloperAsync(); },
            OpenSerialScannerWindow, () => IsProductionWorkspace,
            _stationProjects, ActivateStationEcuProjectAsync,
            OpenProductionProjectLibrary, ImportProductionProjectFromOperatorAsync);
        AutomaticTestView = new AutomaticTestHomeView { DataContext = _automaticTestHome };
        EnterEngineeringVerificationCommand = new DelegateCommand(
            async () => await EnterEngineeringVerificationAsync(),
            () => !_realTest.IsRunning && !_automaticTestHome.IsOperatorRunning &&
                !_hardware.IsFlashSecuritySensitive);
        ArmEngineeringFullRunCommand = new DelegateCommand(() =>
        {
            _automaticTestHome.ArmEngineeringVerification();
            ShowEngineeringVerificationMonitor();
            StatusMessage = "工程测试已打开，请扫描 ECU 编号并检查设备连接。";
        }, () => IsEngineerWorkspace && !_automaticTestHome.IsOperatorRunning);
        RunEngineeringFullRunCommand = _automaticTestHome.StartOperatorVerificationCommand;
        StopEngineeringFullRunCommand = _automaticTestHome.StopOperatorVerificationCommand;
        ShowEngineeringFullRunMonitorCommand = new DelegateCommand(
            ShowEngineeringVerificationMonitor, () => IsEngineerWorkspace);
        ConfirmProductionConfigurationCommand = new DelegateCommand(
            async () => await PrepareAndOpenProductionLibraryAsync(),
            () => IsEngineerWorkspace && !_realTest.IsRunning &&
                !_automaticTestHome.IsOperatorRunning);
        ConfigureAutomaticTestCommand = new DelegateCommand(
            async () => await NavigateWithErrorReportingAsync(
                ShowDeveloperAsync, "打开工程开发"));
        ShowEngineerWorkspaceCommand = new DelegateCommand(
            async () => await NavigateWithErrorReportingAsync(
                ShowDeveloperAsync, "切换到工程开发"));
        ShowProductionWorkspaceCommand = new DelegateCommand(
            async () => await NavigateWithErrorReportingAsync(
                ShowAutomaticTestAsync, "切换到生产检测"));
        NavigateProductionPreparationCommand = new DelegateCommand(
            OpenProductionPreparationWindow);
    }

    /// <summary>
    /// A saved ECU engineering project is immediately usable in production.
    /// Selecting it never creates, approves, publishes or installs a second
    /// test project or firmware profile. Only a new START may act on hardware.
    /// </summary>
    private async Task PrepareAndOpenProductionLibraryAsync()
    {
        if (!IsEngineerWorkspace || _realTest.IsRunning ||
            _automaticTestHome.IsOperatorRunning)
            return;
        if (_workspace.Current is null)
        {
            StatusMessage = "请先新建或打开 ECU 工程。";
            return;
        }
        if (!await PrepareEditorsForCloseAsync()) return;
        if (_nativeFlashProfileWindow is { IsVisible: true } profile &&
            !await profile.PrepareForParentShutdownAsync())
        {
            StatusMessage = "FLASH 参数编辑尚未完成，请先保存。";
            return;
        }
        try
        {
            var source = _workspace.Current ??
                throw new InvalidOperationException("当前 ECU 工程已关闭。");
            var selected = await StationEcuProjectRegistry.OpenProjectAsync(
                source.ManifestPath);
            if (!await StationProjectAssociation.EnsureRegisteredAsync(
                    _stationProjects, selected,
                    global::System.Windows.Application.Current?.MainWindow))
                return;
            await _stationProjects.SelectAsync(selected);
            await ShowAutomaticTestAsync();
            if (!IsProductionWorkspace) return;
            if (_automaticTestPlans.Current is not { } loaded ||
                !string.Equals(loaded.Project.ManifestPath, selected.ManifestPath,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "生产工位未能读取刚才保存的 ECU 工程。");
            // Engineers decide when their FLASH/TEST is ready. Entering the
            // production view is not a formal test, so missing resources are
            // reported on scan/START rather than inventing an approval gate.
            _automaticTestHome.SelectProductionProjectAfterImport(selected);
            StatusMessage = "生产检测当前使用：" + selected.ProjectName +
                "。型号已关联，直接扫码并等待 START。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusMessage = "无法打开当前 ECU 工程：" + error.Message;
        }
    }

    /// <summary>
    /// Choose the actual saved ECU project here without opening an editor.
    /// An external .atpkg is only file transfer between PCs, not a publishing
    /// or production-enablement operation. No physical outputs change here.
    /// </summary>
    private async Task ImportProductionProjectFromOperatorAsync()
    {
        if (!IsProductionWorkspace || _operatorProjectImportBusy ||
            _realTest.IsRunning || _automaticTestHome.IsOperatorRunning ||
            _hardwareBusy || _ecuCanBaudApplying ||
            _hardware.IsTestRunApproved || _hardware.HasManualCanRowLeases ||
            _hardware.IsFlashSecuritySensitive ||
            _hardware.IsManualCanBatchApproved ||
            _hardware.IsManualKeyActionApproved)
        {
            _automaticTestHome.ReportProductionImportError(
                "工位正在执行真实操作。请先完成本台检测后再切换工程。");
            return;
        }

        _operatorProjectImportBusy = true;
        _automaticTestHome.SetProductionImportInProgress(true);
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入 ECU 检测工程",
                Filter = "ECU 工程 (*.autotest)|*.autotest|" +
                         "完整 ECU 工程包 (*.atpkg)|*.atpkg",
                Multiselect = false,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(global::System.Windows.Application.Current?.MainWindow) != true)
                return;

            var selected = await _stationProjects.ImportFileAsync(dialog.FileName);
            if (!await ActivateStationEcuProjectAsync(selected))
                throw new InvalidOperationException("工位尚不能切换到导入的工程。");
            if (!await StationProjectAssociation.EnsureRegisteredAsync(
                    _stationProjects, selected,
                    global::System.Windows.Application.Current?.MainWindow))
            {
                _automaticTestHome.ReportProductionImportError(
                    "未设置型号标记，当前工程不会匹配扫码。");
                return;
            }
            _automaticTestHome.SelectProductionProjectAfterImport(selected);
            StatusMessage = "已添加 ECU 工程：" + selected.ProjectName +
                "。直接扫码，匹配后等待 START。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _automaticTestHome.ReportProductionImportError(error.Message);
            StatusMessage = "导入检测工程失败：" + error.Message;
        }
        finally
        {
            _operatorProjectImportBusy = false;
            _automaticTestHome.SetProductionImportInProgress(false);
        }
    }

    /// <summary>One occasional station setting: marker → ECU project.</summary>
    private void OpenProductionProjectLibrary()
    {
        if (_barcodeBindingsWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var window = new StationBarcodeBindingsWindow(_stationProjects,
            () => !_realTest.IsRunning &&
                !_automaticTestHome.IsOperatorRunning,
            () => _automaticTestHome.OnPublishedConfigurationChanged())
        { Owner = global::System.Windows.Application.Current?.MainWindow };
        _barcodeBindingsWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_barcodeBindingsWindow, window))
                _barcodeBindingsWindow = null;
        };
        window.Show();
    }

    private void OpenProductionPreparationWindow()
    {
        if (_realTest.IsRunning || _automaticTestHome.IsOperatorRunning ||
            _hardware.IsTestRunApproved || _hardware.IsFlashSecuritySensitive ||
            _hardware.HasManualCanRowLeases)
        {
            StatusMessage = "设备正在使用中，请完成当前测试后再修改工位设置。";
            return;
        }
        if (_productionPreparationWindow is { IsVisible: true } current)
        {
            if (current.WindowState == WindowState.Minimized)
                current.WindowState = WindowState.Normal;
            current.Activate();
            return;
        }
        var window = new ProductionPreparationWindow(
            _scannerWorkbench,
            () => !_realTest.IsRunning &&
                  !_automaticTestHome.IsOperatorRunning &&
                  !_hardware.IsTestRunApproved &&
                  !_hardware.IsFlashSecuritySensitive &&
                  !_hardware.HasManualCanRowLeases &&
                  !_hardware.IsManualCanBatchApproved &&
                  !_hardware.IsManualKeyActionApproved,
            OpenSerialScannerWindow,
            () => !_hardware.IsConnected ? "主控未连接" :
                _hardware.IsEcuCanBitrateApplied
                    ? "主控已连接 · ECU CAN " +
                      _hardware.ConfirmedEcuCanBitrateKbps + " kbit/s"
                    : "主控已连接 · CAN 波特率尚未确认",
            () => _hardware.ReadClampLevelsAsync(),
            () => _automaticTestHome.OnPublishedConfigurationChanged())
        { Owner = global::System.Windows.Application.Current?.MainWindow };
        _productionPreparationWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_productionPreparationWindow, window))
                _productionPreparationWindow = null;
        };
        window.Show();
        window.Activate();
    }

    /// <summary>
    /// Use the actual saved ECU project, not an installed/published package.
    /// Never change the engineering editor's Current. Production reads this
    /// exact saved project on each scan, including later engineering edits.
    /// This operation has no clamp, IGN or FLASH side effects.
    /// </summary>
    private async Task<bool> ActivateStationEcuProjectAsync(
        StationEcuProject selected)
    {
        if (!IsProductionWorkspace ||
            _hardwareBusy || _ecuCanBaudApplying ||
            _realTest.IsRunning || _automaticTestHome.IsOperatorRunning ||
            _hardware.IsTestRunApproved || _hardware.HasManualCanRowLeases ||
            _hardware.IsFlashSecuritySensitive ||
            _hardware.IsManualCanBatchApproved ||
            _hardware.IsManualKeyActionApproved)
            throw new InvalidOperationException(
                "工位正在执行任务，请结束当前 ECU 后再切换工程。");
        var projectRef = await StationEcuProjectRegistry.OpenProjectAsync(
            selected.ManifestPath);
        if (projectRef.ProjectId != selected.ProjectId)
            throw new InvalidDataException("此路径对应的 ECU 工程已改变，请重新定位工程。");
        var path = projectRef.ManifestPath;
        var bytes = await File.ReadAllBytesAsync(path);
        var definition = await ProjectRepository.OpenDefinitionAsync(path);
        var context = new OpenProjectContext(definition, path,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        var native = await NativeFlashProfileStore.LoadAsync(context.RootDirectory);
        // An engineer may open a work-in-progress project. Absence of FLASH
        // is reported as the specific missing resource on scanning, rather
        // than creating a fake "production approval" workflow.
        if (native is not null && _hardware.IsConnected)
        {
            _hardware.SelectRequestedEcuCanBitrate(native.Profile.EcuCanKbps);
            if (!_hardware.IsEcuCanBitrateApplied ||
                _hardware.ConfirmedEcuCanBitrateKbps != native.Profile.EcuCanKbps)
            {
                var applied = await _hardware.ApplyRequestedEcuCanBitrateAsync();
                if (applied != native.Profile.EcuCanKbps)
                    throw new IOException("ECU CAN 波特率设置失败，当前不能开始真实检测。");
            }
        }
        var prior = _automaticTestPlans.Current?.Project;
        try
        {
            var sameProject = _automaticTestPlans.Current is { ResourceReady: true } current &&
                current.Project.Definition.Id.Value == selected.ProjectId &&
                string.Equals(current.Project.ManifestPath, context.ManifestPath,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(current.Project.ManifestSha256, context.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase);
            if (!sameProject)
            {
                await _automaticTestPlans.RestoreAsync(context);
                if (_automaticTestPlans.Current?.Project.Definition.Id.Value !=
                    selected.ProjectId)
                    throw new InvalidDataException(
                        "工程 TEST 无法读取：" + _automaticTestPlans.Issue);
            }
            await _stationProjects.SelectAsync(projectRef);
        }
        catch
        {
            if (prior is not null) await _automaticTestPlans.RestoreAsync(prior);
            else _automaticTestPlans.ClearForProductionScan();
            throw;
        }
        StatusMessage = "当前 ECU 工程：" + projectRef.ProjectName +
            "。扫码后匹配完整资源，等待 START。";
        return true;
    }

    /// <summary>
    /// The optional engineering whole-group verification is a direct tool
    /// action, not a required "debug completion" phase. Normal step/case
    /// debugging remains in TEST editor without any scanner prerequisite.
    /// </summary>
    private async Task EnterEngineeringVerificationAsync()
    {
        if (_realTest.IsRunning || _automaticTestHome.IsOperatorRunning ||
            _hardware.IsFlashSecuritySensitive ||
            _hardware.IsTestRunApproved ||
            _hardware.HasManualCanRowLeases ||
            _hardware.IsManualCanBatchApproved ||
            _hardware.IsManualKeyActionApproved)
        {
            StatusMessage = "设备正在执行任务或资源被占用，请先安全停止后进入工程实测。";
            return;
        }
        try
        {
            // Do not open IDE documents or ask the user to prepare a second
            // test plan. The engineering runner still uses the published
            // project, barcode binding and real TEST/FLASH execution service.
            if (IsProductionWorkspace)
            {
                SetWorkspaceMode(false);
                if (_workspace.Current is null)
                    await RestoreAutomaticTestAtStartupAsync();
            }
            await _automaticTestHome.RestoreAsync();
            _automaticTestHome.ArmEngineeringVerification(
                startWithExplicitConsentOnScan: true);
            ShowEngineeringVerificationMonitor();
            StatusMessage = "工程测试已打开，请连接设备并扫描本台 ECU 编号。" +
                "涉及烧录或夹具动作时，开始前会再次请求确认。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException or
            ArgumentException or ProjectDataException or FormatException)
        {
            StatusMessage = "无法打开工程测试：" + error.Message;
        }
    }

    private void ShowEngineeringVerificationMonitor()
    {
        if (!IsEngineerWorkspace) return;
        if (_engineeringVerificationWindow is { IsVisible: true } existing)
        {
            existing.Activate();
            return;
        }
        var window = new EngineeringVerificationWindow(_automaticTestHome, OpenRecordHistory)
        {
            Owner = global::System.Windows.Application.Current?.MainWindow
        };
        _engineeringVerificationWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_engineeringVerificationWindow, window))
                _engineeringVerificationWindow = null;
        };
        window.Show();
        window.Activate();
    }

    private void CloseEngineeringVerificationMonitor()
    {
        if (_engineeringVerificationWindow is { IsVisible: true } window)
            window.Close();
    }

    /// <summary>
    /// AutoTest and engineering TEST use one opened ECU project and one station
    /// hardware session. Opening the previous project here does NOT open IDE
    /// editing tabs or perform physical CAN/FLASH actions.
    /// </summary>
    public async Task RestoreAutomaticTestAtStartupAsync()
    {
        // A station must be capable of starting production with NO engineering
        // project open. Only the station's own saved selection is restored.
        // The engineer's recent project is restored by ShowDeveloperAsync
        // when and only when the user enters engineering.
        await NavigateWithErrorReportingAsync(
            () => _automaticTestHome.RestoreAsync(), "启动恢复生产工位");
    }

    /// <summary>
    /// WPF DelegateCommand uses async-void callbacks. Catch errors at the
    /// originating navigation action so the operator sees a concrete failure,
    /// rather than an unrelated "edits not saved" dispatcher dialog. The
    /// exception and its full stack are retained for developer diagnosis.
    /// </summary>
    private async Task NavigateWithErrorReportingAsync(
        Func<Task> navigation, string action)
    {
        try { await navigation(); }
        catch (Exception error) when (error is not OutOfMemoryException and not
            AccessViolationException)
        {
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Workspace navigation: " + action, error);
            StatusMessage = action + "失败：" +
                AutoTest.Desktop.Diagnostics.UiExceptionReporter.Describe(error);
        }
    }

    private async Task ShowDeveloperAsync()
    {
        if (_realTest.IsRunning || _automaticTestHome.IsOperatorRunning)
        {
            StatusMessage = "开发测试正在执行，请先结束当前测试再切换工作区。";
            return;
        }
        SetWorkspaceMode(false);
        if (!_developerRestored)
        {
            _developerRestored = true;
            if (_workspace.Current is null) await RestoreLastProjectAsync();
        }
        // Engineering is project-first: a valid recently opened TEST editor
        // is preserved; otherwise the project home owns the next actions.
        if (_workspace.Current is not null && OpenEditors.Count == 0)
            ShowOverview();
        // Engineering and production each reopen their own saved ECU project
        // context. The selected station project never changes the editor.
        await _automaticTestHome.RestoreAsync();
    }

    private async Task ShowAutomaticTestAsync()
    {
        if (_realTest.IsRunning || _automaticTestHome.IsOperatorRunning)
        {
            StatusMessage = "开发测试正在运行；请先停止，避免自动测试与调试争用工位。";
            return;
        }
        if (!await PrepareEditorsForCloseAsync()) return;
        // Navigation does not install, publish or bind any marker.
        // The operator explicitly scans the ECU identity or selects a project.
        _automaticTestHome.DisarmEngineeringVerification();
        CloseEngineeringVerificationMonitor();
        SetWorkspaceMode(true);
        // Production restores its chosen real project, independently of the
        // engineering editor. Unknown barcode markers remain visible.
        await _automaticTestHome.RestoreAsync();
    }

    private void SetWorkspaceMode(bool automaticTest) =>
        SetWorkspaceArea(automaticTest
            ? AutoTestWorkspaceKind.Production
            : AutoTestWorkspaceKind.Engineering);

    /// <summary>
    /// An explicit task workspace is independent of the active editor tab.
    /// Switching navigation never chooses, publishes or opens another ECU
    /// project and never changes the hardware execution scope.
    /// </summary>
    private void SetWorkspaceArea(AutoTestWorkspaceKind area)
    {
        if (_activeWorkspace == area) return;
        _activeWorkspace = area;
        RaisePropertyChanged(nameof(IsProductionWorkspace));
        RaisePropertyChanged(nameof(IsEngineerWorkspace));
        RaisePropertyChanged(nameof(IsWorkbenchWorkspace));
        RaisePropertyChanged(nameof(IsEngineeringHomeSpace));
        RaisePropertyChanged(nameof(WindowTitle));
        // Workspace transitions affect production, engineering, tool and
        // device commands together. No module-specific refresh list.
        RefreshCommands();
        StatusMessage = area switch
        {
            AutoTestWorkspaceKind.Production => "生产检测",
            AutoTestWorkspaceKind.Engineering => "工程开发与调试",
            _ => "AutoTest"
        };
    }
}
