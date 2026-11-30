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
    private AutoTestWorkspaceKind _activeWorkspace = AutoTestWorkspaceKind.Production;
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
    public bool IsWorkbenchWorkspace => !IsProductionWorkspace;
    public string WindowTitle => IsProductionWorkspace
        ? "AutoTest · 生产检测"
        : IsSpecialistWorkspace ? "AutoTest · 专业工具"
        : IsEquipmentWorkspace ? "AutoTest · 设备调试"
        : "AutoTest · 工程开发";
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
    private ProductionProjectLibraryWindow? _productionLibraryWindow;
    private string? _preferredProductionVersionSha;
    private readonly ProductionProjectCatalog _productionCatalog = new();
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
            _productionCatalog, ActivateCatalogPackageAsync,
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
            async () => await ShowDeveloperAsync());
        ShowEngineerWorkspaceCommand = new DelegateCommand(
            async () => await ShowDeveloperAsync());
        ShowProductionWorkspaceCommand = new DelegateCommand(
            async () => await ShowAutomaticTestAsync());
        NavigateProductionPreparationCommand = new DelegateCommand(
            OpenProductionPreparationWindow);
    }

    /// <summary>
    /// The engineering handoff is now one natural operation, not the old
    /// deployment-library administration journey. Settle the saved project,
    /// install its complete real resource closure, select it for the station
    /// and open production. No TEST/FLASH plan selection or barcode rule wizard.
    /// Production's own direct-import path remains equally available.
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
            var selected = await _productionCatalog.InstallEngineeringProjectAsync(
                source.ManifestPath);
            await _productionCatalog.VerifySelectionAsync(selected);
            await _productionCatalog.SetStationSelectionAsync(selected);
            await ShowAutomaticTestAsync();
            if (!IsProductionWorkspace) return;
            if (_automaticTestPlans.Current is not { ResourceReady: true } loaded ||
                !string.Equals(loaded.Project.ManifestPath, selected.ManifestPath,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "生产工位未能实际加载刚才保存的完整 TEST/FLASH 工程。");
            _automaticTestHome.SelectProductionProjectAfterImport(selected);
            StatusMessage = "当前工程已交给生产检测：" + selected.ProjectName +
                "。直接扫描本台 ECU；未关联的型号标记首次确认一次。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            StatusMessage = "当前 ECU 工程尚不能用于生产：" + error.Message;
        }
    }

    /// <summary>
    /// Normal production workflow: choose a complete saved ECU project right
    /// here, without first entering the engineering editor or opening the
    /// production-library administration window. Installing copies immutable
    /// resources; it never actuates the fixture, START, CAN or FLASH.
    /// The first physical scan confirms the model marker once and thereafter
    /// uses the regular unambiguous marker routing.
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
                Filter = "ECU 工程 (project.autotest-project.json)|project.autotest-project.json|" +
                         "完整 ECU 工程包 (*.atpkg)|*.atpkg",
                Multiselect = false,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(global::System.Windows.Application.Current?.MainWindow) != true)
                return;

            var isArchive = string.Equals(Path.GetExtension(dialog.FileName), ".atpkg",
                StringComparison.OrdinalIgnoreCase);
            var selected = isArchive
                ? await _productionCatalog.ImportAsync(dialog.FileName)
                : await _productionCatalog.InstallEngineeringProjectAsync(dialog.FileName);
            await _productionCatalog.VerifySelectionAsync(selected);
            if (!await ActivateCatalogPackageAsync(selected))
                throw new InvalidOperationException("工位尚不能切换到导入的工程。");

            _automaticTestHome.SelectProductionProjectAfterImport(selected);
            StatusMessage = "已导入检测工程：" + selected.ProjectName +
                "。现在直接扫描本台 ECU；首次扫描会确认型号标记。";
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

    private void OpenProductionProjectLibrary()
    {
        if (_productionLibraryWindow is { IsVisible: true } opened)
        {
            if (_preferredProductionVersionSha is { } preferred)
            {
                opened.PreferPackage(preferred);
                _preferredProductionVersionSha = null;
            }
            if (opened.WindowState == WindowState.Minimized)
                opened.WindowState = WindowState.Normal;
            opened.Activate();
            return;
        }
        var window = new ProductionProjectLibraryWindow(
            _productionCatalog, _workspace,
            () => !_realTest.IsRunning &&
                  !_automaticTestHome.IsOperatorRunning &&
                  !_hardware.IsTestRunApproved &&
                  !_hardware.IsFlashSecuritySensitive &&
                  !_hardware.HasManualCanRowLeases &&
                  !_hardware.IsManualCanBatchApproved &&
                  !_hardware.IsManualKeyActionApproved,
            () => IsEngineerWorkspace,
            () => _automaticTestHome.OnPublishedConfigurationChanged(),
            _preferredProductionVersionSha)
        { Owner = global::System.Windows.Application.Current?.MainWindow };
        _preferredProductionVersionSha = null;
        _productionLibraryWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_productionLibraryWindow, window))
                _productionLibraryWindow = null;
        };
        window.Show();
        window.Activate();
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
    /// Loads a verified library package into the production plan without
    /// touching the engineering editor's open project. This is metadata and
    /// CAN bitrate selection only: no fixture, START or FLASH authorization.
    /// </summary>
    private async Task<bool> ActivateCatalogPackageAsync(
        InstalledProductionPackage selected)
    {
        if (!IsProductionWorkspace ||
            _hardwareBusy || _ecuCanBaudApplying ||
            _realTest.IsRunning || _automaticTestHome.IsOperatorRunning ||
            _hardware.IsTestRunApproved || _hardware.HasManualCanRowLeases ||
            _hardware.IsFlashSecuritySensitive ||
            _hardware.IsManualCanBatchApproved ||
            _hardware.IsManualKeyActionApproved)
            throw new InvalidOperationException(
                "工位正在运行或设备被占用，请先完成当前检测。");
        await _productionCatalog.VerifySelectionAsync(selected);
        var path = Path.GetFullPath(selected.ManifestPath);
        var bytes = await File.ReadAllBytesAsync(path);
        var project = await ProjectRepository.OpenDefinitionAsync(path);
        if (project.Id.Value != selected.ProjectId ||
            project.Revision != selected.ProjectRevision)
            throw new InvalidDataException("已安装工程版本与工程库记录不一致。");
        var context = new OpenProjectContext(project, path,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)));
        var native = await NativeFlashProfileStore.LoadAsync(context.RootDirectory)
            ?? throw new InvalidDataException("检测工程缺少原生 FLASH 参数。");
        _ = NativeFlashJobBuilder.Freeze(native.Profile, context.RootDirectory);
        if (_hardware.IsConnected)
        {
            _hardware.SelectRequestedEcuCanBitrate(native.Profile.EcuCanKbps);
            var confirmed = await _hardware.ApplyRequestedEcuCanBitrateAsync();
            if (confirmed != native.Profile.EcuCanKbps)
                throw new IOException("主控 ECU CAN 波特率未确认，请检查连接。");
        }
        // Production has its own read-only project selection. Never call
        // ProjectWorkspaceService.OpenAsync here: that is the engineering
        // editor's live document and would silently replace a user's draft.
        var previousPlan = _automaticTestPlans.Current?.Project;
        try
        {
            await _automaticTestPlans.RestoreAsync(context);
            if (_automaticTestPlans.Current is not { ResourceReady: true })
                throw new InvalidDataException(_automaticTestPlans.Issue);
            await _productionCatalog.SetStationSelectionAsync(selected);
        }
        catch
        {
            if (previousPlan is not null)
                await _automaticTestPlans.RestoreAsync(previousPlan);
            else
                _automaticTestPlans.ClearForProductionScan();
            throw;
        }
        StatusMessage = "已选择检测工程：" + project.Name +
            "。等待本台 ECU 的启动条件。";
        return true;
    }

    /// <summary>
    /// One explicit acceptance of THIS saved ECU project and its immutable
    /// FLASH release. Not another test plan and never a physical START.
    /// Edits after confirmation invalidate the deployment automatically.
    /// </summary>
    /// <summary>
    /// A test operator should not need to navigate production preparation,
    /// engineering menus, and a second "arm scan" step merely to inspect
    /// one real ECU. Switching here only changes UI context, refreshes the
    /// existing pinned resource snapshot, and arms real COM barcode reception.
    /// USB clamp/CAN/FLASH writes still require the existing explicit physical
    /// action consent and the full preflight inside StartOperatorVerificationAsync.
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
        await _automaticTestHome.RestoreAsync();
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
        if (_workspace.Current is not null &&
            (OpenEditors.Count == 0 ||
             ActiveEditorTab?.Key is "specialist-home" or "equipment-home"))
            ShowOverview();
        else if (_workspace.Current is null &&
            ActiveEditorTab?.Key is "specialist-home" or "equipment-home")
            // Engineering without a project must display its native
            // create/open entry, not leave the previous tool home active.
            ClearEditor();
        // Mode switch must reload the one project under the correct policy:
        // engineering may inspect saved drafts, while production only reads
        // a verified station deployment. Never carry the previous mode's
        // loaded plan into engineer-run preflight.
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
        // Navigation MUST NOT install a draft as a new production version.
        // Only "用于生产" in the engineering journey explicitly saves an
        // immutable production copy and binds the physical barcode marker.
        // Simply viewing the production screen changes no scan route.
        _automaticTestHome.DisarmEngineeringVerification();
        CloseEngineeringVerificationMonitor();
        SetWorkspaceMode(true);
        // The production runner reopens only verified installed resources.
        await _automaticTestHome.RestoreAsync();
        // Unmatched real scans remain visible even if no production package
        // is installed yet. Operators never inherit the engineering draft.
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
        RaisePropertyChanged(nameof(IsSpecialistWorkspace));
        RaisePropertyChanged(nameof(IsEquipmentWorkspace));
        RaisePropertyChanged(nameof(WindowTitle));
        ArmEngineeringFullRunCommand?.RaiseCanExecuteChanged();
        EnterEngineeringVerificationCommand?.RaiseCanExecuteChanged();
        RunEngineeringFullRunCommand?.RaiseCanExecuteChanged();
        ShowEngineeringFullRunMonitorCommand?.RaiseCanExecuteChanged();
        ConfirmProductionConfigurationCommand?.RaiseCanExecuteChanged();
        OpenProductionPreparationCommand?.RaiseCanExecuteChanged();
        NavigateProductionPreparationCommand?.RaiseCanExecuteChanged();
        StatusMessage = area switch
        {
            AutoTestWorkspaceKind.Production => "生产检测",
            AutoTestWorkspaceKind.Engineering => "工程开发与调试",
            AutoTestWorkspaceKind.Specialist => "专业工具",
            AutoTestWorkspaceKind.Equipment => "设备调试",
            _ => "AutoTest"
        };
    }
}
