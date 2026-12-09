using System.Collections.Immutable;
using System.Diagnostics;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Testing.Tests;

/// <summary>
/// Deterministic software-only TEST regressions: these are source observations,
/// NOT simulated ECU PASS evidence for a production run.
/// </summary>
public sealed class CausalSignalObservationTests
{
    private static readonly TestTargetMapping Signal = new(
        "KeyStat", TestTargetKind.Signal, default, 0, "",
        BusRole.DutCan, 0x702, false, "KeyStat");

    private static readonly TestTargetMapping CanAction = new(
        "RawAction", TestTargetKind.RawCan, default, 0, "",
        BusRole.DutCan, 0x123);

    private static StepNode Write() => StepNode.Create("Write")
        .WithProperty("target", CanAction.Name)
        .WithProperty("value", "HEX:01");

    private static StepNode AssertKeyStat() =>
        StepDescriptorCatalog.Builtins().CreateNodeForAction("assert-signal")
            .WithProperty("target", Signal.Name)
            .WithProperty("expected", "2")
            .WithProperty("operator", "==")
            .WithProperty("timeoutMs", "500");

    private static StepNode WaitKeyStat() =>
        StepDescriptorCatalog.Builtins().CreateNodeForAction("wait-signal")
            .WithProperty("target", Signal.Name)
            .WithProperty("expected", "2")
            .WithProperty("operator", "==")
            .WithProperty("variable", "observed")
            .WithProperty("timeoutMs", "500");

    private static PreparedTestPlan Plan(StepNode check)
    {
        var doc = TestDocument.Create("CAN 响应窗口") with
        {
            Mappings = ImmutableArray.Create(CanAction, Signal)
        };
        var tx = new StepEditTransaction(doc);
        tx.Insert(TestPhase.Test, null, null, 0, Write());
        tx.Insert(TestPhase.Test, null, null, 1, check);
        var prepared = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        return prepared;
    }

    private sealed class Observations : ITestCausalSignalPort
    {
        private readonly List<TestSignalResult> _physical = [];

        public void Receive(double value)
        {
            // The value comes from the fake software test input, but the
            // production implementation uses only actual decoded CAN frames.
            var asset = new AssetRef(AssetId.New(), AssetRevision.Create(1),
                RevisionFingerprint.FromSha256(new string('a', 64)));
            var reference = new SignalRef(asset, Signal.Role, Signal.CanId,
                Signal.SignalName, "");
            var sample = new SignalObservation(reference, value, "",
                TimePoint.FromHostArrival(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp()),
                EvidenceQuality.Derived, EvidenceRef.New(), false);
            _physical.Add(new TestSignalResult(TestSignalStatus.Valid, sample, "REAL_FRAME_TEST_INPUT"));
        }

        public Task<TestSignalResult> ReadAsync(TestTargetMapping target, TestReadMode mode,
            TimeSpan timeout, TimeSpan maxAge, CancellationToken ct) =>
            Task.FromResult(_physical.Last());

        public async IAsyncEnumerable<TestSignalResult> ObserveAsync(
            TestTargetMapping target,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            // What the old future-only subscription would observe: the last
            // state, AFTER a Write which had already emitted its transition.
            yield return _physical.Last();
            await Task.CompletedTask;
        }

        public async IAsyncEnumerable<TestSignalResult> ObserveAfterAsync(
            TestTargetMapping target, DateTimeOffset started,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            foreach (var sample in _physical.Where(x =>
                         x.Observation is { } observed && observed.Time.Utc >= started))
                yield return sample;
            await Task.CompletedTask;
        }
    }

    private sealed class PhysicalWrite : ITestActuationPort
    {
        private readonly System.Action _whileWriting;
        public PhysicalWrite(System.Action whileWriting) => _whileWriting = whileWriting;
        public async ValueTask<TestOperationResult> WriteAsync(
            TestTargetMapping target, string action, CancellationToken ct)
        {
            _whileWriting(); // actual response occurs before the Write returns
            await Task.Delay(10, ct);
            return new TestOperationResult(true, false, "ACK", "not ECU feedback",
                DateTimeOffset.UtcNow);
        }

        public ValueTask CleanupAsync(CancellationToken ct) => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AssertSignalAcceptsActualResponseDuringPreviousWrite()
    {
        var bus = new Observations();
        var action = new PhysicalWrite(() =>
        {
            bus.Receive(2); // ECU key state changed while physical action executed
            bus.Receive(1); // later repeated status is different
        });
        var plan = Plan(AssertKeyStat());
        var result = await new RealRunCoordinator(bus, action, new NoWave())
            .StartAsync(plan);
        Assert.Equal(RealTestVerdict.Passed, result.Verdict);
        Assert.Contains(result.Facts, fact =>
            fact.Type == "AssertSignal" &&
            fact.Status == RealStepStatus.Completed &&
            fact.Actual == "2");
    }

    [Fact]
    public async Task WaitUntilCanUseActionWindowWithoutMissingTransientResponse()
    {
        var bus = new Observations();
        var action = new PhysicalWrite(() => { bus.Receive(2); bus.Receive(1); });
        var result = await new RealRunCoordinator(bus, action, new NoWave())
            .StartAsync(Plan(WaitKeyStat()));
        Assert.Equal(RealTestVerdict.Passed, result.Verdict);
        Assert.Contains(result.Facts, fact =>
            fact.Type == "WaitUntil" && fact.Status == RealStepStatus.Completed);
    }

    [Fact]
    public async Task PriorUnitResponseCannotSatisfyLaterWrite()
    {
        var bus = new Observations();
        bus.Receive(2); // before TEST: no proof this action caused the value
        await Task.Delay(10);
        var action = new PhysicalWrite(() => bus.Receive(1));
        var result = await new RealRunCoordinator(bus, action, new NoWave())
            .StartAsync(Plan(AssertKeyStat()));
        Assert.Equal(RealTestVerdict.Failed, result.Verdict);
        Assert.Contains(result.Facts, fact =>
            fact.Type == "AssertSignal" &&
            fact.Status == RealStepStatus.ConditionFalse &&
            fact.Actual == "1");
    }

    private sealed class NoWave : ITestWavePort
    {
        public Task StartAsync(TestTargetMapping target, string captureKey, int durationMs,
            CancellationToken ct) => Task.CompletedTask;
        public Task<TestWaveResult> StopAsync(string captureKey, CancellationToken ct) =>
            Task.FromResult(new TestWaveResult(false, "UNUSED", null, null, ""));
        public Task<TestWaveResult> AnalyzeAsync(string captureKey, string referenceKey,
            double tolerance, double minimumCoverage, CancellationToken ct) =>
            Task.FromResult(new TestWaveResult(false, "UNUSED", null, null, ""));
        public Task CleanupAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
