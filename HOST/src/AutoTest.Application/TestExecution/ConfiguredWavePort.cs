using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Projects.Dbc;
using AutoTest.Records.Operator;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// Wave recording is a data acquisition operation, not a test verdict.
/// Both Read and Wave use the same verified live DBC signal source.
/// A comparison result is returned as data for an explicit TEST Expect step.
/// </summary>
public sealed class ConfiguredWavePort : ITestWavePort, ITestStepContextPort
{
    private readonly ProjectWorkspaceService _projects;
    private readonly OpenProjectContext? _runProject;
    private readonly LiveDbcSignalService _signals;
    private readonly WaveCaptureService _capture;
    private readonly WaveReferenceCatalog _catalog;
    private readonly Dictionary<string, WaveCaptureId> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (StepId StartStep, Guid StartOccurrence)> _captureOwner =
        new(StringComparer.OrdinalIgnoreCase);
    private sealed record StandardChannel(WaveReferenceEntry Reference,
        TestTargetMapping Signal, bool VerifiedHistoricalDbc);
    private readonly Dictionary<Guid, StandardChannel[]> _standards = new();
    private readonly Dictionary<Guid, List<(WaveCaptureId Capture, StandardChannel Channel,
        StepId Owner, Guid Occurrence)>> _standardCaptures = new();

    private StepId _currentStep;
    private Guid _currentStepOccurrence;
    private RunId? _actualRun;

    // Called from the actual TEST interpreter only after the durable
    // StepOccurrenceId is allocated. A repeated StepId in a loop receives
    // a fresh occurrence, never the previous iteration's evidence.
    public void BindStep(TestDocumentId caseId, StepId stepId, Guid stepOccurrenceId)
    {
        if (caseId.Value == Guid.Empty || stepId.Value == Guid.Empty ||
            stepOccurrenceId == Guid.Empty)
            throw new InvalidDataException("TEST 波形步骤缺少合法 StepOccurrence 身份。");
        _currentStep = stepId;
        _currentStepOccurrence = stepOccurrenceId;
    }

    public void BindActualRun(RunId run)
    {
        if (run.Value == Guid.Empty || _actualRun.HasValue)
            throw new InvalidOperationException("波形采集必须只绑定本次真实 TEST RunId 一次。");
        _actualRun = run;
    }
    private readonly Dictionary<string, WaveEvidenceRef> _completed = new(StringComparer.OrdinalIgnoreCase);
    // A named wave reference is resolved ONCE before TEST can touch the ECU.
    // It cannot silently drift to a different reference between Start and Compare.
    private readonly Dictionary<string, WaveReferenceEntry> _frozenReferences =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> _verifiedProfileDbc =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Immutable reference asset identities actually frozen for this run's
    /// WAVE/TEST steps, never names or mutable standard-group identifiers.
    /// </summary>
    public IReadOnlyList<ReferenceRef> PinnedReferenceAssets =>
        _standards.Values.SelectMany(channels =>
                channels.Select(x => x.Reference.Reference))
            .Concat(_frozenReferences.Values.Select(x => x.Reference))
            .Distinct()
            .OrderBy(x => x.Asset.Id.Value).ToArray();

