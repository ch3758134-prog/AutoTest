using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Hardware;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
using AutoTest.Records.Operator;
using AutoTest.Application.Production;
using AutoTest.Specialists.Flash;
using Prism.Commands;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Real operator-initiated full-project engineering verification. It runs
/// FLASH once, then every configured test case using the existing physical
/// executor and RECORD engine. This is NOT a production release: there is no
/// physical START input and the individual REAL TEST records remain
/// Development mode. We never publish a production PASS from this path.
/// </summary>
public sealed partial class AutomaticTestHomeViewModel
{
    private RealTestWorkbenchService _operatorEngine = null!;
    private CancellationTokenSource? _operatorStop;
    private bool _operatorRunning;
    private int _startRequestInFlight;
    private string _productionVerdict = "等待检测结果";
    // A terminal failure is captured from the authoritative run, not inferred
    // from the final banner or the last successful step.
    private string _operatorCancellationReason = "";
    private string _productionStopPosition = "";
    private string _productionStopReason = "";
    private string _productionStopDisposition = "";
    private string _productionFunctionalFailure = "";
    private string _productionPostCommitWarning = "";
    // Application is the source of truth for the frozen TEST invocation.
    // WPF renders only its counters and never recomputes them from strings.
    private ProductionCaseProgress? _productionCaseProgress;

    private InspectionStage _productionRunStage = InspectionStage.Preflight;
    private string ProductionRunStageLabel => _productionRunStage.DisplayName();

    public string ProductionFunctionalFailure => _productionFunctionalFailure;
    public string ProductionPostCommitWarning => _productionPostCommitWarning;
    public bool HasProductionPostCommitWarning =>
        !string.IsNullOrWhiteSpace(_productionPostCommitWarning);

    public bool HasProductionStopDetails => !IsOperatorRunning &&
        (_productionVerdict is "检测未完成" or "记录失败");
    public string ProductionStopPosition => _productionStopPosition;
    public string ProductionStopReason => _productionStopReason;
    public string ProductionStopProgress =>
        "已完成 " + ProductionCompletedCaseCount + " / " + Cases.Count + " 项" +
        (Cases.Any(item => item.State is "已停止" or "执行异常")
            ? " · 当前用例中断" : "");
    public string ProductionStopDisposition => _productionStopDisposition;
    public bool ProductionTestsFullyExecuted => _productionCaseProgress?.AllExecuted ?? false;

    private void ResetProductionPresentationForNewDut()
    {
        if (IsOperatorRunning || _emergencyStopLatched) return;
        StartRequestStatus = "";
        _productionVerdict = "等待检测结果";
        _productionFunctionalFailure = "";
        _productionPostCommitWarning = "";
        RaisePropertyChanged(nameof(HasProductionPostCommitWarning));
        _activeRunBarcode = "";
        _productionCaseProgress = null;
        _productionStopPosition = "";
        _productionStopReason = "";
        _productionStopDisposition = "";
        _operatorCancellationReason = "";
        OperatorHtmlReportPath = "";
        OperatorRunEvidence = "";
        OperatorCurrentCase = "—";
        OperatorCurrentStep = "—";
        OperatorStepStatus = "未执行";
        OperatorActual = "—";
        OperatorExpected = "—";
        OperatorFailure = "";
        OperatorFlashState = "尚未开始";
        ProductionFixtureState = "等待本台检测";
        OperatorRunState = "等待开始检测";
        _operatorActiveCaseIndex = -1;
        _operatorActiveStepId = null;
        _operatorLastStepByAuthoredId.Clear();
        _operatorCaseSummaryFacts.Clear();
        SelectOperatorNode(null);
        OperatorEvents.Clear();
        ProductionStepTimeline.Clear();
        _pendingTimelineRows.Clear();
        RaisePropertyChanged(nameof(HasProductionStepTimeline));
        for (var i = 0; i < Cases.Count; i++)
            Cases[i] = Cases[i] with
            {
                State = "未执行",
                Children = Cases[i].Children.Select(ResetStepProjection).ToArray()
            };
        RefreshCaseProgress();
        ShowProductionLamp(0, "等待本台编号匹配");
    }

    private void CaptureProductionStopPosition(InspectionStage? stageOverride = null)
    {
        if (_productionStopPosition.Length != 0) return;

        // A physical cleanup failure must not be described as an archive
        // error only because the report writer is already running.
        var failureStage = stageOverride ?? _productionRunStage;
        _productionStopPosition = failureStage.DisplayName();
        if (failureStage == InspectionStage.Test &&
            _operatorActiveCaseIndex >= 0 &&
            _operatorActiveCaseIndex < Cases.Count)
        {
            var active = Cases[_operatorActiveCaseIndex];
            _productionStopPosition += " · 第 " + (_operatorActiveCaseIndex + 1) +
                " 项 " + active.Name;
            if (active.State == "执行中" &&
                _operatorActiveStepId is not null &&
                OperatorCurrentStep is not ("—" or "正在准备..."))
                _productionStopPosition += " / " + OperatorCurrentStep;
        }
        RaisePropertyChanged(nameof(ProductionStopPosition));
    }

    private void SetProductionPostCommitWarning(string message)
    {
        _productionPostCommitWarning = message;
        RaisePropertyChanged(nameof(ProductionPostCommitWarning));
        RaisePropertyChanged(nameof(HasProductionPostCommitWarning));
    }

    private void SetProductionStopReason(string reason)
    {
        // The initial execution fault remains the primary diagnosis. A later
        // IGN/clamp/archive failure is additional evidence, not a replacement.
        if (!string.IsNullOrWhiteSpace(_productionStopReason) &&
            !string.IsNullOrWhiteSpace(reason) &&
            !reason.StartsWith(_productionStopReason, StringComparison.Ordinal))
            reason = _productionStopReason + "；附加异常：" + reason;
        _productionStopReason = reason;
        OperatorFailure = reason;
        RaisePropertyChanged(nameof(ProductionStopReason));
        RefreshProductionVisualState();
    }

    private void SetProductionStopDisposition(bool ignAttempted, bool ignOff,
        bool fixtureAttempted, bool fixtureReleased, bool noFixture)
    {
        var ign = !ignAttempted ? "IGN 未启动" :
            ignOff ? "IGN OFF 主控回读已确认" : "IGN OFF 未确认";
        var fixture = noFixture ? "未配置自动夹具动作" :
            fixtureReleased ? "夹具释放指令已回读（机械状态未测量）" :
            fixtureAttempted ? "夹具释放未确认，需现场核查" : "夹具尚未动作";
        _productionStopDisposition = ign + "；" + fixture;
        RaisePropertyChanged(nameof(ProductionStopDisposition));
    }
    // The active DUT remains pinned to its inspection RunId even if another
    // barcode is observed during the physical cycle.
    private string _activeRunBarcode = "";
    private string _productionBatchToday = "今日检测数据正在读取";
    public string ProductionBatchToday
    {
        get => _productionBatchToday;
        private set => SetProperty(ref _productionBatchToday, value);
    }

    private async Task RefreshProductionBatchAsync()
    {
        try
        {
            var summary = await Task.Run(() =>
                ProductionInspectionArchive.ReadDay().Display).ConfigureAwait(false);
            OnUi(() => ProductionBatchToday = summary);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      System.Text.Json.JsonException)
        {
            OnUi(() => ProductionBatchToday = "今日统计不可读取：" + error.Message);
        }
    }
    private string _operatorRunState = "尚未开始工程整组验证";
    private string _operatorCurrentCase = "—";
    private string _operatorCurrentStep = "—";
    private string _operatorRunEvidence = "";
    private string _operatorHtmlReportPath = "";
    public string OperatorHtmlReportPath
    {
        get => _operatorHtmlReportPath;
        private set
        {
            if (SetProperty(ref _operatorHtmlReportPath, value))
            {
                OpenCurrentReportCommand?.RaiseCanExecuteChanged();
                RaisePropertyChanged(nameof(ProductionReportButtonText));
                RaisePropertyChanged(nameof(HasProductionReport));
            }
        }
    }
    private string _operatorFlashState = "尚未开始";
    private string _operatorFixtureState = "等待扫码";
    private bool _flashTelemetryOpen;
    private long _flashAckedBytes;
    private long _flashVerifiedBytes;
    private long _flashTotalBytes;
    public string ProductionFixtureState
    {
        get => _operatorFixtureState;
        private set => SetProperty(ref _operatorFixtureState, value);
    }
    // Incomplete/aborted cases never contribute to terminal progress.
    // Case status strings remain presentation only.
    public int ProductionCompletedCaseCount =>
        _productionCaseProgress?.CompletedCases ?? 0;
    public string ProductionCaseProgressLabel =>
        Cases.Count == 0 ? "0 项" :
        IsOperatorRunning ? "已完成 " + ProductionCompletedCaseCount + " / " + Cases.Count :
        Cases.Any(item => item.State != "未执行" && item.State != "引用需修复")
            ? "上次结果 " + ProductionCompletedCaseCount + " / " + Cases.Count
            : "共 " + Cases.Count + " 项";
    public double ProductionCaseProgressValue =>
        Cases.Count == 0 ? 0 : 100d * ProductionCompletedCaseCount / Cases.Count;
    // FLASH is a real physical operation; progress comes from ECU transfer ACKs.
    // Before the first ACK the bar is indeterminate (security/erase/setup).
    public bool ShowProductionFlashProgress => IsOperatorRunning && _flashTelemetryOpen;
    public bool IsProductionFlashProgressIndeterminate =>
        ShowProductionFlashProgress && _flashAckedBytes == 0;
    public double ProductionFlashProgressValue =>
        _flashTotalBytes > 0 ? 100d * Math.Clamp(_flashAckedBytes, 0, _flashTotalBytes) /
            _flashTotalBytes : 0;
    public string ProductionFlashProgressLabel =>
        _flashAckedBytes == 0 ? "准备中" :
        _flashTotalBytes > 0 && _flashAckedBytes >= _flashTotalBytes
            ? _flashVerifiedBytes >= _flashTotalBytes ? "正在完成烧录" : "传输完成，正在校验"
            : "已传输 " + ProductionFlashProgressValue.ToString("0",
                System.Globalization.CultureInfo.InvariantCulture) + "%";

    private void RefreshCaseProgress()
    {
        RefreshProductionVisualState();
        RaisePropertyChanged(nameof(ProductionCompletedCaseCount));
        RaisePropertyChanged(nameof(ProductionCaseProgressLabel));
        RaisePropertyChanged(nameof(ProductionCaseProgressValue));
        RaisePropertyChanged(nameof(ProductionStopProgress));
        RaisePropertyChanged(nameof(HasCurrentProductionCase));
    }

    private void RefreshFlashProgress()
    {
        RefreshProductionVisualState();
        RaisePropertyChanged(nameof(ShowProductionFlashProgress));
        RaisePropertyChanged(nameof(IsProductionFlashProgressIndeterminate));
        RaisePropertyChanged(nameof(ProductionFlashProgressValue));
        RaisePropertyChanged(nameof(ProductionFlashProgressLabel));
    }

    /// <summary>
    /// Actual CanTool FLASH progress is surfaced by the existing physical
    /// HardwareConnectionService. Never synthesize progress from elapsed
    /// time or the number of TEST cases.
    /// </summary>
    private void OnHardwareExecutionEvidence(string line)
    {
        if (!InspectionRunFacts.TryParseFlashProgress(line, out var progress))
            return;
        var runId = _operatorRunId;
        OnUi(() =>
        {
            // Progress callbacks can be queued behind the dispatcher.
            // A late ACK from the prior ECU must never update a new DUT's bar.
            if (runId != _operatorRunId || !_flashTelemetryOpen || !IsOperatorRunning)
                return;
            // Ignore backwards/replayed transport counts for this attempt.
            if (_flashTotalBytes != 0 &&
                _flashTotalBytes != progress.TotalBytes ||
                progress.AcknowledgedBytes < _flashAckedBytes ||
                progress.VerifiedBytes < _flashVerifiedBytes)
                return;
            _flashAckedBytes = progress.AcknowledgedBytes;
            _flashVerifiedBytes = progress.VerifiedBytes;
            _flashTotalBytes = progress.TotalBytes;
            RefreshFlashProgress();
        });
    }

