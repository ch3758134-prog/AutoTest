using AutoTest.Desktop.Hardware;
using System.IO;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Application.TestRecord;
using AutoTest.Application.TestAuthoring;
using AutoTest.Records.Exports;
using AutoTest.Records.Model;
using AutoTest.Records.Storage;
using AutoTest.Records.Operator;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Testing;

/// <summary>
/// Single station execution entry. The source TEST file is the only authored program.
/// No mock fallback. Real writes are permitted only after an operator enters the
/// exact fingerprint confirmation for this prepared TEST snapshot.
/// </summary>
public sealed partial class RealTestWorkbenchService
{
    private readonly HardwareConnectionService _hardware;
    private readonly ProjectWorkspaceService _projects;
    private readonly LiveDbcSignalService _signals;
    private readonly TestAuthoringUseCases _authoring;
    private readonly SemaphoreSlim _station = new(1, 1);
    private RealRunCoordinator? _running;
    private ProjectExecutionSession? _projectSession;

    public RealTestWorkbenchService(HardwareConnectionService hardware,
        ProjectWorkspaceService projects, LiveDbcSignalService signals,
        TestAuthoringUseCases authoring)
    {
        _hardware = hardware;
        _projects = projects;
        _signals = signals;
        _authoring = authoring ?? throw new ArgumentNullException(nameof(authoring));
    }

    public bool IsRunning => _projectSession is not null || (_running?.IsRunning ?? false);
    public bool IsHardwareConnected => _hardware.IsConnected;
    public string KeyRequestStatus => _hardware.KeyRequestStatus;
    public long ConnectedStationEpoch => _hardware.CurrentStationEpoch;
    public event Action<RealStepFact>? StepReported;
    public event Action<StepId, string, TestPhase>? StepBegan;
    public event Action<StepId, string, TestPhase>? EngineeringStepPaused;
    /// <summary>Developer TEST observations, never formal production release results.</summary>
    public event Action<TestDocumentId, string>? DevelopmentRunStarted;
    public event Action<TestDocumentId, RealRunResult>? DevelopmentRunCompleted;
    public event Action<TestDocumentId, string>? DevelopmentRunFailed;

    public PreparedTestPlan Prepare(TestDocument document,
        IReadOnlyCollection<string>? inheritedVariables = null,
        OpenProjectContext? runProject = null) =>
        // Runtime uses this execution's frozen project snapshot and current
        // engineering DBC. A TEST step does not pin an independent DBC revision.
        _authoring.PrepareForExecution(
            // Canonical TEST data is expanded only after every called public
            // flow SHA/revision has been checked, never by an interpreter
            // performing mutable resource lookup during physical writes.
            document.Walk().Any(x => x.Type == "CallPublicFlow" &&
                                      StepExecutionPolicy.IsEnabled(x))
                ? PublicFlowRuntimeExpander.Expand(
                    runProject ?? _projects.Current ??
                        throw new InvalidOperationException(
                            "调用公共流程前必须打开有效 ECU 工程。"), document)
                : document,
            inheritedVariables);

    public static bool HasPhysicalWrites(TestDocument document) =>
        TestRunStepScope.RequiresPhysicalWrite(document);

    public async Task ValidateWaveStandardsAsync(TestDocument document,
        CancellationToken ct = default)
    {
        var standardIds = WaveCheckScope.Bindings(document)
            .Select(x => x.StandardId).Distinct().ToArray();
        if (standardIds.Length == 0) return;
        var wave = new ConfiguredWavePort(_projects, _signals);
        _ = await wave.FreezeStandardsAsync(standardIds, ct);
    }

    public static string ExpectedApproval(PreparedTestPlan plan) =>
        "AUTHORIZE TEST RUN " + plan.Fingerprint;

    public Task<RealRunResult> ExecuteAsync(TestDocument document, string confirmation,
        CancellationToken ct) => ExecuteAsync(document, confirmation, "", ct);