    /// <summary>
    /// Resolve every channel of each referenced saved standard BEFORE any
    /// physical TEST action. The reference remains immutable; no comparison
    /// profile or stimulus recipe is required to use it.
    /// </summary>
    public async Task<IReadOnlyList<TestTargetMapping>> FreezeStandardsAsync(
        IEnumerable<Guid> requiredIds, CancellationToken ct)
    {
        var project = _runProject ?? _projects.Current ??
            throw new InvalidOperationException("工程尚未打开。");
        var boundSignals = new List<TestTargetMapping>();
        foreach (var id in requiredIds.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            var group = _catalog.ListStandards().SingleOrDefault(g =>
                g.Channels.Count > 0 &&
                (g.Channels[0].StandardId ??
                    g.Channels[0].Reference.Asset.Id.Value) == id);
            if (group is null || group.Channels.Count is < 1 or > 12)
                throw new InvalidDataException("TEST 引用的标准波形不存在，或通道数量超出 12 路。");
            var channels = new List<StandardChannel>();
            foreach (var entry in group.Channels)
            {
                var signal = entry.Signal;
                var compatibility = await ProjectDbcSignalCompatibility.VerifyAsync(
                    project, signal, ct);
                var dbcAsset = compatibility.CurrentAsset;
                var message = compatibility.CurrentMessage;
                var reference = _catalog.Load(entry.Reference);
                if (reference.Series.Signal != signal ||
                    !WaveTimeQuality.Describe(reference.Series).CanJudge)
                    throw new InvalidDataException("标准「" + group.Name +
                        "」存在无效的参考信号或采集数据。");
                var mapping = new TestTargetMapping(
                    "WAVE-" + entry.Reference.Asset.Id.Value.ToString("N"),
                    TestTargetKind.Signal, dbcAsset.Id, dbcAsset.Revision,
                    dbcAsset.Sha256, signal.Role, signal.FrameId, message.IsExtended,
                    signal.SignalName, signal.Unit);
                mapping.Validate();
                channels.Add(new StandardChannel(entry, mapping,
                    compatibility.VerifiedHistoricalDbc));
                boundSignals.Add(mapping);
            }
            _standards.Add(id, channels.ToArray());
        }
        return boundSignals;
    }

    public async Task BeginStandardAsync(Guid standardId, Guid checkStepId,
        int captureDurationMs, CancellationToken ct)
    {
        if (captureDurationMs is < 1000 or > WaveCheckScope.MaximumCaptureDurationMs)
            throw new ArgumentOutOfRangeException(nameof(captureDurationMs));
        if (_actualRun is null || _currentStep.Value == Guid.Empty ||
            _currentStepOccurrence == Guid.Empty)
            throw new InvalidOperationException("TEST 波形采集缺少真实运行和步骤身份。");
        if (!_standards.TryGetValue(standardId, out var channels))
            throw new InvalidDataException("标准波形没有在真实 TEST 开始前冻结。");
        if (_standardCaptures.ContainsKey(checkStepId))
            throw new InvalidOperationException("同一波形判定步骤仍有未结束采集。");
        var started = new List<(WaveCaptureId Capture, StandardChannel Channel,
            StepId Owner, Guid Occurrence)>();
        _standardCaptures.Add(checkStepId, started);
        try
        {
            foreach (var channel in channels)
            {
                var signal = _signals.ResolveSignal(channel.Signal);
                if (!ProjectDbcSignalCompatibility.SamePhysicalSignal(
                        signal, channel.Reference.Signal))
                    throw new InvalidDataException("实时 DBC 与标准波形的 CAN 信号不一致。");
                var capture = await _capture.StartAsync(signal,
                    new WaveCaptureConfig(TimeSpan.FromMilliseconds(captureDurationMs),
                        100000), ct);
                started.Add((capture, channel, _currentStep, _currentStepOccurrence));
            }
        }
        catch
        {
            foreach (var session in started)
                try { await _capture.StopAsync(session.Capture, CancellationToken.None); }
                catch (Exception) { /* Preserve the original start error. */ }
            _standardCaptures.Remove(checkStepId);
            throw;
        }
    }

    public Task<TestWaveResult> JudgeStandardAsync(Guid checkStepId,
        IReadOnlyDictionary<Guid, double> absoluteTolerances, int maximumShiftMs,
        int durationToleranceMs, int maximumSampleGapMs, CancellationToken ct) =>
        JudgeCoreAsync(checkStepId, absoluteTolerances, maximumShiftMs,
            durationToleranceMs, maximumSampleGapMs, null, ct);

    public Task<TestWaveResult> JudgeFeaturesAsync(Guid checkStepId,
        string featureRulesJson, int maximumSampleGapMs, CancellationToken ct)
    {
        var rules = WaveFeatureRules.Parse(featureRulesJson);
        return JudgeCoreAsync(checkStepId, new Dictionary<Guid, double>(),
            0, 0, maximumSampleGapMs, rules, ct);
    }

