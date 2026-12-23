using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Testing.Tests;

public sealed class CanObservationScopeTests
{
    private static StepNode Start(string target = "speed") =>
        StepNode.Create("CanObserveStart").WithProperty("target", target)
            .WithProperty("observation", "before");
    private static StepNode Read(string target = "speed") =>
        StepNode.Create("Read").WithProperty("target", target)
            .WithProperty("observation", "before").WithProperty("mode", "Next");

    private static TestDocument Document(params StepNode[] steps)
    {
        var map = new TestTargetMapping("speed", TestTargetKind.Signal, AssetId.New(),
            1, new string('a', 64), BusRole.DutCan, 0x123, SignalName: "Speed");
        var tx = new StepEditTransaction(TestDocument.Create("Observation") with
            { Mappings = ImmutableArray.Create(map) });
        foreach (var step in steps)
            tx.Insert(TestPhase.Test, null, null, tx.Current.Get(TestPhase.Test).Length, step);
        return tx.Current;
    }

    [Fact]
    public void OriginMustPrecedeReadAndMatchItsSignal()
    {
        Assert.Empty(CanObservationScope.Validate(Document(Start(), Read())));
        Assert.Contains(CanObservationScope.Validate(Document(Read(), Start())),
            x => x.Contains("上游起点"));
        Assert.Contains(CanObservationScope.Validate(Document(Start("other"), Read())),
            x => x.Contains("同一信号"));
        Assert.Contains(CanObservationScope.Validate(Document(Start(),
            Read().WithProperty("mode", "Latest"))), x => x.Contains("Next"));
    }

    [Fact]
    public void AConditionalOriginCannotEscapeAnUnchosenBranch()
    {
        var branch = StepNode.Create("If").WithSlot("then", Start()).WithSlot("else");
        Assert.Contains(CanObservationScope.Validate(Document(branch, Read())),
            x => x.Contains("上游起点"));
        var loop = StepNode.Create("Loop").WithSlot("body", Start());
        Assert.Contains(CanObservationScope.Validate(Document(loop, Read())),
            x => x.Contains("上游起点"));
    }
}