    private string _operatorRecordState = "尚无工程验证记录";
    private string _operatorStepStatus = "未执行";
    private string _operatorPeriodicStatus = "当前没有已确认的项目周期 CAN 任务";
    public string OperatorPeriodicStatus
    {
        get => _operatorPeriodicStatus;
        private set => SetProperty(ref _operatorPeriodicStatus, value);
    }
    private string _operatorActual = "—";
    private string _operatorExpected = "—";
    private string _operatorFailure = "";
    private bool _engineeringVerificationArmed;
    // Only the explicit top-level "工程实测" entry allows a valid real COM scan
    // to open the existing physical-operation confirmation automatically.
    // A scan alone NEVER grants fixture/CAN/FLASH permissions.
    private bool _quickEngineeringStartOnScan;
    private int _operatorActiveCaseIndex = -1;
    private StepId? _operatorActiveStepId;
    private bool _operatorCaseAcceptsEvents;
    private Guid _operatorRunId;
    private long _operatorEventTotal;
    // UI-only lookup of the latest real occurrence for each authored step.
    // Repeats/loops are not merged into fabricated PASS values.
    private readonly Dictionary<(int CaseIndex, StepId Step), RealStepFact> _operatorLastStepByAuthoredId = new();
    private readonly Dictionary<int, RealStepFact> _operatorCaseSummaryFacts = new();
    private Task? _operatorExecutionTask;

    private void ClearDisplayedOperatorFactsForNewPlan()
    {
        // A different TEST/resource revision must not inherit measurements or
        // a PASS banner from the last DUT. Its archived report stays available.
        _operatorLastStepByAuthoredId.Clear();
        _operatorCaseSummaryFacts.Clear();
        ProductionStepTimeline.Clear();
        _pendingTimelineRows.Clear();
        RaisePropertyChanged(nameof(HasProductionStepTimeline));
        _operatorActiveCaseIndex = -1;
        _operatorActiveStepId = null;
        OperatorCurrentCase = "—";
        OperatorCurrentStep = "—";
        OperatorStepStatus = "未执行";
        OperatorActual = "—";
        OperatorExpected = "—";
        OperatorFailure = "";
        _productionVerdict = "等待检测结果";
        RaisePropertyChanged(nameof(ProductionResultLabel));
        RaisePropertyChanged(nameof(HasFormalExecutionFacts));
        RaisePropertyChanged(nameof(HasTestStepFacts));
        RaisePropertyChanged(nameof(ProductionHeadline));
    }

    private void RefreshSelectedOperatorEvidence()
    {
        RealStepFact? fact = null;
        if (_selectedOperatorStepId is StepId id && _selectedOperatorCaseIndex >= 0)
            _operatorLastStepByAuthoredId.TryGetValue((_selectedOperatorCaseIndex, id), out fact);
        else if (_selectedOperatorCaseIndex >= 0)
            _operatorCaseSummaryFacts.TryGetValue(_selectedOperatorCaseIndex, out fact);
        HasInspectedExecutionFact = fact is not null;
        InspectedActual = string.IsNullOrWhiteSpace(fact?.Actual) ? "—" : fact.Actual;
        InspectedExpected = string.IsNullOrWhiteSpace(fact?.Expected) ? "—" : fact.Expected;
        var caseFailed = _selectedOperatorCaseIndex >= 0 &&
            _selectedOperatorCaseIndex < Cases.Count &&
            Cases[_selectedOperatorCaseIndex].State == "功能判定失败";
        InspectedFailure = fact is null ||
            (!caseFailed && fact.Status is (RealStepStatus.Completed or
                RealStepStatus.Skipped or RealStepStatus.ConditionFalse))
            ? "" : fact.Detail;
        RaisePropertyChanged(nameof(HasInspectedExecutionFact));
        RaisePropertyChanged(nameof(InspectedActual));
        RaisePropertyChanged(nameof(InspectedExpected));
        RaisePropertyChanged(nameof(InspectedFailure));
    }

    public DelegateCommand OpenCurrentReportCommand { get; private set; } = null!;
    public DelegateCommand ArmOperatorVerificationCommand { get; private set; } = null!;
    public DelegateCommand StartOperatorVerificationCommand { get; private set; } = null!;
    public DelegateCommand StopOperatorVerificationCommand { get; private set; } = null!;
    public ObservableCollection<string> OperatorEvents { get; } = new();
    public ObservableCollection<ProductionExecutionRow> ProductionStepTimeline { get; } = new();
    // A loop may execute the same authored step many times. Pending rows are
    // matched FIFO so live completion never scans the whole DUT history.
    private readonly Dictionary<(int CaseIndex, StepId Step), Queue<int>>
        _pendingTimelineRows = new();
    public bool HasProductionStepTimeline => ProductionStepTimeline.Count > 0;
    public bool IsOperatorRunning
    {
        get => _operatorRunning;
        private set
        {
            if (!SetProperty(ref _operatorRunning, value)) return;
            RefreshProductionVisualState();
            RaisePropertyChanged(nameof(StationReadiness));
            RaisePropertyChanged(nameof(ProductionHeadline));
            RaisePropertyChanged(nameof(ProductionGuidance));
            RaisePropertyChanged(nameof(ProductionDisplayStage));
            RaisePropertyChanged(nameof(HasFormalExecutionFacts));
            RaisePropertyChanged(nameof(HasTestStepFacts));
            RaisePropertyChanged(nameof(HasCurrentProductionCase));
            RaisePropertyChanged(nameof(ProductionResultLabel));
            RaisePropertyChanged(nameof(ProductionStopVisibility));
            RaisePropertyChanged(nameof(ProductionReportButtonText));
            RefreshOperatorCommands();
            RaisePropertyChanged(nameof(EngineeringNextAction));
        }
    }
    public string OperatorRunState
    {
        get => _operatorRunState;
        private set
        {
            if (SetProperty(ref _operatorRunState, value))
            {
                RefreshProductionVisualState();
                RaisePropertyChanged(nameof(ProductionDisplayStage));
                RaisePropertyChanged(nameof(ProductionTestState));
                RaisePropertyChanged(nameof(ProductionGuidance));
                RaisePropertyChanged(nameof(PhysicalStartStatus));
            }
        }
    }
    public string OperatorCurrentCase
    {
        get => _operatorCurrentCase;
        private set
        {
            if (SetProperty(ref _operatorCurrentCase, value))
            {
                RaisePropertyChanged(nameof(ProductionCurrentCase));
                RaisePropertyChanged(nameof(ProductionTaskTitle));
            }
        }
    }
    public string OperatorCurrentStep
    {
        get => _operatorCurrentStep;
        private set
        {
            if (SetProperty(ref _operatorCurrentStep, value))
            {
                RaisePropertyChanged(nameof(ProductionCurrentStep));
                RaisePropertyChanged(nameof(HasTestStepFacts));
                RaisePropertyChanged(nameof(ProductionTaskDescription));
            }
        }
    }
    public string OperatorStepStatus { get => _operatorStepStatus; private set
        {
            if (SetProperty(ref _operatorStepStatus, value))
            {
                RaisePropertyChanged(nameof(ProductionStepStatus));
                RaisePropertyChanged(nameof(HasTestStepFacts));
                RaisePropertyChanged(nameof(ProductionTaskDescription));
            }
        } }
    public string OperatorActual { get => _operatorActual; private set
        {
            if (SetProperty(ref _operatorActual, value))
                RaisePropertyChanged(nameof(ProductionMeasuredValue));
        } }
    public string OperatorExpected { get => _operatorExpected; private set
        {
            if (SetProperty(ref _operatorExpected, value))
                RaisePropertyChanged(nameof(ProductionExpectedValue));
        } }
    public string OperatorFailure { get => _operatorFailure; private set
        {
            if (SetProperty(ref _operatorFailure, value))
            {
                RaisePropertyChanged(nameof(ProductionFailure));
                RaisePropertyChanged(nameof(ProductionTaskFailure));
                RaisePropertyChanged(nameof(ShowProductionTaskFailure));
            }
        } }

    public string OperatorRunEvidence
    {
        get => _operatorRunEvidence;
        private set => SetProperty(ref _operatorRunEvidence, value);
    }
    /// <summary>Physical FLASH stage state from the existing real operator run, never a simulated percentage.</summary>
    public string OperatorFlashState
    {
        get => _operatorFlashState;
        private set
        {
            if (SetProperty(ref _operatorFlashState, value))
            {
                RefreshProductionVisualState();
                RaisePropertyChanged(nameof(ProductionFlashState));
            }
        }
    }
    public string OperatorRecordState
    {
        get => _operatorRecordState;
        private set
        {
            if (SetProperty(ref _operatorRecordState, value))
                RaisePropertyChanged(nameof(ProductionRecordState));
        }
    }
    /// <summary>
    /// Engineer-only explicit arming of the existing full-project real
    /// verification. Production cannot expose its software START.
    /// A fresh real scan is required for every armed attempt.
    /// </summary>
    public void DisarmEngineeringVerification()
    {
        if (IsOperatorRunning) return;
        // Production must show the immutable authored TEST plan, NEVER the
        // latest engineering real-run colours/verdicts left in the shared
        // projection. Rebuild even if another callback already disarmed us.
        _engineeringVerificationArmed = false;
        _quickEngineeringStartOnScan = false;
        RebuildCases();
        InvalidateScan("工程测试已退出，重新开始时请扫码。", requiresAttention: false);
        RefreshOperatorCommands();
    }

    public void ArmEngineeringVerification(bool startWithExplicitConsentOnScan = false)
    {
        if (_isProductionWorkspace() || IsOperatorRunning) return;
        _engineeringVerificationArmed = true;
        _quickEngineeringStartOnScan = startWithExplicitConsentOnScan;
        InvalidateScan("请使用扫码枪扫描本台 ECU 编号。", requiresAttention: false);
        StartRequestStatus = startWithExplicitConsentOnScan
            ? "扫码核对成功后会显示夹具与烧录确认。"
            : "请扫码。确认编号后即可开始工程测试。";
        RefreshOperatorCommands();
    }

    public bool CanStartOperatorVerification =>
        !_emergencyStopLatched &&
        !_operatorRunning && !_busy && !_productionImportInProgress &&
        (_isProductionWorkspace() || _engineeringVerificationArmed) &&
        _plans.Current is { ResourceReady: true } &&
        _prepared?.AcceptedScannerObservation is { } scan &&
        !string.IsNullOrWhiteSpace(scan.RawBarcode) &&
        string.Equals(scan.RawBarcode, _lastObservedBarcode, StringComparison.Ordinal) &&
        scan.Source == (_isProductionWorkspace()
            ? FrozenScanSource.ProductionFixedMarker : FrozenScanSource.EngineeringRaw) &&
        (_isProductionWorkspace()
            ? ProductionScanSourcePolicy.IsSelectedPhysicalSource(
                new PhysicalBarcodeObservation(scan.RawBarcode,
                    scan.ScannerPort, scan.CapturedAtUtc),
                _scanner.ConnectedPort, _scanner.IsConnected,
                _scanner.ConnectedHidPath, _scanner.IsHidConnected)
            : _scanner.MatchesSource(scan.ScannerPort)) &&
        _hardware.IsConnected &&
        _hardware.IsEcuCanBitrateApplied &&
        _hardware.ConfirmedEcuCanBitrateKbps == _prepared.EcuCanKbps &&
        (_isProductionWorkspace() ||
         string.Equals(_engineering.Current?.ManifestPath,
             _plans.Current.Project.ManifestPath, StringComparison.OrdinalIgnoreCase)) &&
        _acceptedStationEpoch == _hardware.CurrentStationEpoch &&
        !_operatorEngine.IsRunning;

