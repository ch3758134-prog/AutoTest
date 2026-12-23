using System.Collections.Immutable;
using AutoTest.Application.TestRecord;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Records.Exports;
using AutoTest.Records.Model;
using AutoTest.Records.Queries;
using AutoTest.Records.Storage;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Application.Tests;

/// <summary>
/// Offline adapter contract tests. The fixtures are synthetic and MUST NOT be
/// used as any evidence of real ECU behavior, physical safety or production PASS.
/// </summary>
public sealed class RealTestRecordSessionTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(),
            "AutoTest-TestRecord-Contract-" + Guid.NewGuid().ToString("N"));
        public RecordDatabase Database { get; }
        public RunRecordWriter Writer { get; }
        public RunReportExporter Reports { get; }
        public ArtifactRepository Artifacts { get; }
        public string ReportFolder => Path.Combine(_root, "reports");
        public Fixture()
        {
            Database = new RecordDatabase(Path.Combine(_root, "runs.db"));
            Writer = new RunRecordWriter(Database);
            Artifacts = new ArtifactRepository(Path.Combine(_root, "objects"));
            Reports = new RunReportExporter(Database, Artifacts);
        }
        public RunRecord Record(PreparedTestPlan plan, params AssetRef[] currentProjectAssets)
        {
            // A real run locks the current project DBC. Do the same in contract
            // tests: a TEST mapping is NOT itself the authoritative DBC pin.
            var assets = currentProjectAssets.Length == 0
                ? plan.RestoreDocument().Mappings
                    .Where(m => m.Kind == TestTargetKind.Signal &&
                        m.Asset.Value != Guid.Empty && m.AssetRevision > 0 &&
                        m.AssetSha256.Length == 64)
                    .Select(m => new AssetRef(m.Asset, AssetRevision.Create(m.AssetRevision),
                        RevisionFingerprint.FromSha256(m.AssetSha256)))
                    .Distinct().ToImmutableArray()
                : currentProjectAssets.ToImmutableArray();
            var project = new ProjectSnapshot(ProjectId.New(), new ProjectRevision(1),
                RevisionFingerprint.FromSha256(new string('a', 64)), assets, 1);
            var station = new StationProfile(StationId.Create("UNIT-TEST-STATION"),
                new BusRoleMap(RevisionFingerprint.FromSha256(new string('b', 64)), 1, 0),
                "UNIT-TEST-NO-PHYSICAL-VOLTAGE", RevisionFingerprint.FromSha256(new string('c', 64)));
            var snapshot = new RunSnapshot(RunId.New(), project, station,
                RevisionFingerprint.FromSha256(plan.Fingerprint), assets);
            return RunRecord.CreateFromSnapshot(snapshot,
                new SessionIdentity("UNIT-TEST-DUT", new string('d', 64), "UNIT-TEST-NOT-SCAN"),
                RecordRunMode.Development, DateTimeOffset.UtcNow, "UNIT-TEST-BUILD");
        }
        public void Dispose()
        {
            try { Directory.Delete(_root, true); }
            catch (IOException) { /* best effort */ }
        }
    }
    private sealed class EvidenceFinalizer(
        RunRecordWriter writer, ArtifactRepository artifacts, EvidenceRef evidence,
        bool reject = false, long dropped = 0,
        IReadOnlyList<EvidenceRef>? additionalEvidence = null) : IRealRunEvidenceFinalizer
    {
        public int Calls;
        public async ValueTask<RunEvidenceCaptureResult> FinalizeEvidenceAsync(RunId run, CancellationToken ct)
        {
            Calls++;
            if (reject) throw new IOException("UNIT_TEST_ARTIFACT_FLUSH_FAILED");
            // Synthetic contract bytes only. Real wave captures and comparison
            // verdicts are independently verified by the Desktop finalizer.
            foreach (var reference in new[] { evidence }.Concat(
                         additionalEvidence ?? Array.Empty<EvidenceRef>()))
            {
                await using var bytes = new MemoryStream(new byte[] { 0x12, 0x34, 0x56 });
                var artifact = await artifacts.PutAsync(bytes, "UnitTestEvidence",
                    "application/octet-stream", "SYNTHETIC_UNIT_TEST", reference, ct);
                await writer.AttachArtifactAsync(run, artifact, ct);
            }
            return new RunEvidenceCaptureResult(dropped == 0, dropped,
                dropped == 0 ? null : "UNIT_TEST_CAPTURE_LOSS");
        }
    }

    private sealed class Signals : ITestSignalPort
    {
        private readonly TestSignalResult _result;
        public Signals(TestSignalResult result) => _result = result;
        public Task<TestSignalResult> ReadAsync(TestTargetMapping target, TestReadMode mode,
            TimeSpan timeout, TimeSpan maxAge, CancellationToken ct) => Task.FromResult(_result);
        public async IAsyncEnumerable<TestSignalResult> ObserveAsync(TestTargetMapping target,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            yield return _result;
            await Task.CompletedTask;
        }
    }
    private sealed class Actions : ITestActuationPort
    {
        public int Writes;
        public int CleanupCalls;
        public ValueTask<TestOperationResult> WriteAsync(TestTargetMapping target,
            string action, CancellationToken ct)
        {
            Writes++;
            return ValueTask.FromResult(new TestOperationResult(true, false,
                "ACK_ONLY", "Not DUT feedback", DateTimeOffset.UtcNow));
        }
        public ValueTask CleanupAsync(CancellationToken ct)
        {
            CleanupCalls++;
            return ValueTask.CompletedTask;
        }
    }
    private sealed class Waves : ITestWavePort
    {
        private readonly TestWaveResult? _waveCheck;
        public Waves(TestWaveResult? waveCheck = null) => _waveCheck = waveCheck;
        public Task StartAsync(TestTargetMapping target, string key, int ms,
            CancellationToken ct) => throw new NotSupportedException();
        public Task<TestWaveResult> StopAsync(string key, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<TestWaveResult> AnalyzeAsync(string key, string reference, double tolerance,
            double coverage, CancellationToken ct) => throw new NotSupportedException();
        public Task BeginStandardAsync(Guid standardId, Guid checkStepId,
            int captureDurationMs, CancellationToken ct) => Task.CompletedTask;
        public Task<TestWaveResult> JudgeStandardAsync(Guid checkStepId,
            IReadOnlyDictionary<Guid, double> absoluteTolerances, int maximumShiftMs,
            int durationToleranceMs, int maximumSampleGapMs, CancellationToken ct) =>
            Task.FromResult(_waveCheck ??
                throw new NotSupportedException("Synthetic wave result was not configured."));
        public Task CleanupAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private static (TestTargetMapping Mapping, TestSignalResult Sample) Signal(double? actual,
        TestSignalStatus status = TestSignalStatus.Valid)
    {
        var target = new TestTargetMapping("EcuStatus", TestTargetKind.Signal,
            AssetId.New(), 1, new string('f', 64), BusRole.DutCan, 0x123,
            SignalName: "Status", Unit: "count");
        var source = new SignalRef(new AssetRef(target.Asset,
            AssetRevision.Create(target.AssetRevision),
            RevisionFingerprint.FromSha256(target.AssetSha256)), target.Role,
            target.CanId, target.SignalName, target.Unit);
        var observation = actual is null ? null : new SignalObservation(source, actual, "count",
            TimePoint.FromHostArrival(DateTimeOffset.UtcNow, 42), EvidenceQuality.HostObserved,
            EvidenceRef.New(), status == TestSignalStatus.LostFrames);
        return (target, new TestSignalResult(status, observation, "UNIT_TEST_SIGNAL"));
    }
    private static PreparedTestPlan Plan(TestTargetMapping mapping, string expected,
        bool twoLoops = false)
    {
        var test = StepNode.Create("AssertSignal")
            .WithProperty("target", mapping.Name)
            .WithProperty("operator", "==")
            .WithProperty("expected", expected)
            .WithProperty("timeoutMs", "30");
        var doc = TestDocument.Create("Unit test DBC assertion") with
        { Mappings = ImmutableArray.Create(mapping) };
        if (twoLoops)
            test = StepNode.Create("Loop").WithProperty("count", "2")
                .WithSlot("body", test);
        doc = doc with
        {
            Phases = doc.Phases.SetItem(TestPhase.Test, ImmutableArray.Create(test))
        };
        var prepared = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(prepared.Diagnostics);
        return prepared;
    }

    [Fact]
    public async Task DatabaseAndReportsReflectSameExecutedOccurrences()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var prepared = Plan(mapping, "2", twoLoops: true);
        var record = fixture.Record(prepared);
        var session = new RealTestRecordSession(record, fixture.Writer, fixture.Reports);
        var actions = new Actions();
        var completed = await session.ExecuteAsync(
            new RealRunCoordinator(new Signals(sample), actions, new Waves()),
            prepared, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, completed.Result.Verdict);
        Assert.Equal(record.RunId, completed.Result.Run);
        Assert.True(File.Exists(completed.Reports.HtmlPath));
        Assert.True(File.Exists(completed.Reports.JsonPath));
        Assert.True(File.Exists(completed.Reports.CsvPath));
        Assert.Equal(0, actions.Writes);
        Assert.Equal(1, actions.CleanupCalls);

        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotNull(history);
        Assert.Equal(RecordRunMode.Development, history.Mode);
        Assert.Equal(RecordPersistenceState.Committed, history.Persistence);
        // TEST's assertion passed, but without a raw evidence finalizer this is
        // not a formal ECU PASS in the RECORD database.
        Assert.Equal("Unknown", history.TerminalState);
        Assert.Equal(Verdict.Inconclusive, history.Verdict);
        Assert.Equal("EVIDENCE_GATE_NOT_MET", history.FailureReason);
        var steps = await fixture.Database.ReadStepFactsAsync(record.RunId);
        var assertions = steps.Where(x => x.Disposition == nameof(RealStepStatus.Completed) &&
            x.StepOccurrenceId is not null && x.Unit == "count").ToArray();
        Assert.Equal(2, assertions.Length);
        Assert.NotEqual(assertions[0].StepOccurrenceId, assertions[1].StepOccurrenceId);
        Assert.Equal(new[] { 1, 2 }, assertions.Select(x => x.LoopIteration!.Value));
        Assert.All(assertions, step =>
        {
            Assert.Equal("== 2", step.Expected);
            Assert.Equal("2", step.Actual);
            Assert.Equal(EvidenceQuality.HostObserved, step.Quality);
            Assert.Single(step.Evidence);
            Assert.NotNull(step.SignalProvenance);
            Assert.Equal(mapping.Asset.Value, step.SignalProvenance.DbcAssetId);
            Assert.Equal(mapping.AssetSha256, step.SignalProvenance.DbcSha256);
            Assert.Equal(mapping.CanId, step.SignalProvenance.FrameId);
            Assert.Equal("HostArrival", step.SignalProvenance.TimeSource);
            Assert.Equal("HostArrivalOnly", step.SignalProvenance.TimeQuality);
        });
        var raw = await fixture.Database.ReadFactsAsync(new RecordQuery(record.RunId, 100));
        Assert.Contains(raw, f => f.Description.StartsWith("STEP_BEGIN", StringComparison.Ordinal));
        Assert.Contains(raw, f => f.Description.StartsWith("STEP_END", StringComparison.Ordinal));
        Assert.Contains(raw, f => f.Description == "RUN_TERMINAL Passed");
        var html = await File.ReadAllTextAsync(completed.Reports.HtmlPath);
        Assert.Contains(assertions[0].StepOccurrenceId!.Value.ToString("D"), html);
        Assert.Contains(assertions[1].StepOccurrenceId!.Value.ToString("D"), html);
        Assert.Contains("证据归档不完整", html);
        Assert.Contains(mapping.AssetSha256, html);
        var json = await File.ReadAllTextAsync(completed.Reports.JsonPath);
        Assert.Contains("\"evidenceArchiveIncomplete\": true", json);
    }

    [Theory]
    [InlineData(2d, "4", "Failed", "Unknown", "Inconclusive")]
    [InlineData(null, "2", "Inconclusive", "Unknown", "Inconclusive")]
    public async Task NonPassIsPersistedAndReported(
        double? sampleValue, string expected, string testOutcome,
        string terminal, string verdict)
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(sampleValue, sampleValue is null
            ? TestSignalStatus.NoFrame : TestSignalStatus.Valid);
        var plan = Plan(mapping, expected);
        var record = fixture.Record(plan);
        var done = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports)
            .ExecuteAsync(new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(testOutcome, done.Result.Verdict.ToString());
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotNull(history);
        Assert.Equal(terminal, history.TerminalState);
        Assert.Equal(verdict, history.Verdict?.ToString());
        Assert.Equal(RecordPersistenceState.Committed, history.Persistence);
        var step = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        if (testOutcome == "Failed")
        {
            Assert.Equal("CONDITION_FALSE", step.FailureCode);
            var events = await fixture.Database.ReadFactsAsync(new RecordQuery(record.RunId, 20));
            Assert.Contains(events, f => f.Kind == RunFactKind.Judgement &&
                f.Description.StartsWith("STEP_END", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal("NO_DATA", step.FailureCode);
        }
        Assert.True(File.Exists(done.Reports.HtmlPath));
    }

    [Fact]
    public async Task PlanFingerprintMismatchCannotBeginRecordOrOperateEquipment()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var plan = Plan(mapping, "2");
        var different = Plan(mapping, "5");
        var record = fixture.Record(plan);
        var actions = new Actions();
        var session = new RealTestRecordSession(record, fixture.Writer, fixture.Reports);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.ExecuteAsync(new RealRunCoordinator(new Signals(sample), actions, new Waves()),
                different, fixture.ReportFolder));
        Assert.Equal(0, actions.Writes);
        Assert.Null(await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId));
    }
    [Fact]
    public async Task UnexpectedExceptionAfterBeginIsFinalizedUnknownAndReportRemainsReadable()
    {
        using var fixture = new Fixture();
        var invalidJson = "{invalid-json";
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(invalidJson))).ToLowerInvariant();
        // Valid fingerprint but malformed payload models a corrupted prepared plan
        // discovered only after RECORD Begin. No hardware is touched.
        var corrupt = new PreparedTestPlan(hash, invalidJson, ImmutableArray<string>.Empty);
        // The malformed plan must be discovered by the run after RECORD Begin.
        // Supplying the run's explicit project asset keeps this fixture setup
        // from deserializing the same corrupt payload before the intended boundary.
        var (mapping, _) = Signal(1);
        var record = fixture.Record(corrupt, new AssetRef(mapping.Asset,
            AssetRevision.Create(mapping.AssetRevision),
            RevisionFingerprint.FromSha256(mapping.AssetSha256)));
        var (_, sample) = Signal(1);
        var actions = new Actions();
        var session = new RealTestRecordSession(record, fixture.Writer, fixture.Reports);
        var ex = await Assert.ThrowsAsync<IOException>(() =>
            session.ExecuteAsync(new RealRunCoordinator(new Signals(sample), actions, new Waves()),
                corrupt, fixture.ReportFolder));
        Assert.Contains(record.RunId.ToString(), ex.Message);
        Assert.Equal(0, actions.Writes);

        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotNull(history);
        Assert.Equal(RecordPersistenceState.Committed, history.Persistence);
        Assert.Equal("Unknown", history.TerminalState);
        Assert.Equal(Verdict.Error, history.Verdict);
        Assert.Equal("TEST_UNEXPECTED_TERMINATION", history.FailureReason);
        Assert.True(File.Exists(Path.Combine(fixture.ReportFolder,
            record.RunId.Value.ToString("N") + ".html")));
    }

    [Fact]
    public async Task CompletedNonAssertionDoesNotProduceDutJudgementFact()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var doc = TestDocument.Create("ReadOnly") with
            { Mappings = ImmutableArray.Create(mapping) };
        var read = StepNode.Create("Read").WithProperty("target", mapping.Name)
            .WithProperty("mode", "Latest").WithProperty("timeoutMs", "30")
            .WithProperty("maxAgeMs", "100").WithProperty("variable", "observation");
        doc = doc with
            { Phases = doc.Phases.SetItem(TestPhase.Test, ImmutableArray.Create(read)) };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan);
        var outcome = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports)
            .ExecuteAsync(new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Inconclusive, outcome.Result.Verdict);
        var rows = await fixture.Database.ReadFactsAsync(new RecordQuery(record.RunId, 100));
        Assert.Contains(rows, f => f.Kind == RunFactKind.RecordWrite &&
            f.Description.Contains("STEP_END", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, f => f.Kind == RunFactKind.Judgement &&
            f.Description.Contains("STEP_END", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SkippedStepStillHasDurableBeginAndCompletion()
    {
        using var fixture = new Fixture();
        var (_, sample) = Signal(2);
        var disabled = StepNode.Create("Write").WithProperty("enabled", "false");
        var empty = TestDocument.Create("Disabled");
        var doc = empty with
        {
            Phases = empty.Phases.SetItem(TestPhase.Test, ImmutableArray.Create(disabled))
        };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan);
        var actions = new Actions();
        var outcome = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports)
            .ExecuteAsync(new RealRunCoordinator(new Signals(sample), actions, new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Inconclusive, outcome.Result.Verdict);
        Assert.Equal(0, actions.Writes);
        var steps = await fixture.Database.ReadStepFactsAsync(record.RunId);
        var skipped = Assert.Single(steps);
        Assert.Equal("Skipped", skipped.Disposition);
        Assert.NotNull(skipped.StepOccurrenceId);
        var audit = await fixture.Database.ReadFactsAsync(new RecordQuery(record.RunId, 20));
        Assert.Contains(audit, f => f.Description.StartsWith("STEP_BEGIN", StringComparison.Ordinal));
        Assert.Contains(audit, f => f.Description.StartsWith("STEP_END", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MeasuredMismatchRequiresItsOwnArchivedEvidenceBeforeFormalFail()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(6);
        var plan = Plan(mapping, "2");
        var record = fixture.Record(plan, sample.Observation!.Signal.DbcAsset);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence);
        var result = await new RealTestRecordSession(record, fixture.Writer,
            fixture.Reports, finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);

        Assert.True(result.Result.Verdict == RealTestVerdict.Failed,
            string.Join(Environment.NewLine, result.Result.Facts));
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.True(history!.Verdict == Verdict.Fail,
            await DirectProofDiagnostics(fixture, record.RunId, result.Result.Facts));
        Assert.Equal("TEST_ASSERTION_FAILED", history.FailureReason);
        var row = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Equal(nameof(RealStepStatus.ConditionFalse), row.Disposition);
        Assert.Equal("DirectDbcSignal", row.JudgementEvidenceKind);
        Assert.Equal(sample.Observation.Evidence, Assert.Single(row.Evidence));
        Assert.Equal("6", row.Actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnarchivedOrIncompleteMismatchCannotBecomeFormalFail(bool dropped)
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(6);
        var plan = Plan(mapping, "2");
        var record = fixture.Record(plan, sample.Observation!.Signal.DbcAsset);
        IRealRunEvidenceFinalizer? finalizer = dropped
            ? new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
                sample.Observation!.Evidence, dropped: 1)
            : null;
        await new RealTestRecordSession(record, fixture.Writer, fixture.Reports, finalizer)
            .ExecuteAsync(new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);

        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal(Verdict.Inconclusive, history!.Verdict);
        Assert.Equal("EVIDENCE_GATE_NOT_MET", history.FailureReason);
    }

    [Fact]
    public async Task LiteralMismatchCannotBecomeFormalFailEvenWithCompleteCapture()
    {
        using var fixture = new Fixture();
        var (_, sample) = Signal(6);
        var literal = StepNode.Create("Expect").WithProperty("left", "1")
            .WithProperty("operator", "==").WithProperty("right", "2");
        var doc = TestDocument.Create("Literal mismatch");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            ImmutableArray.Create(literal)) };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence);
        await new RealTestRecordSession(record, fixture.Writer, fixture.Reports, finalizer)
            .ExecuteAsync(new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal(Verdict.Inconclusive, history!.Verdict);
        Assert.Equal("EVIDENCE_GATE_NOT_MET", history.FailureReason);
        var row = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Null(row.JudgementEvidenceKind);
    }

    [Fact]
    public async Task EvidenceMustBeAttachedBeforeCommitToCountAsArchived()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var plan = Plan(mapping, "2");
        var runRecord = fixture.Record(plan, sample.Observation!.Signal.DbcAsset);
        var evidence = sample.Observation!.Evidence;
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts, evidence);
        var done = await new RealTestRecordSession(
            runRecord, fixture.Writer, fixture.Reports, finalizer)
            .ExecuteAsync(new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, done.Result.Verdict);
        Assert.Equal(1, finalizer.Calls);
        var reportJson = await File.ReadAllTextAsync(done.Reports.JsonPath);
        Assert.Contains("\"evidenceArchiveIncomplete\": false", reportJson);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(runRecord.RunId);
        Assert.Equal(RecordPersistenceState.Committed, history!.Persistence);
        Assert.True(history.TerminalState == "Completed" && history.Verdict == Verdict.Pass,
            await DirectProofDiagnostics(fixture, runRecord.RunId, done.Result.Facts));
        var onlyJudgement = Assert.Single(await fixture.Database.ReadStepFactsAsync(runRecord.RunId));
        Assert.Equal("DirectDbcSignal", onlyJudgement.JudgementEvidenceKind);
        Assert.Contains("DirectDbcSignal", reportJson);
    }

    [Fact]
    public async Task LogicalSignalMappingUsesTheCurrentFrozenProjectDbc()
    {
        using var fixture = new Fixture();
        var (current, sample) = Signal(6);
        // Production TEST binds a logical CAN signal, while the ECU project
        // owns the single active DBC and its revision/hash.
        var authored = new TestTargetMapping(current.Name, current.Kind,
            default, 0, "", current.Role, current.CanId,
            SignalName: current.SignalName, Unit: current.Unit);
        var plan = Plan(authored, "6");
        var observed = sample.Observation!;
        var record = fixture.Record(plan, observed.Signal.DbcAsset);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            observed.Evidence);
        var result = await new RealTestRecordSession(
            record, fixture.Writer, fixture.Reports, finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);

        Assert.Equal(RealTestVerdict.Passed, result.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.True(history!.Verdict == Verdict.Pass,
            await DirectProofDiagnostics(fixture, record.RunId, result.Result.Facts));
        var step = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Equal("DirectDbcSignal", step.JudgementEvidenceKind);
        Assert.Equal(observed.Signal.DbcAsset.Id.Value, step.SignalProvenance!.DbcAssetId);
    }

    [Fact]
    public async Task RealSignalFromDbcNotPinnedInThisProjectCannotProvePass()
    {
        using var fixture = new Fixture();
        var (current, sample) = Signal(6);
        var authored = new TestTargetMapping(current.Name, current.Kind,
            default, 0, "", current.Role, current.CanId,
            SignalName: current.SignalName, Unit: current.Unit);
        var plan = Plan(authored, "6");
        var observed = sample.Observation!;
        var wrongPin = new AssetRef(observed.Signal.DbcAsset.Id,
            observed.Signal.DbcAsset.Revision,
            RevisionFingerprint.FromSha256(new string('e', 64)));
        var record = fixture.Record(plan, wrongPin);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            observed.Evidence);
        var result = await new RealTestRecordSession(
            record, fixture.Writer, fixture.Reports, finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);

        Assert.Equal(RealTestVerdict.Passed, result.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal(Verdict.Inconclusive, history!.Verdict);
        var step = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Null(step.JudgementEvidenceKind);
    }

    private static PreparedTestPlan WaveCheckPlan()
    {
        // A normal action marks the wave sampling interval. The waveform
        // judgement uses the same authored TEST model as production.
        var start = StepNode.Create("Wait", "Motor action start")
            .WithProperty("milliseconds", "1");
        var check = StepNode.Create("WaveCheck", "Motor current comparison")
            .WithProperty("standardId", Guid.NewGuid().ToString("D"))
            .WithProperty("startStepId", start.Id.ToString())
            .WithProperty("tolerances",
                System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, double>
                {
                    [Guid.NewGuid().ToString("D")] = 0.5
                }))
            .WithProperty("fixedOffsetMs", "0");
        var document = TestDocument.Create("WaveCheck contract") with
        {
            Phases = TestDocument.Create("empty").Phases.SetItem(TestPhase.Test,
                ImmutableArray.Create(start, check))
        };
        var plan = new PlanCompiler().Prepare(document, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        return plan;
    }

    [Theory]
    [InlineData(1, "Pass")]
    [InlineData(2, "Pass")]
    [InlineData(1, "Fail")]
    [InlineData(2, "Fail")]
    public async Task WaveCheckAllArchivedChannelPairsProveTheWholeCase(int channelCount, string verdict)
    {
        using var fixture = new Fixture();
        var plan = WaveCheckPlan();
        var refs = Enumerable.Range(0, channelCount * 2)
            .Select(_ => EvidenceRef.New()).ToArray();
        var result = new TestWaveResult(true, verdict, verdict,
            string.Join(",", refs.Select(x => x.Value.ToString("D"))), "UNIT_TEST_WAVE");
        var record = fixture.Record(plan);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            refs[0], additionalEvidence: refs.Skip(1).ToArray());
        var completed = await new RealTestRecordSession(
            record, fixture.Writer, fixture.Reports, finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(Signal(0).Sample),
                    new Actions(), new Waves(result)), plan, fixture.ReportFolder);

        Assert.Equal(verdict == "Pass" ? RealTestVerdict.Passed : RealTestVerdict.Failed,
            completed.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal(verdict == "Pass" ? Verdict.Pass : Verdict.Fail, history!.Verdict);
        var judgement = Assert.Single((await fixture.Database.ReadStepFactsAsync(record.RunId))
            .Where(row => row.JudgementEvidenceKind == "WaveCheckPendingArchive"));
        Assert.Equal(channelCount * 2, judgement.Evidence.Length);
    }

    [Fact]
    public async Task PassingDbcSignalCannotMaskWaveCheckWithNoWaveProof()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(6);
        var direct = StepNode.Create("AssertSignal", "ECU state")
            .WithProperty("target", mapping.Name)
            .WithProperty("operator", "==")
            .WithProperty("expected", "6")
            .WithProperty("timeoutMs", "30");
        var original = WaveCheckPlan().RestoreDocument();
        var doc = original with
        {
            Mappings = ImmutableArray.Create(mapping),
            Phases = original.Phases.SetItem(TestPhase.Test,
                original.Get(TestPhase.Test).Insert(0, direct))
        };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan, sample.Observation!.Signal.DbcAsset);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence);
        // Even if capture bookkeeping says it is healthy, a wave judgement
        // without its OWN capture/comparison pair must not inherit the direct
        // CAN assertion's proof.
        var wave = new TestWaveResult(true, "Pass", "Pass", null,
            "SYNTHETIC_MISSING_WAVE_PROOF");
        var done = await new RealTestRecordSession(record, fixture.Writer,
            fixture.Reports, finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(sample), new Actions(),
                    new Waves(wave)), plan, fixture.ReportFolder);

        Assert.Equal(RealTestVerdict.Passed, done.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal(Verdict.Inconclusive, history!.Verdict);
        Assert.Equal("EVIDENCE_GATE_NOT_MET", history.FailureReason);
        var rows = await fixture.Database.ReadStepFactsAsync(record.RunId);
        var directProofs = rows.Where(x =>
            x.JudgementEvidenceKind == "DirectDbcSignal").ToArray();
        Assert.True(directProofs.Length == 1,
            "Expected exactly one direct signal proof, found " + directProofs.Length +
            Environment.NewLine + await DirectProofDiagnostics(
                fixture, record.RunId, done.Result.Facts));
        Assert.Single(rows.Where(x => x.Actual == "Pass" &&
            x.JudgementEvidenceKind is null));
    }

    [Fact]
    public async Task WaveCheckMissingOneChannelArchiveCannotProveCasePass()
    {
        using var fixture = new Fixture();
        var plan = WaveCheckPlan();
        var refs = Enumerable.Range(0, 4).Select(_ => EvidenceRef.New()).ToArray();
        var result = new TestWaveResult(true, "Pass", "Pass",
            string.Join(",", refs.Select(x => x.Value.ToString("D"))), "UNIT_TEST_WAVE");
        var record = fixture.Record(plan);
        // Three of four evidence objects archived: this cannot be called PASS.
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            refs[0], additionalEvidence: refs.Skip(1).Take(2).ToArray());
        var completed = await new RealTestRecordSession(
            record, fixture.Writer, fixture.Reports, finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(Signal(0).Sample),
                    new Actions(), new Waves(result)), plan, fixture.ReportFolder);

        Assert.Equal(RealTestVerdict.Passed, completed.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal(Verdict.Inconclusive, history!.Verdict);
        Assert.Equal("EVIDENCE_GATE_NOT_MET", history.FailureReason);
    }

    [Fact]
    public async Task FailedEvidenceFinalizationCannotCommitAConfirmedPass()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var plan = Plan(mapping, "2");
        var record = fixture.Record(plan);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence, reject: true);
        await Assert.ThrowsAsync<IOException>(() =>
            new RealTestRecordSession(record, fixture.Writer, fixture.Reports, finalizer)
                .ExecuteAsync(new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                    plan, fixture.ReportFolder));
        Assert.Equal(1, finalizer.Calls);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotNull(history);
        Assert.Equal(RecordPersistenceState.Committed, history.Persistence);
        Assert.Equal("Unknown", history.TerminalState);
        Assert.Equal(Verdict.Error, history.Verdict);
        Assert.True(File.Exists(Path.Combine(fixture.ReportFolder,
            record.RunId.Value.ToString("N") + ".html")));
    }

    [Theory]
    [InlineData(TestSignalStatus.Timeout)]
    [InlineData(TestSignalStatus.Disconnected)]
    [InlineData(TestSignalStatus.DecodeError)]
    public async Task MissingOrDisconnectedSignalCannotCommitPassAndRetainsQuality(
        TestSignalStatus failure)
    {
        using var fixture = new Fixture();
        var (mapping, _) = Signal(null);
        var plan = Plan(mapping, "2");
        var record = fixture.Record(plan);
        var completed = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports)
            .ExecuteAsync(new RealRunCoordinator(
                new Signals(new TestSignalResult(failure, null, "REAL_SAMPLE_NOT_AVAILABLE")),
                new Actions(), new Waves()), plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Inconclusive, completed.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotNull(history);
        Assert.Equal("Unknown", history.TerminalState);
        Assert.Equal(Verdict.Inconclusive, history.Verdict);
        var fact = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Equal("NoData", fact.Disposition);
        Assert.Equal("NO_DATA", fact.FailureCode);
        Assert.Equal(failure.ToString(), fact.SignalStatus);
        Assert.Null(fact.SignalProvenance);
        Assert.Empty(fact.Evidence);
        var json = await File.ReadAllTextAsync(completed.Reports.JsonPath);
        Assert.Contains(failure.ToString(), json);
    }


    [Fact]
    public async Task UnarchivedLiteralExpectCannotBePromotedToFormalEcuPass()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var doc = TestDocument.Create("LiteralOnly");
        var onlyLiteral = StepNode.Create("Expect").WithProperty("left", "1")
            .WithProperty("operator", "==").WithProperty("right", "1");
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            ImmutableArray.Create(onlyLiteral)) };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan);
        var run = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports)
            .ExecuteAsync(new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, run.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal(RunState.Unknown.ToString(), history!.TerminalState);
        Assert.Equal(Verdict.Inconclusive, history.Verdict);
        Assert.Equal("EVIDENCE_GATE_NOT_MET", history.FailureReason);
    }

    [Fact]
    public async Task DroppedRawEvidencePreventsFormalPassEvenWhenSourceSignalMatches()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var plan = Plan(mapping, "2");
        var record = fixture.Record(plan);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence, dropped: 1);
        var result = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports,
            finalizer).ExecuteAsync(new RealRunCoordinator(new Signals(sample),
                new Actions(), new Waves()), plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, result.Result.Verdict);
        var stored = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal("Unknown", stored!.TerminalState);
        Assert.Equal(Verdict.Inconclusive, stored.Verdict);
        var facts = await fixture.Database.ReadFactsAsync(new RecordQuery(record.RunId, 100));
        Assert.Contains(facts, fact =>
            fact.Description.StartsWith("EVIDENCE_GATE_NOT_MET", StringComparison.Ordinal));
    }

    [Fact]
    public void FrozenTestCaseReportMetadataRoundTripsWithLegacyDefault()
    {
        var original = TestDocument.Create("Test-Case") with
        {
            ReportSettings = new TestReportSettings("电控测试报告", "EPB-01", "校验驻车状态")
        };
        var data = TestDocumentCodec.Serialize(original);
        var restored = TestDocumentCodec.Deserialize(data);
        Assert.Equal(original.ReportSettings, restored.ReportSettings);
        var document = System.Text.Json.Nodes.JsonNode.Parse(data)!.AsObject();
        Assert.True(document.Remove("ReportSettings"));
        var legacy = TestDocumentCodec.Deserialize(document.ToJsonString());
        Assert.Equal(TestReportSettings.Default, legacy.ReportSettings);
    }

    [Fact]
    public async Task ReportUsesFrozenCaseMetadataAndSameCaseAttemptAcrossOccurrences()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var check = StepNode.Create("AssertSignal")
            .WithProperty("target", mapping.Name)
            .WithProperty("operator", "==")
            .WithProperty("expected", "2")
            .WithProperty("timeoutMs", "30");
        var loop = StepNode.Create("Loop").WithProperty("count", "2")
            .WithSlot("body", check);
        var original = TestDocument.Create("冻结前名称") with
        {
            Mappings = ImmutableArray.Create(mapping),
            ReportSettings = new TestReportSettings(
                "驻车功能测试报告", "EPB-CASE-01", "验证驻车信号正确响应")
        };
        var doc = original with { Phases = original.Phases.SetItem(
            TestPhase.Test, ImmutableArray.Create(loop)) };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan);
        var session = new RealTestRecordSession(record, fixture.Writer, fixture.Reports,
            new EvidenceFinalizer(fixture.Writer, fixture.Artifacts, sample.Observation!.Evidence));
        var done = await session.ExecuteAsync(
            new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
            plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, done.Result.Verdict);
        var rows = (await fixture.Database.ReadStepFactsAsync(record.RunId))
            .Where(x => x.Step == check.Id).ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, x => Assert.Equal(session.CaseAttemptId, x.CaseAttemptId!.Value));
        var json = await File.ReadAllTextAsync(done.Reports.JsonPath);
        using (var document = System.Text.Json.JsonDocument.Parse(json))
        {
            Assert.Equal(2, document.RootElement.GetProperty("schema").GetInt32());
            var captureHealth = document.RootElement.GetProperty("captureHealth");
            Assert.True(captureHealth.GetProperty("recordingComplete").GetBoolean());
            Assert.Equal(0, captureHealth.GetProperty("droppedEvents").GetInt64());
            var testCase = document.RootElement.GetProperty("testCase");
            Assert.Equal("EPB-CASE-01", testCase.GetProperty("caseNumber").GetString());
            Assert.Equal("驻车功能测试报告", testCase.GetProperty("reportTitle").GetString());
            Assert.Equal("验证驻车信号正确响应", testCase.GetProperty("description").GetString());
            Assert.Equal(session.CaseAttemptId.ToString("D"),
                testCase.GetProperty("caseAttemptId").GetString());
            var stepFacts = document.RootElement.GetProperty("stepFacts");
            var signalFacts = stepFacts.EnumerateArray().Where(row =>
                row.GetProperty("signalProvenance").ValueKind ==
                    System.Text.Json.JsonValueKind.Object).ToArray();
            Assert.Equal(2, signalFacts.Length);
            foreach (var signalFact in signalFacts)
            {
                var provenance = signalFact.GetProperty("signalProvenance");
                Assert.Equal(sample.Observation!.Signal.DbcAsset.Id.Value.ToString("D"),
                    provenance.GetProperty("dbcAssetId").GetString());
                Assert.Equal(sample.Observation.Signal.SignalName,
                    provenance.GetProperty("signalName").GetString());
            }
        }
        var html = await File.ReadAllTextAsync(done.Reports.HtmlPath);
        Assert.Contains("驻车功能测试报告", html);
        Assert.Contains("EPB-CASE-01", html);
        Assert.Contains("验证驻车信号正确响应", html);
    }

    [Fact]
    public void LegacyProgramWithNoReportSettingsKeepsCanonicalSerialization()
    {
        var previous = TestDocument.Create("旧测试程序");
        var unchanged = TestDocumentCodec.Serialize(previous);
        Assert.DoesNotContain("ReportSettings", unchanged);
        Assert.Equal(unchanged, TestDocumentCodec.Serialize(
            TestDocumentCodec.Deserialize(unchanged)));
    }

    private static PreparedTestPlan ReadAndExpectPlan(TestTargetMapping mapping, string left)
    {
        var read = StepNode.Create("Read")
            .WithProperty("target", mapping.Name)
            .WithProperty("variable", "observed")
            .WithProperty("mode", "Latest")
            .WithProperty("timeoutMs", "100")
            .WithProperty("maxAgeMs", "100");
        var expect = StepNode.Create("Expect")
            .WithProperty("left", left)
            .WithProperty("operator", "==")
            .WithProperty("right", left == "$observed" ? "2" : "1");
        var doc = TestDocument.Create("B-01 synthetic mixed proof") with
        {
            Mappings = ImmutableArray.Create(mapping)
        };
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            ImmutableArray.Create(read, expect)) };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        return plan;
    }

    [Theory]
    [InlineData("1")]
    [InlineData("$observed")]
    public async Task UnrelatedValidReadDoesNotProveAnExpectJudgement(string operand)
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var plan = ReadAndExpectPlan(mapping, operand);
        var record = fixture.Record(plan);
        // Synthetic byte attachment deliberately makes the *old* global Any()
        // pass. Only the actual deciding occurrence must count after B-01.
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence);
        var done = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports,
            finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, done.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotNull(history);
        Assert.Equal("Unknown", history.TerminalState);
        Assert.Equal(Verdict.Inconclusive, history.Verdict);
        Assert.Equal("EVIDENCE_GATE_NOT_MET", history.FailureReason);
        var facts = await fixture.Database.ReadStepFactsAsync(record.RunId);
        Assert.Equal(2, facts.Length);
        Assert.Contains(facts, f => f.SignalStatus == "Valid" &&
            f.Evidence.Length == 1 && f.JudgementEvidenceKind is null);
        Assert.Contains(facts, f => f.Disposition == "Completed" &&
            f.Evidence.IsEmpty && f.JudgementEvidenceKind is null);
        var json = await File.ReadAllTextAsync(done.Reports.JsonPath);
        Assert.Contains("EVIDENCE_GATE_NOT_MET", json);
        Assert.DoesNotContain("DirectDbcSignal", json);
    }

    [Fact]
    public async Task DirectAssertSignalDoesNotLaunderAdditionalLiteralExpect()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var direct = StepNode.Create("AssertSignal")
            .WithProperty("target", mapping.Name)
            .WithProperty("operator", "==")
            .WithProperty("expected", "2")
            .WithProperty("timeoutMs", "100");
        var unrelated = StepNode.Create("Expect")
            .WithProperty("left", "1").WithProperty("operator", "==")
            .WithProperty("right", "1");
        var doc = TestDocument.Create("B-01 all assertions must be causal") with
        {
            Mappings = ImmutableArray.Create(mapping)
        };
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            ImmutableArray.Create(direct, unrelated)) };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan, sample.Observation!.Signal.DbcAsset);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence);
        var done = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports,
            finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, done.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.Equal("Unknown", history!.TerminalState);
        Assert.Equal(Verdict.Inconclusive, history.Verdict);
        var rows = await fixture.Database.ReadStepFactsAsync(record.RunId);
        Assert.True(rows.Any(f => f.Step == direct.Id &&
            f.JudgementEvidenceKind == "DirectDbcSignal"),
            await DirectProofDiagnostics(fixture, record.RunId, done.Result.Facts));
        Assert.Contains(rows, f => f.Step == unrelated.Id &&
            f.JudgementEvidenceKind is null);
    }

    [Fact]
    public async Task DirectWaitUntilIsEligibleWithItsOwnPinnedSignalAndArchivedEvidence()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var waiting = StepNode.Create("WaitUntil")
            .WithProperty("target", mapping.Name)
            .WithProperty("variable", "observed")
            .WithProperty("operator", "==")
            .WithProperty("expected", "2")
            .WithProperty("timeoutMs", "100");
        var doc = TestDocument.Create("DirectWaitUntil") with
        {
            Mappings = ImmutableArray.Create(mapping)
        };
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test,
            ImmutableArray.Create(waiting)) };
        var plan = new PlanCompiler().Prepare(doc, allowRealOperations: true);
        Assert.Empty(plan.Diagnostics);
        var record = fixture.Record(plan, sample.Observation!.Signal.DbcAsset);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            sample.Observation!.Evidence);
        var done = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports,
            finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(sample), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Passed, done.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.True(history!.TerminalState == "Completed" && history.Verdict == Verdict.Pass,
            await DirectProofDiagnostics(fixture, record.RunId, done.Result.Facts));
        var row = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Equal(waiting.Id, row.Step);
        Assert.Equal("DirectDbcSignal", row.JudgementEvidenceKind);
        Assert.Single(row.Evidence);
        Assert.Equal(sample.Observation.Evidence, row.Evidence[0]);
    }

    [Fact]
    public async Task MismatchedDbcSignalCanNeverBecomeCausalProof()
    {
        using var fixture = new Fixture();
        var (mapping, sample) = Signal(2);
        var bad = sample.Observation! with
        {
            Signal = sample.Observation!.Signal with { FrameId = 0x456 }
        };
        var wrong = new TestSignalResult(TestSignalStatus.Valid, bad,
            "SYNTHETIC_WRONG_FRAME");
        var plan = Plan(mapping, "2");
        var record = fixture.Record(plan);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            bad.Evidence);
        var done = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports,
            finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(wrong), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.Equal(RealTestVerdict.Inconclusive, done.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotEqual(Verdict.Pass, history!.Verdict);
        var row = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Null(row.JudgementEvidenceKind);
        Assert.Equal("DBC_SNAPSHOT_MISMATCH", row.FailureCode);
    }


    [Fact]
    public async Task LostCanFramesCannotBeMarkedAsCausalJudgementOrFormalPass()
    {
        using var fixture = new Fixture();
        var (mapping, valid) = Signal(2);
        var lost = valid with
        {
            Status = TestSignalStatus.LostFrames,
            Observation = valid.Observation! with { HasGap = true }
        };
        var plan = Plan(mapping, "2");
        var record = fixture.Record(plan);
        var finalizer = new EvidenceFinalizer(fixture.Writer, fixture.Artifacts,
            lost.Observation!.Evidence);
        var done = await new RealTestRecordSession(record, fixture.Writer, fixture.Reports,
            finalizer).ExecuteAsync(
                new RealRunCoordinator(new Signals(lost), new Actions(), new Waves()),
                plan, fixture.ReportFolder);
        Assert.NotEqual(RealTestVerdict.Passed, done.Result.Verdict);
        var history = await new RunHistoryQuery(fixture.Database).FindByRunAsync(record.RunId);
        Assert.NotEqual(Verdict.Pass, history!.Verdict);
        var row = Assert.Single(await fixture.Database.ReadStepFactsAsync(record.RunId));
        Assert.Null(row.JudgementEvidenceKind);
        Assert.Equal("LostFrames", row.SignalStatus);
        Assert.True(row.Disposition is "InvalidData" or "NoData");
    }

    private static async Task<string> DirectProofDiagnostics(Fixture fixture, RunId run,
        IReadOnlyList<RealStepFact> executed)
    {
        var facts = await fixture.Database.ReadFactsAsync(new RecordQuery(run, 100));
        var steps = await fixture.Database.ReadStepFactsAsync(run);
        var gate = facts.FirstOrDefault(x => x.Description.StartsWith(
            "EVIDENCE_GATE_NOT_MET", StringComparison.Ordinal))?.Description ??
            "No evidence-gate fact.";
        return "Evidence gate: " + gate + Environment.NewLine +
            "Executed: " + string.Join(Environment.NewLine, executed.Select(x => x.ToString())) +
            Environment.NewLine + "Persisted: " +
            string.Join(Environment.NewLine, steps.Select(x => x.ToString()));
    }

}
