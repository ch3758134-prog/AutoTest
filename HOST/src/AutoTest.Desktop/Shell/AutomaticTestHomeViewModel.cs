using System.Collections.ObjectModel;
using AutoTest.Desktop.Projects;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Testing;
using Prism.Commands;
using Prism.Mvvm;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Shell;

/// <summary>
/// Operator-facing AUTOMATIC TEST view. The plan is selected and restored here,
/// independently of the developer IDE's selected project. No TEST run or CAN
/// action is issued by this UI-only iteration.
/// </summary>
public sealed partial class AutomaticTestHomeViewModel : BindableBase, IDisposable
{
    private readonly AutomaticTestPlanService _plans;
    private readonly ProjectWorkspaceService _engineering;
    private readonly HardwareConnectionService _hardware;
    private readonly SerialScannerWorkbenchViewModel _scanner;
    private readonly Action _openEngineer;
    private readonly Action _openScannerSettings;
    private readonly Action _openProductionLibrary;
    private readonly Func<Task> _importProductionProject;
    private bool _productionImportInProgress;
    internal bool IsProductionImportInProgress => _productionImportInProgress;
    public string ProductionImportStatus { get; private set; } = "可以直接扫码匹配已有工程，也可以导入完整 ECU 工程。";
    private readonly Func<bool> _isProductionWorkspace;
    private readonly StationEcuProjectRegistry _stationProjects;
    private readonly Func<StationEcuProject, Task<bool>> _activateProject;
    private bool _busy;
    private string _status = "正在读取检测工程";
    private string _usbAutoStatus = "启动后自动连接主控 USB";
    public string UsbAutoStatus
    {
        get => _usbAutoStatus;
        private set => SetProperty(ref _usbAutoStatus, value);
    }
    public void PublishUsbAutoStatus(string message)
    {
        OnUi(() => UsbAutoStatus = message);
    }
    private EngineeringTestProjectPreview? _draftPreview;
    private string _draftIssue = "";
    private long _previewVersion;
    private string _startRequestStatus = "";
    private bool _physicalStartConfirmed;
    private bool _softwareStartConfirmed;
    public System.Windows.Visibility SoftwareStartVisibility =>
        !IsOperatorRunning || _pauseRequested
            ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
    public string SoftwareStartButtonText => IsOperatorRunning && _pauseRequested
        ? "继续检测" : _isProductionWorkspace() ? "开始检测" : "开始工程测试";
    public bool CanRequestSoftwareStart => IsOperatorRunning && _pauseRequested &&
        !_emergencyStopLatched || CanStartOperatorVerification;
    private string _inspectedNode = "选择用例或步骤";
    private string _inspectedStatus = "";
    private AutoTest.Core.StepId? _selectedOperatorStepId;
    private int _selectedOperatorCaseIndex = -1;

    // Public flows can reuse an authored StepId in multiple case invocations.
    // Locate the clicked projection by object identity so evidence cannot leak
    // between two different cases that reference the same public flow.
    private static bool ContainsOperatorStepReference(
        IReadOnlyList<AutomaticTestStep> items, AutomaticTestStep target)
    {
        foreach (var item in items)
            if (ReferenceEquals(item, target) ||
                ContainsOperatorStepReference(item.Children, target))
                return true;
        return false;
    }

    public string InspectedNode { get => _inspectedNode; private set => SetProperty(ref _inspectedNode, value); }
    public string InspectedStatus { get => _inspectedStatus; private set => SetProperty(ref _inspectedStatus, value); }
    public string InspectedActual { get; private set; } = "—";
    public string InspectedExpected { get; private set; } = "—";
    public string InspectedFailure { get; private set; } = "";
    public bool HasInspectedExecutionFact { get; private set; }
    public bool HasInspectedNode => !string.IsNullOrWhiteSpace(InspectedStatus);
    public void SelectOperatorNode(object? selected)
    {
        _selectedOperatorStepId = null;
        _selectedOperatorCaseIndex = -1;
        switch (selected)
        {
            case AutomaticTestCase testCase:
                for (var i = 0; i < Cases.Count; i++)
                    if (ReferenceEquals(Cases[i], testCase))
                    {
                        _selectedOperatorCaseIndex = i;
                        break;
                    }
                InspectedNode = testCase.Name;
                InspectedStatus = testCase.State;
                break;
            case AutomaticTestStep step:
                _selectedOperatorStepId = step.AuthoredStepId;
                for (var i = 0; i < Cases.Count; i++)
                    if (ContainsOperatorStepReference(Cases[i].Children, step))
                    {
                        _selectedOperatorCaseIndex = i;
                        break;
                    }
                InspectedNode = step.Name;
                InspectedStatus = step.State;
                break;
            default:
                InspectedNode = "选择用例或步骤";
                InspectedStatus = "";
                break;
        }
        RefreshSelectedOperatorEvidence();
        RaisePropertyChanged(nameof(HasInspectedNode));
    }