    private void InitializeOperatorExecution(RealTestWorkbenchService engine)
    {
        _operatorEngine = engine;
        OpenCurrentReportCommand = new DelegateCommand(() =>
        {
            if (string.IsNullOrWhiteSpace(OperatorHtmlReportPath) ||
                !File.Exists(OperatorHtmlReportPath))
            {
                StartRequestStatus = "当前尚无可打开的完整检测报告。";
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(OperatorHtmlReportPath)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception error) when (error is IOException or
                                          System.ComponentModel.Win32Exception or
                                          UnauthorizedAccessException or InvalidOperationException)
            {
                StartRequestStatus = "检测报告无法打开：" + error.Message;
            }
        }, () => !string.IsNullOrWhiteSpace(OperatorHtmlReportPath) &&
                  File.Exists(OperatorHtmlReportPath));
        ArmOperatorVerificationCommand = new DelegateCommand(
            () => ArmEngineeringVerification(),
            () => !_isProductionWorkspace() && !IsOperatorRunning);
        StartOperatorVerificationCommand = new DelegateCommand(
            async () => await RunOperatorCommandAsync(),
            () => CanStartOperatorVerification);
        StopOperatorVerificationCommand = new DelegateCommand(
            () => RequestEmergencyStop("界面红色停止"),
            () => _operatorRunning && !_emergencyStopLatched);
        InitializeStationControls();
        _operatorEngine.StepBegan += OnOperatorStepBegan;
        _operatorEngine.StepReported += OnOperatorStepCompleted;
        _hardware.EvidenceRecorded += OnHardwareExecutionEvidence;
    }

    /// <summary>
    /// Prism's DelegateCommand accepts Action: an async lambda is async void.
    /// Do not let an unexpected exception escape through the WPF dispatcher.
    /// The actual execution task still owns hardware cleanup and terminal
    /// records; this boundary only locks an uncertain station or reports a
    /// post-commit UI failure, never fabricates a production verdict.
    /// </summary>
    private async Task RunOperatorCommandAsync()
    {
        if (Interlocked.CompareExchange(ref _startRequestInFlight, 1, 0) != 0)
            return;
        try
        {
            _operatorExecutionTask = StartOperatorVerificationAsync();
            await _operatorExecutionTask;
        }
        catch (Exception error) when (error is not OutOfMemoryException and not
            AccessViolationException)
        {
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Run operator production/engineering command", error);
            if (_isProductionWorkspace() && (_productionVerdict is "PASS" or "FAIL"))
            {
                // The archived result is immutable after the durable marker.
                SetProductionPostCommitWarning(
                    "本台结果已归档，界面后处理异常：" + error.Message);
            }
            else
            {
                // If an exception escaped before the normal execution finally,
                // an active station must not admit a new ECU without a physical
                // check. Request the same controlled stop as the red button.
                if (IsOperatorRunning)
                    RequestEmergencyStop("运行入口异常", systemFault: true);
                OperatorFailure = error.Message;
                OperatorRunState = "执行异常 · 工位状态待核查";
                StartRequestStatus = "运行异常：" + error.Message;
                RefreshProductionVisualState();
            }
        }
        finally
        {
            // Preflight can return before it consumes the UI/physical START
            // provenance (for example a project or device became unavailable
            // after CanExecute was last evaluated). Never leave that stale
            // pending request blocking a fresh green/software START.
            if (!IsOperatorRunning)
                _requestedProductionStartSource = null;
            Interlocked.Exchange(ref _startRequestInFlight, 0);
            RefreshOperatorCommands();
        }
    }

    private void RefreshOperatorCommands()
    {
        ArmOperatorVerificationCommand?.RaiseCanExecuteChanged();
        StartOperatorVerificationCommand?.RaiseCanExecuteChanged();
        StopOperatorVerificationCommand?.RaiseCanExecuteChanged();
        RefreshStationControls();
        RaisePropertyChanged(nameof(CanStartOperatorVerification));
        RaisePropertyChanged(nameof(EngineeringNextAction));
    }

    private void OnOperatorStepBegan(StepId id, string name, TestPhase phase)
    {
        var caseIndex = _operatorActiveCaseIndex;
        var runId = _operatorRunId;
        OnUi(() =>
        {
            // Delayed WPF notifications from a previous case or DUT must
            // never appear in the next case's continuous execution history.
            // The executor's immutable final facts reconcile any skipped
            // delayed notifications when a case finishes.
            if (!IsOperatorRunning || runId != _operatorRunId ||
                caseIndex != _operatorActiveCaseIndex ||
                !_operatorCaseAcceptsEvents) return;
            _operatorActiveStepId = id;
            OperatorCurrentStep = name;
            OperatorStepStatus = "执行中";
            OperatorActual = "—";
            OperatorExpected = "—";
            OperatorFailure = "";
            ChangeStepState(id, "执行中");
            if (_operatorActiveCaseIndex >= 0)
                AddProductionTimelineRow(new ProductionExecutionRow(
                    _operatorActiveCaseIndex, id, DateTime.Now.ToString("HH:mm:ss"),
                    name, "执行中", false));
            if (OperatorEvents.Count < 1000)
                AddOperatorEvent("步骤开始 · " + phase + " · " + name);
        });
    }

    private void OnOperatorStepCompleted(RealStepFact fact)
    {
        var caseIndex = _operatorActiveCaseIndex;
        var runId = _operatorRunId;
        OnUi(() =>
        {
            if (!IsOperatorRunning || runId != _operatorRunId ||
                caseIndex != _operatorActiveCaseIndex ||
                !_operatorCaseAcceptsEvents) return;
            var state = InspectionRunFacts.StepStatusName(fact);
            if (_operatorActiveCaseIndex >= 0)
                _operatorLastStepByAuthoredId[(_operatorActiveCaseIndex, fact.Step)] = fact;
            ChangeStepState(fact.Step, state);
            CompleteProductionTimelineStep(_operatorActiveCaseIndex, fact.Step,
                state, fact.Type);
            if (_selectedOperatorCaseIndex == _operatorActiveCaseIndex &&
                _selectedOperatorStepId == fact.Step)
                RefreshSelectedOperatorEvidence();
            if (_operatorActiveStepId == fact.Step)
            {
                OperatorStepStatus = state;
                OperatorActual = string.IsNullOrWhiteSpace(fact.Actual) ? "—" : fact.Actual;
                OperatorExpected = string.IsNullOrWhiteSpace(fact.Expected) ? "—" : fact.Expected;
                OperatorFailure = fact.Status is RealStepStatus.Completed or
                    RealStepStatus.Skipped ||
                    (fact.Status == RealStepStatus.ConditionFalse &&
                        !InspectionRunFacts.IsAssertionMismatch(fact))
                    ? "" : fact.Detail;
            }
            if (fact.Status is not RealStepStatus.Completed && OperatorEvents.Count < 1000)
                AddOperatorEvent("步骤 · " + fact.Type + " · " + fact.Status +
                    " · " + fact.Detail);
        });
    }

    private void AddProductionTimelineRow(ProductionExecutionRow row)
    {
        // The operator needs the complete sequence for this ECU, not just
        // its most recent 500 rows. The ListBox uses recycled virtualization
        // and this collection is cleared at the beginning of the next DUT.
        var rowIndex = ProductionStepTimeline.Count;
        ProductionStepTimeline.Add(row);
        if (!row.IsCase && row.Step is { } id && row.State == "执行中")
        {
            var key = (row.CaseIndex, id);
            if (!_pendingTimelineRows.TryGetValue(key, out var pending))
                _pendingTimelineRows.Add(key, pending = new Queue<int>());
            pending.Enqueue(rowIndex);
        }
        RaisePropertyChanged(nameof(HasProductionStepTimeline));
    }

    private static string FindProductionStepName(
        IReadOnlyList<AutomaticTestStep> items, StepId id)
    {
        foreach (var item in items)
        {
            if (item.AuthoredStepId == id) return item.Name;
            var nested = FindProductionStepName(item.Children, id);
            if (nested.Length != 0) return nested;
        }
        return "";
    }

    private void CompleteProductionTimelineStep(int caseIndex, StepId id,
        string state, string fallbackName, DateTimeOffset? occurredAt = null)
    {
        if (caseIndex < 0 || caseIndex >= Cases.Count) return;
        if (_pendingTimelineRows.TryGetValue((caseIndex, id), out var pending))
        {
            while (pending.TryDequeue(out var index))
            {
                if (index >= ProductionStepTimeline.Count) continue;
                var row = ProductionStepTimeline[index];
                if (row.IsCase || row.CaseIndex != caseIndex ||
                    row.Step != id || row.State != "执行中") continue;
                ProductionStepTimeline[index] = row with { State = state };
                return;
            }
        }
        var name = FindProductionStepName(Cases[caseIndex].Children, id);
        var timestamp = occurredAt?.ToLocalTime().ToString("HH:mm:ss") ??
            DateTime.Now.ToString("HH:mm:ss");
        AddProductionTimelineRow(new ProductionExecutionRow(
            caseIndex, id, timestamp,
            name.Length != 0 ? name : fallbackName, state, false));
    }

    private void FinishProductionTimelineCase(int caseIndex, string state)
    {
        for (var i = ProductionStepTimeline.Count - 1; i >= 0; i--)
        {
            var row = ProductionStepTimeline[i];
            if (row.IsCase && row.CaseIndex == caseIndex)
            {
                ProductionStepTimeline[i] = row with { State = state };
                return;
            }
        }
    }

    private void FinishInterruptedProductionTimeline(string state)
    {
        var index = _operatorActiveCaseIndex;
        if (index < 0 || index >= Cases.Count ||
            Cases[index].State != "执行中") return;
        if (_operatorActiveStepId is StepId active)
            ChangeStepState(active, state);
        for (var i = 0; i < ProductionStepTimeline.Count; i++)
        {
            var row = ProductionStepTimeline[i];
            if (row.CaseIndex == index && row.State == "执行中")
                ProductionStepTimeline[i] = row with { State = state };
        }
        ChangeCaseState(index, state);
    }

    // Immutable facts close the event/dispatcher race at each case boundary.
    private void ReconcileProductionTimeline(int caseIndex,
        IReadOnlyList<RealStepFact> facts)
    {
        // The final real facts are authoritative. Count existing occurrences
        // once, not once for every loop iteration against the entire DUT list.
        var displayed = new Dictionary<(StepId Step, string State), int>();
        foreach (var row in ProductionStepTimeline)
        {
            if (row.IsCase || row.CaseIndex != caseIndex || row.Step is not { } id)
                continue;
            var key = (id, row.State);
            displayed.TryGetValue(key, out var count);
            displayed[key] = count + 1;
        }

        var required = new Dictionary<(StepId Step, string State), int>();
        foreach (var fact in facts)
        {
            var state = InspectionRunFacts.StepStatusName(fact);
            var key = (fact.Step, state);
            required.TryGetValue(key, out var count);
            required[key] = ++count;
            displayed.TryGetValue(key, out var present);
            if (present >= count) continue;
            CompleteProductionTimelineStep(caseIndex, fact.Step, state, fact.Type,
                fact.StartedUtc ?? fact.At);
            displayed[key] = present + 1;
        }
        // A Begin event without a corresponding final fact cannot remain
        // "执行中" after the executor has closed this case. Keep the
        // occurrence visible instead of inventing a successful completion.
        foreach (var (_, pending) in _pendingTimelineRows)
        {
            while (pending.TryDequeue(out var index))
            {
                if (index >= ProductionStepTimeline.Count) continue;
                var row = ProductionStepTimeline[index];
                if (row.CaseIndex == caseIndex && !row.IsCase && row.State == "执行中")
                    ProductionStepTimeline[index] = row with { State = "步骤结果未知" };
            }
        }
        _pendingTimelineRows.Clear();
    }

    private void AddOperatorEvent(string line)
    {
        _operatorEventTotal++;
        OperatorEvents.Add(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line);
        while (OperatorEvents.Count > 250) OperatorEvents.RemoveAt(0);
    }

    private void ChangeCaseState(int index, string status)
    {
        if (index < 0 || index >= Cases.Count) return;
        Cases[index] = Cases[index] with { State = status };
        if (_selectedOperatorCaseIndex == index &&
            _selectedOperatorStepId is null)
        {
            InspectedStatus = status;
            RefreshSelectedOperatorEvidence();
        }
        RefreshCaseProgress();
    }

    private static AutomaticTestStep ResetStepProjection(AutomaticTestStep step) =>
        step with
        {
            State = step.State == "步骤已禁用（不执行）" ?
                step.State : "未执行",
            Children = step.Children.Select(ResetStepProjection).ToArray()
        };

