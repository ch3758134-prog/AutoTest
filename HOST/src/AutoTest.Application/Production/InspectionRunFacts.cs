using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;

namespace AutoTest.Application.Production;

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


/// <summary>Pure projection of actual TEST evidence; not another TEST executor.</summary>
public static class InspectionRunFacts
{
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
        var failedTestStep = facts.Any(fact => fact.Phase == TestPhase.Test &&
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
            boundaryFailure is null && failedTestStep;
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
            RealTestVerdict.Failed => "执行异常",
            RealTestVerdict.Inconclusive when
                recordFailureReason == "EVIDENCE_GATE_NOT_MET" => "判定证据未核实",
            RealTestVerdict.Inconclusive => "数据不足 · 未得结论",
            RealTestVerdict.Aborted => "已停止",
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
    /// A functional TEST result is only a candidate. Formal completion also
    /// requires the real fixture/IGN commands to reach their verified safe
    /// end state and the station lease to be revoked. This does not infer
    /// pneumatic motion from an MCU GPIO acknowledgment.
    /// </summary>
    public static bool StationReadyForTerminal(
        bool fixtureActuationAttempted, bool fixtureReleaseComplete,
        bool fixtureScopeRevoked, bool ignOnAttempted, bool ignOffConfirmed) =>
        (!fixtureActuationAttempted ||
         fixtureReleaseComplete && fixtureScopeRevoked) &&
        (!ignOnAttempted || ignOffConfirmed);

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
