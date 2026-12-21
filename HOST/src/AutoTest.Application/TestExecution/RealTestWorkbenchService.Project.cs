using System.IO;
using System.Security.Cryptography;
using AutoTest.Application.Production;
using System.Text;
using System.Text.Json;
using AutoTest.Core;
using AutoTest.Contracts;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Records.Operator;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Preparation;
using AutoTest.Testing.Runtime;

namespace AutoTest.Desktop.Testing;

public sealed partial class RealTestWorkbenchService
{
    /// <summary>
    /// READ-ONLY preflight for all WAVE profile references, mandatory before
    /// the irreversible engineering FLASH and before the pneumatic outputs.
    /// A valid TEST step + file SHA is not sufficient if its reviewed waveform
    /// algorithm or named reference is missing/stale.
    /// </summary>
    public async Task VerifyProjectWaveProfilesBeforeHardwareAsync(
        IReadOnlyList<TestDocument> orderedCases, CancellationToken ct,
        OpenProjectContext? runProject = null)
    {
        var project = runProject ?? _projects.Current ??
            throw new InvalidOperationException("未打开完整 ECU 工程。");
        var mappingValidation =
            new AutomaticTestResourceContract.MappingValidationScope(project);
        var waveMappings = new HashSet<TestTargetMapping>();
        var waveStandards = new HashSet<Guid>();
        var upstreamVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in orderedCases)
        {
            ct.ThrowIfCancellationRequested();
            var plan = Prepare(source, upstreamVariables, project);
            if (!plan.Diagnostics.IsEmpty)
                throw new InvalidDataException("真实 TEST 执行前检查失败：" +
                    source.Name + " · " + string.Join("；", plan.Diagnostics));
            var preparedCase = plan.RestoreDocument();
            foreach (var standard in WaveCheckScope.Bindings(preparedCase))
                waveStandards.Add(standard.StandardId);
            foreach (var mapping in TestRunStepScope.RequiredMappings(
                         preparedCase).Where(x =>
                         x.Kind == TestTargetKind.WaveProfile))
            {
                await mappingValidation.ValidateAsync(mapping, ct)
                    .ConfigureAwait(false);
                waveMappings.Add(mapping);
            }
            // WAVE profile preflight happens before any physical fixture/FLASH.
            // It must use the same inherited TEST variables as resource
            // resolution and the real continuous project executor.
            upstreamVariables.UnionWith(
                TestVariableFlowValidator.GuaranteedAfter(
                    preparedCase, upstreamVariables));
        }
        if (waveMappings.Count != 0 || waveStandards.Count != 0)
        {
            var source = new ConfiguredWavePort(_projects, _signals, project);
            await source.FreezeProfileReferencesAsync(waveMappings.ToArray(), ct)
                .ConfigureAwait(false);
            _ = await source.FreezeStandardsAsync(waveStandards, ct)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Acquires ONE physical grant for the complete ordered project. The existing
    /// RealRunCoordinator and RealTestRecordSession execute each case independently.
    /// FLASH must already be completed by the caller under its separate grant.
    /// </summary>
    public async Task<ProjectExecutionSession> OpenProjectSessionAsync(
        IReadOnlyList<TestDocument> orderedCases, Guid projectRunId,
        string dutIdentity, CancellationToken ct = default,
        bool allowOrderedSubset = false, bool productionRun = false,
        string? scannerMarker = null, OpenProjectContext? runProject = null,
        string? outputDirectory = null,
        IReadOnlyList<ReferenceRef>? frozenWaveReferences = null,
        IReadOnlyList<Guid>? frozenProjectAssetIds = null)
    {
        if (projectRunId == Guid.Empty || orderedCases.Count == 0 ||
            !allowOrderedSubset && string.IsNullOrWhiteSpace(dutIdentity))
            throw new ArgumentException("整组运行需要项目运行号、DUT 编号和有序 TEST 用例。");
        // Check output before granting station authority or sending hardware IO.
        var recordRoot = Path.GetFullPath(outputDirectory ??
            (productionRun ? InspectionOutputStorage.ProductionRoot :
                InspectionOutputStorage.EngineeringRoot));
        InspectionOutputStorage.EnsureWritable(
            Path.Combine(recordRoot, "test-records"));
        InspectionOutputStorage.EnsureWritable(
            InspectionOutputStorage.WaveEvidenceDirectory(recordRoot));
        if (!await _station.WaitAsync(0, ct))
            throw new InvalidOperationException("工位正在由另一测试任务占用。");
        ConfiguredStationActionPort? actions = null;
        ProjectExecutionSession? pending = null;
        try
        {
            var project = runProject ?? _projects.Current ??
                throw new InvalidOperationException("ECU 工程尚未打开。");
            // 正式生产只能使用唯一固定格式，匹配号必须来自已经选定的工程。
            // 不能使用包含任意关键词的旧判断，否则可能烧录错误产品。
            if (productionRun)
                EcuProjectBarcodeMatch.RequireMatch(dutIdentity,
                    scannerMarker ?? "", project.Definition);
            var epoch = _hardware.CurrentStationEpoch;
            if (!_hardware.IsConnected || epoch <= 0)
                throw new IOException("整组 TEST 必须绑定已连接的真实主控 USB 会话。");
            _hardware.RequireConfiguredEcuCanBitrate();
            var pinned = new List<(TestDocumentId Id, string Sha)>();
            var executableCases = new List<TestDocument>();
            var inheritedVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // Local mapping aliases are NOT global resource identities.
            var maps = new HashSet<TestTargetMapping>();
            var batchValidation =
                new AutomaticTestResourceContract.MappingValidationScope(project);
            foreach (var source in orderedCases)
            {
                var plan = Prepare(source, inheritedVariables, project);
                if (!plan.Diagnostics.IsEmpty)
                    throw new InvalidDataException(source.Name + " 的运行前检查失败：" +
                        string.Join("；", plan.Diagnostics));
                var doc = plan.RestoreDocument();
                executableCases.Add(doc);
                // The project may intentionally invoke one TEST asset more than once;
                // separate CaseAttempt/RunIds still identify each invocation.
                pinned.Add((doc.Id, plan.Fingerprint));
                inheritedVariables.UnionWith(
                    TestVariableFlowValidator.GuaranteedAfter(doc, inheritedVariables));
                foreach (var mapping in TestRunStepScope.RequiredMappings(doc))
                {
                    // The development subset is authoritative only for THIS
                    // debugging scope. Check every selected DBC/wave dependency
                    // before opening the shared physical grant; an unrelated
                    // draft case need not participate in developer preflight.
                    await batchValidation.ValidateAsync(mapping, ct)
                        .ConfigureAwait(false);
                    maps.Add(mapping);
                }
            }
            var waveSource = new ConfiguredWavePort(_projects, _signals, project);
            var requiredStandards = executableCases.SelectMany(
                x => WaveCheckScope.Bindings(x)).Select(x => x.StandardId).Distinct();
            var waveformMappings = await waveSource.FreezeStandardsAsync(
                requiredStandards, ct);
            foreach (var mapping in waveformMappings)
            {
                await batchValidation.ValidateAsync(mapping, ct)
                    .ConfigureAwait(false);
                maps.Add(mapping);
            }
            var union = maps.ToArray();
            var frozenProjectAssets = productionRun
                ? AutomaticTestResourceContract.ResolveFrozenAssets(project,
                    frozenProjectAssetIds ?? throw new InvalidDataException(
                        "正式生产缺少扫码固定的 TEST 资源闭包。"))
                : Array.Empty<AssetEntry>();
            if (productionRun && !frozenProjectAssets.Any(asset =>
                asset.Kind == ProjectWorkspaceService.TestProjectKind))
                throw new InvalidDataException("正式生产的冻结资源缺少有序 TEST 项目。");
            if (productionRun)
                await AutomaticTestResourceContract.VerifyFrozenAssetsAsync(
                    project, frozenProjectAssets, ct).ConfigureAwait(false);
            await waveSource.FreezeProfileReferencesAsync(union, ct);
            var actualWavePins = waveSource.PinnedReferenceAssets;
            if (productionRun)
            {
                if (frozenWaveReferences is null ||
                    !SamePinnedWaveReferences(frozenWaveReferences, actualWavePins))
                    throw new InvalidDataException(
                        "当前工程波形标准已不同于本台扫码时固定的版本，不能执行 TEST。");
            }
            await _signals.BindAsync(union, ct, runProject);
            actions = new ConfiguredStationActionPort(_hardware, _projects, project);
            await actions.PrepareAsync(union, ct);
            foreach (var doc in executableCases) actions.ValidateRunSteps(doc);
            if (!_hardware.IsConnected || _hardware.CurrentStationEpoch != epoch)
                throw new IOException("整组准备期间主控 USB 连接代次发生变化。");

            var grantMaterial = "AUTOTEST_R1_PROJECT_SCOPE_V1\n" +
                projectRunId.ToString("N") + "\n" + project.Definition.Id.Value +
                "\n" + project.ManifestSha256 + "\n" + dutIdentity + "\n" +
                epoch + "\n" + string.Join("\n", pinned.Select(x => x.Id + "=" + x.Sha)) +
                "\nWAVE-ASSETS\n" + string.Join("\n", actualWavePins.Select(x =>
                    x.Asset.Id.Value.ToString("N") + ":" + x.Asset.Revision.Value +
                    ":" + x.Asset.Fingerprint.Sha256)) +
                "\nPROJECT-ASSETS\n" + string.Join("\n", frozenProjectAssets.Select(x =>
                    x.Id.Value.ToString("N") + ":" + x.Revision + ":" + x.Sha256));
            var fingerprint = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(grantMaterial)));
            var session = new ProjectExecutionSession(this, actions, project,
                projectRunId, dutIdentity, epoch, fingerprint, pinned,
                allowOrderedSubset, productionRun, scannerMarker,
                independentProject: runProject is not null,
                recordRoot: recordRoot, waveReferences: actualWavePins,
                frozenProjectAssets: frozenProjectAssets);
            pending = session;
            // Durable parent receipt before the first physical TEST write.
            await session.PersistAsync("PREPARED", CancellationToken.None);
            await actions.AuthorizeProjectAsync(fingerprint,
                "AUTHORIZE TEST RUN " + fingerprint, union, executableCases, ct);
            if (!_hardware.IsConnected || _hardware.CurrentStationEpoch != epoch)
                throw new IOException("整组授权时主控 USB 会话失效。");
            _projectSession = session;
            await session.PersistAsync("RUNNING", CancellationToken.None);
            return session;
        }
        catch
        {
            if (actions is not null)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                try { await actions.CleanupAsync(stop.Token); }
                catch { /* A failed transport cannot be presented as safe cleanup. */ }
                // Even a partially acknowledged grant must be revoked.
                // Otherwise the next run could inherit an unowned USB fence.
                try { await _hardware.RevokeTestRunAsync(); }
                catch { /* Disconnect is UNKNOWN; preserve original failure. */ }
            }
            if (pending is not null)
            {
                pending.DetachTimeline();
                try { await pending.PersistAsync("REJECTED_OR_AUTHORIZATION_FAILED",
                    CancellationToken.None); }
                catch { /* Failure is still raised; no success may be claimed. */ }
            }
            _projectSession = null;
            if (runProject is not null)
                _signals.ReleaseIndependentRun(runProject);
            _station.Release();
            throw;
        }
    }

    /// <summary>Canonical identity comparison for frozen reference bytes.</summary>
    private static bool SamePinnedWaveReferences(
        IEnumerable<ReferenceRef> expected, IEnumerable<ReferenceRef> actual)
    {
        var left = expected.OrderBy(x => x.Asset.Id.Value).ToArray();
        var right = actual.OrderBy(x => x.Asset.Id.Value).ToArray();
        return left.Length == left.Select(x => x.Asset.Id.Value).Distinct().Count() &&
            right.Length == right.Select(x => x.Asset.Id.Value).Distinct().Count() &&
            left.SequenceEqual(right);
    }

    public sealed class ProjectExecutionSession : IAsyncDisposable
    {
        private readonly RealTestWorkbenchService _owner;
        private readonly OpenProjectContext _project;
        internal OpenProjectContext Project => _project;
        internal string RecordRoot { get; }
        private readonly bool _independentProject;
        private readonly long _stationEpoch;
        private readonly string _dut;
        private readonly (TestDocumentId Id, string Sha)[] _pinnedCases;
        private readonly Dictionary<Guid, ReferenceRef> _pinnedWaveReferences;
        private readonly AssetEntry[] _frozenProjectAssets;
        private readonly bool _allowOrderedSubset;
        private readonly Dictionary<string, TestDatum> _projectVariables =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _guaranteedVariables =
            new(StringComparer.OrdinalIgnoreCase);
        internal IDictionary<string, TestDatum> SharedVariables => _projectVariables;
        internal IReadOnlyCollection<string> GuaranteedVariables => _guaranteedVariables;
        public PreparedTestPlan PrepareNextCase(TestDocument document) =>
            _owner.Prepare(document, _guaranteedVariables, _project);
        public bool IsProduction { get; }
        public string? ScannerMarker { get; }
        private readonly List<ProjectCaseReceipt> _cases = new();
        private readonly SemaphoreSlim _persistGate = new(1, 1);
        private readonly RealRunEvidenceRecorder _projectTimeline;
        private string? _projectTimelinePath;
        private long _timelineDropped;
        private int _next;
        private bool _markedComplete;
        private bool _disposed;
        private InspectionCaseAssessment? _lastCaseAssessment;

        // The physical session owns case continuation. WPF only observes the
        // resulting ledger; its text and UI event ordering cannot authorize IO.
        private readonly ProductionTestCaseLedger _assessmentLedger;
        public ProductionCaseProgress CaseProgress => _assessmentLedger.Snapshot();
        /// <summary>
        /// Verifies the currently owned station-action session without exposing
        /// the mutable action port to presentation assemblies.
        /// </summary>
        public Task CheckStationHealthAsync(CancellationToken ct) =>
            Actions.CheckHealthAsync(ct).AsTask();
        public InspectionCaseAssessment LastCaseAssessment =>
            _lastCaseAssessment ?? throw new InvalidOperationException(
                "尚无已经持久化的用例判定。");

        private sealed record ProjectCaseReceipt(
            int Sequence, string TestDocumentId, Guid CaseRunId,
            Guid CaseAttemptId, string PlanFingerprint, string Verdict, string? EvidencePath,
            DateTimeOffset CompletedUtc, string AssessedState,
            string Continuation, string? RecordFailureReason);
        private sealed record ProjectPeriodicCaseBoundary(
            int Sequence, string TestDocumentId, DateTimeOffset CapturedUtc,
            PeriodicCanTaskEvidence[] ActiveBefore,
            PeriodicCanTaskEvidence[] ActiveAfter,
            PeriodicCanTaskEvidence[] StoppedDuring);
        private readonly List<ProjectPeriodicCaseBoundary> _periodicCaseBoundaries = new();

        internal ConfiguredStationActionPort Actions { get; }
        public Guid ProjectRunId { get; }
        public string ScopeFingerprint { get; }
        public int CompletedCases => _next;
        public int PlannedCases => _pinnedCases.Length;
        public IReadOnlyList<PeriodicCanTaskEvidence> PeriodicTasks =>
            Actions.PeriodicEvidenceSnapshot();
        public IReadOnlyList<PeriodicCanTaskEvidence> LastCaseStoppedPeriodic =>
            _periodicCaseBoundaries.Count == 0
                ? Array.Empty<PeriodicCanTaskEvidence>()
                : _periodicCaseBoundaries[^1].StoppedDuring;

        internal ProjectExecutionSession(RealTestWorkbenchService owner,
            ConfiguredStationActionPort actions, OpenProjectContext project,
            Guid projectRunId, string dut, long epoch, string fingerprint,
            IReadOnlyList<(TestDocumentId Id, string Sha)> pinnedCases,
            bool allowOrderedSubset, bool productionRun, string? scannerMarker,
            bool independentProject, string recordRoot,
            IReadOnlyList<ReferenceRef> waveReferences,
            IReadOnlyList<AssetEntry> frozenProjectAssets)
        {
            if (productionRun && allowOrderedSubset)
                throw new ArgumentException("正式生产必须运行完整有序 TEST 项目。");
            _owner = owner; Actions = actions; _project = project;
            RecordRoot = recordRoot;
            _independentProject = independentProject;
            _allowOrderedSubset = allowOrderedSubset;
            IsProduction = productionRun;
            ScannerMarker = scannerMarker;
            ProjectRunId = projectRunId; _dut = dut; _stationEpoch = epoch;
            ScopeFingerprint = fingerprint; _pinnedCases = pinnedCases.ToArray();
            _assessmentLedger = new ProductionTestCaseLedger(_pinnedCases.Length);
            _pinnedWaveReferences = waveReferences.ToDictionary(
                x => x.Asset.Id.Value);
            _frozenProjectAssets = frozenProjectAssets.ToArray();
            _projectTimeline = new RealRunEvidenceRecorder(owner._hardware, owner._signals);
        }

        /// <summary>
        /// Each WAVE operator reopens the immutable reference immediately
        /// before executing its case. Do not accept another catalog version
        /// after FLASH, even if the group keeps the same visible name/ID.
        /// </summary>
        internal void RequirePinnedWaveReferences(
            IReadOnlyList<ReferenceRef> observed)
        {
            foreach (var reference in observed)
                if (!_pinnedWaveReferences.TryGetValue(reference.Asset.Id.Value,
                        out var approved) || approved != reference)
                    throw new InvalidDataException(
                        "连续 TEST 的波形标准在运行期间发生变化；本用例不能继续。");
        }

        internal void ValidateCase(TestDocument document, string fingerprint, long epoch)
        {
            if (_disposed || _markedComplete || _next >= _pinnedCases.Length ||
                epoch != _stationEpoch || !_owner._hardware.IsConnected ||
                _pinnedCases[_next].Id != document.Id ||
                !string.Equals(_pinnedCases[_next].Sha, fingerprint,
                    StringComparison.OrdinalIgnoreCase))
                throw new IOException("本次用例不属于冻结的项目顺序或真实 USB 会话已改变。");
            // Only engineering's live editor must remain the same document.
            // Production is based on its independent immutable station copy;
            // no editor switch may stop or retarget a running ECU inspection.
            if (!_independentProject)
            {
                var active = _owner._projects.Current;
                if (active is null || active.Definition.Id != _project.Definition.Id ||
                    !string.Equals(active.ManifestPath, _project.ManifestPath,
                        StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(active.ManifestSha256, _project.ManifestSha256,
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("本次项目运行的 ECU 工程修订发生变化，禁止扩大原授权。");
            }
        }

        public async Task<RealRunResult> ExecuteCaseAsync(TestDocument doc,
            CancellationToken ct = default)
        {
            if (_assessmentLedger.Stopped || _assessmentLedger.AllExecuted)
                throw new InvalidOperationException(
                    "上一用例已停止执行链，或整组 TEST 已结束；不得继续发送物理命令。");
            var currentPlan = PrepareNextCase(doc);
            if (!currentPlan.Diagnostics.IsEmpty)
                throw new InvalidDataException("用例变量或步骤定义不完整：" +
                    string.Join("；", currentPlan.Diagnostics));
            ValidateCase(doc, currentPlan.Fingerprint,
                _owner._hardware.CurrentStationEpoch);
            // Re-verify real on-disk project closure before each new case.
            // An out-of-process DBC/TEST edit must invalidate this session even
            // if the UI did not publish a CurrentChanged event.
            // Each CASE boundary verifies the same saved manifest SHA
            // without allocating or reparsing a potentially large project.
            // Reject changes during stream hashing rather than consuming
            // unbounded data from a replaced file.
            await using (var manifest = new FileStream(_project.ManifestPath,
                FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var limit = ProjectPathPolicy.MaximumResourceBytes("manifest");
                if (manifest.Length is < 1 || manifest.Length > limit)
                    throw new InvalidDataException(
                        "用例边界的 ECU 工程清单大小异常，检测必须中止。");
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536];
                long length = 0;
                int read;
                while ((read = await manifest.ReadAsync(buffer, ct)) != 0)
                {
                    length += read;
                    if (length > limit)
                        throw new InvalidDataException(
                            "用例间工程清单读取过程中变大，检测必须中止。");
                    digest.AppendData(buffer, 0, read);
                }
                if (!string.Equals(Convert.ToHexString(digest.GetHashAndReset()),
                        _project.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("整组运行期间工程清单被外部修改。");
            }
            if (IsProduction)
            {
                // The scanner-fixed TEST tree and its source/flow/DBC/WAVE
                // configuration were fully resolved before the first clamp.
                // At every boundary rehash those exact files; repeatedly
                // parsing and recompiling the entire ordered tree is both
                // redundant and can stall the real station between cases.
                await AutomaticTestResourceContract.VerifyFrozenAssetsAsync(
                    _project, _frozenProjectAssets, ct).ConfigureAwait(false);
            }
            else
            {
            var actual = await AutomaticTestResourceContract.ResolveAsync(_project, ct);
            if (!_allowOrderedSubset)
            {
                // Production/full project must match the entire ordered tree.
                actual.RequireExecutable();
                var fullSequence = actual.OrderedExecutions();
                if (fullSequence.Count != _pinnedCases.Length ||
                    fullSequence.Where((entry, i) =>
                        entry.Program.Id != _pinnedCases[i].Id ||
                        !string.Equals(_owner.Prepare(entry.Program, runProject: _project).Fingerprint,
                            _pinnedCases[i].Sha, StringComparison.OrdinalIgnoreCase)).Any())
                    throw new IOException("整组用例或 DBC/波形/TEST 资源版本在运行中发生变化。");
            }
            else
            {
                // Development selection is an ordered SUBSEQUENCE of one
                // pinned project, never a second persisted production recipe.
                // Unselected authoring drafts cannot expand the USB grant.
                var cursor = 0;
                // Project setup/teardown are executable TEST invocations too.
                // A selected engineering subset must be allowed to run those
                // pinned environment stages without creating another recipe.
                var available = actual.OrderedExecutions();
                foreach (var pin in _pinnedCases)
                {
                    while (cursor < available.Count)
                    {
                        var current = available[cursor++].Program;
                        if (current.Id == pin.Id &&
                            string.Equals(_owner.Prepare(current, runProject: _project).Fingerprint,
                                pin.Sha, StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                    if (cursor == 0 || cursor > available.Count ||
                        available[cursor - 1].Program.Id != pin.Id ||
                        !string.Equals(_owner.Prepare(available[cursor - 1].Program, runProject: _project).Fingerprint,
                            pin.Sha, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("开发勾选范围已不再属于当前工程冻结的有序 TEST 树（含项目准备和收尾）。");
                }
                // Recheck only the selected CASE's live sources with a
                // fresh validation scope. Other drafts cannot widen this
                // engineering run's physical resource closure.
                var caseValidation =
                    new AutomaticTestResourceContract.MappingValidationScope(_project);
                foreach (var map in TestRunStepScope.RequiredMappings(doc))
                    await caseValidation.ValidateAsync(map, ct)
                        .ConfigureAwait(false);
            }
            }
            await Actions.CheckHealthAsync(ct);
            // A persistent sender that was active when the previous case
            // finished must still exist when the next case begins. Otherwise
            // do not attribute a missing environment CAN to an ECU assertion.
            if (_periodicCaseBoundaries.Count > 0)
            {
                var expected = _periodicCaseBoundaries[^1].ActiveAfter
                    .Where(x => x.DurationMs == 0).ToArray();
                var current = Actions.PeriodicEvidenceSnapshot();
                foreach (var pinned in expected)
                {
                    var now = current.FirstOrDefault(x => x.TaskId == pinned.TaskId);
                    if (now is null || now.StoppedUtc is not null)
                        throw new IOException("跨用例 CAN 环境已中断：0x" +
                            pinned.CanId.ToString("X") + " / " + pinned.PeriodMs +
                            "ms；停止原因 " + (now?.StopReason ?? "任务丢失") +
                            "。禁止继续 ECU 功能判定，请检查项目周期 CAN 记录。");
                }
            }
            // Record the physical CAN sender transition at the actual case
            // boundary, not merely as a single end-of-project snapshot.
            var caseBoundaryStartedUtc = DateTimeOffset.UtcNow;
            var activeBefore = Actions.PeriodicEvidenceSnapshot()
                .Where(x => x.StoppedUtc is null).ToArray();
            var result = await _owner.ExecuteAsync(doc, "", _dut, ct,
                projectSession: this);
            var after = Actions.PeriodicEvidenceSnapshot();
            var activeAfter = after.Where(x => x.StoppedUtc is null).ToArray();
            // Include tasks started AND stopped inside this same case. Looking
            // only at activeBefore would miss the most common unexpected
            // duration expiry on a setup case.
            var stoppedDuring = after.Where(x => x.StoppedUtc is { } stopped &&
                stopped >= caseBoundaryStartedUtc).ToArray();
            _periodicCaseBoundaries.Add(new ProjectPeriodicCaseBoundary(
                _next + 1, doc.Id.ToString(), DateTimeOffset.UtcNow,
                activeBefore, activeAfter, stoppedDuring));
            // A sender can silently stall during a long case. Do not let the
            // next ECU judgement proceed on a stale periodic environment.
            await Actions.CheckHealthAsync(ct);
            // A VIEW may report the decision but cannot reclassify a failed
            // preparation, device or recording boundary to continue testing.
            var assessment = InspectionRunFacts.AssessCase(
                result.Verdict, result.Facts, result.RecordFailureReason);
            _assessmentLedger.Record(_next, result.Verdict, assessment);
            _lastCaseAssessment = assessment;
            _cases.Add(new ProjectCaseReceipt(_next + 1, doc.Id.ToString(),
                result.Run.Value, result.CaseAttemptId,
                result.PlanFingerprint, result.Verdict.ToString(),
                result.EvidencePath, DateTimeOffset.UtcNow,
                assessment.DisplayState, assessment.Continuation.ToString(),
                result.RecordFailureReason));
            _next++;
            // Static GuaranteedAfter describes a SUCCESSFULLY finished
            // authored case, not necessarily what physically ran after a
            // failed assertion or conditional branch. Cross-case reads may
            // inherit only variables that actually exist in this project
            // session's single interpreter-owned dictionary.
            _guaranteedVariables.Clear();
            _guaranteedVariables.UnionWith(_projectVariables.Keys);
            await PersistAsync("RUNNING", CancellationToken.None);
            return result;
        }

        /// <summary>
        /// The Application session advances one immutable ordered TEST list.
        /// UI callbacks may display a case or wait at an explicit pause
        /// boundary, but cannot decide whether another physical case starts.
        /// A STOP assessment always exits BEFORE the next case authorization.
        /// </summary>
        public async Task<ProductionCaseProgress> ExecuteOrderedCasesAsync(
            IReadOnlyList<TestDocument> orderedCases,
            Func<int, TestDocument, CancellationToken, Task>? beforeCase,
            Func<int, TestDocument, RealRunResult,
                InspectionCaseAssessment, CancellationToken, Task>? onCaseCompleted,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(orderedCases);
            if (_disposed || _markedComplete || _next != 0 ||
                orderedCases.Count != _pinnedCases.Length)
                throw new InvalidOperationException(
                    "整组 TEST 必须从冻结的完整顺序开始，不能重复或跳过用例。");
            for (var i = 0; i < orderedCases.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (_assessmentLedger.Stopped)
                    throw new InvalidOperationException(
                        "上一项 TEST 已阻断连续执行；禁止下一个物理用例。");
                var document = orderedCases[i];
                // Callbacks cannot expand the hardware grant. ExecuteCaseAsync
                // checks the pinned ID, plan fingerprint, epoch, resources and
                // active periodic senders after the operator pause boundary.
                if (beforeCase is not null)
                    await beforeCase(i, document, ct);
                var result = await ExecuteCaseAsync(document, ct);
                var assessment = LastCaseAssessment;
                if (onCaseCompleted is not null)
                    await onCaseCompleted(i, document, result, assessment, ct);
                if (assessment.Continuation == InspectionCaseContinuation.Stop)
                {
                    var problem = InspectionRunFacts.FirstProblematicStep(result.Facts);
                    var detail = assessment.BlockingBoundaryFailure is { } boundary
                        ? InspectionRunFacts.DescribeBlockingStep(document, boundary)
                        : result.Facts.Length == 0 && result.Verdict is
                            (RealTestVerdict.Passed or RealTestVerdict.CompletedNoAssertion)
                            ? "没有任何实际步骤记录，不能接受本次成功汇总。"
                            : InspectionRunFacts.DescribeCaseResultProblem(
                                document, result, problem);
                    throw new InvalidDataException("用例未能继续：" +
                        document.Name + "；" + detail);
                }
            }
            var progress = CompleteCaseAssessments();
            if (IsProduction &&
                progress.FunctionalResult == InspectionFunctionalResult.NotJudged)
                throw new InvalidOperationException(
                    "冻结 TEST 没有全部完成有效判定，不能结束本次项目会话。");
            // A formal DUT ends with an explicit MCU periodic STOP. Engineering
            // sessions retain the authored sender state. Cancellation or a
            // failed STOP leaves this session uncompleted for station cleanup.
            ct.ThrowIfCancellationRequested();
            if (IsProduction)
                await Actions.StopPeriodicAsync(ct);
            ct.ThrowIfCancellationRequested();
            MarkCompleted();
            return progress;
        }

        public ProductionCaseProgress CompleteCaseAssessments()
        {
            if (_disposed || _next != _pinnedCases.Length)
                throw new InvalidOperationException("仍有尚未执行的冻结用例。");
            if (!_assessmentLedger.AllExecuted)
                _assessmentLedger.Complete();
            return _assessmentLedger.Snapshot();
        }

        public void MarkCompleted()
        {
            // Existing engineering paths can finish directly here; the
            // application, never the WPF operator, closes the case ledger.
            var progress = CompleteCaseAssessments();
            if (IsProduction &&
                progress.FunctionalResult == InspectionFunctionalResult.NotJudged)
                throw new InvalidOperationException(
                    "冻结 TEST 没有全部完成有效判定，不能结束本次项目会话。");
            _markedComplete = true;
        }

        internal async Task PersistAsync(string state, CancellationToken ct)
        {
            await _persistGate.WaitAsync(ct);
            try
            {
                var folder = Path.Combine(RecordRoot,
                    "test-records", "project-runs");
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, ProjectRunId.ToString("N") + ".json");
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    SchemaVersion = 1,
                    Mode = IsProduction
                        ? "PRODUCTION_CONTINUOUS_PROJECT"
                        : _allowOrderedSubset
                            ? "ENGINEERING_CONTINUOUS_SELECTED_SUBSET"
                            : "ENGINEERING_CONTINUOUS_PROJECT",
                    ProjectRunId, DutSerial = _dut,
                    ScannerMarker, StationEpoch = _stationEpoch,
                    ProjectId = _project.Definition.Id.Value,
                    _project.ManifestSha256, ScopeFingerprint, State = state,
                    CompletedCases = _next, PlannedCases = _pinnedCases.Length,
                    AssessedCases = _assessmentLedger.AttemptedCases,
                    VerifiedCompletedCases = _assessmentLedger.CompletedCases,
                    AssessedSequenceStopped = _assessmentLedger.Stopped,
                    FunctionalResult = _assessmentLedger.FunctionalResult.ToString(),
                    PinnedCases = _pinnedCases.Select(x => new
                        { TestDocumentId = x.Id.ToString(), Fingerprint = x.Sha }).ToArray(),
                    WaveReferences = _pinnedWaveReferences.Values
                        .OrderBy(x => x.Asset.Id.Value)
                        .Select(x => new
                        {
                            AssetId = x.Asset.Id.Value,
                            Revision = x.Asset.Revision.Value,
                            Sha256 = x.Asset.Fingerprint.Sha256
                        }).ToArray(),
                    ProjectResources = _frozenProjectAssets.Select(x => new
                    {
                        AssetId = x.Id.Value, x.Kind,
                        x.RelativePath, x.Sha256
                    }).ToArray(),
                    Cases = _cases.ToArray(),
                    PeriodicCaseBoundaries = _periodicCaseBoundaries.ToArray(),
                    PeriodicCan = Actions.PeriodicEvidenceSnapshot(),
                    PeriodicEvidenceType = "MCU_BROADCAST_STATUS_READBACK_NOT_BUS_TX",
                    ProjectCanTimeline = _projectTimelinePath,
                    ProjectCanTimelineDropped = _timelineDropped,
                    Utc = DateTimeOffset.UtcNow
                });
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough))
                    {
                        stream.Write(bytes);
                        stream.Flush(flushToDisk: true);
                    }
                    File.Move(temp, path, overwrite: true);
                    using (var verification = File.OpenRead(path))
                        if (!SHA256.HashData(verification).AsSpan().SequenceEqual(
                                SHA256.HashData(bytes)))
                            throw new IOException("连续 TEST 运行记录 SHA256 回读不一致。");
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            finally { _persistGate.Release(); }
        }

        internal void DetachTimeline() => _projectTimeline.Dispose();

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;
            Exception? cleanupError = null;
            // The software TEST grant spans this run's durable evidence
            // closing. Releasing it must not send any CAN, KEY_SIM or IGN
            // state-changing command. Production handles explicit physical
            // station actions in its own workflow.
            try
            {
                try
                {
                    using var deadline =
                        new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    await Actions.CleanupAsync(deadline.Token);
                }
                catch (Exception error)
                {
                    cleanupError = error;
                    // Revoking the local HOST/USB write fence does not send
                    // CAN, change KEY_SIM outputs or operate IGN. If the
                    // adapter's own cleanup failed, still try to close that
                    // physical-write authority before releasing the station.
                    try { await _owner._hardware.RevokeTestRunAsync(); }
                    catch (Exception revokeError) when (revokeError is not
                        OutOfMemoryException and not AccessViolationException)
                    {
                        cleanupError = new AggregateException(error, revokeError);
                    }
                }
                finally
                {
                    // Stop observing real bus traffic at the exact cleanup
                    // boundary before snapshotting the final CAN timeline.
                    _projectTimeline.Dispose();
                }

                try
                {
                    _timelineDropped = _projectTimeline.CaptureHealth().DroppedEvents;
                    _projectTimelinePath = await _projectTimeline.SaveProjectTimelineAsync(
                        RecordRoot, ProjectRunId, CancellationToken.None);
                    if (_timelineDropped != 0 && cleanupError is null)
                        cleanupError = new IOException(
                            "整组连续 CAN 时间线存在记录溢出或接收丢帧。");
                }
                catch (Exception error) { cleanupError ??= error; }

                try
                {
                    await PersistAsync(cleanupError is not null
                            ? "CLEANUP_OR_EVIDENCE_ERROR"
                            : _markedComplete
                                ? _assessmentLedger.HasFunctionalFailure
                                    ? "FINISHED_WITH_FUNCTIONAL_FAILURE"
                                    : IsProduction
                                        ? "PRODUCTION_TEST_EXECUTED"
                                        : "ENGINEERING_TEST_EXECUTED"
                                : "INTERRUPTED",
                        CancellationToken.None);
                }
                catch (Exception error) { cleanupError ??= error; }

                if (cleanupError is not null)
                    throw new IOException(
                        "整组运行清理或记录归档未完成，不能放行本台 ECU。",
                        cleanupError);
            }
            finally
            {
                _owner._projectSession = null;
                if (_independentProject)
                    _owner._signals.ReleaseIndependentRun(_project);
                _owner._station.Release();
            }
        }
    }
}
