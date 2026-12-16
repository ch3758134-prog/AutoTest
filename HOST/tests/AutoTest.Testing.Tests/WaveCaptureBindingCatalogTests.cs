using System.Collections.Immutable;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Testing.Tests;

/// <summary>Static TEST edit relations, never simulated DUT execution.</summary>
public sealed class WaveCaptureBindingCatalogTests
{
    private static TestDocument Document(params StepNode[] steps)
    {
        var original = TestDocument.Create("波形编辑");
        return original with
        {
            Phases = original.Phases.SetItem(TestPhase.Test, steps.ToImmutableArray())
        };
    }

    private static StepNode Start(string key) => StepNode.Create("WaveStart", "采集电流")
        .WithProperty("captureKey", key).WithProperty("target", "MotorCurrent");

    private static StepNode Stop(string key) => StepNode.Create("WaveStop", "停止采集")
        .WithProperty("captureKey", key);

    private static StepNode Judge(string key) => StepNode.Create("WaveCompare", "电流判定")
        .WithProperty("captureKey", key);

    [Fact]
    public void WaveStopLinksOnlyActiveSiblingCapture()
    {
        var first = Start("capture_A");
        var stop = Stop("capture1");
        var doc = Document(first, stop);
        var source = Assert.Single(WaveCaptureBindingCatalog.Before(doc, stop.Id).Sources);
        Assert.Equal(first.Id, source.StartStepId);
        Assert.Equal("capture_A", source.CaptureKey);
        Assert.Null(source.StopStepId);
    }

    [Fact]
    public void JudgementUsesCompletedCaptureAndNotUnfinishedOne()
    {
        var first = Start("capture_A");
        var stop = Stop("capture_A");
        var later = Start("capture_B");
        var compare = Judge("capture1");
        var sources = WaveCaptureBindingCatalog.Before(
            Document(first, stop, later, compare), compare.Id).Sources;
        var match = Assert.Single(sources);
        Assert.Equal("capture_A", match.CaptureKey);
        Assert.Equal(first.Id, match.StartStepId);
        Assert.Equal(stop.Id, match.StopStepId);
    }

    [Fact]
    public void ConditionalBranchCannotLeakIntoFollowingJudgement()
    {
        var start = Start("capture_A");
        var stop = Stop("capture_A");
        var branch = StepNode.Create("If").WithSlot("then", start, stop)
            .WithSlot("else");
        var after = Judge("capture_A");
        Assert.Empty(WaveCaptureBindingCatalog.Before(
            Document(branch, after), after.Id).Sources);
        var inside = Judge("capture_A");
        branch = branch.WithSlot("then", start, stop, inside);
        Assert.Single(WaveCaptureBindingCatalog.Before(
            Document(branch), inside.Id).Sources);
    }

    [Fact]
    public void AnUnrelatedIfDoesNotEraseEarlierCompletedCapture()
    {
        var start = Start("capture_A");
        var stop = Stop("capture_A");
        var condition = StepNode.Create("If")
            .WithSlot("then", StepNode.Create("Wait"))
            .WithSlot("else", StepNode.Create("Write"));
        var compare = Judge("capture_A");
        Assert.Single(WaveCaptureBindingCatalog.Before(
            Document(start, stop, condition, compare), compare.Id).Sources);
    }

    [Fact]
    public void ReusedKeyIsNotSuggestedAndRepeatedLoopIsRejected()
    {
        var a = Start("capture_A");
        var b = Start("capture_A");
        var stop = Stop("capture_A");
        var judge = Judge("capture_A");
        Assert.Empty(WaveCaptureBindingCatalog.Before(
            Document(a, b, stop, judge), judge.Id).Sources);
        var loop = StepNode.Create("Loop").WithProperty("count", "2")
            .WithSlot("body", a, stop, judge);
        var options = WaveCaptureBindingCatalog.Before(
            Document(loop), judge.Id);
        Assert.True(options.InRepeatedLoop);
        Assert.Empty(options.Sources);
    }

    [Fact]
    public void DisabledCaptureAndPublicFlowBoundaryAreNotTrusted()
    {
        var start = Start("capture_A").WithProperty("enabled", "false");
        var stop = Stop("capture_A");
        Assert.Empty(WaveCaptureBindingCatalog.Before(
            Document(start, stop), stop.Id).Sources);
        var active = Start("capture_B");
        var flow = StepNode.Create("CallPublicFlow");
        var compare = Judge("capture_B");
        Assert.Empty(WaveCaptureBindingCatalog.Before(
            Document(active, Stop("capture_B"), flow, compare), compare.Id).Sources);
    }
    [Fact]
    public void BulkWaveBindingIndexCoversNestedBranchesAndDistinctCaptures()
    {
        var start = Start("A");
        var stop = Stop("A");
        var compare = Judge("A");
        var branchStart = Start("B");
        var branchStop = Stop("B");
        var branchJudge = Judge("B");
        var conditional = StepNode.Create("If").WithSlot("then",
            branchStart, branchStop, branchJudge).WithSlot("else");
        var repeated = StepNode.Create("Loop").WithProperty("count", "3")
            .WithSlot("body", Start("C"), Stop("C"), Judge("C"));
        var doc = Document(start, stop, compare, conditional, repeated);
        var index = WaveCaptureBindingCatalog.Index(doc);
        Assert.Equal(doc.Walk().Count(), index.Count);
        Assert.Equal(start.Id, Assert.Single(index[compare.Id].Sources).StartStepId);
        Assert.Equal(branchStart.Id,
            Assert.Single(index[branchJudge.Id].Sources).StartStepId);
        Assert.True(index[repeated.Slots["body"][2].Id].InRepeatedLoop);
        Assert.Empty(index[repeated.Slots["body"][2].Id].Sources);
        Assert.Empty(index[conditional.Id].Sources);
        foreach (var node in doc.Walk())
        {
            var current = WaveCaptureBindingCatalog.Before(doc, node.Id);
            Assert.Equal(index[node.Id].InRepeatedLoop, current.InRepeatedLoop);
            Assert.Equal(index[node.Id].Sources.Select(x => x.CaptureKey),
                current.Sources.Select(x => x.CaptureKey));
            Assert.Equal(index[node.Id].Sources.Select(x => x.StartStepId),
                current.Sources.Select(x => x.StartStepId));
        }
    }

}
