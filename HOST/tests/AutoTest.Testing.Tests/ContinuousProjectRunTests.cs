using System.Collections.Immutable;
using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Testing.Tests;

/// <summary>Interpreter contract tests only. These do not prove ECU bus timing
/// or physical actuation; that requires a Windows station and CAN analyzer.</summary>
public sealed class ContinuousProjectRunTests
{
    private sealed class Signals : ITestSignalPort
    {
        public Task<TestSignalResult> ReadAsync(TestTargetMapping target,
            TestReadMode mode, TimeSpan timeout, TimeSpan maxAge, CancellationToken ct) =>
            Task.FromResult(new TestSignalResult(TestSignalStatus.NoFrame, null, "none"));
        public async IAsyncEnumerable<TestSignalResult> ObserveAsync(
            TestTargetMapping target,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            yield break;
        }
    }
    private sealed class Actuation : ITestActuationPort
    {
        public int Writes;
        public int CleanupCount;
        public int PeriodicStopCount;
        public bool FailWrite;
        public ValueTask StopPeriodicAsync(CancellationToken ct)
        {
            PeriodicStopCount++;
            return ValueTask.CompletedTask;
        }
        public ValueTask<TestOperationResult> WriteAsync(TestTargetMapping target,
            string action, CancellationToken ct)
        {
            Writes++;
            if (FailWrite) throw new IOException("simulated device write failure");
            return ValueTask.FromResult(new TestOperationResult(true, false,
                "USB_ACK_ONLY", "No ECU RX assertion", DateTimeOffset.UtcNow));
        }
        public ValueTask CleanupAsync(CancellationToken ct)
        {
            CleanupCount++;
            return ValueTask.CompletedTask;
        }
    }
    private sealed class Waves : ITestWavePort
    {
        public int CleanupCount;
        public Task StartAsync(TestTargetMapping t, string key, int durationMs,
            CancellationToken ct) => Task.CompletedTask;
        public Task<TestWaveResult> StopAsync(string key, CancellationToken ct) =>
            Task.FromResult(new TestWaveResult(false, "NONE", null, null, "none"));
        public Task<TestWaveResult> AnalyzeAsync(string key, string reference,
            double tolerance, double coverage, CancellationToken ct) =>
            Task.FromResult(new TestWaveResult(false, "NONE", null, null, "none"));
        public Task CleanupAsync(CancellationToken ct)
        {
            CleanupCount++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task EngineeringSkipRecordsSkippedFactWithoutSendingThatStep()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Skip once") with
        { Mappings = ImmutableArray.Create(target) });
        var skipped = CanWrite(target).WithProperty("editor.breakpoint", "true");
        var remaining = CanWrite(target);
        tx.Insert(TestPhase.Test, null, null, 0, skipped);
        tx.Insert(TestPhase.Test, null, null, 1, remaining);
        var actions = new Actuation();
        var runner = new RealRunCoordinator(new Signals(), actions, new Waves());
        var firstPause = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPause = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseCount = 0;
        runner.StepPaused += (_, _, _) =>
        {
            if (Interlocked.Increment(ref pauseCount) == 1)
                firstPause.TrySetResult();
            else secondPause.TrySetResult();
        };
        var work = runner.StartAsync(
            new PlanCompiler().Prepare(tx.Current, allowRealOperations: true),
            RunId.New(), null, enableEngineeringBreakpoints: true);
        try
        {
            await firstPause.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, actions.Writes);
            runner.SkipPausedStep();
            await secondPause.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(0, actions.Writes);
            runner.Resume();
            var result = await work.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(1, actions.Writes);
            Assert.Contains(result.Facts, fact =>
                fact.Step == skipped.Id && fact.Status == RealStepStatus.Skipped &&
                fact.Detail.Contains("工程调试跳过", StringComparison.Ordinal));
            Assert.Contains(result.Facts, fact =>
                fact.Step == remaining.Id && fact.Status == RealStepStatus.Completed);
        }
        finally { runner.RequestStop(); }
    }

    [Fact]
    public async Task RunToTargetExecutesPrerequisitesButStopsBeforeTargetWrite()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Run to") with
        { Mappings = ImmutableArray.Create(target) });
        var before = CanWrite(target);
        var selected = CanWrite(target);
        var after = CanWrite(target);
        tx.Insert(TestPhase.Test, null, null, 0, before);
        tx.Insert(TestPhase.Test, null, null, 1, selected);
        tx.Insert(TestPhase.Test, null, null, 2, after);
        var actions = new Actuation();
        var runner = new RealRunCoordinator(new Signals(), actions, new Waves());
        var paused = new TaskCompletionSource<StepId>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pauses = 0;
        runner.StepPaused += (step, _, _) =>
        {
            Interlocked.Increment(ref pauses);
            paused.TrySetResult(step);
        };
        var run = runner.StartAsync(
            new PlanCompiler().Prepare(tx.Current, allowRealOperations: true),
            RunId.New(), null, enableEngineeringBreakpoints: true,
            pauseAtStep: selected.Id);
        try
        {
            Assert.Equal(selected.Id, await paused.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(1, actions.Writes); // prerequisite executed
            runner.Resume();
            await run.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(3, actions.Writes); // target + remaining steps
            Assert.Equal(1, pauses); // run-to is one-shot
        }
        finally { runner.RequestStop(); }
    }

    [Fact]
    public async Task EngineeringBreakpointPausesBeforePhysicalWriteAndStepRunsOneBoundary()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Debug") with
        { Mappings = ImmutableArray.Create(target) });
        var first = CanWrite(target).WithProperty("editor.breakpoint", "true");
        var second = CanWrite(target);
        tx.Insert(TestPhase.Test, null, null, 0, first);
        tx.Insert(TestPhase.Test, null, null, 1, second);
        var actions = new Actuation();
        var runner = new RealRunCoordinator(new Signals(), actions, new Waves());
        var firstPause = new TaskCompletionSource<StepId>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPause = new TaskCompletionSource<StepId>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var pauseCount = 0;
        runner.StepPaused += (step, _, _) =>
        {
            if (Interlocked.Increment(ref pauseCount) == 1)
                firstPause.TrySetResult(step);
            else secondPause.TrySetResult(step);
        };
        var run = runner.StartAsync(
            new PlanCompiler().Prepare(tx.Current, allowRealOperations: true),
            RunId.New(), null, enableEngineeringBreakpoints: true);
        try
        {
            Assert.Equal(first.Id, await firstPause.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(0, actions.Writes);
            runner.Step();
            Assert.Equal(second.Id,
                await secondPause.Task.WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(1, actions.Writes);
            runner.Resume();
            await run.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(2, actions.Writes);
            Assert.Equal(2, pauseCount);
        }
        finally
        {
            runner.RequestStop();
        }
    }

    [Fact]
    public async Task ProductionNeverPausesForEditorOnlyBreakpointFlags()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Production") with
        { Mappings = ImmutableArray.Create(target) });
        tx.Insert(TestPhase.Test, null, null, 0,
            CanWrite(target).WithProperty("editor.breakpoint", "true"));
        var actions = new Actuation();
        var runner = new RealRunCoordinator(new Signals(), actions, new Waves());
        var pauses = 0;
        runner.StepPaused += (_, _, _) => Interlocked.Increment(ref pauses);
        var result = await runner.StartAsync(
            new PlanCompiler().Prepare(tx.Current, allowRealOperations: true),
            RunId.New(), null, retainProjectActuation: true,
            enableEngineeringBreakpoints: true,
            pauseAtStep: tx.Current.Get(TestPhase.Test)[0].Id)
            .WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(0, pauses);
        Assert.Equal(1, actions.Writes);
        Assert.Equal(RealTestVerdict.CompletedNoAssertion, result.Verdict);
    }

    [Fact]
    public async Task StopUnblocksPausedEngineeringBreakpointWithoutWritingToEcu()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Stopped debug") with
        { Mappings = ImmutableArray.Create(target) });
        tx.Insert(TestPhase.Test, null, null, 0,
            CanWrite(target).WithProperty("editor.breakpoint", "true"));
        var actions = new Actuation();
        var runner = new RealRunCoordinator(new Signals(), actions, new Waves());
        var paused = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        runner.StepPaused += (_, _, _) => paused.TrySetResult();
        var run = runner.StartAsync(
            new PlanCompiler().Prepare(tx.Current, allowRealOperations: true),
            RunId.New(), null, enableEngineeringBreakpoints: true);
        try
        {
            await paused.Task.WaitAsync(TimeSpan.FromSeconds(3));
            runner.RequestStop();
            var result = await run.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(RealTestVerdict.Aborted, result.Verdict);
            Assert.Equal(0, actions.Writes);
        }
        finally { runner.RequestStop(); }
    }

    [Fact]
    public async Task ProjectKeepsPhysicalPortBetweenActionOnlyAndJudgementCase()
    {
        var can = new TestTargetMapping("VCU_65MS", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x160);
        var prepare = new StepEditTransaction(TestDocument.Create("Prepare") with
        { Mappings = ImmutableArray.Create(can) });
        prepare.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("Write").WithProperty("target", can.Name)
                .WithProperty("value", "HEX:0011223344556677")
                .WithProperty("periodMs", "65")
                .WithProperty("durationMs", "0"));
        var judgement = new StepEditTransaction(TestDocument.Create("Park"));
        judgement.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("Expect").WithProperty("left", "1")
                .WithProperty("operator", "==").WithProperty("right", "1"));

        var actions = new Actuation();
        var waves = new Waves();
        var first = new RealRunCoordinator(new Signals(), actions, waves)
            .StartAsync(new PlanCompiler().Prepare(prepare.Current, allowRealOperations: true),
                RunId.New(), null, default, retainProjectActuation: true);
        var started = await first;
        Assert.Equal(RealTestVerdict.CompletedNoAssertion, started.Verdict);
        Assert.Equal(1, actions.Writes);
        Assert.Equal(0, actions.CleanupCount);
        Assert.Equal(1, waves.CleanupCount);

        var second = await new RealRunCoordinator(new Signals(), actions, waves)
            .StartAsync(new PlanCompiler().Prepare(judgement.Current, allowRealOperations: true),
                RunId.New(), null, default, retainProjectActuation: true);
        Assert.Equal(RealTestVerdict.Passed, second.Verdict);
        Assert.Equal(0, actions.CleanupCount);
        await actions.CleanupAsync(default);
        Assert.Equal(1, actions.CleanupCount);
    }

    [Fact]
    public async Task ContinuousProjectSharesVariablesButIsolatedCaseCannotInheritThem()
    {
        var first = new StepEditTransaction(TestDocument.Create("Environment"));
        first.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("SetVariable").WithProperty("variable", "projectState")
                .WithProperty("value", "READY"));
        var second = new StepEditTransaction(TestDocument.Create("Confirm"));
        second.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("Expect").WithProperty("left", "$projectState")
                .WithProperty("operator", "==").WithProperty("right", "READY"));
        var authoredNames = TestVariableFlowValidator.GuaranteedAfter(first.Current);
        Assert.Contains("projectState", authoredNames);
        var shared = new Dictionary<string, TestDatum>(StringComparer.OrdinalIgnoreCase);
        var signals = new Signals();
        var actions = new Actuation();
        var waves = new Waves();

        var environment = await new RealRunCoordinator(signals, actions, waves)
            .StartAsync(new PlanCompiler().Prepare(first.Current,
                    allowRealOperations: true),
                RunId.New(), null, default,
                retainProjectActuation: true, projectVariables: shared);
        Assert.Equal(RealTestVerdict.CompletedNoAssertion, environment.Verdict);
        Assert.Equal("READY", shared["projectState"].Value);
        // A following case inherits the actual shared environment. It must
        // never assume an authored assignment executed when runtime stopped.
        var names = shared.Keys.ToArray();
        Assert.Contains("projectState", names);

        var confirmed = await new RealRunCoordinator(signals, actions, waves)
            .StartAsync(new PlanCompiler().Prepare(second.Current,
                    allowRealOperations: true, inheritedVariables: names),
                RunId.New(), null, default,
                retainProjectActuation: true, projectVariables: shared);
        Assert.Equal(RealTestVerdict.Passed, confirmed.Verdict);

        var isolated = await new RealRunCoordinator(signals, new Actuation(), new Waves())
            .StartAsync(new PlanCompiler().Prepare(second.Current,
                    allowRealOperations: true));
        Assert.NotEqual(RealTestVerdict.Passed, isolated.Verdict);
        await actions.CleanupAsync(default);
    }

    [Fact]
    public async Task IsolatedActionOnlyCaseKeepsInconclusiveAndReleasesScope()
    {
        var tx = new StepEditTransaction(TestDocument.Create("Single"));
        tx.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("Wait").WithProperty("milliseconds", "1"));
        var actions = new Actuation();
        var result = await new RealRunCoordinator(new Signals(), actions, new Waves())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Inconclusive, result.Verdict);
        Assert.Equal(1, actions.CleanupCount);
    }
    private static TestTargetMapping CanTarget() =>
        new("CAN_160", TestTargetKind.RawCan, default, 0, "",
            BusRole.DutCan, 0x160);

    private static StepNode CanWrite(TestTargetMapping target) =>
        StepNode.Create("Write")
            .WithProperty("target", target.Name)
            .WithProperty("value", "HEX:0102030405060708");

    [Fact]
    public async Task ExplicitFollowUpRunsAsAnOrdinaryNormalStep_NotAsExceptionCleanup()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Ordinary-tail")
            with { Mappings = ImmutableArray.Create(target) });
        tx.Insert(TestPhase.Test, null, null, 0, CanWrite(target));
        tx.Insert(TestPhase.Cleanup, null, null, 0, CanWrite(target));
        var actions = new Actuation();
        var result = await new RealRunCoordinator(new Signals(), actions, new Waves())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(2, actions.Writes);
        Assert.Equal(0, actions.PeriodicStopCount);
        Assert.Contains(result.Facts, x => x.Phase == TestPhase.Cleanup &&
            x.Status == RealStepStatus.Completed);
        Assert.Equal(1, actions.CleanupCount); // grant release, not a CAN write
    }

    [Fact]
    public async Task OrdinaryFunctionalFailureDoesNotCancelAnExplicitFollowingStep()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("False expectation")
            with { Mappings = ImmutableArray.Create(target) });
        tx.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("Expect").WithProperty("left", "1")
                .WithProperty("operator", "==").WithProperty("right", "2"));
        tx.Insert(TestPhase.Cleanup, null, null, 0, CanWrite(target));
        var actions = new Actuation();
        var result = await new RealRunCoordinator(new Signals(), actions, new Waves())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Failed, result.Verdict);
        Assert.Equal(1, actions.Writes); // user-authored ordinary later step
        Assert.Equal(0, actions.PeriodicStopCount);
    }

    [Fact]
    public async Task CancelDoesNotExecuteAuthoredTailOrStopPersistentCan()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Cancel")
            with { Mappings = ImmutableArray.Create(target) });
        tx.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("Wait").WithProperty("milliseconds", "1000"));
        tx.Insert(TestPhase.Cleanup, null, null, 0, CanWrite(target));
        var actions = new Actuation();
        var runner = new RealRunCoordinator(new Signals(), actions, new Waves());
        var task = runner.StartAsync(new PlanCompiler().Prepare(
            tx.Current, allowRealOperations: true));
        await Task.Delay(50);
        runner.RequestStop();
        var result = await task;
        Assert.Equal(RealTestVerdict.Aborted, result.Verdict);
        Assert.Equal(0, actions.Writes);
        Assert.Equal(0, actions.PeriodicStopCount);
        Assert.Equal(1, actions.CleanupCount); // release only
    }

    [Fact]
    public async Task DeviceErrorDoesNotTriggerHiddenCanStopOrAuthoredTail()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Device Error")
            with { Mappings = ImmutableArray.Create(target) });
        tx.Insert(TestPhase.Test, null, null, 0, CanWrite(target));
        tx.Insert(TestPhase.Cleanup, null, null, 0, CanWrite(target));
        var actions = new Actuation { FailWrite = true };
        var result = await new RealRunCoordinator(new Signals(), actions, new Waves())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Error, result.Verdict);
        Assert.Equal(1, actions.Writes); // failed current step, NOT authored tail
        Assert.Equal(0, actions.PeriodicStopCount);
        Assert.Equal(1, actions.CleanupCount);
    }

    [Fact]
    public async Task FailedPrepareDoesNotRunLaterHardwareSteps()
    {
        var target = CanTarget();
        var tx = new StepEditTransaction(TestDocument.Create("Failed preparation")
            with { Mappings = ImmutableArray.Create(target) });
        tx.Insert(TestPhase.Prepare, null, null, 0,
            StepNode.Create("Expect").WithProperty("left", "1")
                .WithProperty("operator", "==").WithProperty("right", "2"));
        tx.Insert(TestPhase.Test, null, null, 0, CanWrite(target));
        tx.Insert(TestPhase.Cleanup, null, null, 0, CanWrite(target));
        var actions = new Actuation();
        var result = await new RealRunCoordinator(new Signals(), actions, new Waves())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Failed, result.Verdict);
        Assert.Equal(0, actions.Writes);
        Assert.Equal(0, actions.PeriodicStopCount);
        Assert.Equal(1, actions.CleanupCount);
    }

    [Fact]
    public async Task OnlyAnAuthoredExplicitStopInvokesPhysicalCanStop()
    {
        var tx = new StepEditTransaction(TestDocument.Create("Explicit STOP"));
        tx.Insert(TestPhase.Test, null, null, 0,
            StepNode.Create("CanStopPeriodic").WithProperty("mode", "All"));
        var actions = new Actuation();
        var result = await new RealRunCoordinator(new Signals(), actions, new Waves())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(1, actions.PeriodicStopCount);
        Assert.Equal(1, actions.CleanupCount);
        Assert.Contains(result.Facts, f =>
            f.Type == "CanStopPeriodic" && f.Status == RealStepStatus.Completed);
    }

}