    public AutomaticTestHomeViewModel(AutomaticTestPlanService plans,
        HardwareConnectionService hardware,
        SerialScannerWorkbenchViewModel scanner,
        ProjectWorkspaceService engineering, RealTestWorkbenchService realTest,
        Action openEngineer,
        Action openScannerSettings, Func<bool>? isProductionWorkspace = null,
        StationEcuProjectRegistry? stationProjects = null,
        Func<StationEcuProject, Task<bool>>? activateProject = null,
        Action? openProductionLibrary = null,
        Func<Task>? importProductionProject = null)
    {
        _plans = plans;
        _hardware = hardware;
        _scanner = scanner;
        _engineering = engineering;
        _openEngineer = openEngineer;
        _openScannerSettings = openScannerSettings;
        _openProductionLibrary = openProductionLibrary ?? (() => _openEngineer());
        _importProductionProject = importProductionProject ?? (() => Task.CompletedTask);
        _isProductionWorkspace = isProductionWorkspace ?? (() => true);
        _stationProjects = stationProjects ?? new StationEcuProjectRegistry();
        _activateProject = activateProject ??
            (_ => Task.FromResult(false));
        ChoosePlanCommand = new DelegateCommand(() => _openEngineer());
        OpenScannerSettingsCommand = new DelegateCommand(() => _openScannerSettings());
        OpenProductionLibraryCommand = new DelegateCommand(() => _openProductionLibrary());
        ImportProductionProjectCommand = new DelegateCommand(async () =>
            await _importProductionProject(), () => !IsOperatorRunning && !_productionImportInProgress);
        RefreshStationCommand = new DelegateCommand(() => UpdateConnection());
        InitializeOperatorExecution(realTest);
        RequestSoftwareStartCommand = new DelegateCommand(RequestSoftwareStart);
        _plans.Changed += OnPlanChanged;
        _hardware.ConnectionChanged += OnConnectionChanged;
        _hardware.EcuCanBitrateSelectionChanged += OnEcuCanBitrateChanged;
        _hardware.KeyRequestStateChanged += OnKeyRequestStateChanged;
        _scanner.PropertyChanged += OnScannerPropertyChanged;
        _scanner.BarcodeReceived += OnCompleteBarcodeReceived;
        _scanner.IncompleteBarcodeObserved += OnIncompleteBarcodeObserved;
        _scanner.UnboundBarcodeObserved += OnUnboundBarcodeObserved;
        _scanner.RejectedBarcodeObserved += OnRejectedBarcodeObserved;
        _engineering.CurrentChanged += OnEngineeringProjectChanged;
        _ = RefreshProductionBatchAsync();
    }

    public ObservableCollection<AutomaticTestCase> Cases { get; } = new();
    public DelegateCommand ChoosePlanCommand { get; }
    public DelegateCommand OpenScannerSettingsCommand { get; }
    public DelegateCommand OpenProductionLibraryCommand { get; }
    public DelegateCommand ImportProductionProjectCommand { get; }

    /// <summary>Production host lifecycle/scan coordination; no user-edited TEST changes.</summary>
    public void SetProductionImportInProgress(bool inProgress)
    {
        _productionImportInProgress = inProgress;
        if (inProgress)
        {
            InvalidateScan("正在导入检测工程，请完成选择后重新扫码。", requiresAttention: false);
            ProductionImportStatus = "正在导入 ECU 工程…";
        }
        if (!inProgress && ProductionImportStatus == "正在导入 ECU 工程…")
        {
            ProductionImportStatus = "可以直接扫码匹配已有工程，也可以重新选择导入文件。";
            InvalidateScan("工程选择已取消，重新扫描本台 ECU 即可继续。", requiresAttention: false);
        }
        ImportProductionProjectCommand.RaiseCanExecuteChanged();
        Notify();
    }

    /// <summary>Production host lifecycle/scan coordination; no user-edited TEST changes.</summary>
    public void SelectProductionProjectAfterImport(StationEcuProject package)
    {
        _productionVerdict = "等待检测结果";
        _activeRunBarcode = "";
        _lastObservedBarcode = "";
        _lastObservedAt = "";
        OperatorHtmlReportPath = "";
        InvalidateScan("检测工程已导入，请扫描本台 ECU 编号。", requiresAttention: false);
        ProductionImportStatus = "已导入：" + package.ProjectName +
            "。型号识别标记已关联，直接扫码即可开始准备。";
        Notify();
    }

    /// <summary>Production host lifecycle/scan coordination; no user-edited TEST changes.</summary>
    public void ReportProductionImportError(string error)
    {
        InvalidateScan("ECU 工程导入未完成：" + error, requiresAttention: false);
        ProductionImportStatus = "导入未完成：" + error;
        Notify();
    }
    public DelegateCommand RefreshStationCommand { get; }
    public DelegateCommand RequestSoftwareStartCommand { get; }

    /// <summary>
    /// One real inspection screen using the shared full-project execution.
    /// No separate manufacturing admission approval or fake physical START.
    /// </summary>
    public string StartRequestStatus
    {
        get => _startRequestStatus;
        private set
        {
            if (SetProperty(ref _startRequestStatus, value))
                RefreshProductionVisualState();
        }
    }

    // A rejected new scan is the current operator task. Do not present the
    // PREVIOUS successful ECU barcode as if it were this rejected observation.
    private bool IsPinnedProductionIdentityVisible =>
        (IsOperatorRunning ||
            _isProductionWorkspace() && _productionVerdict != "等待检测结果") &&
        !string.IsNullOrWhiteSpace(_activeRunBarcode);

    public string CurrentInspectionBarcode =>
        IsPinnedProductionIdentityVisible ? _activeRunBarcode : LastObservedBarcode;


    // Operator display only. These values project the existing station/run
    // state; they never authorize a device command or create another run model.
    // One operator-facing state. Input/matching faults are NOT test verdicts.
    // Device readiness never changes a completed functional PASS/FAIL into a
    // scan failure and never bypasses the existing START interlocks.
    public string ProductionVisualMode =>
        IsOperatorRunning && _emergencyStopLatched ? "Stopping" :
        IsOperatorRunning ? "Running" :
        _emergencyStopLatched ? "Stopped" :
        _scanAlertRequired ? "ScanIssue" :
        _productionVerdict == "PASS" ? "Pass" :
        _productionVerdict == "FAIL" ? "Fail" :
        _productionVerdict is "记录失败" or "检测未完成" ? "Stopped" :
        _plans.Current is { ResourceReady: false } ? "Attention" :
        _prepared is not null && (!CanBitrateReady || !IdentityAccepted)
            ? "DeviceIssue" :
        IdentityAccepted && CanBitrateReady ? "Ready" : "Idle";

    public string ProductionVisualSerial =>
        IsPinnedProductionIdentityVisible ? _activeRunBarcode :
        _prepared?.AcceptedScannerObservation?.RawBarcode is { Length: > 0 } accepted
            ? accepted :
        string.IsNullOrWhiteSpace(_lastObservedBarcode)
            ? "等待扫描 ECU 编号" : _lastObservedBarcode;

