using AutoTest.Core;
using AutoTest.Records.Operator;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;

namespace AutoTest.Application.Production;

/// <summary>
/// A real execution timeline projection shared by engineering and production.
/// It is display data only, never an independent TEST program or verdict.
/// </summary>
public sealed record ProductionExecutionRow(
    int CaseIndex, StepId? Step, string Time, string Name, string State, bool IsCase);

/// <summary>Observer-only station phase. Does not authorize any physical IO.</summary>
public enum InspectionStage
{
    Preflight, Clamp, Ign, EcuResponse, Flash, Test, Cleanup, Archive
}

public static class InspectionStageNames
{
    public static string DisplayName(this InspectionStage stage) => stage switch
    {
        InspectionStage.Preflight => "启动前检查",
        InspectionStage.Clamp => "夹具压紧",
        InspectionStage.Ign => "打开 IGN",
        InspectionStage.EcuResponse => "等待 ECU 通信响应",
        InspectionStage.Flash => "烧录",
        InspectionStage.Test => "测试执行",
        InspectionStage.Cleanup => "工位收尾",
        InspectionStage.Archive => "检测记录归档",
        _ => throw new ArgumentOutOfRangeException(nameof(stage))
    };
}

public enum InspectionFunctionalResult { NotJudged, Passed, Failed }

/// <summary>
/// Immutable progress and functional verdict from one physical project session.
/// WPF may display this snapshot but cannot record or complete its cases.
/// </summary>
public readonly record struct ProductionCaseProgress(
    int PlannedCases, int AttemptedCases, int CompletedCases,
    bool HasVerifiedPass, bool HasFunctionalFailure, bool AllExecuted,
    bool Stopped, InspectionFunctionalResult FunctionalResult);

/// <summary>Decides whether the next TEST case is safe to execute.</summary>
public enum InspectionCaseContinuation
{
    Continue,
    ContinueAfterFunctionalFailure,
    Stop
}

/// <summary>Pure case interpretation, independent of WPF and hardware ownership.</summary>
public sealed record InspectionCaseAssessment(
    InspectionCaseContinuation Continuation, string DisplayState,
    RealStepFact? BlockingBoundaryFailure);

/// <summary>
/// Application verdict gate for one completed physical production attempt.
/// A TEST PASS/FAIL can become a candidate only after station disposition,
/// STOP and cancellation have all been resolved. No UI label grants it.
/// </summary>
public sealed record ProductionTerminalDecision(
    string? Candidate, string? BlockReason);




/**
 * One authoritative aggregate for a frozen, ordered production TEST session.
 * UI progress and the final functional judgement derive from these same case
 * decisions, never from localized row labels or raw optimistic verdicts.
 * This object does not send CAN, change a fixture, or certify an archive.
 */
public sealed class ProductionTestCaseLedger
{
    public int PlannedCases { get; }
    public int AttemptedCases { get; private set; }
    public int CompletedCases { get; private set; }
    public bool HasVerifiedPass { get; private set; }
    public bool HasFunctionalFailure { get; private set; }
    public bool AllExecuted { get; private set; }
    public bool Stopped { get; private set; }

    public ProductionTestCaseLedger(int plannedCases)
    {
        if (plannedCases <= 0)
            throw new ArgumentOutOfRangeException(nameof(plannedCases));
        PlannedCases = plannedCases;
    }

    public void Record(int caseIndex, RealTestVerdict verdict,
        InspectionCaseAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);
        if (Stopped || AllExecuted || caseIndex != AttemptedCases ||
            caseIndex >= PlannedCases)
            throw new InvalidOperationException(
                "用例运行顺序、终态或整组执行次数与冻结计划不一致。");
        if (assessment.Continuation == InspectionCaseContinuation.Continue &&
            verdict is not (RealTestVerdict.Passed or RealTestVerdict.CompletedNoAssertion) ||
            assessment.Continuation ==
                InspectionCaseContinuation.ContinueAfterFunctionalFailure &&
            verdict != RealTestVerdict.Failed)
            throw new InvalidDataException("TEST 判定与实际执行结果相互矛盾。");

