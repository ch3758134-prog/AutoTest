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

/// <summary>Pure projection of actual TEST evidence; not another TEST executor.</summary>
public static class InspectionRunFacts
{
    /// <summary>Only a failed physical prerequisite or cleanup blocks subsequent cases.
    /// A successful PrepareGate must not turn a later functional FAIL into an abort.</summary>
    public static bool IsBlockingBoundaryFailure(RealStepFact fact) =>
        (fact.Type == "PrepareGate" ||
         fact.Phase is TestPhase.Prepare or TestPhase.Cleanup) &&
        fact.Status is not (RealStepStatus.Completed or RealStepStatus.Skipped or
            RealStepStatus.ConditionFalse);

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