    public string ProductionVisualKicker => ProductionVisualMode switch
    {
        "Pass" or "Fail" => "本台检测结果",
        "Running" => "检测进行中",
        "Stopping" => "正在中止",
        "Stopped" => "工位状态",
        "ScanIssue" => "扫码识别",
        "Ready" => "检测准备",
        "DeviceIssue" => "设备状态",
        "Attention" => "工程状态",
        _ => "扫码识别"
    };

    public string ProductionVisualTitle => ProductionVisualMode switch
    {
        "Pass" => "PASS",
        "Fail" => "FAIL",
        "Stopped" => _emergencyStopLatched ? "中止锁定" :
            ProductionTestsFullyExecuted ? "检测结束 · 不可放行" : "检测中断",
        "Stopping" => "正在停止",
        "Running" when _pauseActive => "已暂停",
        "Running" when _pauseRequested => "正在暂停",
        "Running" => "正在检测",
        "ScanIssue" => "编号未识别",
        "Ready" => "等待开始",
        "DeviceIssue" => "设备未就绪",
        "Attention" => "检查工程",
        _ => "等待扫码"
    };

    public string ProductionVisualDescription => ProductionVisualMode switch
    {
        "Pass" => "检测通过",
        "Fail" => "检测不合格",
        "Stopped" => ProductionStopProgress,
        "Stopping" => "正在执行安全收尾",
        "Running" => "已完成 " + ProductionCompletedCaseCount + " / " +
                     Cases.Count + " 项",
        "ScanIssue" => "尚未开始检测，请重新扫码",
        "Ready" => "编号及工程已匹配",
        "DeviceIssue" => "启动条件尚未满足",
        "Attention" => "工程资源尚未就绪",
        _ => "请扫描 ECU 编号"
    };

    // Right panel: one current operator task, not three copies of a scan error.
    // These are read-only projections of the existing production state.
    public string ProductionTaskTitle => ProductionVisualMode switch
    {
        "Pass" => "本台检测完成",
        "Fail" => "查看失败项目",
        "Stopped" => ProductionTestsFullyExecuted
            ? "检测已结束 · 不可放行" : "检测中断",
        "Stopping" => "等待安全停止",
        "Running" => HasCurrentProductionCase ? OperatorCurrentCase : OperatorRunState,
        "ScanIssue" => "请重新扫码",
        "Ready" when StartRequestStatus.StartsWith("实体 START 不可用",
            StringComparison.Ordinal) => "可使用界面开始",
        "Ready" => "按绿色开始键",
        "DeviceIssue" => !_hardware.IsConnected ? "等待主控连接" : "检查 CAN 配置",
        "Attention" => "检查检测工程",
        _ => "请扫描 ECU 标签"
    };

    public string ProductionTaskDescription => ProductionVisualMode switch
    {
        "Pass" => "可查看本台报告，取出 ECU 后扫描下一台。",
        "Fail" => "本台检测不合格，请核对失败项目与检测记录。",
        "Stopped" => ProductionStopPosition.Length > 0
            ? "发生位置：" + ProductionStopPosition
            : "当前操作未形成可放行结果，查看下方原因及工位状态。",
        "Stopping" => "系统正在停止测试并收尾，请勿取走 ECU。",
        "Running" when _pauseActive => "检测已暂停，可按绿色键或点击继续。",
        "Running" when _pauseRequested => "正在等待安全暂停位置。",
        "Running" when HasTestStepFacts => OperatorCurrentStep + " · " + OperatorStepStatus,
        "Running" => OperatorRunState,
        "ScanIssue" when _lastObservedBarcode.Any(char.IsWhiteSpace) =>
            "编号包含空格或空白字符，请扫描有效 ECU 标签。",
        "ScanIssue" => _scanStatus,
        "Ready" => !string.IsNullOrWhiteSpace(StartRequestStatus)
            ? StartRequestStatus : "编号及工程已匹配，可以开始检测。",
        "DeviceIssue" => !_hardware.IsConnected
            ? "主控尚未连接，连接后将重新核对启动条件。"
            : "请检查主控 CAN 波特率是否与工程一致。",
        "Attention" => "当前工程的测试或烧录资源需要检查。",
        _ => "扫码后自动匹配检测工程。"
    };

    public bool ShowProductionTaskFailure =>
        (ProductionVisualMode is "Fail" or "Stopped") &&
        !string.IsNullOrWhiteSpace(ProductionTaskFailure);

    public string ProductionTaskFailure => ProductionVisualMode switch
    {
        "Stopped" when ProductionStopReason.Length != 0 => ProductionStopReason,
        "Fail" when ProductionFunctionalFailure.Length != 0 =>
            ProductionFunctionalFailure,
        _ => OperatorFailure
    };

    public bool HasProductionReport =>
        !string.IsNullOrWhiteSpace(OperatorHtmlReportPath);

    public bool ShowProductionCaseProgress => IsOperatorRunning ||
        (!_scanAlertRequired && (_productionVerdict is
            "PASS" or "FAIL" or "记录失败" or "检测未完成"));


    private void RefreshProductionVisualState()
    {
        RaisePropertyChanged(nameof(ProductionVisualMode));
        RaisePropertyChanged(nameof(ProductionVisualSerial));
        RaisePropertyChanged(nameof(HasDistinctLastObservedBarcode));
        RaisePropertyChanged(nameof(ProductionVisualKicker));
        RaisePropertyChanged(nameof(ProductionVisualTitle));
        RaisePropertyChanged(nameof(ProductionVisualDescription));
        RaisePropertyChanged(nameof(ProductionTaskTitle));
        RaisePropertyChanged(nameof(ProductionTaskDescription));
        RaisePropertyChanged(nameof(ProductionTaskFailure));
        RaisePropertyChanged(nameof(ShowProductionTaskFailure));
        RaisePropertyChanged(nameof(HasProductionPostCommitWarning));
        RaisePropertyChanged(nameof(ProductionPostCommitWarning));
        RaisePropertyChanged(nameof(HasProductionStopDetails));
        RaisePropertyChanged(nameof(ProductionStopPosition));
        RaisePropertyChanged(nameof(ProductionStopReason));
        RaisePropertyChanged(nameof(ProductionStopProgress));
        RaisePropertyChanged(nameof(ProductionStopDisposition));
        RaisePropertyChanged(nameof(ShowProductionCaseProgress));
        RaisePropertyChanged(nameof(HasProductionReport));
    }