        AttemptedCases++;
        if (assessment.Continuation == InspectionCaseContinuation.Stop)
        {
            Stopped = true;
            return;
        }

        CompletedCases++;
        if (verdict == RealTestVerdict.Passed)
            HasVerifiedPass = true;
        if (assessment.Continuation ==
            InspectionCaseContinuation.ContinueAfterFunctionalFailure)
            HasFunctionalFailure = true;
    }

    public void Complete()
    {
        if (Stopped || AllExecuted || AttemptedCases != PlannedCases ||
            CompletedCases != PlannedCases)
            throw new InvalidOperationException(
                "尚未真实执行完成全部冻结用例，禁止生成整台生产终态。");
        AllExecuted = true;
    }

    public InspectionFunctionalResult FunctionalResult =>
        InspectionRunFacts.Interpret(AllExecuted, HasFunctionalFailure, HasVerifiedPass);

    public ProductionCaseProgress Snapshot() => new(
        PlannedCases, AttemptedCases, CompletedCases, HasVerifiedPass,
        HasFunctionalFailure, AllExecuted, Stopped, FunctionalResult);
}

/// <summary>
/// Controller transport acknowledgment counts, not an estimated ECU progress.
/// A verified count may never exceed the transport-acknowledged count.
/// </summary>
public readonly record struct FlashProgressSample(
    long AcknowledgedBytes, long VerifiedBytes, long TotalBytes);

/// <summary>Pure projection of actual TEST evidence; not another TEST executor.</summary>
public static class InspectionRunFacts
{
    /// <summary>Parse only hardware-originated FLASH progress evidence.</summary>
    public static bool TryParseFlashProgress(string line, out FlashProgressSample sample)
    {
        sample = default;
        if (string.IsNullOrEmpty(line)) return false;
        const string prefix = "FLASH_PROGRESS ";
        var at = line.IndexOf(prefix, StringComparison.Ordinal);
        if (at < 0) return false;
        var fields = line[(at + prefix.Length)..].Split(' ',
            StringSplitOptions.RemoveEmptyEntries);
        static bool Field(string[] fields, string key, out long value)
        {
            value = 0;
            var match = fields.FirstOrDefault(x =>
                x.StartsWith(key, StringComparison.Ordinal));
            return match is not null && long.TryParse(match[key.Length..],
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out value);
        }
        if (!Field(fields, "ACK=", out var acknowledged) ||
            !Field(fields, "CHECKSUM_OK=", out var verified) ||
            !Field(fields, "TOTAL=", out var total) ||
            total <= 0 || acknowledged < 0 || acknowledged > total ||
            verified < 0 || verified > acknowledged)
            return false;
        sample = new FlashProgressSample(acknowledged, verified, total);
        return true;
    }