    private static AutomaticTestStep UpdateStepProjection(AutomaticTestStep step,
        StepId id, string state)
    {
        // Keep unaffected tree nodes by reference. A large TEST with many
        // real step events must not rebuild every UI row per occurrence.
        var ownChanged = step.AuthoredStepId == id && step.State != state;
        List<AutomaticTestStep>? newChildren = null;
        for (var i = 0; i < step.Children.Count; i++)
        {
            var original = step.Children[i];
            var next = UpdateStepProjection(original, id, state);
            if (newChildren is null && !ReferenceEquals(original, next))
            {
                newChildren = new List<AutomaticTestStep>(step.Children.Count);
                for (var before = 0; before < i; before++)
                    newChildren.Add(step.Children[before]);
            }
            newChildren?.Add(next);
        }
        if (!ownChanged && newChildren is null) return step;
        return step with
        {
            State = ownChanged ? state : step.State,
            Children = newChildren is null ? step.Children : newChildren.ToArray()
        };
    }

    private void ChangeStepState(StepId id, string state)
    {
        if (_operatorActiveCaseIndex < 0 || _operatorActiveCaseIndex >= Cases.Count)
            return;
        var item = Cases[_operatorActiveCaseIndex];
        var children = item.Children.Select(x =>
            UpdateStepProjection(x, id, state)).ToArray();
        if (children.Length == item.Children.Count &&
            !children.Where((child, i) =>
                !ReferenceEquals(child, item.Children[i])).Any()) return;
        Cases[_operatorActiveCaseIndex] = item with { Children = children };
    }

    private async Task ObserveProductionCanWriterAsync(
        ProductionInspectionCapture capture, Guid attemptId)
    {
        try
        {
            // No polling or extra capture thread: observe the one already
            // running disk writer. Normal completion happens during close;
            // a full disk or failed write faults it while the ECU is live.
            await capture.WriterCompletion.ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OutOfMemoryException and
            not AccessViolationException)
        {
            OnUi(() =>
            {
                if (!IsOperatorRunning || _operatorRunId != attemptId)
                    return;
                // Use the already established stop/0x52/cleanup workflow.
                // A capture failure must never be labelled an operator red
                // button press, but must block the next ECU until inspected.
                RequestEmergencyStop("生产记录写入失败：" + error.Message,
                    systemFault: true);
            });
        }
    }