    public string ProductionHeadline =>
        _emergencyStopLatched ? (IsOperatorRunning ? "紧急中止 · 正在受控收尾" : "紧急中止锁定 · 禁止启动") :
        _pauseActive ? "检测已暂停" :
        IsOperatorRunning && _pauseRequested ? "正在等待暂停边界" :
        IsOperatorRunning ? "正在检测" :
        _scanAlertRequired ? "扫码未匹配 · 当前 ECU 未开始检测" :
        _productionVerdict == "PASS" ? "检测合格" :
        _productionVerdict == "FAIL" ? "检测不合格" :
        _productionVerdict is "记录失败" or "检测未完成" ? "本次检测未完成" :
        !_scanner.IsInputAvailable ? "等待扫码枪数据" :
        !_hardware.IsConnected ? "等待主控连接" :
        _plans.Current is null ? "等待扫码识别 ECU" :
        !_plans.Current.ResourceReady ? "当前工程需要修复" :
        !IdentityAccepted ? "请扫描本台 ECU 编号" :
        !CanBitrateReady ? "ECU CAN 码率未确认" :
        "ECU 已识别 · 可以开始检测";

    public string ProductionDisplayStage =>
        _emergencyStopLatched && !IsOperatorRunning ? "紧急中止锁定" :
        IsOperatorRunning ? OperatorRunState :
        _scanAlertRequired ? "扫码识别" :
        _productionVerdict != "等待检测结果" ? "检测结果" :
        _prepared is null ? "扫码识别" : "等待开始";

    public string ProductionGuidance =>
        _emergencyStopLatched ? (IsOperatorRunning
            ? "已请求取消，正在处理 FLASH/TEST 中止并核查夹具与 IGN。"
            : "请现场确认设备状态，点击复位中止锁定；复位不会自动启动检测。") :
        IsOperatorRunning && !_physicalStartConfirmed && !_softwareStartConfirmed &&
            _isProductionWorkspace()
            ? OperatorRunState :
        IsOperatorRunning && _operatorActiveCaseIndex >= 0
            ? "当前：" + OperatorCurrentCase + "。请等待检测结果。" :
        IsOperatorRunning ? "正在执行自动检测，请等待。" :
        _scanAlertRequired ? _scanStatus :
        _productionVerdict != "等待检测结果" ? "可查看本次报告和检测记录。" :
        _prepared is null ? _scanStatus :
        !CanBitrateReady ? _hardware.EcuCanBitrateStatus :
        "ECU 已就绪；按绿色开始键或点击开始检测。";

    public bool HasFormalExecutionFacts => _isProductionWorkspace() &&
        (IsOperatorRunning || _productionVerdict != "等待检测结果");
    // The fixture and FLASH stages have no TEST step facts yet. Showing
    // placeholders there would imply a step had actually been evaluated.
    public bool HasCurrentProductionCase =>
        IsOperatorRunning && _operatorActiveCaseIndex >= 0;
    public bool HasTestStepFacts => HasFormalExecutionFacts &&
        OperatorCurrentStep != "—" && OperatorStepStatus != "未执行";
    public string ProductionCurrentCase => OperatorCurrentCase;
    public string ProductionCurrentStep => OperatorCurrentStep;
    public string ProductionStepStatus => OperatorStepStatus;
    public string ProductionMeasuredValue => OperatorActual;
    public string ProductionExpectedValue => OperatorExpected;
    public string ProductionFailure => OperatorFailure;
    public string ProductionFlashState => OperatorFlashState;
    public string ProductionTestState => OperatorRunState;
    public string ProductionRecordState => OperatorRecordState;
    public string ProductionAlert =>
        _scanAlertRequired ? _scanStatus :
        _productionVerdict is "检测未完成" or "记录失败" ? OperatorFailure : "";
    public string ProductionResultLabel => _emergencyStopLatched && !IsOperatorRunning
        ? "紧急中止锁定" : _scanAlertRequired && !IsOperatorRunning
        ? "当前扫码未检测" : _productionVerdict;
    public string ProductionReportButtonText =>
        _scanAlertRequired && !string.IsNullOrWhiteSpace(OperatorHtmlReportPath)
            ? "上一台报告" : "查看报告";
    public Visibility ProductionStopVisibility =>
        IsOperatorRunning ? Visibility.Visible : Visibility.Collapsed;
    public string PhysicalStartStatus =>
        IsOperatorRunning
            ? _physicalStartConfirmed
                ? "实体 START 已确认"
                : _softwareStartConfirmed
                    ? "界面 START 已确认"
                    : "正在执行本台检测"
            : _productionVerdict != "等待检测结果" ? "本台执行已结束" :
            _prepared is null ? "等待扫码" : "等待 START（未执行夹具和 IGN）";
    public string StartInputHint => "实体 START";