    public async Task<RealRunResult> ExecuteAsync(TestDocument document, string confirmation,
        string dutIdentity = "", CancellationToken ct = default,
        bool isolatedStep = false, ProjectExecutionSession? projectSession = null,
        bool enableEngineeringBreakpoints = false, StepId? pauseAtStep = null,
        Action<RealStepFact>? onStep = null)
    {
        bool ownsStation = projectSession is null;
        if (ownsStation && !await _station.WaitAsync(0, ct))
            throw new InvalidOperationException("Another test is already running.");
        ConfiguredStationActionPort? actions = null;
        RealRunEvidenceRecorder? evidence = null;
        var startedReporting = false;
        RealRunResult? completedResult = null;
        Exception? originalFailure = null;
        try
        {
            var openingEpoch = _hardware.CurrentStationEpoch;
            if (!_hardware.IsConnected || openingEpoch <= 0)
                throw new InvalidOperationException("真实测试要求 USB 主控已经连接并建立有效会话。");
            _hardware.RequireConfiguredEcuCanBitrate();
            var plan = Prepare(document, projectSession?.GuaranteedVariables,
                projectSession?.Project);
            projectSession?.ValidateCase(document, plan.Fingerprint, openingEpoch);
            if (!plan.Diagnostics.IsEmpty)
                throw new InvalidOperationException(string.Join(Environment.NewLine, plan.Diagnostics));
            document = plan.RestoreDocument();
            // An unused or disabled mapping must not widen a physical CAN lease
            // or break the run because its unrelated historical asset is stale.
            var recordRoot = projectSession?.RecordRoot ??
                InspectionOutputStorage.EngineeringRoot;
            var wave = new ConfiguredWavePort(_projects, _signals,
                projectSession?.Project, recordRoot);
            var standardSignalMappings = await wave.FreezeStandardsAsync(
                WaveCheckScope.Bindings(document).Select(x => x.StandardId), ct);
            var mappings = TestRunStepScope.RequiredMappings(document)
                .Concat(standardSignalMappings).Distinct().ToArray();
            // TEST steps refer to objects in the frozen ECU project resources.
            // Freeze all destructive resources before the first hardware write.
            var project = projectSession?.Project ?? _projects.Current ??
                throw new InvalidOperationException("请先打开 ECU 工程。");
            if (dutIdentity.Length > 0 &&
                (string.IsNullOrWhiteSpace(dutIdentity) ||
                 dutIdentity != dutIdentity.Trim() || dutIdentity.Length > 256 ||
                 dutIdentity.Any(char.IsControl)))
                throw new InvalidDataException("ECU 编号如填写，必须是不含控制字符且无首尾空格的真实编号。");
            // All TEST evidence in this run is pinned to one selected destination.
            // Standalone engineering and continuous project runs must never write
            // an independent hidden test-records directory into ECU project data.
            InspectionOutputStorage.EnsureWritable(
                Path.Combine(recordRoot, "test-records"));
            InspectionOutputStorage.EnsureWritable(
                InspectionOutputStorage.WaveEvidenceDirectory(recordRoot));
            // Verify the current project's actual DBC and signal existence
            // before physical activity. Do not compare per-step file generations.
            if (ownsStation)
            {
                var mappingValidation =
                    new AutomaticTestResourceContract.MappingValidationScope(project);
                foreach (var mapping in mappings)
                {
                    try
                    {
                        await mappingValidation.ValidateAsync(mapping, ct)
                            .ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is InvalidDataException or
                        IOException or ArgumentException or ProjectDataException or
                        FormatException or NotSupportedException)
                    {
                        throw new InvalidDataException(
                            "TEST 运行前资源检查失败：「" + mapping.Name +
                            "」：" + error.Message +
                            "。请在 TEST 编辑器中核对该步骤绑定的当前工程资源。",
                            error);
                    }
                }
            }
            // Keep the union DBC observation binding alive for the full group.
            // Rebinding per case would drop continuous signal subscriptions.
            if (ownsStation) await _signals.BindAsync(mappings, ct);
            actions = projectSession?.Actions ??
                new ConfiguredStationActionPort(_hardware, _projects);
            if (ownsStation)
            {
                await actions.PrepareAsync(mappings, ct);
                actions.ValidateRunSteps(document);
            }
            await wave.FreezeProfileReferencesAsync(mappings, ct);
            projectSession?.RequirePinnedWaveReferences(
                wave.PinnedReferenceAssets);
            if (!_hardware.IsConnected ||
                _hardware.CurrentStationEpoch != openingEpoch)
                throw new IOException("测试预检期间主控会话已切换；拒绝使用旧授权执行。");
            if (ownsStation && HasPhysicalWrites(document))
                await actions.AuthorizeAsync(plan.Fingerprint, confirmation, mappings,
                    document, ct);
            if (!_hardware.IsConnected ||
                _hardware.CurrentStationEpoch != openingEpoch)
                throw new IOException("测试授权期间 USB 会话已改变；中止运行并清理。");
            // The WAVE references were already fixed and checked before
            // the first authorized physical step.
            // Subscribe to physical evidence before TEST operations begin.
            evidence = new RealRunEvidenceRecorder(_hardware, _signals);
            var run = new RealRunCoordinator(_signals, actions, wave);
            run.StepStarted += (step, name, phase) =>
            {
                try { StepBegan?.Invoke(step, name, phase); }
                catch { /* Observer errors must never stop physical TEST. */ }
            };
            run.StepCompleted += fact =>
            {
                try { onStep?.Invoke(fact); } catch { /* Scoped display cannot alter execution. */ }
                try { StepReported?.Invoke(fact); }
                catch { /* Operator visualization must never break evidence or hardware cleanup. */ }
            };
            if (enableEngineeringBreakpoints && ownsStation && !isolatedStep)
                run.StepPaused += (step, name, phase) =>
                {
                    try { EngineeringStepPaused?.Invoke(step, name, phase); }
                    catch { /* Only explicit engineering controls may resume. */ }
                };
            _running = run;
            // The reviewed RECORD service starts a durable RunRecord before TEST
            // steps; only it can publish a final PASS after checking raw archives.
            var db = new RecordDatabase(Path.Combine(recordRoot,
                "test-records", "r1-records.sqlite"));
            await db.MigrateAsync(ct);
            var writer = new RunRecordWriter(db);
            var artifacts = new ArtifactRepository(Path.Combine(recordRoot,
                "test-records", "artifacts"));
            var reports = new RunReportExporter(db, artifacts);
            var record = FreezeActualRunIdentity(project, plan.Fingerprint, dutIdentity,
                isolatedStep, projectSession?.IsProduction == true,
                projectSession?.ScannerMarker);
            // The actual immutable wave capture/comparison bytes must carry
            // the same RunId as the authoritative RECORD, not just a later
            // StepFact reference that might be mis-associated during export.
            wave.BindActualRun(record.RunId);
            var capture = new RecordedRealRunEvidenceFinalizer(evidence, writer,
                artifacts, recordRoot);
            var session = new RealTestRecordSession(record, writer, reports, capture);
            if (!_hardware.IsConnected ||
                _hardware.CurrentStationEpoch != openingEpoch)
                throw new IOException("RUN RECORD 建立前设备会话改变；拒绝启动 DUT 步骤。");
            startedReporting = true;
            try { DevelopmentRunStarted?.Invoke(document.Id, document.Name); }
            catch { /* UI observer cannot veto execution after authorization. */ }
            var finished = await session.ExecuteAsync(run, plan,
                Path.Combine(recordRoot, "test-records", "reports"), ct,
                retainProjectActuation: projectSession is not null,
                projectVariables: projectSession?.SharedVariables,
                enableEngineeringBreakpoints: enableEngineeringBreakpoints &&
                    ownsStation && !isolatedStep,
                pauseAtStep: ownsStation && !isolatedStep ? pauseAtStep : null);
            var summary = await reports.ExportSummaryAsync(finished.Result.Run, ct);
            var formalVerdict = summary.Header.Verdict switch
            {
                Verdict.Pass => RealTestVerdict.Passed,
                Verdict.Fail => RealTestVerdict.Failed,
                Verdict.Error => RealTestVerdict.Error,
                _ => RealTestVerdict.Inconclusive
            };
            if (projectSession is not null &&
                finished.Result.Verdict == RealTestVerdict.CompletedNoAssertion &&
                formalVerdict == RealTestVerdict.Inconclusive &&
                string.Equals(summary.Header.TerminalState, nameof(RunState.Completed),
                    StringComparison.Ordinal))
                formalVerdict = RealTestVerdict.CompletedNoAssertion;
            var reported = finished.Result with
            {
                Verdict = formalVerdict,
                EvidencePath = finished.Reports.HtmlPath,
                RecordFailureReason = summary.Header.FailureReason,
                CaseAttemptId = session.CaseAttemptId
            };
            completedResult = reported;
        }
        catch (Exception error)
        {
            originalFailure = error;
            if (startedReporting)
            {
                try { DevelopmentRunFailed?.Invoke(document.Id, error.Message); }
                catch { /* Original TEST failure must be preserved. */ }
            }
            throw;
        }
        finally
        {
            _running = null;
            evidence?.Dispose();
            // Only standalone engineering runs revoke their own authorization.
            // A continuous project session retains its KEY/CAN/IGN state
            // across TEST cases and is cleaned by its project owner.
            if (ownsStation)
            {
                Exception? cleanupFailure = null;
                try
                {
                    if (actions is not null)
                    {
                        using var cleanup = new CancellationTokenSource(
                            TimeSpan.FromSeconds(6));
                        try { await actions.CleanupAsync(cleanup.Token); }
                        catch (Exception error) when (error is not
                            OutOfMemoryException and not AccessViolationException)
                        {
                            cleanupFailure = error;
                        }
                    }
                }
                finally { _station.Release(); }

                if (cleanupFailure is not null)
                {
                    if (originalFailure is not null)
                    {
                        // Keep the original physical/recording failure as the
                        // primary exception while still logging cleanup loss.
                        System.Diagnostics.Trace.TraceWarning(
                            "TEST authorization cleanup also failed: " +
                            cleanupFailure.Message);
                    }
                    else
                    {
                        const string reason =
                            "TEST 执行结束，但工位授权撤销未确认，不能按正常完成处理。";
                        if (startedReporting)
                        {
                            try { DevelopmentRunFailed?.Invoke(document.Id, reason); }
                            catch { /* Observer errors cannot conceal cleanup failure. */ }
                        }
                        throw new IOException(reason, cleanupFailure);
                    }
                }
            }
        }
        // Do not tell engineering that the case finished successfully before
        // the station fence is actually revoked (or the project retains it).
        var completed = completedResult ??
            throw new InvalidOperationException("TEST 执行未产生完整结果。");
        try { DevelopmentRunCompleted?.Invoke(document.Id, completed); }
        catch { /* UI observers do not decide RECORD or physical cleanup. */ }
        return completed;
    }

