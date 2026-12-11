using AutoTest.Application.Production;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class InspectionRunFactsTests
{
    [Theory]
    [InlineData(true, false, true, InspectionFunctionalResult.Passed)]
    [InlineData(true, true, true, InspectionFunctionalResult.Failed)]
    [InlineData(true, true, false, InspectionFunctionalResult.Failed)]
    [InlineData(true, false, false, InspectionFunctionalResult.NotJudged)]
    [InlineData(false, false, true, InspectionFunctionalResult.NotJudged)]
    public void CandidateDoesNotPromoteMissingEvidence(
        bool complete, bool failed, bool passed, InspectionFunctionalResult expected) =>
        Assert.Equal(expected, InspectionRunFacts.Interpret(complete, failed, passed));

    [Theory]
    [InlineData("PrepareGate", TestPhase.Prepare, RealStepStatus.Completed, false)]
    [InlineData("PrepareGate", TestPhase.Prepare, RealStepStatus.Timeout, true)]
    [InlineData("PrepareGate", TestPhase.Prepare, RealStepStatus.ConditionFalse, false)]
    [InlineData("AssertSignal", TestPhase.Test, RealStepStatus.InvalidData, false)]
    [InlineData("Ign", TestPhase.Cleanup, RealStepStatus.DeviceError, true)]
    [InlineData("Ign", TestPhase.Cleanup, RealStepStatus.Completed, false)]
    public void SuccessfulPreparationDoesNotBlockLaterFunctionalFailures(
        string type, TestPhase phase, RealStepStatus status, bool shouldBlock)
    {
        var fact = new RealStepFact(default, type, status, "", "", "",
            DateTimeOffset.UtcNow) { Phase = phase };
        Assert.Equal(shouldBlock, InspectionRunFacts.IsBlockingBoundaryFailure(fact));
    }

    [Fact]
    public void ArchivePresentationRespectsDurableOutcome()
    {
        Assert.Equal("PASS", InspectionRunFacts.ArchivedOperatorLabel("生产检测 PASS"));
        Assert.Equal("FAIL", InspectionRunFacts.ArchivedOperatorLabel("生产检测 FAIL"));
        Assert.Equal("检测未完成",
            InspectionRunFacts.ArchivedOperatorLabel("执行被取消，检测未完成"));
        Assert.Null(InspectionRunFacts.ProductionCandidate(
            InspectionFunctionalResult.NotJudged));
        Assert.Equal("工位收尾", InspectionStage.Cleanup.DisplayName());
    }
}