    private void RequestSoftwareStart()
    {
        if (IsOperatorRunning && _pauseRequested)
        {
            RequestOperatorResume();
            return;
        }
        if (_isProductionWorkspace())
        {
            if (!CanRequestSoftwareStart)
            {
                StartRequestStatus = "请先扫描本台 ECU 完整编号，匹配工程并确认主控连接。";
                return;
            }
            // The operator starts one physical cycle explicitly. No scan
            // callback is allowed to trigger clamp, IGN, FLASH or TEST.
            if (TryStartProduction("SOFTWARE_START"))
                StartRequestStatus = "已开始本台 ECU 自动检测。";
            else
                StartRequestStatus = "本台已有 START 或正执行检测，请查看当前运行状态。";
            return;
        }
        if (!CanStartOperatorVerification)
        {
            StartRequestStatus = _prepared is null
                ? "请先扫描 ECU 编号并匹配检测工程。"
                : !_hardware.IsConnected ? "主控 USB 尚未连接。"
                : !_hardware.IsEcuCanBitrateApplied ? "请确认 ECU CAN 波特率。"
                : IsOperatorRunning ? "当前 ECU 正在检测。"
                : "当前工程或设备状态不能开始本台检测。";
            return;
        }
        StartRequestStatus = "正在启动本台 ECU 检测";
        StartOperatorVerificationCommand.Execute();
    }
    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (SetProperty(ref _busy, value)) ChoosePlanCommand.RaiseCanExecuteChanged();
        }
    }
    public bool HasPlan => _plans.Current is not null ||
        (!_isProductionWorkspace() && _draftPreview is { HasTestProject: true });
    public bool NeedsSetup => Cases.Count == 0;
    public string SetupIssue => _scanAlertRequired && _isProductionWorkspace()
        ? _scanStatus : _isProductionWorkspace()
        ? _plans.Current is not null ? _plans.Issue :
            string.IsNullOrWhiteSpace(_plans.Issue)
                ? "请导入完整 ECU 工程，或扫描已关联的 ECU 编号。"
                : _plans.Issue
        : _plans.Current is not null ? _plans.Issue :
            _draftPreview is not null
                ? "工程可编辑，检测配置待完善：" + _draftPreview.Description
                : string.IsNullOrWhiteSpace(_draftIssue)
                    ? "尚未打开检测工程。进入开发与调试创建或打开 ECU 工程。"
                    : _draftIssue;
    public string ProjectName => _scanAlertRequired && !IsOperatorRunning
        ? "未匹配工程" : _plans.Current?.Project.Definition.Name ??
        (_isProductionWorkspace() ? "正式检测工程未确认" :
            _draftPreview?.Project.Definition.Name ?? "未打开工程");
    public bool MainControllerConnected => _hardware.IsConnected;
    public string KeyRequestStatus => _hardware.KeyRequestStatus;
    public bool ScannerConnected => _scanner.IsInputAvailable;
    public bool CanBitrateReady => _hardware.IsConnected &&
        _hardware.IsEcuCanBitrateApplied &&
        (_prepared is null ||
         _hardware.ConfirmedEcuCanBitrateKbps == _prepared.EcuCanKbps);
    public bool IdentityAccepted => _prepared?.AcceptedScannerObservation is { } observed &&
        (_isProductionWorkspace()
            ? observed.Source == FrozenScanSource.ProductionFixedMarker &&
              observed.RecognitionMarker.Length > 0
            : observed.Source == FrozenScanSource.EngineeringRaw) &&
        string.Equals(observed.RawBarcode, _lastObservedBarcode,
            StringComparison.Ordinal) &&
        _scanner.MatchesSource(observed.ScannerPort) &&
        _hardware.IsConnected && _acceptedStationEpoch > 0 &&
        _hardware.CurrentStationEpoch == _acceptedStationEpoch;
    /// <summary>Next engineering action, derived from actual readiness, not used for physical approval.</summary>
    public string EngineeringNextAction
    {
        get
        {
            if (IsOperatorRunning) return "测试进行中，可在下方查看当前步骤。";
            if (!_engineeringVerificationArmed &&
                !string.IsNullOrWhiteSpace(OperatorHtmlReportPath))
                return "测试已结束，可查看本次报告；再次测试请重新扫码。";
            if (_plans.Current is null) return "请先打开检测工程。";
            if (!_plans.Current.ResourceReady)
                return "检测工程需要检查，请修正测试用例或烧录资源。";
            if (!_hardware.IsConnected) return "请连接主控设备。";
            if (!_hardware.IsEcuCanBitrateApplied)
                return "请在主窗口确认 ECU CAN 波特率。";
            if (!_scanner.IsInputAvailable) return "请连接扫码枪并扫描 ECU 编号。";
            if (_prepared is null) return "请扫描本台 ECU 编号。";
            if (_hardware.ConfirmedEcuCanBitrateKbps != _prepared.EcuCanKbps)
                return "CAN 波特率与工程配置不一致，请核对后重新扫码。";
            if (!CanStartOperatorVerification)
                return "请核对当前 ECU、工程和设备状态。";
            return "已准备就绪。点击“开始测试”并确认夹具与烧录操作。";
        }
    }

    public string ControllerLabel => MainControllerConnected ? "主控已连接" : "主控未连接";
    public string ScannerLabel => _scanner.IsHidConnected
        ? "扫码已接收" : _scanner.HasHidCandidate
            ? "USB 已就绪 · 待扫码" : _scanner.IsConnected
                ? "COM 已打开 · 待扫码" : "等待扫码枪";
    public string CanLabel => CanBitrateReady ? "CAN 已配置" : "CAN 待配置";
    public string ControllerDetail => MainControllerConnected
        ? "USB 协议已连接 · " + (_hardware.ConnectedDeviceIdentity ?? "设备已识别")
        : "主工位自动发现设备并受控重试，无需人工连接";
    public string ScannerDetail => _scanner.HasHidCandidate
        ? _scanner.HidDeviceStatus
        : _scanner.IsConnected ? "COM：" + _scanner.ConnectedPort + " · 等待扫码数据"
        : _scanner.HidDeviceStatus;
    public string CanDetail => _hardware.EcuCanBitrateStatus +
        (_prepared is not null && _hardware.ConfirmedEcuCanBitrateKbps != _prepared.EcuCanKbps
            ? " · 工程要求 " + _prepared.EcuCanKbps + "k"
            : "") + " · 不代表 ECU 已响应";
    public string StationReadiness =>
        !_hardware.IsConnected ? "主控未连接" :
        !_hardware.IsEcuCanBitrateApplied ? "CAN 波特率待确认" :
        !_scanner.IsInputAvailable ? "扫码枪等待真实数据" :
        IsOperatorRunning ? OperatorRunState :
        _prepared is null ? "等待扫码" :
        !CanBitrateReady ? "ECU CAN 与工程配置不一致" :
        "主控已连接 · 已匹配当前工程";
    public string IdentityLabel => IdentityAccepted ? "编号已核对" : "编号待核对";
    public string DutSerial => _dutSerial;
    public string ScanStatus => _scanStatus;
    public string ScannerDiagnostic => _scanner.Status;
    public string Status => _status;
    public string DeploymentStatus => _plans.Current is null
        ? _isProductionWorkspace()
            ? "可以在生产检测界面直接导入工程并扫码。"
            : _draftPreview is null
                ? "当前没有可用工程，请进入开发与调试"
                : "当前工程 · 检测配置待完善"
        : "使用当前已匹配工程";
    public int CaseCount => Cases.Count;
    public string DeviceStatus => (_hardware.IsConnected ? "主控已连接" : "主控未连接") +
        " · " + ScannerLabel;
    public string CurrentCase => "—";
    public string CurrentStep => "—";
    public string ActualValue => "—";
    public string ExpectedValue => "—";
    public string FailureReason => "—";
    public string ExecutionNotice => _plans.Current is null
        ? _isProductionWorkspace() || _draftPreview is null ? _plans.Issue
            : "仅供工程师预览：当前尚未确认正式生产工程。" +
              _draftPreview.Description
        : _plans.Current.ResourceIssues.Count != 0
            ? "当前工程有 " + _plans.Current.ResourceIssues.Count +
              " 项运行资源问题；请进入开发与调试定位。"
            : _prepared is null
                ? "当前工程已读取；需要实际扫码及工位预检。"
                : "扫码与资源已匹配，等待 START；启动后压紧夹具、IGN ON、FLASH、TEST。";

    public async Task RestoreAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            if (_isProductionWorkspace())
            {
                // The station's last explicitly selected project is a persistent
                // production context, not the editor's most recent document.
                // A scan can still route a different model, but no scan is
                // necessary to inspect the current project's real TEST tree.
                try
                {
                    var selected = await _stationProjects.GetSelectedAsync();
                    if (selected is null)
                    {
                        _plans.ClearForProductionScan();
                        ProductionImportStatus = "导入完整 ECU 工程，或直接扫描已匹配型号的 ECU。";
                    }
                    else
                    {
                        if (!await _activateProject(selected))
                            throw new InvalidOperationException("工位忙碌，暂时不能恢复选中的工程。");
                        // Restoring the selected project does not authorize
                        // any ECU identity; only a new physical scan can.
                        ProductionImportStatus = "当前工程：" + selected.ProjectName +
                            "。扫码后使用当前 TEST 和前置 FLASH。";
                    }
                }
                catch (Exception error) when (error is IOException or InvalidDataException or
                    UnauthorizedAccessException or InvalidOperationException or ArgumentException or
                    System.Text.Json.JsonException or NotSupportedException or FormatException or
                    AutoTest.Projects.Project.ProjectDataException)
                {
                    // A damaged or moved local station selection is a recoverable
                    // operator setup problem, not an unhandled WPF dispatcher
                    // crash. Log the real reason; do not infer that the engineer
                    // forgot to save anything or silently rebind a barcode.
                    AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                        "Restore production station ECU project", error);
                    _plans.ClearForProductionScan();
                    ProductionImportStatus = "当前工位无法恢复上次选择的工程：" +
                        error.Message + "。可重新选择实际 ECU 工程；扫码标记不会被覆盖。";
                }
                RaisePropertyChanged(nameof(ProductionImportStatus));
            }
            else
                await _plans.RestoreAsync(_engineering.Current);
            await RefreshDraftPreviewAsync();
        }
        finally { IsBusy = false; }
    }

    public async Task RefreshPlanAsync()
    {
        if (!HasPlan || IsBusy) return;
        await RestoreAsync(); // Reload the current saved ECU project.
    }

    public Task ChoosePlanAsync()
    {
        // The operator uses the ECU project edited in the engineering workspace.
        _openEngineer();
        return Task.CompletedTask;
    }

    // Authoring/plan notifications are deferred during a running immutable
    // inspection; no editor save may cancel or rewrite the active ECU run.
    private bool _runProjectChangedWhileActive;

    private void OnPlanChanged(object? sender, EventArgs e) =>
        OnUi(() =>
    {
        if (IsOperatorRunning)
        {
            // The run captured its own project, programs and physical scope.
            // Editing/refreshing the next ECU project cannot change or stop it.
            // Reproject the saved definition only after the run is archived.
            _runProjectChangedWhileActive = true;
            return;
        }
        // Changing the loaded project invalidates its cached resources,
        // even when the switch was initiated by the current barcode.
        _cachedModelPreparation = null;
        // A legitimate barcode-driven model switch refreshes the visible
        // TEST tree, but must NOT revoke that very barcode while it is being
        // matched. An unrelated engineer/station change still invalidates START.
        if (_isProductionWorkspace() && _projectSelectedByScan is Guid target &&
            _plans.Current?.Project.Definition.Id.Value == target)
        {
            RebuildCases();
            UpdateConnection();
            return;
        }
        _engineeringVerificationArmed = false;
        var waitingForProductionProject = _isProductionWorkspace() && _plans.Current is null;
        InvalidateScan(waitingForProductionProject
                ? "请导入完整 ECU 工程，或直接扫码匹配已关联的工程。"
                : "检测工程已经切换，请重新扫描本台 ECU 编号。",
            requiresAttention: false);
        StartRequestStatus = waitingForProductionProject
            ? "可以在生产检测直接导入工程，不需要先进入工程开发。"
            : "已加载检测工程，扫码后使用当前 TEST 与前置 FLASH。";
        RebuildCases();
        UpdateConnection();
    });

    private void OnEngineeringProjectChanged(object? sender, EventArgs e) =>
        OnUi(() =>
        {
            // Engineering edits must not silently replace an installed
            // production package selected by the station scanner.
            if (_isProductionWorkspace()) return;
            if (IsOperatorRunning)
            {
                // Do not confuse an engineering save with physical STOP.
                // This inspection continues on the already-frozen definition.
                _runProjectChangedWhileActive = true;
                return;
            }
            // A persisted project edit can occur without switching the
            // operator screen. The previously scanned and frozen test/flash
            // assets must not survive a new manifest revision.
            var previous = _plans.Current?.Project;
            var actual = _engineering.Current;
            if (previous is not null && actual is not null &&
                (!string.Equals(previous.ManifestPath, actual.ManifestPath,
                    StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(previous.ManifestSha256, actual.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase)))
            {
                InvalidateScan("工程资源已更新，旧扫码与烧录/TEST 冻结失效；请重新校验并扫码。");
                StartRequestStatus = "工程变更后必须重新完成正式资源检查与扫码。";
                _ = RestoreAsync();
                return;
            }
            if (previous is not null && actual is null)
                InvalidateScan("ECU 工程已关闭，原扫码及生产准备失效。");
            _ = RefreshDraftPreviewAsync();
        });

    private async Task RefreshDraftPreviewAsync()
    {
        if (IsOperatorRunning) return;
        var revision = Interlocked.Increment(ref _previewVersion);
        var opened = _engineering.Current;
        EngineeringTestProjectPreview? preview = null;
        string error = "";
        if (opened is not null)
        {
            try
            {
                preview = await EngineeringTestProjectPreviewReader.ReadAsync(opened);
            }
            catch (Exception failure) when (failure is IOException or
                InvalidDataException or UnauthorizedAccessException or ArgumentException or
                FormatException or NotSupportedException or
                System.Text.Json.JsonException or OverflowException or
                AutoTest.Projects.Project.ProjectDataException)
            {
                // Invalid authoring resources must be visible in their own
                // editor/preview context. A malformed project file is not an
                // unhandled global WPF failure, and no repair is fabricated.
                AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                    "Preview engineering TEST resources", failure);
                error = "当前工程的 TEST 资源无法读取：" + failure.Message;
            }
        }
        if (revision != _previewVersion || IsOperatorRunning ||
            !ReferenceEquals(_engineering.Current, opened)) return;
        _draftPreview = preview;
        _draftIssue = error;
        RebuildCases();
        UpdateConnection();
    }

    private string _displayedTestDefinitionKey = "";

    private static bool SameAuthoredStep(AutomaticTestStep left, AutomaticTestStep right)
    {
        if (left.AuthoredStepId != right.AuthoredStepId ||
            left.Name != right.Name || left.ActionSummary != right.ActionSummary ||
            left.Children.Count != right.Children.Count) return false;
        for (var i = 0; i < left.Children.Count; i++)
            if (!SameAuthoredStep(left.Children[i], right.Children[i])) return false;
        return true;
    }

    private static bool SameAuthoredCase(AutomaticTestCase left, AutomaticTestCase right)
    {
        if (left.DocumentId != right.DocumentId ||
            left.Name != right.Name || left.Children.Count != right.Children.Count)
            return false;
        for (var i = 0; i < left.Children.Count; i++)
            if (!SameAuthoredStep(left.Children[i], right.Children[i])) return false;
        return true;
    }

    private void RebuildCases()
    {
        var deployedPlan = _plans.Current;
        var nextKey = deployedPlan is null ? "" :
            deployedPlan.Project.Definition.Id.Value.ToString() + "|" +
            deployedPlan.Project.ManifestPath + "|" +
            deployedPlan.ResourceRevisionFingerprint;
        // Scanning another ECU of the same model reloads saved resources,
        // but must not erase the previous inspection before the next START.
        // Only retain the rows if the actual TEST definition is unchanged.
        if (_isProductionWorkspace() && deployedPlan is not null &&
            string.Equals(_displayedTestDefinitionKey, nextKey,
                StringComparison.OrdinalIgnoreCase) &&
            Cases.Count == deployedPlan.Cases.Count &&
            Cases.Zip(deployedPlan.Cases).All(pair =>
                SameAuthoredCase(pair.First, pair.Second)))
        {
            RefreshCaseProgress();
            return;
        }
        _displayedTestDefinitionKey = nextKey;
        _productionCaseProgress = null;
        Cases.Clear();
        ClearDisplayedOperatorFactsForNewPlan();
        SelectOperatorNode(null);
        if (_plans.Current is { } deployed)
        {
            foreach (var item in deployed.Cases) Cases.Add(item);
        }
        else if (!_isProductionWorkspace() && _draftPreview is { } draft)
        {
            for (var i = 0; i < draft.Cases.Count; i++)
            {
                var item = draft.Cases[i];
                Cases.Add(new AutomaticTestCase((i + 1).ToString("D2"),
                    item.Name, default,
                    !item.ReferenceCurrent ? "引用需修复" : "未执行"));
            }
        }
        RefreshCaseProgress();
    }

    private void OnKeyRequestStateChanged() => OnUi(() =>
        RaisePropertyChanged(nameof(KeyRequestStatus)));

    private void OnEcuCanBitrateChanged(int targetKbps) => OnUi(() =>
    {
        if (IsOperatorRunning)
        {
            // A benign repeated 0x43 readback may publish a notification.
            // Cancel only when the actual frozen rate is no longer satisfied.
            if (_prepared is not { } pinned ||
                pinned.EcuCanKbps != targetKbps ||
                !_hardware.IsEcuCanBitrateApplied ||
                _hardware.ConfirmedEcuCanBitrateKbps != pinned.EcuCanKbps)
            {
                const string reason = "主控 ECU CAN 波特率或配置与本次检测不一致，已取消后续操作。";
                if (_operatorCancellationReason.Length == 0)
                    _operatorCancellationReason = reason;
                AddOperatorEvent(reason);
                _operatorStop?.Cancel();
                _operatorEngine.RequestStop();
            }
            UpdateConnection();
            return;
        }
        if (_prepared is { } prepared &&
            (prepared.EcuCanKbps != targetKbps || !_hardware.IsEcuCanBitrateApplied))
            InvalidateScan("ECU CAN 配置在扫码后变化；旧测试准备已失效，请确认码率并重新扫码。");
        UpdateConnection();
    });

    private void OnConnectionChanged(long sessionEpoch)
    {
        // A barcode is an observation from ONE station session. A new USB
        // epoch (including reconnect) must never inherit the previous ECU's
        // prepared identity; pending async barcode checks are invalidated too.
        void RefreshSession()
        {
            // A reconnect is a NEW physical session. Cancel ongoing TEST
            // immediately; do not let a paused or waiting case inherit it.
            if (IsOperatorRunning)
            {
                if (_operatorCancellationReason.Length == 0)
                    _operatorCancellationReason = "主控 USB 会话中断或重建，已取消本台检测";
                AddOperatorEvent("检测中止请求 · " + _operatorCancellationReason);
                _operatorStop?.Cancel();
                _operatorEngine.RequestStop();
                UpdateConnection();
                return;
            }
            if (!IsOperatorRunning &&
                (_prepared is not null || _dutSerial == "正在核对"))
                InvalidateScan("主控 USB 会话发生变化；请重新确认 ECU CAN 并扫描本台 ECU。");
            UpdateConnection();
            if (_isProductionWorkspace() && sessionEpoch > 0)
                ShowProductionLamp(_emergencyStopLatched ? (byte)1 : (byte)0,
                    _emergencyStopLatched ? "中止锁定" : "USB已重连，等待扫码");
        }
        var dispatcher = global::System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) RefreshSession();
        else dispatcher.BeginInvoke(new Action(RefreshSession));
    }

    private void UpdateConnection()
    {
        _status = StationReadiness;
        Notify();
    }

    private void Notify()
    {
        RaisePropertyChanged(nameof(ProjectName));
        RaisePropertyChanged(nameof(MainControllerConnected));
        RaisePropertyChanged(nameof(ScannerConnected));
        RaisePropertyChanged(nameof(CanBitrateReady));
        RaisePropertyChanged(nameof(IdentityAccepted));
        RaisePropertyChanged(nameof(ControllerLabel));
        RaisePropertyChanged(nameof(ScannerLabel));
        RaisePropertyChanged(nameof(CanLabel));
        RaisePropertyChanged(nameof(ControllerDetail));
        RaisePropertyChanged(nameof(ScannerDetail));
        RaisePropertyChanged(nameof(CanDetail));
        RaisePropertyChanged(nameof(KeyRequestStatus));
        RaisePropertyChanged(nameof(ProductionHeadline));
        RefreshProductionVisualState();
        RaisePropertyChanged(nameof(ProductionDisplayStage));
        RaisePropertyChanged(nameof(ProductionGuidance));
        RaisePropertyChanged(nameof(ProductionResultLabel));
        RaisePropertyChanged(nameof(ProductionReportButtonText));
        RaisePropertyChanged(nameof(ProductionStopVisibility));
        RaisePropertyChanged(nameof(HasFormalExecutionFacts));
        RaisePropertyChanged(nameof(HasTestStepFacts));
        RaisePropertyChanged(nameof(ProductionCurrentCase));
        RaisePropertyChanged(nameof(ProductionCurrentStep));
        RaisePropertyChanged(nameof(ProductionStepStatus));
        RaisePropertyChanged(nameof(ProductionMeasuredValue));
        RaisePropertyChanged(nameof(ProductionExpectedValue));
        RaisePropertyChanged(nameof(ProductionFailure));
        RaisePropertyChanged(nameof(ProductionFlashState));
        RaisePropertyChanged(nameof(ProductionFixtureState));
        RaisePropertyChanged(nameof(ProductionTestState));
        RaisePropertyChanged(nameof(ProductionRecordState));
        RaisePropertyChanged(nameof(PhysicalStartStatus));
        RefreshStationControls();
        RaisePropertyChanged(nameof(SoftwareStartVisibility));
        RaisePropertyChanged(nameof(SoftwareStartButtonText));
        RaisePropertyChanged(nameof(CanRequestSoftwareStart));
        RaisePropertyChanged(nameof(ProductionAlert));
        RaisePropertyChanged(nameof(StationReadiness));
        RaisePropertyChanged(nameof(EngineeringNextAction));
        RaisePropertyChanged(nameof(IdentityLabel));
        RaisePropertyChanged(nameof(HasPlan));
        RaisePropertyChanged(nameof(NeedsSetup));
        RaisePropertyChanged(nameof(SetupIssue));
        RaisePropertyChanged(nameof(ProjectName));
        RaisePropertyChanged(nameof(DutSerial));
        RaisePropertyChanged(nameof(ScanStatus));
        RaisePropertyChanged(nameof(LastObservedBarcode));
        RaisePropertyChanged(nameof(HasDistinctLastObservedBarcode));
        RaisePropertyChanged(nameof(CurrentInspectionBarcode));
        RaisePropertyChanged(nameof(LastObservedAt));
        RaisePropertyChanged(nameof(ScannerDiagnostic));
        RaisePropertyChanged(nameof(ScanTraceSummary));
        RaisePropertyChanged(nameof(Status));
        RaisePropertyChanged(nameof(DeploymentStatus));
        RaisePropertyChanged(nameof(DeviceStatus));
        RaisePropertyChanged(nameof(CaseCount));
        RefreshCaseProgress();
        RaisePropertyChanged(nameof(CurrentCase));
        RaisePropertyChanged(nameof(CurrentStep));
        RaisePropertyChanged(nameof(ActualValue));
        RaisePropertyChanged(nameof(ExpectedValue));
        RaisePropertyChanged(nameof(FailureReason));
        RaisePropertyChanged(nameof(ExecutionNotice));
        RaisePropertyChanged(nameof(ProductionImportStatus));
        ImportProductionProjectCommand?.RaiseCanExecuteChanged();
        RefreshOperatorCommands();
        RefreshStationControls();
    }

    public void Dispose()
    {
        CancelPendingPhysicalStart();
        DisposeOperatorExecution();
        _plans.Changed -= OnPlanChanged;
        _hardware.ConnectionChanged -= OnConnectionChanged;
        _hardware.EcuCanBitrateSelectionChanged -= OnEcuCanBitrateChanged;
        _hardware.KeyRequestStateChanged -= OnKeyRequestStateChanged;
        _scanner.PropertyChanged -= OnScannerPropertyChanged;
        _scanner.BarcodeReceived -= OnCompleteBarcodeReceived;
        _scanner.IncompleteBarcodeObserved -= OnIncompleteBarcodeObserved;
        _scanner.UnboundBarcodeObserved -= OnUnboundBarcodeObserved;
        _scanner.RejectedBarcodeObserved -= OnRejectedBarcodeObserved;
        _engineering.CurrentChanged -= OnEngineeringProjectChanged;
    }
}
