using AutoTest.Application.Production;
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