    /// <summary>
    /// Ordinary ECU function failures do not revoke the shared TEST session.
    /// A failed preparation/cleanup boundary, inconclusive record or aborted
    /// execution does: subsequent cases must not use an uncertain environment.
    /// </summary>
    public static InspectionCaseAssessment AssessCase(
        RealTestVerdict verdict, IReadOnlyList<RealStepFact> facts,
        string? recordFailureReason)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var boundaryFailure = facts.FirstOrDefault(IsBlockingBoundaryFailure);
        // ConditionFalse is the REAL coordinator's assertion mismatch, not
        // InvalidData. A SWITCH branch with no match is NOT an assertion.
        var assertionMismatch = facts.Any(IsAssertionMismatch);
        var unreliableTestData = facts.Any(fact =>
            fact.Phase == TestPhase.Test &&
            fact.Status is (RealStepStatus.NoData or RealStepStatus.InvalidData or
                RealStepStatus.Timeout));
        var failedTestStep = assertionMismatch || facts.Any(fact =>
            fact.Phase == TestPhase.Test &&
            fact.Status is not (RealStepStatus.Completed or
                RealStepStatus.Skipped or RealStepStatus.ConditionFalse));
        // A positive terminal summary is not sufficient when no step
        // occurrence was recorded, or when any TEST step failed. Neither
        // situation can authorize continuing the shared physical session.
        var positiveSummary = verdict is
            (RealTestVerdict.Passed or RealTestVerdict.CompletedNoAssertion);
        var emptySuccess = positiveSummary && facts.Count == 0;
        var inconsistentSuccess = positiveSummary && failedTestStep;
        // The real record writer emits TEST_ASSERTION_FAILED only for a
        // functional FAIL. An unknown or missing terminal reason must not
        // authorize more physical actions on the shared ECU station.
        var functionalFailure = verdict == RealTestVerdict.Failed &&
            recordFailureReason == "TEST_ASSERTION_FAILED" &&
            boundaryFailure is null && assertionMismatch && !unreliableTestData;
        var displayState = verdict switch
        {
            // Device and boundary evidence is authoritative even if an
            // inconsistent terminal summary mistakenly claims PASS.
            RealTestVerdict.Aborted => "已停止",
            _ when boundaryFailure?.Status == RealStepStatus.Cancelled => "已停止",
            _ when boundaryFailure?.Status == RealStepStatus.DeviceError => "设备异常",
            _ when boundaryFailure is not null => "准备或收尾失败",
            _ when emptySuccess => "步骤证据缺失",
            _ when inconsistentSuccess => "执行异常",
            RealTestVerdict.Passed => "实测通过",
            RealTestVerdict.CompletedNoAssertion => "动作完成 · 无功能判定",
            RealTestVerdict.Failed when functionalFailure => "功能判定失败",
            RealTestVerdict.Failed when
                recordFailureReason == "TEST_ASSERTION_FAILED" &&
                unreliableTestData => "数据不足 · 未得结论",
            RealTestVerdict.Failed => "执行异常",
            RealTestVerdict.Inconclusive when
                recordFailureReason == "EVIDENCE_GATE_NOT_MET" => "判定证据未核实",
            RealTestVerdict.Inconclusive => "数据不足 · 未得结论",
            _ => "执行异常"
        };
        var continuation = verdict switch
        {
            RealTestVerdict.Passed or RealTestVerdict.CompletedNoAssertion
                when boundaryFailure is null && !emptySuccess &&
                     !inconsistentSuccess =>
                    InspectionCaseContinuation.Continue,
            RealTestVerdict.Failed when functionalFailure =>
                InspectionCaseContinuation.ContinueAfterFunctionalFailure,
            _ => InspectionCaseContinuation.Stop
        };
        return new InspectionCaseAssessment(continuation, displayState, boundaryFailure);
    }

    /// <summary>
    /// A conclusive predicate mismatch is an expected DUT functional FAIL.
    /// ConditionFalse on a branch/SWITCH is only a control-flow outcome.
    /// NoData, InvalidData or Timeout does not supply measured evidence.
    /// </summary>
    public static bool IsAssertionMismatch(RealStepFact fact) =>
        fact.Phase == TestPhase.Test &&
        fact.Status == RealStepStatus.ConditionFalse &&
        fact.Type is ("AssertSignal" or "WaitUntil" or "Expect" or
            "WaveCompare" or "WaveCheck");

    /// <summary>
    /// Select the first real failed assertion or actual execution problem
    /// for operator presentation. Ordinary false branches are not failures.
    /// </summary>
    public static RealStepFact? FirstProblematicStep(
        IReadOnlyList<RealStepFact> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        // The reason a shared production run must STOP takes precedence over
        // a previously observed ordinary functional FAIL. A readable result
        // must not say "value mismatch" when later CAN evidence was lost.
        return facts.FirstOrDefault(IsBlockingBoundaryFailure) ??
            facts.FirstOrDefault(fact => fact.Phase == TestPhase.Test &&
                fact.Status is (RealStepStatus.NoData or
                    RealStepStatus.InvalidData or RealStepStatus.Timeout)) ??
            facts.FirstOrDefault(IsAssertionMismatch) ??
            facts.FirstOrDefault(fact =>
                fact.Status is not (RealStepStatus.Completed or
                    RealStepStatus.Skipped or RealStepStatus.ConditionFalse));
    }

    /// <summary>
    /// Physical device failure or cancellation blocks at ANY TEST phase;
    /// other non-success states block only at preparation/cleanup boundaries.
    /// A completed PrepareGate never turns a later functional FAIL into an abort.
    /// </summary>
    public static bool IsBlockingBoundaryFailure(RealStepFact fact) =>
        fact.Status is RealStepStatus.DeviceError or RealStepStatus.Cancelled ||
        ((fact.Type == "PrepareGate" ||
          fact.Phase is TestPhase.Prepare or TestPhase.Cleanup) &&
         fact.Status is not (RealStepStatus.Completed or RealStepStatus.Skipped or
             RealStepStatus.ConditionFalse));

    /// <summary>
    /// Real execution status and failure interpretation belong to the
    /// production application, never to a WPF view or its labels.
    /// </summary>
    public static string StepStatusName(RealStepFact fact) =>
        IsAssertionMismatch(fact) ? "功能不符合" : StepStatusName(fact.Status);

    public static string StepStatusName(RealStepStatus status) => status switch
    {
        RealStepStatus.Completed => "已完成",
        RealStepStatus.Skipped => "已跳过",
        RealStepStatus.ConditionFalse => "条件不成立",
        RealStepStatus.NoData => "无数据",
        RealStepStatus.Timeout => "超时",
        RealStepStatus.InvalidData => "数据无效",
        RealStepStatus.DeviceError => "设备异常",
        RealStepStatus.Cancelled => "已取消",
        _ => "状态未知"
    };

    public static string DescribeBlockingStep(TestDocument program, RealStepFact? fact)
    {
        if (fact is null)
            return "执行器没有返回可以定位的异常步骤，请查看本次原始记录。";
        var name = program.Walk().FirstOrDefault(node => node.Id == fact.Step)?.Name ??
            fact.Type;
        var detail = "步骤：" + name + "；状态：" + StepStatusName(fact);
        if (!string.IsNullOrWhiteSpace(fact.Detail))
            detail += "；原因：" + fact.Detail;
        if (!string.IsNullOrWhiteSpace(fact.Expected))
            detail += "；期望：" + fact.Expected;
        if (!string.IsNullOrWhiteSpace(fact.Actual))
            detail += "；实测：" + fact.Actual;
        return detail;
    }

    public static string ExplainFailureReason(string? reason) => reason switch
    {
        "EVIDENCE_GATE_NOT_MET" =>
            "步骤执行记录已形成，但功能判定没有通过真实采样证据核对，" +
            "本项不能判为合格；请检查判定条件与测量来源。",
        "TEST_ACTION_EVIDENCE_INCOMPLETE" =>
            "操作已经执行，但原始步骤证据不完整，结果无法确认。",
        "TEST_EXECUTION_ERROR" =>
            "用例执行期间发生内部错误，记录中没有对应的失败步骤。",
        "TEST_OPERATOR_ABORTED" =>
            "执行收到停止请求，当前用例未完成。",
        "TEST_NO_CONCLUSIVE_ECU_VERDICT" =>
            "用例没有产生可确认的 ECU 功能检测结果。",
        _ => "用例未形成确定的检测结果，后续用例没有执行。"
    };

    /// <summary>
    /// Build operator-visible measurements strictly from immutable physical
    /// TEST facts. UI code must not reimplement status filtering, truncate
    /// raw evidence itself, or infer a successful verdict from this summary.
    /// Full occurrences remain in RECORD independently of the 60-row display.
    /// Preserve the first mismatch and the first stopping problem even when
    /// they occur after the display limit.
    /// </summary>
    public static IReadOnlyList<RealOperatorJudgementEvidence> ProjectCaseFindings(
        TestDocument program, IReadOnlyList<RealStepFact> facts)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(facts);
        var candidates = facts.Where(f =>
                !string.IsNullOrWhiteSpace(f.Actual) ||
                !string.IsNullOrWhiteSpace(f.Expected) ||
                IsAssertionMismatch(f) ||
                f.Status is not (RealStepStatus.Completed or
                    RealStepStatus.Skipped or RealStepStatus.ConditionFalse))
            .Select((fact, index) => (fact, index)).ToArray();
        var firstMismatch = Array.FindIndex(candidates, x => IsAssertionMismatch(x.fact));
        var firstBlocker = Array.FindIndex(candidates, x => IsBlockingBoundaryFailure(x.fact) ||
            x.fact.Status is RealStepStatus.NoData or RealStepStatus.InvalidData or
                RealStepStatus.Timeout);
        var priority = new[] { firstMismatch, firstBlocker }.Where(i => i >= 0)
            .Distinct().ToHashSet();
        // Reserve the critical rows, then fill remaining slots in execution
        // order. Keep the final display in execution order too.
        var selected = candidates.Where(x => priority.Contains(x.index))
            .Concat(candidates.Where(x => !priority.Contains(x.index))
                .Take(60 - priority.Count)).OrderBy(x => x.index);
        return selected.Select(x => x.fact)
            .Select(f => new RealOperatorJudgementEvidence(
                program.Walk().FirstOrDefault(n => n.Id == f.Step)?.Name ?? f.Type,
                StepStatusName(f), f.Expected, f.Actual, f.Detail))
            .ToArray();
    }

    public static string DescribeCaseResultProblem(
        TestDocument program, RealRunResult result, RealStepFact? failedStep) =>
        failedStep is null ? ExplainFailureReason(result.RecordFailureReason) :
            DescribeBlockingStep(program, failedStep);

    /// <summary>
    /// A functional TEST result is only a candidate. Formal completion also
    /// requires the real fixture/IGN commands to reach their verified safe
    /// end state and the station lease to be revoked. This does not infer
    /// pneumatic motion from an MCU GPIO acknowledgment.
    /// </summary>

    /// <summary>
    /// The physical station cleanup boundary is independent of operator UI
    /// state labels. Explicit red STOP always requests a periodic CAN stop
    /// even if the normal project CASE scope has already closed.
    /// </summary>
    public static bool MustStopPeriodicForCloseout(
        bool physicalAttempted, bool periodicSessionClosed,
        bool formalProduction, bool operatorCancelled,
        bool cancellationRequested, bool hasFailure, bool redStop) =>
        physicalAttempted &&
        ((!periodicSessionClosed &&
          (formalProduction || operatorCancelled || cancellationRequested ||
           hasFailure)) || redStop);

    /// <summary>
    /// Engineering may intentionally keep periodic CAN running after an
    /// ordinary full-cycle verification. But once the station has REQUIRED
    /// 0x52 STOP (formal production or interruption), an unconfirmed 0x53
    /// must block automatic fixture release, even if IGN OFF was acknowledged.
    /// </summary>
    public static bool PeriodicAllowsFixtureRelease(
        StationPeriodicCloseout periodic) =>
        !periodic.Required || periodic.ConfirmedStopped;

    /// <summary>
    /// IGN OFF cannot contend with an active TEST/FLASH USB lease or a
    /// changed controller session. A GPIO ACK is not a voltage measurement.
    /// </summary>
    public static bool CanRequestIgnOff(
        bool fixtureGranted, bool ignOnAttempted,
        bool currentUsbSession, bool testOwnsBus, bool flashOwnsBus) =>
        fixtureGranted && ignOnAttempted && currentUsbSession &&
        !testOwnsBus && !flashOwnsBus;

    /// <summary>
    /// Releasing the actual clamp requires a completed normal sequence,
    /// the exclusive hardware boundary and an IGN OFF confirmation. A
    /// completed functional FAIL is distinct from an interrupted sequence.
    /// </summary>
    public static bool CanRequestFixtureRelease(
        bool fixtureGranted, bool pressComplete, bool ignOffConfirmed,
        bool currentUsbSession, bool testOwnsBus, bool flashOwnsBus,
        bool normalSequenceCompleted) =>
        normalSequenceCompleted && fixtureGranted && pressComplete && ignOffConfirmed &&
        currentUsbSession && !testOwnsBus && !flashOwnsBus;

    public static bool StationReadyForTerminal(
        bool fixtureActuationAttempted, bool fixtureReleaseComplete,
        bool fixtureScopeRevoked, bool ignOnAttempted, bool ignOffConfirmed) =>
        (!fixtureActuationAttempted ||
         fixtureReleaseComplete && fixtureScopeRevoked) &&
        (!ignOnAttempted || ignOffConfirmed);

    /// <summary>
    /// Formal production is not a normal terminal merely because TEST passed
    /// and fixture GPIO recovered. The actual MCU 0x53 must also have confirmed
    /// autonomous periodic CAN is stopped for this completed DUT.
    /// Engineering may intentionally retain its periodic scheduler.
    /// </summary>
    public static bool ReadyForProductionTerminal(
        bool periodicCanStopped, bool fixtureRecoveryPending,
        bool fixtureActuationAttempted, bool fixtureReleased,
        bool fixtureScopeRevoked, bool ignOnAttempted,
        bool ignOffConfirmed) =>
        periodicCanStopped && !fixtureRecoveryPending &&
        StationReadyForTerminal(
            fixtureActuationAttempted, fixtureReleased, fixtureScopeRevoked,
            ignOnAttempted, ignOffConfirmed);

    public static ProductionTerminalDecision AssessProductionTerminal(
        string? functionalCandidate, bool interrupted, bool executionFault,
        bool periodicCanStopped, bool fixtureActuationAttempted,
        bool ignOnAttempted, StationOutputCloseoutResult station)
    {
        ArgumentNullException.ThrowIfNull(station);
        if (functionalCandidate is null)
            return new(null, null);
        if (functionalCandidate is not ("生产检测 PASS" or "生产检测 FAIL"))
            throw new InvalidDataException(
                "TEST 判定没有形成受支持的正式生产结果。");
        if (interrupted)
            return new(null, "检测已收到 STOP，不能发布正常生产结果。");
        if (executionFault)
            return new(null, "实际执行或证据记录存在异常，不能发布正常生产结果。");
        // This fixed one-clamp EPB station requires a real physical cycle.
        // Vacuously true cleanup flags before clamp/IGN are NOT evidence of
        // an executed DUT, even if a TEST result was somehow supplied.
        if (!fixtureActuationAttempted || !ignOnAttempted)
            return new(null,
                "未执行本台规定的夹具压紧和 IGN ON 物理流程；" +
                "不能形成正式生产 PASS/FAIL。");
        if (station.ReleaseBlocked || station.Faults.Count != 0 ||
            !ReadyForProductionTerminal(
                periodicCanStopped, station.RecoveryPending,
                fixtureActuationAttempted, station.FixtureReleased,
                station.FixtureScopeRevoked, ignOnAttempted,
                station.IgnOffConfirmed))
            return new(null,
                "周期 CAN 停止、夹具释放、权限撤销、IGN OFF 或" +
                "夹具恢复状态仍有未确认事项；本台不能放行。");
        return new(functionalCandidate, null);
    }

    public static InspectionFunctionalResult Interpret(
        bool fullyExecuted, bool anyFunctionalFailure, bool hasVerifiedPass)
    {
        if (!fullyExecuted) return InspectionFunctionalResult.NotJudged;
        if (anyFunctionalFailure) return InspectionFunctionalResult.Failed;
        return hasVerifiedPass ? InspectionFunctionalResult.Passed :
            InspectionFunctionalResult.NotJudged;
    }

    public static string? ProductionCandidate(InspectionFunctionalResult result) =>
        result switch
        {
            InspectionFunctionalResult.Passed => "生产检测 PASS",
            InspectionFunctionalResult.Failed => "生产检测 FAIL",
            _ => null
        };

    public static string ArchivedOperatorLabel(string outcome) => outcome switch
    {
        "生产检测 PASS" => "PASS",
        "生产检测 FAIL" => "FAIL",
        _ => "检测未完成"
    };
}