    /// <summary>
    /// Both judgement modes use exactly the same physical CAN capture,
    /// zero-to-zero crop, source-quality checks, and report evidence chain.
    /// </summary>
    private async Task<TestWaveResult> JudgeCoreAsync(Guid checkStepId,
        IReadOnlyDictionary<Guid, double> absoluteTolerances, int maximumShiftMs,
        int durationToleranceMs, int maximumSampleGapMs,
        IReadOnlyList<WaveFeatureRule>? rules, CancellationToken ct)
    {
        if (!_standardCaptures.TryGetValue(checkStepId, out var sessions))
            return new(false, "Inconclusive", null, null,
                "实际波形没有开始采集；请运行包含采集起点的 TEST 范围。");
        if (_actualRun is not { } run)
            throw new InvalidOperationException("缺少真实 TEST RunId。");
        if (durationToleranceMs is < 0 or > WaveCheckScope.MaximumCaptureDurationMs)
            throw new ArgumentOutOfRangeException(nameof(durationToleranceMs));
        if (maximumSampleGapMs is < 0 or > WaveCheckScope.MaximumSampleGapMs)
            throw new ArgumentOutOfRangeException(nameof(maximumSampleGapMs));
        var expectedIds = sessions.Select(x =>
            x.Channel.Reference.Reference.Asset.Id.Value).ToHashSet();
        if (rules is null && (absoluteTolerances.Count != sessions.Count ||
            !expectedIds.SetEquals(absoluteTolerances.Keys)))
            throw new InvalidDataException("判定通道及其容差与所选标准不一致，请重新编辑该步骤。");

        try
        {
        // The window was opened at the configured ordinary TEST step, not at
        // this verdict step. If earlier actions already consumed the window,
        // the wait finishes immediately. Parallel channels wait together.
        await Task.WhenAll(sessions.Select(x =>
            _capture.WaitForDurationAsync(x.Capture, ct)));
        var facts = new List<string>();
        var evidenceIds = new List<string>();
        var fail = false;
        var inconclusive = false;
        var noSamples = false;
        foreach (var session in sessions)
        {
            ct.ThrowIfCancellationRequested();
            var reference = session.Channel.Reference;
            var refId = reference.Reference.Asset.Id.Value;
            var tolerance = rules is null ? absoluteTolerances[refId] : 0;
            // The older fixed 1.6x-median limit rejected some physically
            // captured standards despite valid CAN observations. TEST now
            // uses a bounded reference-derived limit, editable in the step.
            var standard = _catalog.Load(reference.Reference).Series;
            var referenceQuality = WaveTimeQuality.Describe(standard);
            var gapLimit = maximumSampleGapMs > 0
                ? maximumSampleGapMs / 1000.0
                : WaveTimeQuality.SuggestedTestSampleGapSeconds(referenceQuality);
            var config = new WaveComparisonConfig(tolerance, 0, 0.95, 1,
                maximumShiftMs / 1000.0, 1.6, 0, 0)
            {
                InterpolationMode = WaveInterpolationMode.Linear,
                MaximumDurationDifferenceSeconds = durationToleranceMs / 1000.0,
                MaximumSampleGapSeconds = gapLimit
            };
            if (config.ValidateThresholds() is { } issue)
                throw new InvalidDataException("波形判据无效：" + issue);
            try
            {
                var captured = await _capture.StopForRunAsync(
                    session.Capture, run, session.Owner, session.Occurrence, ct);
                evidenceIds.Add(captured.Evidence.ToString());
                var original = _capture.ReadEvidence(captured.Evidence).Actual;
                var selected = WaveCropAnalysis.SelectForTest(original);
                if (!selected.CanCompare)
                {
                    fail |= selected.PhysicalFailure;
                    inconclusive |= !selected.PhysicalFailure;
                    facts.Add(reference.Signal.SignalName + "：" +
                        (selected.PhysicalFailure ? "不合格" : "无法判定") +
                        "（" + selected.Code + " · " + selected.Reason +
                        "，原始样本 " + original.Samples.Length + " 点）");
                    continue;
                }
                if (rules is not null)
                {
                    // Feature-only judgement must never bypass the sampling
                    // interval checks formerly enforced by WaveComparator.
                    var actualQuality = WaveTimeQuality.Describe(selected.Section!);
                    if (!actualQuality.CanJudge ||
                        referenceQuality.MaximumIntervalSeconds > gapLimit + 1e-9 ||
                        actualQuality.MaximumIntervalSeconds > gapLimit + 1e-9)
                    {
                        inconclusive = true;
                        facts.Add(reference.Signal.SignalName +
                            "：数据无法判定（采样间隔过大；标准 " +
                            (referenceQuality.MaximumIntervalSeconds * 1000).ToString("0.#") +
                            " ms，实测 " +
                            (actualQuality.MaximumIntervalSeconds * 1000).ToString("0.#") +
                            " ms，允许 " + (gapLimit * 1000).ToString("0.#") + " ms）");
                        continue;
                    }
                }
                var result = rules is null
                    ? await _capture.CompareWithConfigForRunAsync(
                        captured, reference.Reference, config, run,
                        _currentStep, _currentStepOccurrence,
                        session.Channel.VerifiedHistoricalDbc, selected.Section)
                    : await _capture.EvaluateFeaturesForRunAsync(
                        captured, reference.Reference, rules, run,
                        _currentStep, _currentStepOccurrence,
                        session.Channel.VerifiedHistoricalDbc, selected.Section!);
                evidenceIds.AddRange(result.Evidence.Select(x => x.ToString()));
                fail |= result.Verdict == Verdict.Fail;
                inconclusive |= result.Verdict is not (Verdict.Pass or Verdict.Fail);
                facts.Add(reference.Signal.SignalName + "：" + result.Verdict +
                    "（" + result.Reason + "，有效样本 " +
                    selected.Section!.Samples.Length + " 点）");
            }
            catch (WaveCaptureException error)
            {
                inconclusive = true;
                noSamples |= error.Code == "NO_SAMPLES";
                facts.Add(reference.Signal.SignalName + "：无法判定（" +
                    error.Code + " · " + error.Message + "）");
            }
        }
        var code = inconclusive
            ? noSamples ? "NoData" : "Inconclusive"
            : fail ? "Fail" : "Pass";
        return new(!inconclusive, code, code, string.Join(",", evidenceIds.Distinct()),
            string.Join("；", facts));
        }
        finally
        {
            _standardCaptures.Remove(checkStepId);
            // An exception comparing one channel must never leak any other
            // live channel into the next ECU or next TEST run.
            foreach (var session in sessions)
            {
                try { await _capture.StopAsync(session.Capture, CancellationToken.None); }
                catch (Exception ex) when (
                    ex is WaveCaptureException or KeyNotFoundException) { }
            }
        }
    }

