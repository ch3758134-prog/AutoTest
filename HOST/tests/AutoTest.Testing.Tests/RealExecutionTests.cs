using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Testing.Tests;

public sealed class RealExecutionTests
{
    private sealed class SignalPort : ITestSignalPort
    {
        private readonly TestSignalResult _data;
        public SignalPort(TestSignalResult data) => _data = data;
        public Task<TestSignalResult> ReadAsync(TestTargetMapping target, TestReadMode mode,
            TimeSpan timeout, TimeSpan maxAge, CancellationToken ct) => Task.FromResult(_data);
        public async IAsyncEnumerable<TestSignalResult> ObserveAsync(TestTargetMapping target,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            yield return _data;
            await Task.CompletedTask;
        }
    }
    private sealed class ActuationPort : ITestActuationPort
    {
        public int Written;
        public bool CleanupCalled;
        public uint? StoppedFrame;
        public bool StoppedExtended;
        public ValueTask StopPeriodicFrameAsync(bool extended, uint canId, CancellationToken ct)
        {
            StoppedFrame = canId;
            StoppedExtended = extended;
            return ValueTask.CompletedTask;
        }
        public ValueTask<TestOperationResult> WriteAsync(TestTargetMapping target,
            string action, CancellationToken ct)
        {
            Written++;
            return ValueTask.FromResult(new TestOperationResult(true, false,
                "ACK", "Not ECU feedback", DateTimeOffset.UtcNow));
        }
        public ValueTask CleanupAsync(CancellationToken ct)
        {
            CleanupCalled = true;
            return ValueTask.CompletedTask;
        }
    }
    // Pure interpreter test vector. It records identities and never connects
    // to a device or produces a hardware acknowledgement.
    private sealed class TaskIdentityVector : ITestActuationPort
    {
        public readonly List<Guid> Started = [];
        public readonly List<Guid> Stopped = [];
        public ValueTask<TestOperationResult> WriteAsync(TestTargetMapping target,
            string action, CancellationToken ct)
        {
            var id = Guid.NewGuid();
            Started.Add(id);
            return ValueTask.FromResult(new TestOperationResult(true, false,
                "TEST_VECTOR", "Interpreter vector", DateTimeOffset.UtcNow) { PeriodicTaskId = id });
        }
        public ValueTask StopPeriodicTaskAsync(Guid taskId, CancellationToken ct)
        {
            Stopped.Add(taskId);
            return ValueTask.CompletedTask;
        }
        public ValueTask CleanupAsync(CancellationToken ct) => ValueTask.CompletedTask;
    }
    private sealed class WavePort : ITestWavePort
    {
        public Task StartAsync(TestTargetMapping t, string key, int durationMs, CancellationToken ct)
            => Task.CompletedTask;
        public Task<TestWaveResult> StopAsync(string key, CancellationToken ct)
            => Task.FromResult(new TestWaveResult(true, "CAPTURED", "3", "ref", ""));
        public Task<TestWaveResult> AnalyzeAsync(string key, string reference,
            double tolerance, double minimumCoverage, CancellationToken ct)
            => Task.FromResult(new TestWaveResult(true, "FAIL", "Fail", "evidence", ""));
        public TestTargetMapping? SelectedProfile { get; private set; }
        public Task<TestWaveResult> AnalyzeWithProfileAsync(string key, TestTargetMapping profile,
            string reference, CancellationToken ct)
        {
            SelectedProfile = profile;
            return Task.FromResult(new TestWaveResult(true, "FAIL", "Fail", "profile-evidence",
                "Analysis result is data, not a test verdict."));
        }
        public string StandardResultCode { get; set; } = "Pass";
        public string? LastFeatureRules { get; private set; }
        public Task<TestWaveResult> JudgeFeaturesAsync(Guid checkStepId,
            string featureRulesJson, int maximumSampleGapMs, CancellationToken ct)
        {
            LastFeatureRules = featureRulesJson;
            return Task.FromResult(new TestWaveResult(true, "Pass", "Pass", "",
                "Verified configured waveform feature criteria."));
        }
        public readonly List<(Guid Standard, Guid Check, int DurationMs)> Begun = [];
        public readonly List<(Guid Check, int DurationToleranceMs, int MaximumGapMs)> Judged = [];
        public Task BeginStandardAsync(Guid standardId, Guid checkStepId,
            int captureDurationMs, CancellationToken ct)
        {
            Begun.Add((standardId, checkStepId, captureDurationMs));
            return Task.CompletedTask;
        }
        public Task<TestWaveResult> JudgeStandardAsync(Guid checkStepId,
            IReadOnlyDictionary<Guid, double> absoluteTolerances,
            int maximumShiftMs, int durationToleranceMs,
            int maximumSampleGapMs, CancellationToken ct)
        {
            Judged.Add((checkStepId, durationToleranceMs, maximumSampleGapMs));
            return Task.FromResult(new TestWaveResult(
                StandardResultCode is "Pass" or "Fail",
                StandardResultCode, StandardResultCode, "",
                "Recorded waveform comparison fixture."));
        }
        public Task CleanupAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private static TestTargetMapping Target() => new("EcuStatus", TestTargetKind.Signal,
        AssetId.New(), 1, new string('a', 64), BusRole.DutCan, 0x123,
        SignalName: "Status", Unit: "count");

