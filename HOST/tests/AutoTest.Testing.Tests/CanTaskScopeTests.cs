using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Testing.Tests;

public sealed class CanTaskScopeTests
{
    private static StepNode Start(string name = "stim") => StepNode.Create("Write")
        .WithProperty("periodMs", "50").WithProperty("task", name);
    private static StepNode Stop(string name = "stim") => StepNode.Create("CanStopPeriodic")
        .WithProperty("mode", "Task").WithProperty("task", name);
    private static TestDocument Document(params StepNode[] nodes)
    {
        var edit = new StepEditTransaction(TestDocument.Create("Tasks"));
        foreach (var node in nodes)
            edit.Insert(TestPhase.Test, null, null, edit.Current.Get(TestPhase.Test).Length, node);
        return edit.Current;
    }
    [Fact]
    public void StopsRequireAnUnconsumedGuaranteedStart()
    {
        Assert.Empty(CanTaskScope.Validate(Document(Start(), Stop())));
        Assert.NotEmpty(CanTaskScope.Validate(Document(Stop(), Start())));
        Assert.NotEmpty(CanTaskScope.Validate(Document(Start(), Stop(), Stop())));
        Assert.NotEmpty(CanTaskScope.Validate(Document(Start(), Stop("other"))));
    }
    [Fact]
    public void ConditionalAndLoopStartsCannotEscapeTheirScope()
    {
        var branch = StepNode.Create("If").WithSlot("then", Start()).WithSlot("else");
        var loop = StepNode.Create("Loop").WithSlot("body", Start());
        Assert.NotEmpty(CanTaskScope.Validate(Document(branch, Stop())));
        Assert.NotEmpty(CanTaskScope.Validate(Document(loop, Stop())));
    }
}