    public async Task FreezeProfileReferencesAsync(
        IReadOnlyList<TestTargetMapping> required, CancellationToken ct)
    {
        var project = _runProject ?? _projects.Current ??
            throw new InvalidOperationException("工程尚未打开。");
        foreach (var mapping in required.Where(x => x.Kind == TestTargetKind.WaveProfile))
        {
            ct.ThrowIfCancellationRequested();
            mapping.Validate();
            var asset = project.Definition.Assets.SingleOrDefault(x => x.Id == mapping.Asset)
                ?? throw new InvalidDataException("波形映射资源缺失：" + mapping.Name);
            if (asset.Kind != ProjectWorkspaceService.WaveSettingsKind ||
                asset.Revision != mapping.AssetRevision ||
                !string.Equals(asset.Sha256, mapping.AssetSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("波形配置引用已失效：" + mapping.Name);
            var path = ProjectPathPolicy.Normalize(project.RootDirectory, asset.RelativePath);
            var bytes = await File.ReadAllBytesAsync(path, ct);
            if (!asset.VerifyHash(bytes))
                throw new InvalidDataException("波形配置文件与保存的指纹不一致：" + mapping.Name);
            var cfg = (WaveSettingsDocument)ProjectConfigurationCodec.Decode(asset.Kind, bytes);
            if (!cfg.IsComparisonReviewCurrent)
                throw new InvalidDataException("波形判据尚未批准新版比较算法，或已改变 DBC、参考、阈值：" +
                    mapping.Name + "。请在 WAVE 配置中复核后保存新修订，再更新 TEST 资源引用。");
            if (string.IsNullOrWhiteSpace(cfg.ReferenceName) || !cfg.DbcAssetId.HasValue)
                throw new InvalidDataException("波形判定缺少已确认的参考波形或 DBC：" + mapping.Name);
            var matches = _catalog.List().Where(x =>
                x.Name == cfg.ReferenceName &&
                x.Signal.DbcAsset.Id.Value == cfg.DbcAssetId.Value &&
                x.Signal.DbcAsset.Revision.Value == cfg.DbcAssetRevision &&
                string.Equals(x.Signal.DbcAsset.Fingerprint.Sha256,
                    cfg.DbcAssetFingerprint, StringComparison.OrdinalIgnoreCase) &&
                x.Signal.Role == cfg.Bus && x.Signal.FrameId == cfg.CanId &&
                x.Signal.SignalName == cfg.SignalName && x.Signal.Unit == cfg.Unit).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException("标准波形没有唯一有效的资源版本：" + mapping.Name);
            var approved = matches[0].Reference.Asset;
            if (approved.Id.Value != cfg.ApprovedReferenceAssetId ||
                approved.Revision.Value != cfg.ApprovedReferenceAssetRevision ||
                !string.Equals(approved.Fingerprint.Sha256, cfg.ApprovedReferenceAssetSha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("WAVE 标准参考的资产 ID、修订或 SHA 已改变：" +
                    mapping.Name + "。请重新人工确认并保存新的 WAVE 配置修订。");
            _ = _catalog.Load(matches[0].Reference);
            var compatibility = await ProjectDbcSignalCompatibility.VerifyAsync(
                project, matches[0].Signal, ct);
            _frozenReferences.Add(mapping.Name, matches[0]);
            _verifiedProfileDbc.Add(mapping.Name,
                compatibility.VerifiedHistoricalDbc);
        }
    }

    public ConfiguredWavePort(ProjectWorkspaceService projects,
        LiveDbcSignalService signals, OpenProjectContext? runProject = null,
        string? outputRoot = null)
    {
        _projects = projects;
        _signals = signals;
        _runProject = runProject;
        var context = _runProject ?? _projects.Current ??
            throw new InvalidOperationException("An open project is required for wave evidence.");
        var root = ProjectWavePaths.Root(context.RootDirectory);
        var evidenceDirectory = outputRoot is null
            ? ProjectWavePaths.Evidence(context.RootDirectory)
            : InspectionOutputStorage.WaveEvidenceDirectory(outputRoot);
        _catalog = new WaveReferenceCatalog(ProjectWavePaths.References(context.RootDirectory));
        _capture = new WaveCaptureService(_signals, new WaveEvidenceStore(evidenceDirectory),
            new WaveReferenceRepository(Path.Combine(root, "references", "assets")));
    }

    public async Task StartAsync(TestTargetMapping target, string captureKey, int durationMs,
        CancellationToken ct)
    {
        if (_actualRun is null)
            throw new InvalidOperationException("正式 TEST 波形开始前必须绑定真实 RunId。");
        if (target.Kind != TestTargetKind.Signal)
            throw new ArgumentException("Wave capture requires a mapped DBC signal.");
        if (string.IsNullOrWhiteSpace(captureKey))
            throw new ArgumentException("Wave capture identifier required.");
        if (_active.ContainsKey(captureKey) || _completed.ContainsKey(captureKey))
            throw new InvalidOperationException("Wave capture key already used in this run.");
        if (durationMs <= 0 || durationMs > 3600000)
            throw new ArgumentOutOfRangeException(nameof(durationMs));
        if (_currentStep.Value == Guid.Empty || _currentStepOccurrence == Guid.Empty)
            throw new InvalidOperationException(
                "波形采集必须从真实 TEST 步骤开始，不能缺失 StepOccurrence。");
        var owner = (_currentStep, _currentStepOccurrence);
        var signal = _signals.ResolveSignal(target);
        var id = await _capture.StartAsync(signal,
            new WaveCaptureConfig(TimeSpan.FromMilliseconds(durationMs), 100000), ct);
        _active.Add(captureKey, id);
        _captureOwner.Add(captureKey, owner);
    }

    public async Task<TestWaveResult> StopAsync(string captureKey, CancellationToken ct)
    {
        if (!_active.Remove(captureKey, out var id))
            return new(false, "CAPTURE_MISSING", null, null, "Wave capture has not started.");
        if (!_captureOwner.Remove(captureKey, out var owner))
            throw new InvalidDataException(
                "波形采集没有所属的真实 WaveStart StepOccurrence，禁止归档。");
        try
        {
            var evidence = _actualRun is { } actualRun
                ? await _capture.StopForRunAsync(id, actualRun,
                    owner.StartStep, owner.StartOccurrence, ct)
                : await _capture.StopAsync(id, ct);
            _completed[captureKey] = evidence;
            var recorded = _capture.ReadEvidence(evidence.Evidence);
            return new(true, "CAPTURED", recorded.Actual.Samples.Length.ToString(),
                evidence.Evidence.ToString(), "Actual DBC-decoded samples recorded; no judgement yet.");
        }
        catch (WaveCaptureException ex)
        {
            return new(false, ex.Code, null, null, ex.Message);
        }
    }

    public Task<TestWaveResult> AnalyzeAsync(string captureKey, string referenceKey,
        double tolerance, double minimumCoverage, CancellationToken ct)
    {
        // Legacy ad-hoc TEST WaveCompare parameters cannot establish approval
        // of an immutable algorithm/reference/threshold contract. The WAVE
        // workbench still offers independent manual comparisons; an actual
        // automatic TEST must select a reviewed WaveProfile mapping.
        return Task.FromResult(new TestWaveResult(false, "WAVE_PROFILE_REQUIRED",
            null, null,
            "正式 TEST 的波形判定必须指定已保存并复核的 WAVE 配置资源；" +
            "不能再用步骤临时容差与自由参考名绕过算法审查。"));
    }

    /// <summary>
    /// Evaluate using one pinned wave-settings resource from the active project.
    /// This produces a measurement result, never an implicit TEST verdict.
    /// </summary>
    public async Task<TestWaveResult> AnalyzeWithProfileAsync(string captureKey,
        TestTargetMapping profile, string referenceKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (profile.Kind != TestTargetKind.WaveProfile)
            throw new ArgumentException("Selected mapping is not a wave analysis profile.");
        profile.Validate();
        if (!_completed.TryGetValue(captureKey, out var evidence))
            return new(false, "CAPTURE_NOT_AVAILABLE", null, null,
                "Complete the signal recording before applying its analysis profile.");

        var project = _runProject ?? _projects.Current ??
            throw new InvalidOperationException("Project is closed.");
        var asset = project.Definition.Assets.SingleOrDefault(a => a.Id == profile.Asset)
            ?? throw new InvalidDataException("The mapped waveform configuration asset is missing.");
        if (asset.Kind != ProjectWorkspaceService.WaveSettingsKind ||
            asset.Revision != profile.AssetRevision ||
            !string.Equals(asset.Sha256, profile.AssetSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Wave analysis configuration changed after TEST mapping.");

        var file = ProjectPathPolicy.Normalize(project.RootDirectory, asset.RelativePath);
        var bytes = await File.ReadAllBytesAsync(file, ct);
        if (!asset.VerifyHash(bytes))
            throw new InvalidDataException("Wave analysis configuration content differs from project revision.");
        var settings = (WaveSettingsDocument)ProjectConfigurationCodec.Decode(asset.Kind, bytes);
        if (!settings.IsComparisonReviewCurrent)
            return new(false, "WAVE_ALGORITHM_REVIEW_REQUIRED",
                null, evidence.Evidence.ToString(),
                "波形判据的算法、DBC、参考或容差已发生变化，须重新审核保存配置，" +
                "然后更新用例资源修订才允许真实自动判定。");
        var actual = _capture.ReadEvidence(evidence.Evidence).Actual;
        var signal = actual.Signal;
        // The profile stays pinned to the immutable reference; the actual
        // decoder is pinned to the current project DBC. They may have distinct
        // file hashes only after preflight verified their decoding equivalence.
        if (!_frozenReferences.TryGetValue(profile.Name, out var source) ||
            !settings.DbcAssetId.HasValue ||
            settings.DbcAssetId.Value != source.Signal.DbcAsset.Id.Value ||
            settings.DbcAssetRevision != source.Signal.DbcAsset.Revision.Value ||
            !string.Equals(settings.DbcAssetFingerprint,
                source.Signal.DbcAsset.Fingerprint.Sha256, StringComparison.OrdinalIgnoreCase) ||
            settings.Bus != signal.Role || settings.CanId != signal.FrameId ||
            settings.SignalName != signal.SignalName || settings.Unit != signal.Unit ||
            !ProjectDbcSignalCompatibility.SamePhysicalSignal(source.Signal, signal) ||
            signal.DbcAsset != ProjectDbcDefinition.CurrentAsset(project).ToReference())
            return new(false, "PROFILE_SIGNAL_MISMATCH", null, evidence.Evidence.ToString(),
                "波形判定信号与本次冻结的 ECU DBC 不一致。");
        if (_runProject is null &&
            _projects.Current?.ManifestPath != project.ManifestPath)
            throw new InvalidOperationException("Project changed during waveform analysis.");
        // The configured reference is frozen before run. A per-step name is
        // permitted only when it is the SAME approved reference.
        if (!_frozenReferences.TryGetValue(profile.Name, out var pinned) ||
            pinned.Name != settings.ReferenceName ||
            (referenceKey.Length > 0 && referenceKey != pinned.Name) ||
            !ProjectDbcSignalCompatibility.SamePhysicalSignal(pinned.Signal, signal) ||
            pinned.Reference.Asset.Id.Value != settings.ApprovedReferenceAssetId ||
            pinned.Reference.Asset.Revision.Value != settings.ApprovedReferenceAssetRevision ||
            !string.Equals(pinned.Reference.Asset.Fingerprint.Sha256,
                settings.ApprovedReferenceAssetSha256, StringComparison.OrdinalIgnoreCase))
            return new(false, "REFERENCE_PIN_MISMATCH", null, evidence.Evidence.ToString(),
                "运行中参考波形或信号与冻结的批准版本不一致。");

        if (_actualRun is not { } actualRun ||
            _currentStep.Value == Guid.Empty || _currentStepOccurrence == Guid.Empty)
            throw new InvalidOperationException(
                "正式 TEST 波形比较缺少 RunId、StepId 或 StepOccurrence 身份。");
        var evaluated = await _capture.CompareWithConfigForRunAsync(
            evidence, pinned.Reference, settings.Comparison, actualRun,
            _currentStep, _currentStepOccurrence,
            _verifiedProfileDbc.GetValueOrDefault(profile.Name));
        // Inconclusive is a quality/coverage/clock failure, NOT a valid
        // measurement value that TEST variables may promote to PASS.
        var usable = evaluated.Verdict is Verdict.Pass or Verdict.Fail;
        return new(usable, evaluated.Verdict.ToString(), evaluated.Verdict.ToString(),
            string.Join(",", evaluated.Evidence.Select(x => x.ToString())),
            "Profile " + asset.Name + ": " + evaluated.Reason);
    }

    /// <summary>Explicit user action only; never silently bless a failed DUT trace as a reference.</summary>
    public WaveReference PromoteCapturedReference(string captureKey, string name)
    {
        if (!_completed.TryGetValue(captureKey, out var evidence))
            throw new InvalidOperationException("No completed capture.");
        var series = _capture.ReadEvidence(evidence.Evidence).Actual;
        return _catalog.Save(name, series);
    }

    public async Task CleanupAsync(CancellationToken ct)
    {
        foreach (var sessions in _standardCaptures.Values.ToArray())
            foreach (var session in sessions)
            {
                ct.ThrowIfCancellationRequested();
                try { await _capture.StopAsync(session.Capture, ct); }
                catch (WaveCaptureException) { /* Already invalid; never claim PASS. */ }
            }
        _standardCaptures.Clear();
        foreach (var key in _active.Keys.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            await StopAsync(key, ct);
        }
    }
}