    private async Task StartOperatorVerificationAsync()
    {
        if (!CanStartOperatorVerification ||
            _prepared?.AcceptedScannerObservation is not { } scan ||
            _plans.Current is not { } plan)
        {
            StartRequestStatus = "暂不能开始测试，请检查工程、设备连接和 ECU 编号。";
            return;
        }
        // The saved, verified run project belongs to this execution request,
        // NOT to the engineering editor's Current document. The production
        // station can inspect ECU-A while an engineer independently edits ECU-B.
        // Freeze run kind once: later UI navigation must never recast a run
        // from production to engineering or turn its records into PASS.
        var opened = plan.Project;
        var formalProduction = scan.Source == FrozenScanSource.ProductionFixedMarker;
        var requestedStart = _requestedProductionStartSource;
        if (formalProduction &&
            requestedStart is not ("PHYSICAL_START" or "SOFTWARE_START"))
        {
            StartRequestStatus = "本台 ECU 已识别，必须先按 START 才能操作夹具和 IGN。";
            return;
        }
        _requestedProductionStartSource = null;
        if (formalProduction != _isProductionWorkspace())
        {
            StartRequestStatus = "本次扫码的运行类型与当前工作区不符，请重新扫码。";
            return;
        }
        ProductionFixtureConfiguration stationFixture;
        StationFixtureExecutionPlan fixturePlan;
        try
        {
            if (string.IsNullOrEmpty(scan.EngineeringFixtureSha256))
                throw new InvalidDataException(
                    "本次扫码没有工程调试的工位设备快照，请重新扫码。");
            var draft = await StationDeviceConfigurationStore.LoadAsync();
            draft.Fixture.Validate();
            stationFixture = draft.Fixture;
                if (!string.Equals(FingerprintEngineeringFixture(draft.Fixture),
                    scan.EngineeringFixtureSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "扫码后工位夹具设置已变化，请重新扫码。");
            fixturePlan = StationFixtureExecutionPlan.From(draft.Fixture);
        }
        catch (Exception error)
        {
            StartRequestStatus = "不能开始工程测试：" + error.Message;
            return;
        }
        var fixtureDescription = fixturePlan.Press.Count == 0
            ? "本次不自动控制夹具，请确认 ECU 已正确固定。"
            : "自动压紧：" + string.Join(" → ", fixturePlan.Press
                .Select(x => "夹具 " + x.Clamp)) +
              "；测试结束后将请求释放。" +
              "压紧后等待 ECU CAN 通信就绪反馈；这不是机械位置传感器。";
        // One operation-specific confirmation. The physical interlocks,
        // project identity checks and execution authority are unchanged.
        if (!formalProduction && MessageBox.Show(
                "ECU 编号：" + scan.RawBarcode + "\n" +
                "测试用例：" + plan.Cases.Count + " 项\n" +
                "夹具：" + fixtureDescription + "\n\n" +
                "即将擦写 ECU 固件并执行整套测试。" +
                "请确认接线正确、夹具运动范围内无人，" +
                "且已现场核对机械状态。\n\n是否开始？",
                "开始工程测试", MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        // The modal physical-operation confirmation pumps the WPF dispatcher.
        // An asynchronous scanner observation or project switch must not
        // replace the frozen DUT/fixture identity while that dialog is open.
        if (_prepared?.AcceptedScannerObservation?.ObservationId != scan.ObservationId ||
            _plans.Current?.Project.ManifestSha256 != plan.Project.ManifestSha256)
        {
            StartRequestStatus = "确认过程中扫码身份、工程或设备发生变化；" +
                "操作已取消，请重新扫码。";
            return;
        }

        // The modal confirmation may process other UI events. A changed
        // station device configuration invalidates the original consent.
        try
        {
            var latest = await StationDeviceConfigurationStore.LoadAsync();
            latest.Fixture.Validate();
            if (!string.Equals(FingerprintEngineeringFixture(latest.Fixture),
                    scan.EngineeringFixtureSha256, StringComparison.OrdinalIgnoreCase))
            {
                StartRequestStatus = "工位设置已改变，请重新扫码后确认。";
                return;
            }
        }
        catch (Exception error)
        {
            StartRequestStatus = "工位设置无法核对，已取消：" + error.Message;
            return;
        }

        // Pin the chosen destination before any fixture, IGN or FLASH action.
        // Never scatter one ECU's report and CAN capture across two folders.
        string productionDataRoot;
        string receiptDataRoot;
        try
        {
            var selectedRoot = InspectionOutputStorage.GetRoot();
            productionDataRoot = InspectionOutputStorage.ProductionDirectory(selectedRoot);
            receiptDataRoot = formalProduction
                ? productionDataRoot : InspectionOutputStorage.EngineeringDirectory(selectedRoot);
            InspectionOutputStorage.EnsureWritable(receiptDataRoot);
            // Complete RECORD creation is a preflight requirement, not a
            // surprise after clamp, IGN or irreversible FLASH have started.
            InspectionOutputStorage.EnsureWritable(
                Path.Combine(receiptDataRoot, "test-records"));
            InspectionOutputStorage.EnsureWritable(
                InspectionOutputStorage.WaveEvidenceDirectory(receiptDataRoot));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or NotSupportedException)
        {
            StartRequestStatus = "检测数据保存位置不可用，未开始检测：" + error.Message +
                "。请在“数据存储”中选择可写文件夹。";
            return;
        }

        var frozen = _prepared!;
        var sessionEpoch = _hardware.CurrentStationEpoch;
        // Persist the controller identity observed for THIS physical attempt.
        // A later reconnect must never rewrite historical Receipt.DeviceIdentity
        // to refer to a replacement controller.
        var runDeviceIdentity = _hardware.ConnectedDeviceIdentity ?? "UNKNOWN";
        var started = DateTimeOffset.UtcNow;
        var results = new List<RealOperatorCaseEvidence>();
        var plannedCaseNames = plan.Cases.Select(item => item.Name).ToArray();
        var flashState = "未执行";
        var startSource = formalProduction ? requestedStart! : "工程软件确认";
        var stationOperationsMayHaveStarted = false;
        var fixtureScopeGranted = false;
        var fixtureScopeRevoked = false;
        ProductionPhysicalKeyGate? physicalInputs;
        try
        {
            physicalInputs = formalProduction ? TakePhysicalGateForRun() : null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            // No physical actuation or inspection has started. A disposed
            // START observer must not escape as an unobserved async failure.
            StartRequestStatus = "实体 START 状态已变化，未启动检测：" +
                error.Message + "。可使用界面重新开始。";
            return;
        }
        ProductionInspectionCapture? inspectionCapture = null;
        var ignOnAttempted = false;
        // Until an IGN ON command is attempted there is no new IGN state to undo.
        // After that attempt, both production and engineering must prove IGN OFF.
        var ignOffConfirmed = true;
        var fixtureActuationAttempted = false;
        var fixturePressComplete = false;
        var fixtureReleaseComplete = false;
        var fixtureRecoveryArmed = false;
        var flashAttemptStarted = false;
        // Execution facts are independent of localized display messages.
        // These flags preserve the existing release and cancellation gates.
        var periodicSessionClosed = false;
        var operatorCancelled = false;
        var outcome = "未完成";
        // A production PASS/FAIL is a candidate until fixture release and the
        // complete HTML+JSON report succeed. Never persist terminal PASS early.
        string? productionOutcomeCandidate = null;
        string? failure = null;
        _operatorRunId = Guid.NewGuid();
        _physicalStartConfirmed = startSource == "PHYSICAL_START";
        _softwareStartConfirmed = startSource == "SOFTWARE_START";
        _activeRunBarcode = scan.RawBarcode;
        RaisePropertyChanged(nameof(CurrentInspectionBarcode));
        _runProjectChangedWhileActive = false;
        _operatorStop = new CancellationTokenSource();
        EndPauseForCleanup();
        var ct = _operatorStop.Token;
        StartRequestStatus = "";
        _operatorCancellationReason = "";
        _productionStopPosition = "";
        _productionStopReason = "";
        _productionStopDisposition = "";
        _productionFunctionalFailure = "";
        _productionPostCommitWarning = "";
        _productionRunStage = InspectionStage.Preflight;
        _productionCaseProgress = null;
        OperatorEvents.Clear();
        ProductionStepTimeline.Clear();
        _pendingTimelineRows.Clear();
        RaisePropertyChanged(nameof(HasProductionStepTimeline));
        _operatorEventTotal = 0;
        _operatorLastStepByAuthoredId.Clear();
        _operatorCaseSummaryFacts.Clear();
        RefreshSelectedOperatorEvidence();
        OperatorHtmlReportPath = "";
        OperatorRunEvidence = "记录号 " + _operatorRunId.ToString("N");
        OperatorFlashState = "尚未开始";
        ProductionFixtureState = "等待工位预检";
        _flashTelemetryOpen = false;
        _flashAckedBytes = _flashVerifiedBytes = _flashTotalBytes = 0;
        RefreshFlashProgress();
        OperatorPeriodicStatus = "准备整组共享 CAN 发送会话";
        OperatorRecordState = formalProduction
            ? "正在建立生产检测记录" : "准备记录工程验证事实";
        OperatorCurrentStep = "—";
        OperatorCurrentCase = "—";
        OperatorStepStatus = "未执行";
        OperatorActual = OperatorExpected = "—";
        OperatorFailure = "";
        _operatorActiveCaseIndex = -1;
        _operatorActiveStepId = null;
        IsOperatorRunning = true;
        ShowProductionLamp(2, "正在检测");
        for (var i = 0; i < Cases.Count; i++)
            Cases[i] = Cases[i] with
            {
                State = "未执行",
                Children = Cases[i].Children.Select(ResetStepProjection).ToArray()
            };
        RefreshCaseProgress();
        int activeCaseIndex = -1;
        DateTimeOffset? finalizedAt = null;

        RealOperatorRunReceipt CurrentReceipt() => new(
                _operatorRunId, formalProduction ? "PRODUCTION" : "ENGINEERING_VERIFICATION",
                started, outcome == "执行中" ? null :
                    finalizedAt ?? DateTimeOffset.UtcNow,
                scan.RawBarcode, scan.ObservationId,
                scan.ScannerPort, opened.ManifestPath, frozen.PreparationFingerprint,
                frozen.FirmwareSha256, runDeviceIdentity,
                sessionEpoch, flashState, results.ToArray(), outcome, failure,
                OperatorEvents.ToArray(), _operatorEventTotal,
                Math.Max(0, _operatorEventTotal - OperatorEvents.Count),
                opened.Definition.Name, startSource)
            {
                PlannedCases = plannedCaseNames,
                InterruptionStage = _productionStopPosition,
                InterruptionReason = _productionStopReason,
                StationDisposition = _productionStopDisposition,
                FunctionalFailure = _productionFunctionalFailure
            };
        void Snapshot() => OperatorReceiptWriter.SaveJson(receiptDataRoot, CurrentReceipt());

        IReadOnlyList<Guid> archiveRequiredAssets = Array.Empty<Guid>();
        try
        {
            // Begin full-DUT capture before any clamp, IGN, FLASH or TEST action.
            if (formalProduction)
            {
                inspectionCapture = new ProductionInspectionCapture(
                    _hardware, started, _operatorRunId, productionDataRoot);
                _ = ObserveProductionCanWriterAsync(
                    inspectionCapture, _operatorRunId);
            }
            outcome = "执行中";
            Snapshot();
            OperatorRecordState = "已创建本台 ECU 过程记录";
            // Both engineering full-cycle verification and production own real
            // fixture/IGN/FLASH/TEST hardware. The run origin changes only
            // whether a formal Inspection verdict is published.
            // A wired physical STOP must cancel either kind of full run.
            if (stationFixture.StartInput != "NOT_WIRED" ||
                stationFixture.PauseInput != "NOT_WIRED" ||
                stationFixture.StopInput != "NOT_WIRED")
            {
                if (physicalInputs is null)
                {
                    physicalInputs = new ProductionPhysicalKeyGate(_hardware,
                        stationFixture.StartInput, stationFixture.PauseInput,
                        stationFixture.StopInput, sessionEpoch,
                        (reason, pressedLevel) => OnUi(() => RequestEmergencyStop(
                            reason, pressedLevel,
                            systemFault: !pressedLevel.HasValue)),
                        () => OnUi(RequestOperatorPause),
                        () => OnUi(RequestOperatorResume));
                    await physicalInputs.ArmAsync(ct);
                    physicalInputs.MarkRunAccepted();
                }
                AddOperatorEvent("实体按键已连接；已接线的 STOP 在本次运行中有效。");
            }
            else
                AddOperatorEvent("实体开始/停止按钮未连接；界面停止可用。");
            if (!formalProduction)
                AddOperatorEvent("工程完整工艺试运行已确认：本次实际装夹、IGN、FLASH、TEST，" +
                    "但不生成正式生产 PASS/FAIL。");
            AddOperatorEvent(formalProduction
                ? startSource == "PHYSICAL_START"
                    ? "已收到真实实体 START；现在开始压紧夹具，随后 IGN ON。"
                    : "已收到界面 START；现在开始压紧夹具，随后 IGN ON。"
                : "试运行已开始：夹具压紧 → IGN → 烧录 → 测试。");
            // Engineering verification is tied only to the actual physical
            // scanner observation and the station fixture snapshot. Product
            // matching belongs exclusively to the production catalog.
            var currentDraft = await StationDeviceConfigurationStore.LoadAsync(ct);
            currentDraft.Fixture.Validate();
            if (!string.Equals(FingerprintEngineeringFixture(currentDraft.Fixture),
                    scan.EngineeringFixtureSha256, StringComparison.OrdinalIgnoreCase) ||
                scan.Source != (formalProduction
                    ? FrozenScanSource.ProductionFixedMarker : FrozenScanSource.EngineeringRaw) ||
                !string.Equals(scan.RawBarcode, _activeRunBarcode,
                    StringComparison.Ordinal) ||
                scan.ScannerSourceGeneration !=
                    _scanner.CurrentSourceGeneration(scan.ScannerPort) ||
                frozen.ProjectId != plan.Project.Definition.Id.Value)
                throw new InvalidDataException(
                    "工程扫码身份或工位夹具设置已改变，不能复用原物理许可。");
            // The ECU number was captured before START and is already
            // frozen into this Inspection. The scanner need not remain
            // connected during clamp, IGN, FLASH or TEST; disconnection can
            // never replace the current DUT or silently abort firmware work.
            // Production uses the same physical execution with the installed
            // project snapshot; engineering uses its current saved draft.
            AutomaticTestResourceSnapshot programs;
            try
            {
                programs = await ProductionPreparationService.VerifyFrozenStartAsync(
                    plan.Project, frozen, scan.RecognitionMarker,
                    scan.RawBarcode, formalProduction, ct);
                archiveRequiredAssets = programs.RequiredAssetIds;
            }
            catch (InvalidDataException)
            {
                // An invalid resource closure cannot seed a later DUT.
                _cachedModelPreparation = null;
                throw;
            }
            if (!_hardware.IsConnected || _hardware.CurrentStationEpoch != sessionEpoch ||
                _hardware.ConfirmedEcuCanBitrateKbps != frozen.EcuCanKbps)
                throw new InvalidOperationException(
                    "扫描设备、主控连接或 ECU CAN 波特率在预检后发生变化。");

            // Wave profile approval, algorithm revision and reference closure
            // must fail BEFORE ANY clamp/IGN/FLASH physical write, not when
            // the first WaveCompare step happens after ECU erasure.
            await _operatorEngine.VerifyProjectWaveProfilesBeforeHardwareAsync(
                programs.OrderedExecutions().Select(x => x.Program).ToArray(), ct,
                runProject: opened);
            AddOperatorEvent("波形判定配置已就绪。");

            // The resource and equipment checks above are read-only. Do not
            // send fixture cleanup commands if an inspection was rejected
            // before any physical command was even attempted.
            // Only station-owned fixture plan may actuate clamps. A product
            // TEST may contain its own IGN steps, but no project-defined
            // station preparation or release script can run here.
            await WaitAtPauseBoundaryAsync("夹具动作前", ct);
            // A second EXE may have removed or relocated this project AFTER
            // the barcode was matched. Do not re-route the barcode or change
            // the frozen TEST; just reject a stale catalog binding before the
            // first physical GPIO/IGN/FLASH request.
            if (formalProduction)
                await _stationProjects.RequireUnchangedBindingAsync(
                    frozen.ProjectId, opened.ManifestPath, ct);
            // Read-only Application gate is the final precondition for a NEW
            // ECU. STOP or reconnect during the pause cannot grant a stale
            // fixture lease; failed preflight cannot send clamp/IGN commands.
            await ProductionStationExecutionService.VerifyStationIdleBeforeStartAsync(
                _hardware, frozen, fixturePlan, sessionEpoch,
                formalProduction, ct);
            stationOperationsMayHaveStarted = true;
            // Application subscribes after clamp completion and before IGN
            // dispatch, so the ECU's first startup CAN cannot be missed.
            if (fixturePlan.Press.Count != 0)
            {
                await ProductionStationExecutionService.AuthorizeFixtureScopeAsync(
                    _hardware, fixturePlan, frozen, sessionEpoch,
                    () => fixtureScopeGranted = true, ct);
                _productionRunStage = InspectionStage.Clamp;
                OperatorRunState = "正在压紧夹具";
                ProductionFixtureState = "正在压紧夹具";
                await ProductionStationExecutionService.PressFixtureWithRecoveryAsync(
                    _hardware, fixturePlan, frozen, sessionEpoch, _operatorRunId,
                    scan.RawBarcode, currentDraft.Fixture.StationSlotId,
                    (action, level) =>
                    {
                        // The Application has durably armed the station
                        // recovery before this non-actuating UI callback.
                        fixtureRecoveryArmed = true;
                        fixtureActuationAttempted = true;
                        ProductionFixtureState = "正在压紧夹具 " + action.Clamp;
                        AddOperatorEvent("夹具" + action.Clamp + " 请求压紧 · 输出 " +
                            (level ? "HIGH" : "LOW") +
                            " · USB 反馈限时 " + fixturePlan.MovementTimeoutMs + "ms");
                        Snapshot(); // durable UI receipt before energized GPIO
                    },
                    (action, bits) =>
                    {
                        AddOperatorEvent("夹具" + action.Clamp + " MCU GPIO 回读 0x" +
                            bits.ToString("X2") + "；机械位置未验证（非生产到位证据）");
                        Snapshot();
                    },
                    delay => AddOperatorEvent("装夹稳定等待 " + delay +
                        "ms（仅已配置延时，不代表机械到位）"),
                    ct);
                fixturePressComplete = true;
                // Full-cycle engineering verification and formal production
                // share the SAME physical sequence. A bench trial must never
                // burn FLASH with IGN still OFF solely because it is not
                // counted as an official production Inspection.
                var verifiedFrame =
                    await ProductionStationExecutionService.EstablishEcuResponseAfterIgnAsync(
                        _hardware, frozen, sessionEpoch,
                        () =>
                        {
                            ignOnAttempted = true;
                            ignOffConfirmed = false;
                            _productionRunStage = InspectionStage.Ign;
                            OperatorRunState = "夹具压紧完成 · 正在打开 IGN";
                            AddOperatorEvent("准备发送 IGN ON；实际电气状态由硬件观测。");
                            Snapshot();
                        },
                        () =>
                        {
                            AddOperatorEvent("IGN ON 已收到 USB ACK 及 MCU GPIO 回读。");
                            Snapshot();
                            ProductionFixtureState =
                                "夹具 GPIO 已回读、IGN ON · 等待 ECU CAN 响应";
                            _productionRunStage = InspectionStage.EcuResponse;
                            OperatorRunState = "等待 ECU CAN 确认夹具通信就绪";
                            AddOperatorEvent("夹具已请求压紧，等待压紧后新收到的 ECU CAN 报文");
                        },
                        ct);
                ProductionFixtureState = "ECU CAN 已响应 · 夹具通信就绪";
                AddOperatorEvent("夹具功能就绪 · ECU CAN 0x" +
                    verifiedFrame.Frame.Id.ToString("X") +
                    " · " + verifiedFrame.Time.Utc.ToString("O") +
                    " · 这是通信反馈，不是机械传感器或防护联锁");
                Snapshot();
            }
            else
            {
                ProductionFixtureState = "本次未执行夹具动作";
                AddOperatorEvent("工位未选择夹具输出，本次不执行自动装夹。");
            }
            OperatorRunState = "正在准备测试环境";
            await WaitAtPauseBoundaryAsync("FLASH 前", ct);
            // START was accepted before the FIRST fixture command.
            // Never wait for a second START after clamp and CAN feedback.
            _hardware.RequireFrozenEcuCanSession(
                    sessionEpoch, frozen.EcuCanKbps, ct);
            Snapshot();

            _productionRunStage = InspectionStage.Flash;
            OperatorRunState = "正在烧录";
            _flashTelemetryOpen = true;
            _flashTotalBytes = frozen.Job.PlannedBytes;
            RefreshFlashProgress();
            // Record possible destructive activity before issuing the real job.
            flashAttemptStarted = true;
            flashState = "烧录已启动 · 后续若中断 ECU 状态可能未知";
            OperatorFlashState = flashState;
            Snapshot();
            AddOperatorEvent("烧录开始");
            try
            {
                var flash = await ProductionStationExecutionService.ExecuteVerifiedFlashAsync(
                    _hardware, frozen, sessionEpoch, ct);
                // The returned FLASH result is the authoritative final counter,
                // including callbacks that were queued behind WPF dispatcher.
                _flashAckedBytes = flash.TransferAcknowledged;
                _flashVerifiedBytes = flash.VerifiedBytes;
                _flashTotalBytes = frozen.Job.PlannedBytes;
                flashState = "烧录完成 · APP 诊断会话已确认（非固件版本验收）";
                flashAttemptStarted = false;
                OperatorFlashState = flashState;
                Snapshot();
                AddOperatorEvent(flashState);
            }
            finally
            {
                // A failed/cancelled flash must not leave a stale active bar.
                _flashTelemetryOpen = false;
                RefreshFlashProgress();
            }
            await WaitAtPauseBoundaryAsync("FLASH 完成后", ct);

            // All ordered invocations use one physical TEST scope and preserve
            // cross-case periodic CAN tasks; each case retains its own evidence.
            // The application session now owns ordered case verdicts and
            // continuation; the operator window reads their projections only.
            ProductionCaseProgress progress;
            await using (var projectScope = await _operatorEngine.OpenProjectSessionAsync(
                programs.OrderedExecutions().Select(x => x.Program).ToArray(),
                _operatorRunId, scan.RawBarcode, ct,
                productionRun: formalProduction,
                scannerMarker: formalProduction ? scan.RecognitionMarker : null,
                runProject: opened,
                outputDirectory: receiptDataRoot,
                frozenWaveReferences: frozen.WaveReferences,
                frozenProjectAssetIds: programs.RequiredAssetIds))
            {
            progress = projectScope.CaseProgress;
            _productionCaseProgress = progress;
            AddOperatorEvent("连续整组 TEST 会话：按工程顺序执行全部用例，周期 CAN 跨用例保持。");
            progress = await projectScope.ExecuteOrderedCasesAsync(
                programs.OrderedExecutions().Select(x => x.Program).ToArray(),
                async (i, document, caseCt) =>
                {
                    caseCt.ThrowIfCancellationRequested();
                    await WaitAtPauseBoundaryAsync("用例间", caseCt);
                    _hardware.RequireFrozenEcuCanSession(
                        sessionEpoch, frozen.EcuCanKbps, ct);
                    var item = programs.Cases[i];
                    activeCaseIndex = i;
                    _operatorActiveCaseIndex = i;
                    _operatorActiveStepId = null;
                    OperatorCurrentCase = (i + 1) + "/" + programs.Cases.Count +
                        " · " + item.Entry.DisplayName;
                    OperatorCurrentStep = "正在准备...";
                    _productionRunStage = InspectionStage.Test;
                    OperatorRunState = "正在测试 · " + OperatorCurrentCase;
                    ChangeCaseState(i, "执行中");
                    AddProductionTimelineRow(new ProductionExecutionRow(
                        i, null, DateTime.Now.ToString("HH:mm:ss"),
                        (i + 1).ToString("D2") + " · " + item.Entry.DisplayName,
                        "执行中", true));
                    AddOperatorEvent("用例开始 · " + item.Entry.DisplayName);
                    // The Application executor owns compilation,
                    // inherited variables and the frozen plan fingerprint.
                    // WPF must not compile the same TEST a third time merely
                    // to show a running row.
                    // Scope was authorized once, with every permitted CAN ID and
                    // action frozen BEFORE the first case began.
                    _operatorCaseAcceptsEvents = true;
                },
                async (i, document, run, assessment, caseCt) =>
                {
                    var item = programs.Cases[i];
                    // Delayed dispatcher callbacks can never reopen a finished
                    // case. The immutable facts below reconcile any missed rows.
                    _operatorCaseAcceptsEvents = false;
                    // Close the event/UI dispatch race using the executor's
                    // immutable final facts. UI callbacks can be queued when the
                    // engine finishes on a non-UI thread; never lose the last
                    // real step solely because the run has already transitioned.
                    foreach (var fact in run.Facts)
                        ChangeStepState(fact.Step, InspectionRunFacts.StepStatusName(fact));
                    ReconcileProductionTimeline(i, run.Facts);
                    var lastMeasured = run.Facts.LastOrDefault(fact =>
                        !string.IsNullOrWhiteSpace(fact.Actual) ||
                        !string.IsNullOrWhiteSpace(fact.Expected));
                    if (lastMeasured is not null)
                    {
                        OperatorStepStatus = InspectionRunFacts.StepStatusName(lastMeasured);
                        OperatorActual = string.IsNullOrWhiteSpace(lastMeasured.Actual)
                            ? "—" : lastMeasured.Actual;
                        OperatorExpected = string.IsNullOrWhiteSpace(lastMeasured.Expected)
                            ? "—" : lastMeasured.Expected;
                        if (lastMeasured.Status is not (RealStepStatus.Completed or
                            RealStepStatus.Skipped or RealStepStatus.ConditionFalse) ||
                            InspectionRunFacts.IsAssertionMismatch(lastMeasured))
                            OperatorFailure = lastMeasured.Detail;
                    }
                    // Application owns the one projection from immutable TEST
                    // facts; WPF only displays it and keeps full RECORD links.
                    var findings = InspectionRunFacts.ProjectCaseFindings(
                        item.Program, run.Facts);
                    results.Add(new RealOperatorCaseEvidence(item.Entry.DisplayName,
                        run.Run.Value, run.Verdict.ToString(), run.EvidencePath ?? "")
                    {
                        Findings = findings
                    });
                    progress = projectScope.CaseProgress;
                    _productionCaseProgress = progress;
                    var caseState = assessment.DisplayState;
                    var highlighted = assessment.Continuation == InspectionCaseContinuation.Stop ||
                        run.Verdict == RealTestVerdict.Failed
                        ? InspectionRunFacts.FirstProblematicStep(run.Facts)
                        : null;
                    highlighted ??= lastMeasured;
                    if (highlighted is not null)
                        _operatorCaseSummaryFacts[i] = highlighted;
                    ChangeCaseState(i, caseState);
                    FinishProductionTimelineCase(i, caseState);
                    if (_selectedOperatorCaseIndex == i &&
                        _selectedOperatorStepId is null)
                        RefreshSelectedOperatorEvidence();
                    _operatorActiveStepId = null;
                    Snapshot();
                    AddOperatorEvent("用例完成 · " + item.Entry.DisplayName +
                        " · " + run.Verdict + " · Record " + run.Run.Value.ToString("N")[..8]);
                    if (assessment.Continuation ==
                        InspectionCaseContinuation.ContinueAfterFunctionalFailure)
                    {
                        // A normal functional FAIL remains in the shared TEST
                        // session; it must not mask a boundary failure.
                        if (_productionFunctionalFailure.Length == 0)
                        {
                            var failedFact = InspectionRunFacts.FirstProblematicStep(run.Facts);
                            _productionFunctionalFailure = "第 " + (i + 1) + " 项 · " +
                                item.Entry.DisplayName + "；" +
                                InspectionRunFacts.DescribeBlockingStep(item.Program, failedFact);
                            RaisePropertyChanged(nameof(ProductionFunctionalFailure));
                            RaisePropertyChanged(nameof(ProductionTaskFailure));
                            RaisePropertyChanged(nameof(ShowProductionTaskFailure));
                        }
                        AddOperatorEvent("功能 FAIL 已记录；继续执行后续已冻结用例，" +
                            "不会将本项目最终结果覆盖为 PASS。");
                    }
                    // The physical session enforces STOP after this final UI
                    // projection, before authorizing any later case. Do not issue
                    // another board query after an inconclusive case.
                    if (assessment.Continuation == InspectionCaseContinuation.Stop)
                        return;
                    // Application already verified real MCU 0x53 and all
                    // active sender identities AFTER persisting this case,
                    // before this UI callback. The ViewModel must not issue
                    // a second device read or make display I/O decide whether
                    // the next authorized TEST case may execute.
                    var activeSenders = projectScope.PeriodicTasks
                        .Where(x => x.StoppedUtc is null).ToArray();
                    var stoppedInCase = projectScope.LastCaseStoppedPeriodic;
                    OperatorPeriodicStatus = activeSenders.Length == 0
                        ? "本次 TEST 未登记活动周期 CAN（非 MCU STOP 回读）"
                        : "已核对 MCU 周期 CAN：" + activeSenders.Length + " 条 · " +
                          string.Join("；", activeSenders.Take(4).Select(x =>
                              "0x" + x.CanId.ToString("X") + " / " + x.PeriodMs + "ms"));
                    if (stoppedInCase.Count > 0)
                    {
                        var stoppedText = string.Join("；", stoppedInCase.Take(6).Select(x =>
                            "0x" + x.CanId.ToString("X") + " " + x.StopReason +
                            "（源用例 " + x.SourceCaseId + "）"));
                        OperatorPeriodicStatus += " · 本用例停止 " + stoppedInCase.Count + " 条";
                        AddOperatorEvent("周期 CAN 停止原因 · " + stoppedText +
                            "；如果它是下一个用例需要的环境报文，请检查 TEST 的" +
                            "持续时长、CanStopPeriodic 和运行入口。");
                    }
                    AddOperatorEvent("项目 MCU 周期 CAN · " + OperatorPeriodicStatus +
                        "（Application 已校验活动任务，仍不等于物理 CAN 总线 TX 证据）");
                },
                ct);
            _productionCaseProgress = progress;
            RaisePropertyChanged(nameof(ProductionTestsFullyExecuted));
            // A pause request after the final case is no longer meaningful:
            // finish controlled cleanup rather than pausing with the fixture held.
            if (_pauseRequested)
            {
                AddOperatorEvent("全部 TEST 用例已结束；取消尚未到达边界的暂停请求，执行正常收尾。");
                EndPauseForCleanup();
            }
            if (formalProduction &&
                progress.FunctionalResult == InspectionFunctionalResult.NotJudged)
                throw new InvalidDataException(
                    "完整 TEST 没有任何已核实的功能判定，不能生成生产 PASS。");
            // A late physical/software STOP cannot race the final case and
            // silently turn an interrupted operation into a completed cycle.
            ct.ThrowIfCancellationRequested();
            // Formal production ends the entire DUT cycle here, not at a
            // normal CASE boundary. Explicitly stop the board BEFORE
            // releasing clamps / admitting the next ECU. Engineering tests
            // deliberately retain MCU periodic broadcasting after completion.
            if (formalProduction)
            {
                await projectScope.Actions.StopPeriodicAsync(ct);
                AddOperatorEvent("检测结束，已请求停止周期 CAN。");
            }
            projectScope.MarkCompleted();
            } // Project disposal only revokes TEST authority; does NOT stop CAN.
            ct.ThrowIfCancellationRequested();
            // The MCU status must describe the same USB/CAN session that
            // actually ran this ECU, including after the awaited 0x53 read.
            var boardAfter =
                await ProductionStationExecutionService.ReadVerifiedPeriodicCloseoutAsync(
                    _hardware, frozen, sessionEpoch, formalProduction, ct);
            // Engineering may intentionally retain live periodic CAN. A
            // completed TEST scope is not proof that its MCU scheduler stopped.
            // On a subsequent interruption the actual still-running sender
            // must be STOPPED instead of being masked by this UI phase change.
            periodicSessionClosed = !boardAfter.Running;
            OperatorPeriodicStatus = boardAfter.Running
                ? "TEST 用例已结束 · 主控 MCU 周期 CAN 保持 " +
                  boardAfter.Frames.Count + " 条"
                : "主控 MCU 周期 CAN 未运行";
            var functionResult = progress.FunctionalResult;
            productionOutcomeCandidate = formalProduction
                ? InspectionRunFacts.ProductionCandidate(functionResult) : null;
            outcome = formalProduction
                ? "测试已完成，正在收尾并归档正式检测"
                : progress.HasFunctionalFailure
                    ? "工程整组完成 · 存在功能 FAIL"
                    : "工程整组真实实测完成";
            OperatorRunState = progress.HasFunctionalFailure
                ? "测试完成 · 部分用例失败" : "测试完成";
            AddOperatorEvent(outcome);
        }
        catch (OperationCanceledException)
        {
            CaptureProductionStopPosition();
            operatorCancelled = true;
            FinishInterruptedProductionTimeline("已停止");
            if (flashAttemptStarted)
                OperatorFlashState = "烧录中断，ECU 状态待现场核查";
            outcome = "执行被取消，检测未完成";
            failure = string.IsNullOrWhiteSpace(_operatorCancellationReason)
                ? "执行收到了取消请求，但本次未记录到明确的取消来源。请核对工位事件与设备连接。"
                : _operatorCancellationReason;
            OperatorRunState = "检测已中止";
            OperatorFailure = failure;
            SetProductionStopReason(failure);
            AddOperatorEvent("检测中止 · " + _productionStopPosition + " · " + failure);
        }
        catch (Exception error)
        {
            CaptureProductionStopPosition();
            FinishInterruptedProductionTimeline("执行异常");
            if (flashAttemptStarted)
                OperatorFlashState = "烧录未验证完成，ECU 状态未知";
            outcome = "执行异常，检测未完成";
            failure = error.Message;
            OperatorFailure = failure;
            OperatorRunState = "检测中断";
            SetProductionStopReason(failure);
            AddOperatorEvent("执行异常 · " + _productionStopPosition + " · " + error.Message);
        }
        finally
        {
            _operatorCaseAcceptsEvents = false;
            _productionRunStage = InspectionStage.Cleanup;
            // Keep monitoring physical STOP THROUGH the controlled IGN OFF
            // and fixture release. It is safe to finish an authorized cleanup
            // despite cancellation, but not to publish a normal PASS afterward.
            if (stationOperationsMayHaveStarted && !periodicSessionClosed)
                OperatorPeriodicStatus = "运行中断 · MCU 周期 CAN 正在执行受控停止";
            // Periodic CAN cleanup is independent of physical outputs. A
            // failed 0x52/0x53 must be recorded, but must NOT skip an otherwise
            // safe IGN OFF and fixture release on the same USB session.
            var periodicCloseout =
                await ProductionStationExecutionService.TryStopPeriodicForCloseoutAsync(
                    _hardware, sessionEpoch, frozen.EcuCanKbps,
                    stationOperationsMayHaveStarted,
                    periodicSessionClosed, formalProduction,
                    operatorCancelled, ct.IsCancellationRequested,
                    failure is not null, _emergencyStopLatched);
            if (periodicCloseout.ConfirmedStopped)
            {
                periodicSessionClosed = true;
                OperatorPeriodicStatus = "主控 MCU 周期 CAN：STOP 已回读确认";
                AddOperatorEvent("中止/生产收尾 · 已明确执行 MCU 周期 CAN STOP_ALL。");
            }
            if (periodicCloseout.FailureReason is { } periodicFailure)
            {
                outcome = "周期 CAN 停止未确认 · 工位待核查";
                failure = (failure is null ? "" : failure + "；") +
                    "MCU 周期 CAN 停止未确认：" + periodicFailure;
                OperatorPeriodicStatus = "主控 MCU 周期 CAN 停止未确认";
                CaptureProductionStopPosition(InspectionStage.Cleanup);
                AddOperatorEvent(failure);
            }
            if (stationOperationsMayHaveStarted)
                OperatorRunState += " · 工位收尾";
            else
                AddOperatorEvent("预检失败发生在物理动作之前；未向夹具/IGN 发送收尾指令");

            // Application owns the ONE ordered IGN OFF -> clamp release ->
            // authority revoke -> durable GPIO recovery transaction. UI
            // callbacks persist intent and display ACKs, never actuate GPIO.
            var physicalCloseout =
                await ProductionStationExecutionService.CloseStationPhysicalOutputsAsync(
                    _hardware, fixturePlan, frozen, sessionEpoch, _operatorRunId,
                    periodicCloseout, stationOperationsMayHaveStarted, fixtureScopeGranted,
                    fixturePressComplete, fixtureActuationAttempted,
                    ignOnAttempted, ignOffConfirmed, fixtureRecoveryArmed,
                    () =>
                    {
                        AddOperatorEvent("请求 IGN OFF，准备受控释放夹具。");
                        Snapshot();
                    },
                    () =>
                    {
                        AddOperatorEvent("IGN OFF：主控 GPIO 回读一致（非端子电压测量）。");
                        Snapshot();
                    },
                    () =>
                    {
                        ProductionFixtureState = "正在请求夹具释放";
                        Snapshot();
                        AddOperatorEvent("TEST/FLASH 已退出，IGN OFF 已确认；" +
                            "按本次工位夹具动作顺序执行受控释放。");
                    },
                    action =>
                    {
                        AddOperatorEvent("夹具" + action.Clamp +
                            " 释放请求即将发出，记录已持久化。");
                        Snapshot();
                    },
                    (action, bits) =>
                    {
                        AddOperatorEvent("夹具" + action.Clamp +
                            " 请求释放并读回 GPIO 0x" +
                            bits.ToString("X2") +
                            "；实际机械释放仍未测量。");
                        Snapshot();
                    });
            ignOffConfirmed = physicalCloseout.IgnOffConfirmed;
            fixtureReleaseComplete = physicalCloseout.FixtureReleased;
            fixtureScopeRevoked = physicalCloseout.FixtureScopeRevoked;
            fixtureRecoveryArmed = physicalCloseout.RecoveryPending;
            if (physicalCloseout.RecoveryPending)
            {
                ProductionFixtureState = "夹具恢复未确认 · 需现场核查";
                AddOperatorEvent("夹具待核查记录尚未关闭；即使释放命令得到回读，" +
                    "也不能据此确认本台完成或允许下一台自动检测。");
            }
            else if (fixtureReleaseComplete)
            {
                ProductionFixtureState = "夹具释放已确认 · GPIO 已回读";
                OperatorRunState += " · 已请求释放夹具";
            }
            else if (physicalCloseout.ReleaseBlocked)
            {
                ProductionFixtureState = "夹具释放条件未满足 · 需现场核查";
                AddOperatorEvent("周期 CAN 停止确认、IGN、USB 会话或独占工位条件未满足，" +
                    "没有发送不安全的夹具释放命令；请核查实际机械状态。");
            }
            else if (fixtureActuationAttempted)
            {
                ProductionFixtureState = "夹具释放未确认 · 需现场核查";
                AddOperatorEvent("夹具释放命令未全部得到有效回执，" +
                    "请核查实际机械状态后再允许下一台检测。");
            }
            foreach (var problem in physicalCloseout.Faults)
            {
                var (stageName, stageOutcome) = problem.Stage switch
                {
                    StationOutputCloseoutStage.IgnOff =>
                        ("IGN OFF 失败", "IGN 状态未知 · 工位待核查"),
                    StationOutputCloseoutStage.FixtureRelease =>
                        ("夹具释放失败", "夹具收尾异常 · 工位待核查"),
                    StationOutputCloseoutStage.AuthorityRevoke =>
                        ("工位夹具权限撤销失败", "夹具授权撤销异常 · 工位待核查"),
                    StationOutputCloseoutStage.RecoveryReadback =>
                        ("夹具最终释放核对失败", "夹具最终释放状态未确认 · 检测未完成"),
                    _ => ("工位收尾失败", "工位状态待核查")
                };
                outcome = stageOutcome;
                failure = (failure is null ? "" : failure + "；") +
                    stageName + "：" + problem.Message;
                CaptureProductionStopPosition(InspectionStage.Cleanup);
                AddOperatorEvent(failure);
            }
            // No key interrupt may change this run after the physical
            // disposition is finished. Dispose BEFORE publishing the
            // terminal receipt so a late STOP cannot race the PASS marker.
            physicalInputs?.Dispose();
            if (ct.IsCancellationRequested && productionOutcomeCandidate is not null)
            {
                productionOutcomeCandidate = null;
                operatorCancelled = true;
                outcome = "STOP 已请求 · 本次检测不能作为正常完成结果";
                failure = (failure is null ? "" : failure + "；") +
                    "在 TEST 完成后、工位受控收尾期间收到 STOP；本次不发布生产 PASS/FAIL。";
                OperatorRunState = "已停止 · 收尾已处理，检测不放行";
                AddOperatorEvent(failure);
            }
            AddOperatorEvent("KEY 输出状态：" + _hardware.KeyRequestStatus +
                "；测试结束/停止没有自动发送释放帧");
            if (_operatorActiveStepId is { } unfinished &&
                OperatorStepStatus == "执行中")
            {
                ChangeStepState(unfinished, "中断，步骤结果未知");
                OperatorStepStatus = "中断，步骤结果未知";
            }
            if (activeCaseIndex >= 0 && activeCaseIndex < Cases.Count &&
                Cases[activeCaseIndex].State == "执行中")
                ChangeCaseState(activeCaseIndex, operatorCancelled
                    ? "已停止" : "执行异常");
            _productionRunStage = InspectionStage.Archive;
            // Close continuous CAN recording after the physical station cleanup.
            // Missing packets or an archive writer failure cannot certify PASS.
            if (formalProduction)
            {
                try
                {
                    if (inspectionCapture is null)
                        throw new IOException("本台未能建立连续 CAN 检测档案。");
                    await inspectionCapture.CloseAsync();
                    if (inspectionCapture.Dropped > 0)
                        throw new IOException("本台 CAN 证据不完整：" +
                            (inspectionCapture.MalformedIndications > 0
                                ? "主控收到 " + inspectionCapture.MalformedIndications +
                                  " 条格式异常的 CAN 通知；"
                                : "") +
                            "累计无效或丢失 " + inspectionCapture.Dropped +
                            " 条接收证据；已保留原始记录，不允许放行。");
                    if (productionOutcomeCandidate is not null &&
                        inspectionCapture.DutReceived == 0)
                        throw new IOException(
                            "本台连续 CAN 记录没有实际收到任何 ECU CAN 帧；" +
                            "KEY CAN 或 USB 发送 ACK 不能替代 ECU 总线响应，" +
                            "不允许提交正常生产结果。");
                }
                catch (Exception captureError)
                {
                    productionOutcomeCandidate = null;
                    outcome = "检测证据记录不完整";
                    failure = (failure is null ? "" : failure + "；") +
                        captureError.Message;
                    AddOperatorEvent(failure);
                }
            }
            // Application resolves the actual physical terminal; WPF cannot
            // promote a TEST verdict or a partly confirmed fixture into PASS.
            if (formalProduction)
            {
                var terminal = InspectionRunFacts.AssessProductionTerminal(
                    productionOutcomeCandidate,
                    ct.IsCancellationRequested || _emergencyStopLatched,
                    failure is not null, periodicSessionClosed,
                    fixtureActuationAttempted, ignOnAttempted,
                    physicalCloseout);
                productionOutcomeCandidate = terminal.Candidate;
                if (terminal.BlockReason is not null)
                {
                    if (failure is null)
                    {
                        CaptureProductionStopPosition(InspectionStage.Cleanup);
                        outcome = "工位受控收尾未完成 · 检测未完成";
                        failure = terminal.BlockReason;
                    }
                    AddOperatorEvent("正式检测结果未获准提交：" +
                        terminal.BlockReason);
                }
            }
            if (failure is not null)
            {
                CaptureProductionStopPosition();
                SetProductionStopReason(failure);
                // A report/JSON lookup must include the stage as well as the
                // original exception, even if the operator window is closed.
                failure = "发生位置：" + _productionStopPosition + "；" + failure;
            }
            SetProductionStopDisposition(ignOnAttempted, ignOffConfirmed,
                fixtureActuationAttempted,
                fixtureReleaseComplete && !fixtureRecoveryArmed && fixtureScopeRevoked,
                fixturePlan.Press.Count == 0);
            // All representations of this physical attempt share one
            // completion instant, even if generating the report and hashing
            // the full ZIP takes appreciable time.
            finalizedAt = DateTimeOffset.UtcNow;
            var jsonSaved = false;
            var terminalCommitted = false;
            try
            {
                // The snapshot before HTML remains pending, so a process
                // crash or a report failure cannot leave a stored final PASS.
                Snapshot();
                jsonSaved = true;
                var reportOutcome = formalProduction && failure is null &&
                    productionOutcomeCandidate is not null
                    ? productionOutcomeCandidate : outcome;
                var htmlReport = OperatorReceiptWriter.SaveHtml(receiptDataRoot,
                    CurrentReceipt() with { Outcome = reportOutcome });
                // Final JSON is the single durable parent verdict. Only commit
                // the candidate AFTER report creation and fixture cleanup.
                outcome = reportOutcome;
                Snapshot();
                // Final physical release was already verified before any
                // candidate PASS/FAIL report or JSON was written.
                // Publish the production verdict only when the final parent
                // JSON and HTML are both verified by one durable terminal
                // marker. A crash between writes can never count as PASS.
                if (formalProduction)
                {
                    if (inspectionCapture is null)
                        throw new IOException("本台检测缺少完整归档采集器。");
                    var completedCaseEvidence = results.Select(
                        x => (x.RunId, x.ReportFile)).ToArray();
                    // Physical execution and UI callbacks have ended. The
                    // independent ZIP packager and hash verifier are file
                    // operations only; don't stall the WPF dispatcher while
                    // reading thousands of CAN rows and large wave payloads.
                    // The durable marker is still strictly AFTER ZIP close.
                    // One Application-owned transaction packages the pinned
                    // evidence, checks STOP before the marker, and commits the
                    // immutable parent verdict. Do not let WPF choose the gap
                    // between ZIP creation and formal result publication.
                    // STOP cancels physical execution and vetoes a formal
                    // PASS/FAIL marker. It must not also cancel archiving the
                    // already-stopped attempt as an explicitly INCOMPLETE run.
                    // This token governs file-only evidence publication, not
                    // permission to send USB, IGN, clamp, CAN or FLASH commands.
                    var archiveToken = outcome is "生产检测 PASS" or "生产检测 FAIL"
                        ? ct : CancellationToken.None;
                    var rawCleanupWarning = await Task.Run(() =>
                        inspectionCapture.PackageAndCommitTerminalAsync(
                            outcome,
                            Path.Combine(ProductionInspectionArchive.FolderFor(
                                    started, productionDataRoot),
                                _operatorRunId.ToString("N") + ".json"),
                            htmlReport, opened.Definition, opened.RootDirectory,
                            opened.ManifestPath, opened.ManifestSha256,
                            completedCaseEvidence, archiveRequiredAssets,
                            frozen.PreparationFingerprint, frozen.FirmwareSha256,
                            NativeFlashProfileStore.FullProfilePath(opened.RootDirectory),
                            frozen.NativeProfileSha256,
                            InspectionOutputStorage.WaveEvidenceDirectory(receiptDataRoot),
                            archiveToken));
                    terminalCommitted = true;
                    if (!string.IsNullOrWhiteSpace(rawCleanupWarning))
                        SetProductionPostCommitWarning(rawCleanupWarning);
                    // Publish the exact committed result before any UI or
                    // report-link notification can fail.
                    _productionVerdict = InspectionRunFacts.ArchivedOperatorLabel(outcome);
                }
                OperatorHtmlReportPath = htmlReport;
                OperatorRecordState = formalProduction
                    ? "生产检测记录与报告已保存" : "工程测试记录与报告已保存";
                OperatorRunEvidence = (formalProduction
                    ? "生产检测报告：" : "工程验证报告：") + htmlReport +
                    "\n真实原始记录：" +
                    Path.Combine(formalProduction
                            ? ProductionInspectionArchive.FolderFor(started, productionDataRoot)
                            : Path.Combine(receiptDataRoot, "test-records", "operator-verifications"),
                        _operatorRunId.ToString("N") + ".json");
            }
            catch (Exception error)
            {
                if (terminalCommitted)
                {
                    // The durable terminal marker is authoritative. A later
                    // UI/report-opening failure cannot rewrite PASS/FAIL.
                    AddOperatorEvent("正式记录已提交，界面后处理异常：" + error.Message);
                    SetProductionPostCommitWarning(
                        "本台结果已归档，界面后处理发生异常：" + error.Message);
                }
                else if (formalProduction && File.Exists(Path.Combine(
                    ProductionInspectionArchive.FolderFor(started, productionDataRoot),
                    _operatorRunId.ToString("N") + ".committed.json")))
                {
                    // The file-level commit may have reached its atomic marker
                    // before a final verification I/O error was returned. The
                    // original JSON and ZIP must remain byte-for-byte intact
                    // for forensic verification. Never rewrite them to a
                    // different outcome after detecting a marker.
                    _productionVerdict = "记录失败";
                    CaptureProductionStopPosition(InspectionStage.Archive);
                    SetProductionStopReason(
                        "正式归档标记已生成，但完整性核验未确认：" + error.Message);
                    OperatorRecordState = "归档状态需要核查，本台不能放行";
                    OperatorRunEvidence = "原始检测记录：" + Path.Combine(
                        ProductionInspectionArchive.FolderFor(
                            started, productionDataRoot),
                        _operatorRunId.ToString("N") + ".json");
                    AddOperatorEvent("归档回执异常，保留原始证据，禁止覆盖或放行：" +
                        error.Message);
                }
                else
                {
                // Cancellation before the durable terminal marker is a
                // stopped inspection, not a failed ZIP writer. Neither may
                // leave a terminal PASS/FAIL in the parent record.
                var stoppedBeforeCommit = error is OperationCanceledException ||
                    ct.IsCancellationRequested || _emergencyStopLatched;
                if (stoppedBeforeCommit)
                {
                    operatorCancelled = true;
                    CaptureProductionStopPosition(InspectionStage.Archive);
                    SetProductionStopReason(
                        string.IsNullOrWhiteSpace(_operatorCancellationReason)
                            ? "检测结果归档期间收到停止请求：" + error.Message
                            : _operatorCancellationReason);
                    outcome = "执行被取消，检测未完成";
                }
                else
                {
                    CaptureProductionStopPosition();
                    SetProductionStopReason("检测记录或报告归档失败：" + error.Message);
                    outcome = "检测记录或报告归档失败";
                }
                failure = "发生位置：" + _productionStopPosition + "；" +
                    _productionStopReason;
                // Both parent files may already contain a candidate PASS/FAIL.
                // Without a terminal marker neither is a certified result.
                // Re-publish the same incomplete outcome in JSON AND HTML;
                // never leave a stale candidate PASS report beside an updated
                // incomplete JSON after the archive failed.
                try
                {
                    Snapshot();
                    if (formalProduction)
                        _ = OperatorReceiptWriter.SaveHtml(
                            receiptDataRoot, CurrentReceipt());
                }
                catch (Exception saveError)
                {
                    AddOperatorEvent("未提交的检测记录或报告更正失败：" +
                        saveError.Message);
                    if (formalProduction)
                    {
                        // When a failed disk cannot rewrite the old HTML,
                        // remove its misleading candidate verdict if possible.
                        // The raw JSON/CAN evidence remains for investigation.
                        try
                        {
                            var staleHtml = Path.Combine(
                                ProductionInspectionArchive.FolderFor(
                                    started, productionDataRoot),
                                _operatorRunId.ToString("N") + ".html");
                            if (File.Exists(staleHtml)) File.Delete(staleHtml);
                        }
                        catch (Exception removeError) when (
                            removeError is IOException or UnauthorizedAccessException)
                        {
                            AddOperatorEvent("候选报告无法清除，须按未提交记录核查：" +
                                removeError.Message);
                        }
                    }
                }
                if (jsonSaved)
                {
                    if (formalProduction)
                        _productionVerdict = stoppedBeforeCommit
                            ? "检测未完成" : "记录失败";
                    // Do not overwrite the last pending/unknown parent snapshot
                    // with a candidate PASS after an archive failure or STOP.
                    OperatorRecordState = stoppedBeforeCommit
                        ? "检测已停止，保留未提交的过程记录"
                        : "测试记录已保存，但报告或正式归档未完成：" + error.Message;
                    OperatorRunEvidence = "原始 JSON：" +
                        Path.Combine(formalProduction
                                ? ProductionInspectionArchive.FolderFor(started, productionDataRoot)
                                : Path.Combine(receiptDataRoot, "test-records", "operator-verifications"),
                            _operatorRunId.ToString("N") + ".json");
                    AddOperatorEvent(stoppedBeforeCommit
                        ? "本次检测已停止，正式结果未发布；原始记录已保留。"
                        : "检测报告或归档失败；原始记录仍可查看：" + error.Message);
                }
                else
                {
                    OperatorRunState = "记录保存失败；结果不可放行";
                    if (formalProduction) _productionVerdict = "记录失败";
                    OperatorRecordState = "测试记录保存失败：" + error.Message;
                    AddOperatorEvent("本次真实运行汇总未能归档：" + error.Message);
                }
                }
            }
            if (inspectionCapture is not null)
            {
                try { await inspectionCapture.DisposeAsync(); }
                catch (Exception error)
                {
                    AddOperatorEvent("连续 CAN 档案关闭异常：" + error.Message);
                    if (formalProduction && terminalCommitted)
                    {
                        // Already packaged, hashed and committed. Keep that
                        // official outcome immutable; surface the cleanup warning.
                        SetProductionPostCommitWarning(
                            "本台结果已归档，采集资源收尾异常：" + error.Message);
                    }
                    else if (formalProduction)
                    {
                        _productionVerdict = "记录失败";
                        SetProductionStopReason("连续 CAN 档案关闭异常：" + error.Message);
                        CaptureProductionStopPosition();
                    }
                }
            }
            _flashTelemetryOpen = false;
            EndPauseForCleanup();
            _operatorStop?.Dispose();
            _operatorStop = null;
            _physicalStartConfirmed = false;
            _softwareStartConfirmed = false;
            _requestedProductionStartSource = null;
            _engineeringVerificationArmed = false;
            if (formalProduction)
                InvalidateScan("本次检测已结束；请扫描下一台。", requiresAttention: false);
            _operatorActiveCaseIndex = -1;
            _operatorActiveStepId = null;
            IsOperatorRunning = false;
            if (formalProduction)
            {
                var completedNormally = _productionVerdict == "PASS" && !_emergencyStopLatched &&
                    fixtureReleaseComplete && ignOffConfirmed && _hardware.IsConnected &&
                    _hardware.IsEcuCanBitrateApplied;
                // After a physical attempt, neutral is not an acceptable
                // terminal status. Only a committed PASS with all station
                // closeout conditions still satisfied may show green.
                // A late USB fault may require a red station warning while
                // preserving the immutable PASS certificate on disk.
                ShowProductionLamp(completedNormally ? (byte)4 : (byte)1,
                    _emergencyStopLatched ? "紧急中止" :
                    _productionVerdict == "PASS" && !completedNormally
                        ? "结果已归档，工位状态待核查" : _productionVerdict);
            }
            // Do not let a later engineering autosave alter the frozen run.
            // Once its real report and fixture disposition are complete,
            // reload the current saved definition for the NEXT ECU only.
            var definitionChangedDuringRun = _runProjectChangedWhileActive;
            _runProjectChangedWhileActive = false;
            if (definitionChangedDuringRun)
            {
                try
                {
                    await RestoreAsync();
                }
                catch (Exception refreshError) when (refreshError is not
                    OutOfMemoryException and not AccessViolationException)
                {
                    AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                        "Reload saved ECU project after completed inspection", refreshError);
                    AddOperatorEvent("本次运行已结束；下次 ECU 工程重新读取失败：" +
                        refreshError.Message);
                }
            }
            RefreshOperatorCommands();
            StartRequestStatus = OperatorRunState +
                (definitionChangedDuringRun
                    ? "；检测期间工程有更新，下次扫码将使用当前保存的工程，请核对资源状态。"
                    : "");
            if (formalProduction)
                await RefreshProductionBatchAsync();
            RaisePropertyChanged(nameof(ProductionStopProgress));
            RaisePropertyChanged(nameof(HasProductionStopDetails));
            RaisePropertyChanged(nameof(ProductionTestsFullyExecuted));
            Notify();
        }
    }

    public async Task StopOperatorForShutdownAsync()
    {
        if (IsOperatorRunning && _operatorCancellationReason.Length == 0)
            _operatorCancellationReason = "程序关闭期间请求中止检测";
        EndPauseForCleanup();
        _operatorStop?.Cancel();
        _operatorEngine.RequestStop();
        if (_operatorExecutionTask is { IsCompleted: false } running)
            await running.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private void DisposeOperatorExecution()
    {
        EndPauseForCleanup();
        _operatorStop?.Cancel();
        _operatorEngine.RequestStop();
        _operatorEngine.StepBegan -= OnOperatorStepBegan;
        _operatorEngine.StepReported -= OnOperatorStepCompleted;
        _hardware.EvidenceRecorded -= OnHardwareExecutionEvidence;
    }
}