    private RunRecord FreezeActualRunIdentity(OpenProjectContext project,
        string planFingerprint, string dutIdentity, bool isolatedStep,
        bool productionRun, string? scannerMarker)
    {
        var assets = project.Definition.Assets.Select(a => a.ToReference())
            .ToImmutableArray();
        var projectSnapshot = new ProjectSnapshot(project.Definition.Id,
            new ProjectRevision(project.Definition.Revision),
            RevisionFingerprint.FromSha256(project.ManifestSha256),
            assets, project.Definition.SchemaVersion);

        // Fingerprint the CONFIGURED pin mapping, not an invented CAN channel.
        var wiring = RevisionFingerprint.FromBytes(Encoding.UTF8.GetBytes(
            "R1_STATION_ECU=" + StationCanWiring.DutConnectorPins + ":PORT" +
            StationCanWiring.DutPort + "_KEY=" + StationCanWiring.KeypadConnectorPins +
            ":PORT" + StationCanWiring.KeypadPort));
        // One fixed station hardware mapping; never depend on a TBC asset
        // selected in a different document or a previous project session.
        var benchRevision = wiring;
        var station = new StationProfile(
            StationId.Create(_hardware.ConnectedDeviceIdentity ??
                throw new InvalidOperationException("主控身份未确认，不能归档运行。")),
            new BusRoleMap(wiring, StationCanWiring.DutPort, StationCanWiring.KeypadPort),
            "AutoTest 固定工位", benchRevision);
        var snapshot = new RunSnapshot(RunId.New(), projectSnapshot, station,
            RevisionFingerprint.FromSha256(planFingerprint), assets);
        // Diagnostic runs with no DUT serial are deliberately tagged as
        // unbound; the reserved token is NOT an ECU ID and must never appear
        // as a verified scanner result or enter production statistics.
        var unboundDut = dutIdentity.Length == 0;
        var identity = unboundDut
            ? new SessionIdentity("DUT_NOT_IDENTIFIED_DIAGNOSTIC_ONLY",
                RevisionFingerprint.FromBytes("R1_DIAGNOSTIC_NO_DUT_BINDING"u8).Sha256,
                "UNBOUND_DIAGNOSTIC_NOT_A_REAL_DUT_ID")
            : new SessionIdentity(dutIdentity,
                productionRun && scannerMarker is not null
                    // RECORD stores an interpretation fingerprint as internal
                    // evidence; it is derived ONLY from the stable marker, not
                    // a package, firmware version or external approval rule.
                    ? RevisionFingerprint.FromBytes(
                        Encoding.UTF8.GetBytes("R1_FIXED_MARKER:" + scannerMarker)).Sha256
                    : RevisionFingerprint.FromBytes("R1_DEV_TYPED_IDENTITY_RULE_V1"u8).Sha256,
                productionRun ? "REAL_SERIAL_SCANNER_PROJECT_MATCH"
                    : "OPERATOR_OR_KEYBOARD_WEDGE_UNVERIFIED");
        var location = typeof(RealTestWorkbenchService).Assembly.Location;
        // Actual executable evidence is hashed from disk as a stream; an
        // arbitrarily large or substituted assembly must not be copied into
        // the process solely to create a TEST receipt.
        using var buildSource = File.Exists(location) ? File.OpenRead(location) : null;
        var build = buildSource is not null
            ? Convert.ToHexString(SHA256.HashData(buildSource))
            : typeof(RealTestWorkbenchService).Assembly.FullName ?? "HOST_BUILD_UNKNOWN";
        return RunRecord.CreateFromSnapshot(snapshot, identity,
            unboundDut || isolatedStep ? RecordRunMode.Diagnostic :
                productionRun ? RecordRunMode.Production : RecordRunMode.Development,
            DateTimeOffset.UtcNow, build);
    }

    public void RequestStop() => _running?.RequestStop();

    public void ContinueEngineering() 
    {
        if (_projectSession is not null)
            throw new InvalidOperationException("生产或整组 TEST 运行不可由编辑器解除暂停。");
        _running?.Resume();
    }

    public void StepEngineering()
    {
        if (_projectSession is not null)
            throw new InvalidOperationException("生产或整组 TEST 运行不可由编辑器单步执行。");
        _running?.Step();
    }

    public void SkipPausedEngineeringStep()
    {
        if (_projectSession is not null)
            throw new InvalidOperationException("生产或整组 TEST 运行不可由编辑器跳过步骤。");
        _running?.SkipPausedStep();
    }
}