    private static TestSignalResult Signal(TestTargetMapping target, double value)
    {
        var signal = new SignalRef(new AssetRef(target.Asset,
            AssetRevision.Create(target.AssetRevision),
            RevisionFingerprint.FromSha256(target.AssetSha256)),
            target.Role, target.CanId, target.SignalName, target.Unit);
        return new(TestSignalStatus.Valid, new SignalObservation(signal, value, target.Unit,
            TimePoint.FromHostArrival(DateTimeOffset.UtcNow, 120),
            EvidenceQuality.Derived, EvidenceRef.New(), false), "OK");
    }
    private static StepNode N(string type, params (string key, string value)[] fields)
    {
        var node = StepNode.Create(type);
        foreach (var (key, value) in fields) node = node.WithProperty(key, value);
        return node;
    }

    [Fact]
    public async Task TwoWaveChecksShareActionStartButKeepIndependentCaptureDurations()
    {
        var standardA = Guid.NewGuid();
        var standardB = Guid.NewGuid();
        var anchor = StepNode.Create("Wait", "采集起点")
            .WithProperty("milliseconds", "0");
        StepNode Check(string name, Guid standard, int duration, int tolerance)
        {
            var id = Guid.NewGuid();
            return StepNode.Create("WaveCheck", name)
                .WithProperty("standardId", standard.ToString("D"))
                .WithProperty("standardName", name)
                .WithProperty("startStepId", anchor.Id.ToString())
                .WithProperty("captureDurationMs", duration.ToString())
                .WithProperty("durationToleranceMs", tolerance.ToString())
                .WithProperty("fixedOffsetMs", "100")
                .WithProperty("tolerances",
                    System.Text.Json.JsonSerializer.Serialize(
                        new Dictionary<string, double> { [id.ToString("D")] = .05 }));
        }
        var right = Check("右电机", standardA, 10000, 500);
        var left = Check("左电机", standardB, 12000, 700);
        var doc = TestDocument.Create("同一次驻车") with
        {
            Phases = TestDocument.Create("同一次驻车").Phases.SetItem(
                TestPhase.Test, ImmutableArray.Create(anchor, right, left))
        };
        var prepared = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var wavePort = new WavePort();
        var outcome = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "")),
            new ActuationPort(), wavePort).StartAsync(prepared);
        Assert.Equal(2, wavePort.Begun.Count);
        Assert.Contains(wavePort.Begun, entry =>
            entry.Standard == standardA && entry.Check == right.Id.Value &&
            entry.DurationMs == 10000);
        Assert.Contains(wavePort.Begun, entry =>
            entry.Standard == standardB && entry.Check == left.Id.Value &&
            entry.DurationMs == 12000);
        Assert.Contains(wavePort.Judged, entry =>
            entry.Check == right.Id.Value && entry.DurationToleranceMs == 500 &&
            entry.MaximumGapMs == 0);
        Assert.Contains(wavePort.Judged, entry =>
            entry.Check == left.Id.Value && entry.DurationToleranceMs == 700);
        Assert.Equal(2, outcome.Facts.Count(f =>
            f.Type == "WaveCheck" && f.Status == RealStepStatus.Completed));
    }

    [Fact]
    public async Task WaveCheckRoutesStoredFeatureCriteriaToRealWavePort()
    {
        var anchor = StepNode.Create("Wait", "开始采集")
            .WithProperty("milliseconds", "0");
        var criteria = WaveFeatureRules.Serialize(
        [
            WaveFeatureRules.New("Peak") with
            {
                Minimum = 7, Maximum = 14
            }
        ]);
        var step = StepDescriptorCatalog.Builtins()
            .CreateNodeForAction("wave-check")
            .WithProperty("standardId", Guid.NewGuid().ToString("D"))
            .WithProperty("startStepId", anchor.Id.ToString())
            .WithProperty("featureRules", criteria);
        var original = TestDocument.Create("真实特征执行");
        var doc = original with
        {
            Phases = original.Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(anchor, step))
        };
        var prepared = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var port = new WavePort();
        var result = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "")),
            new ActuationPort(), port).StartAsync(prepared);
        Assert.Equal(criteria, port.LastFeatureRules);
        Assert.Contains(result.Facts, x => x.Step == step.Id &&
            x.Status == RealStepStatus.Completed);
        Assert.NotEqual(RealTestVerdict.Inconclusive, result.Verdict);
    }

    [Theory]
    [InlineData("NoData", RealStepStatus.NoData)]
    [InlineData("Inconclusive", RealStepStatus.InvalidData)]
    public async Task WaveCheckDoesNotCallPoorQualitySamplesNoFrames(
        string code, RealStepStatus expectedStatus)
    {
        var anchor = StepNode.Create("Wait", "开始采集")
            .WithProperty("milliseconds", "0");
        var check = StepNode.Create("WaveCheck", "驻车电流判定")
            .WithProperty("standardId", Guid.NewGuid().ToString("D"))
            .WithProperty("startStepId", anchor.Id.ToString())
            .WithProperty("captureDurationMs", "10000")
            .WithProperty("durationToleranceMs", "500")
            .WithProperty("maximumSampleGapMs", "120")
            .WithProperty("fixedOffsetMs", "100")
            .WithProperty("tolerances",
                System.Text.Json.JsonSerializer.Serialize(
                    new Dictionary<string, double>
                    { [Guid.NewGuid().ToString("D")] = .05 }));
        var initial = TestDocument.Create("波形异常分类");
        var doc = initial with
        {
            Phases = initial.Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(anchor, check))
        };
        var prepared = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var port = new WavePort { StandardResultCode = code };
        var result = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "")),
            new ActuationPort(), port).StartAsync(prepared);
        Assert.Contains(result.Facts, fact => fact.Step == check.Id &&
            fact.Status == expectedStatus);
        Assert.NotEqual(RealTestVerdict.Passed, result.Verdict);
    }

    [Fact]
    public async Task CurrentProjectDbcSignalReadAcceptsEditorsUnpinnedMapping()
    {
        var original = Target();
        var saved = original.ForCurrentProjectDbc();
        Assert.Equal(0, saved.AssetRevision);
        Assert.Equal("", saved.AssetSha256);
        var tx = new StepEditTransaction(TestDocument.Create("当前工程 DBC 读取") with
        { Mappings = ImmutableArray.Create(saved) });
        tx.Insert(TestPhase.Test, null, null, 0, N("Read",
            ("target", saved.Name), ("variable", "status"),
            ("mode", "Latest"), ("timeoutMs", "100"), ("maxAgeMs", "500")));
        var prepared = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);

        // Decoder supplies the current DBC source identity; TEST saves only
        // frame/signal selection. The two asset metadata representations differ.
        var run = await new RealRunCoordinator(
            new SignalPort(Signal(original, 2)), new ActuationPort(),
            new WavePort()).StartAsync(prepared);
        Assert.Contains(run.Facts, fact =>
            fact.Type == "Read" && fact.Status == RealStepStatus.Completed &&
            fact.Actual == "2");
    }

    [Fact]
    public async Task CurrentProjectDbcSignalRejectsWrongPhysicalFrame()
    {
        var original = Target();
        var saved = original.ForCurrentProjectDbc();
        var tx = new StepEditTransaction(TestDocument.Create("拒绝其他 CAN ID") with
        { Mappings = ImmutableArray.Create(saved) });
        tx.Insert(TestPhase.Test, null, null, 0, N("Read",
            ("target", saved.Name), ("variable", "status"),
            ("mode", "Latest"), ("timeoutMs", "100"), ("maxAgeMs", "500")));
        var prepared = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var wrongFrame = original with { CanId = 0x124 };
        var run = await new RealRunCoordinator(
            new SignalPort(Signal(wrongFrame, 2)), new ActuationPort(),
            new WavePort()).StartAsync(prepared);
        Assert.Contains(run.Facts, fact =>
            fact.Type == "Read" && fact.Status == RealStepStatus.InvalidData);
    }

    [Fact]
    public async Task WrongDbcSignalIsConfigurationErrorNotNoFrame()
    {
        var actualMapping = Target();
        var stored = actualMapping.ForCurrentProjectDbc();
        var tx = new StepEditTransaction(TestDocument.Create("DBC 绑定判定") with
        { Mappings = ImmutableArray.Create(stored) });
        var assertion = StepDescriptorCatalog.Builtins()
            .CreateNodeForAction("assert-signal")
            .WithProperty("target", stored.Name)
            .WithProperty("expected", "2")
            .WithProperty("operator", "==")
            .WithProperty("timeoutMs", "50");
        tx.Insert(TestPhase.Test, null, null, 0, assertion);
        var prepared = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var wrong = actualMapping with { SignalName = "WrongSignal" };
        var run = await new RealRunCoordinator(new SignalPort(Signal(wrong, 2)),
            new ActuationPort(), new WavePort()).StartAsync(prepared);
        Assert.Contains(run.Facts, fact =>
            fact.Step == assertion.Id && fact.Status == RealStepStatus.InvalidData);
        Assert.NotEqual(RealTestVerdict.Passed, run.Verdict);
    }

    [Fact]
    public async Task CurrentProjectDbcWaitAndAssertionUseObservedSignal()
    {
        var observedMapping = Target();
        var saved = observedMapping.ForCurrentProjectDbc();
        var tx = new StepEditTransaction(TestDocument.Create("DBC 条件与判定") with
        { Mappings = ImmutableArray.Create(saved) });
        tx.Insert(TestPhase.Test, null, null, 0,
            StepDescriptorCatalog.Builtins().CreateNodeForAction("wait-signal")
                .WithProperty("target", saved.Name)
                .WithProperty("expected", "2")
                .WithProperty("operator", "==")
                .WithProperty("timeoutMs", "100"));
        tx.Insert(TestPhase.Test, null, null, 1,
            StepDescriptorCatalog.Builtins().CreateNodeForAction("assert-signal")
                .WithProperty("target", saved.Name)
                .WithProperty("expected", "2")
                .WithProperty("operator", "==")
                .WithProperty("timeoutMs", "100"));
        var prepared = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var run = await new RealRunCoordinator(
            new SignalPort(Signal(observedMapping, 2)), new ActuationPort(),
            new WavePort()).StartAsync(prepared);
        Assert.Equal(2, run.Facts.Count(fact =>
            fact.Type is "WaitUntil" or "AssertSignal" &&
            fact.Status == RealStepStatus.Completed));
    }

    [Fact]
    public async Task PeriodicTaskReferenceUsesTheLatestAcknowledgedOccurrence()
    {
        var target = new TestTargetMapping("stim", TestTargetKind.RawCan, default, 0, "",
            BusRole.DutCan, 0x123);
        var tx = new StepEditTransaction(TestDocument.Create("任务引用") with
            { Mappings = ImmutableArray.Create(target) });
        var start = StepDescriptorCatalog.Builtins().CreateNodeForAction("can")
            .WithProperty("target", "stim").WithProperty("value", "HEX:01")
            .WithProperty("periodMs", "50").WithProperty("task", "stimTask");
        var stop = StepDescriptorCatalog.Builtins().CreateNodeForAction("stop-task-can")
            .WithProperty("task", "stimTask");
        tx.Insert(TestPhase.Test, null, null, 0, start);
        tx.Insert(TestPhase.Test, null, null, 1, start with { Id = StepId.New() });
        tx.Insert(TestPhase.Test, null, null, 2, stop);
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var actions = new TaskIdentityVector();
        var result = await new RealRunCoordinator(new SignalPort(new TestSignalResult(
            TestSignalStatus.NoFrame, null, "none")), actions, new WavePort()).StartAsync(plan);
        Assert.Equal(2, actions.Started.Count);
        Assert.Equal(actions.Started[1], Assert.Single(actions.Stopped));
        Assert.Contains(result.Facts, x => x.Type == "CanStopPeriodic" && x.Status == RealStepStatus.Completed);
    }

    [Fact]
    public async Task StopOnePeriodicFrameUsesSpecificPhysicalPort()
    {
        var tx = new StepEditTransaction(TestDocument.Create("周期任务"));
        tx.Insert(TestPhase.Test, null, null, 0,
            StepDescriptorCatalog.Builtins().CreateNodeForAction("stop-one-can")
                .WithProperty("canId", "0x160"));
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var actions = new ActuationPort();
        var result = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "none")),
            actions, new WavePort()).StartAsync(plan);
        Assert.Equal<uint?>(0x160u, actions.StoppedFrame);
        Assert.False(actions.StoppedExtended);
        Assert.Equal(RealTestVerdict.Inconclusive, result.Verdict);
        Assert.Contains(result.Facts, x => x.Type == "CanStopPeriodic" &&
            x.Status == RealStepStatus.Completed);
    }

    [Fact]
    public async Task DirectDbcIfReadsCurrentProjectSignalAndExecutesOnlySelectedArm()
    {
        var observedMapping = Target();
        var mapping = observedMapping.ForCurrentProjectDbc();
        var doc = TestDocument.Create("DBC IF") with
        {
            Mappings = ImmutableArray.Create(mapping)
        };
        var tx = new StepEditTransaction(doc);
        var branch = StepDescriptorCatalog.Builtins()
            .CreateNodeForAction("if-signal")
            .WithProperty("target", mapping.Name)
            .WithProperty("equals", "2")
            .WithSlot("then", StepNode.Create("Wait")
                .WithProperty("milliseconds", "0"))
            .WithSlot("else");
        tx.Insert(TestPhase.Test, null, null, 0, branch);
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var actions = new ActuationPort();
        var actual = await new RealRunCoordinator(
            new SignalPort(Signal(observedMapping, 2)), actions, new WavePort())
            .StartAsync(plan);
        Assert.Equal(RealTestVerdict.Inconclusive, actual.Verdict);
        Assert.Contains(actual.Facts, x => x.Step == branch.Id &&
            x.Status == RealStepStatus.Completed);
        Assert.Equal(0, actions.Written);
    }

    [Fact]
    public async Task DirectDbcIfWithNoSignalNeverEntersElse()
    {
        var mapping = Target();
        var tx = new StepEditTransaction(TestDocument.Create("No DBC frame") with
        {
            Mappings = ImmutableArray.Create(mapping)
        });
        var branch = StepDescriptorCatalog.Builtins()
            .CreateNodeForAction("if-signal")
            .WithProperty("target", mapping.Name)
            .WithSlot("then")
            .WithSlot("else", StepNode.Create("Wait")
                .WithProperty("milliseconds", "0"));
        tx.Insert(TestPhase.Test, null, null, 0, branch);
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var result = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "none")),
            new ActuationPort(), new WavePort()).StartAsync(plan);
        Assert.Contains(result.Facts, x => x.Step == branch.Id &&
            x.Status == RealStepStatus.NoData);
        Assert.DoesNotContain(result.Facts, x => x.Type == "Wait");
        Assert.NotEqual(RealTestVerdict.Passed, result.Verdict);
    }

    [Fact]
    public async Task RealReadIsDataAndOnlyExplicitExpectCreatesVerdict()
    {
        var mapping = Target();
        var doc = TestDocument.Create("Real") with
        { Mappings = ImmutableArray.Create(mapping) };
        var tx = new StepEditTransaction(doc);
        tx.Insert(TestPhase.Test, null, null, 0, N("Read", ("target", "EcuStatus"),
            ("variable", "response"), ("mode", "Latest"),
            ("timeoutMs", "1000"), ("maxAgeMs", "500")));
        var actions = new ActuationPort();
        var wave = new WavePort();
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var dataOnly = await new RealRunCoordinator(new SignalPort(Signal(mapping, 2)),
            actions, wave).StartAsync(plan);
        Assert.Equal(RealTestVerdict.Inconclusive, dataOnly.Verdict);
        Assert.Equal("2", dataOnly.Variables["response"].Value);
        tx.Insert(TestPhase.Test, null, null, 1, N("Expect",
            ("left", "$response"), ("operator", "=="), ("right", "2")));
        var full = await new RealRunCoordinator(new SignalPort(Signal(mapping, 2)),
            actions, wave).StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Passed, full.Verdict);
        Assert.True(actions.CleanupCalled);
    }

    [Fact]
    public async Task RealExecutionDoesNotTurnMissingFrameIntoFalseComparison()
    {
        var mapping = Target();
        var tx = new StepEditTransaction(TestDocument.Create("Missing") with
        { Mappings = ImmutableArray.Create(mapping) });
        tx.Insert(TestPhase.Test, null, null, 0, N("Read", ("target", "EcuStatus"),
            ("variable", "response"), ("mode", "Next"),
            ("timeoutMs", "100"), ("maxAgeMs", "100")));
        tx.Insert(TestPhase.Test, null, null, 1, N("Expect",
            ("left", "$response"), ("operator", "=="), ("right", "2")));
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        var result = await new RealRunCoordinator(new SignalPort(
            new TestSignalResult(TestSignalStatus.NoFrame, null, "Missing CAN")), new ActuationPort(),
            new WavePort()).StartAsync(plan);
        Assert.Equal(RealTestVerdict.Inconclusive, result.Verdict);
        Assert.Contains(result.Facts, x => x.Status == RealStepStatus.NoData);
    }

    [Fact]
    public async Task PinnedWaveProfileAnalysis_ProducesDataUntilExplicitExpect()
    {
        var profile = new TestTargetMapping("MyWaveCriteria", TestTargetKind.WaveProfile,
            AssetId.New(), 2, new string('b', 64));
        var tx = new StepEditTransaction(TestDocument.Create("Wave") with
        { Mappings = ImmutableArray.Create(profile) });
        tx.Insert(TestPhase.Test, null, null, 0, N("WaveAnalyze",
            ("captureKey", "capture1"), ("reference", "approved-reference"),
            ("profile", profile.Name), ("variable", "analysis")));
        var prepared = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var wave = new WavePort();
        var signals = new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "No data"));
        var observed = await new RealRunCoordinator(signals, new ActuationPort(), wave)
            .StartAsync(prepared);
        Assert.Equal(RealTestVerdict.Inconclusive, observed.Verdict);
        Assert.Equal("Fail", observed.Variables["analysis"].Value);
        Assert.Equal(profile, wave.SelectedProfile);
        tx.Insert(TestPhase.Test, null, null, 1, N("Expect",
            ("left", "$analysis"), ("operator", "=="), ("right", "Fail")));
        var decided = await new RealRunCoordinator(signals, new ActuationPort(), new WavePort())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Passed, decided.Verdict);
    }

    [Fact]
    public void WaveProfileStep_RejectsUnmappedOrWrongKindAnalysisResource()
    {
        var signal = Target();
        var tx = new StepEditTransaction(TestDocument.Create("Wave") with
        { Mappings = ImmutableArray.Create(signal) });
        tx.Insert(TestPhase.Test, null, null, 0, N("WaveAnalyze",
            ("captureKey", "capture1"), ("reference", "reference"),
            ("profile", signal.Name), ("variable", "analysis")));
        Assert.Contains(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true).Diagnostics,
            x => x.Contains("波形分析必须绑定当前工程中已复核的波形配置。", StringComparison.Ordinal));
    }


    [Theory]
    [InlineData("2", ">=", "THEN")]
    [InlineData("0", ">=", "ELSE")]
    [InlineData("1", "==", "THEN")]
    [InlineData("2", "!=", "THEN")]
    public async Task IfSelectsExactlyOneBranchAndRetainsMeasuredOperands(
        string measured, string comparator, string selected)
    {
        var tx = new StepEditTransaction(TestDocument.Create("If conditions"));
        tx.Insert(TestPhase.Test, null, null, 0,
            N("SetVariable", ("variable", "brakeState"), ("value", measured)));
        var branch = N("If", ("variable", "brakeState"),
            ("operator", comparator), ("equals", "1"))
            .WithSlot("then", N("SetVariable",
                ("variable", "selectedArm"), ("value", "THEN")))
            .WithSlot("else", N("SetVariable",
                ("variable", "selectedArm"), ("value", "ELSE")));
        tx.Insert(TestPhase.Test, null, null, 1, branch);
        tx.Insert(TestPhase.Test, null, null, 2,
            N("Expect", ("left", "$selectedArm"), ("operator", "=="),
                ("right", selected)));
        var prepared = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        var actual = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "no observation requested")),
            new ActuationPort(), new WavePort()).StartAsync(prepared);
        Assert.Equal(RealTestVerdict.Passed, actual.Verdict);
        var fact = Assert.Single(actual.Facts.Where(x => x.Step == branch.Id));
        Assert.Equal(measured, fact.Actual);
        Assert.Contains("→ " + selected, fact.Detail);
        Assert.Equal(selected, actual.Variables["selectedArm"].Value);
    }

    [Fact]
    public async Task UnknownIfAfterInvalidReadBlocksFollowingPhysicalWriteAndStillCleansUp()
    {
        var mapping = Target();
        var can = new TestTargetMapping("CAN_AFTER_IF", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x123);
        var tx = new StepEditTransaction(TestDocument.Create("UnknownBranchGate") with
        { Mappings = ImmutableArray.Create(mapping, can) });
        tx.Insert(TestPhase.Test, null, null, 0,
            N("Read", ("target", mapping.Name), ("variable", "brakeState"),
                ("mode", "Next"), ("timeoutMs", "100"), ("maxAgeMs", "100")));
        var condition = N("If", ("variable", "brakeState"), ("equals", "1"),
            ("operator", "=="))
            .WithSlot("then", N("Wait", ("milliseconds", "0")))
            .WithSlot("else", N("Wait", ("milliseconds", "0")));
        tx.Insert(TestPhase.Test, null, null, 1, condition);
        tx.Insert(TestPhase.Test, null, null, 2,
            N("Write", ("target", can.Name), ("value", "HEX:01")));
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var actions = new ActuationPort();
        var result = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "No ECU CAN")),
            actions, new WavePort()).StartAsync(plan);
        Assert.Equal(RealTestVerdict.Inconclusive, result.Verdict);
        Assert.Equal(0, actions.Written);
        Assert.True(actions.CleanupCalled);
        Assert.Contains(result.Facts, x => x.Step == condition.Id &&
            x.Status == RealStepStatus.NoData && x.Detail.Contains("阻断后续"));
    }

    [Fact]
    public void StepAndAutomaticObjectMapping_InsertAndUndoTogether()
    {
        var doc = TestDocument.Create("Action");
        var tx = new StepEditTransaction(doc);
        var mapping = new TestTargetMapping("RAW_CAN1_0x123", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x123);
        var node = StepNode.Create("Write").WithProperty("target", mapping.Name)
            .WithProperty("value", "HEX:001122");
        tx.InsertWithMapping(TestPhase.Test, null, null, 0, node, mapping);
        Assert.Single(tx.Current.Mappings);
        Assert.Single(tx.Current.Get(TestPhase.Test));
        tx.Undo();
        Assert.Empty(tx.Current.Mappings);
        Assert.Empty(tx.Current.Get(TestPhase.Test));
        tx.Redo();
        Assert.Single(tx.Current.Mappings);
        Assert.Single(tx.Current.Get(TestPhase.Test));
    }

    [Fact]
    public void AutomaticallyResolvedObject_RefusesSilentRevisionReplacement()
    {
        var original = new TestTargetMapping("Frame", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x123);
        var changed = original with { CanId = 0x124 };
        var tx = new StepEditTransaction(TestDocument.Create("Mapping"));
        tx.InsertWithMapping(TestPhase.Test, null, null, 0,
            StepNode.Create("Write").WithProperty("target", original.Name)
                .WithProperty("value", "HEX:00"), original);
        Assert.Throws<InvalidOperationException>(() =>
            tx.InsertWithMapping(TestPhase.Test, null, null, 1,
                StepNode.Create("Write").WithProperty("target", changed.Name)
                    .WithProperty("value", "HEX:00"), changed));
        Assert.Single(tx.Current.Get(TestPhase.Test));
    }


    [Fact]
    public async Task FailedPrepareSignalGate_DoesNotSendTestCanAndStillRunsCleanup()
    {
        var mapping = Target();
        var can = new TestTargetMapping("ECU_CAN0", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x123);
        var tx = new StepEditTransaction(TestDocument.Create("PrepareGate") with
        { Mappings = ImmutableArray.Create(mapping, can) });
        tx.Insert(TestPhase.Prepare, null, null, 0, N("WaitUntil",
            ("target", mapping.Name), ("variable", "ready"),
            ("operator", "=="), ("expected", "9"), ("timeoutMs", "100")));
        tx.Insert(TestPhase.Test, null, null, 0, N("Write",
            ("target", can.Name), ("value", "HEX:01")));
        var actions = new ActuationPort();
        var plan = new PlanCompiler().Prepare(tx.Current, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var result = await new RealRunCoordinator(new SignalPort(Signal(mapping, 2)),
            actions, new WavePort()).StartAsync(plan);
        Assert.Equal(RealTestVerdict.Failed, result.Verdict);
        Assert.Equal(0, actions.Written);
        Assert.True(actions.CleanupCalled);
        Assert.Contains(result.Facts, x => x.Type == "PrepareGate");
    }

    [Fact]
    public async Task WaitUntilMismatch_CannotBeOverruledByLaterPassingExpect()
    {
        var mapping = Target();
        var tx = new StepEditTransaction(TestDocument.Create("NoFalsePass") with
        { Mappings = ImmutableArray.Create(mapping) });
        tx.Insert(TestPhase.Test, null, null, 0, N("WaitUntil",
            ("target", mapping.Name), ("variable", "observed"),
            ("operator", "=="), ("expected", "5"), ("timeoutMs", "100")));
        tx.Insert(TestPhase.Test, null, null, 1, N("Expect",
            ("left", "1"), ("operator", "=="), ("right", "1")));
        var result = await new RealRunCoordinator(
            new SignalPort(Signal(mapping, 2)), new ActuationPort(), new WavePort())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Failed, result.Verdict);
        Assert.Contains(result.Facts, x => x.Type == "WaitUntil" &&
            x.Status == RealStepStatus.ConditionFalse);
    }

    [Fact]
    public async Task MissingComparisonVariable_IsNoDataRatherThanPassingEmptyString()
    {
        var tx = new StepEditTransaction(TestDocument.Create("MissingExpected"));
        tx.Insert(TestPhase.Test, null, null, 0, N("Expect",
            ("left", "1"), ("operator", "!="), ("right", "$unknown")));
        var result = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "")),
            new ActuationPort(), new WavePort())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Inconclusive, result.Verdict);
        Assert.Contains(result.Facts, x => x.Type == "Expect" &&
            x.Status == RealStepStatus.NoData);
    }

    [Fact]
    public async Task MissingDynamicCanPayload_NeverReachesPhysicalWritePort()
    {
        var can = new TestTargetMapping("ECU_CAN0", TestTargetKind.RawCan,
            default, 0, "", BusRole.DutCan, 0x123);
        var tx = new StepEditTransaction(TestDocument.Create("MissingCanPayload") with
        { Mappings = ImmutableArray.Create(can) });
        tx.Insert(TestPhase.Test, null, null, 0, N("Write",
            ("target", can.Name), ("value", "$notCaptured")));
        var actions = new ActuationPort();
        var result = await new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "")),
            actions, new WavePort())
            .StartAsync(new PlanCompiler().Prepare(tx.Current, allowRealOperations: true));
        Assert.Equal(RealTestVerdict.Error, result.Verdict);
        Assert.Equal(0, actions.Written);
        Assert.True(actions.CleanupCalled);
    }
    [Fact]
    public async Task DebugSingleStepSkipsDisabledNodeWithoutExtraPause()
    {
        var first = N("Wait", ("milliseconds", "0"),
            ("editor.breakpoint", "true"));
        var disabled = N("Wait", ("milliseconds", "0"), ("enabled", "false"));
        var after = N("Wait", ("milliseconds", "0"));
        var document = TestDocument.Create("调试跳过禁用步骤");
        document = document with
        {
            Phases = document.Phases.SetItem(TestPhase.Test,
                [first, disabled, after])
        };
        var plan = new PlanCompiler().Prepare(document, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var coordinator = new RealRunCoordinator(
            new SignalPort(new TestSignalResult(TestSignalStatus.NoFrame, null, "")),
            new ActuationPort(), new WavePort());
        var pauses = new List<StepId>();
        coordinator.StepPaused += (id, _, _) =>
        {
            pauses.Add(id);
            if (id == first.Id)
                coordinator.Step();
            else
                coordinator.Resume();
        };
        var result = await coordinator.StartAsync(plan, RunId.New(), null,
            enableEngineeringBreakpoints: true);
        Assert.Equal(new[] { first.Id, after.Id }, pauses);
        Assert.Contains(result.Facts, fact =>
            fact.Step == disabled.Id && fact.Status == RealStepStatus.Skipped);
        Assert.DoesNotContain(result.Facts, fact =>
            fact.Step == disabled.Id && fact.Status == RealStepStatus.Completed);
    }

}
