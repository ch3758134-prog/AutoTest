using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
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
            _frozenReferences.Add(mapping.Name, matches[0]);
        }
    }

    public ConfiguredWavePort(ProjectWorkspaceService projects,
        LiveDbcSignalService signals, OpenProjectContext? runProject = null)
    {
        _projects = projects;
        _signals = signals;
        _runProject = runProject;
        var context = _runProject ?? _projects.Current ??
            throw new InvalidOperationException("An open project is required for wave evidence.");
        var root = Path.Combine(context.RootDirectory, "wave-records");
        _catalog = new WaveReferenceCatalog(Path.Combine(root, "references"));
        _capture = new WaveCaptureService(_signals, new WaveEvidenceStore(Path.Combine(root, "evidence")),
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
        if (!settings.DbcAssetId.HasValue ||
            settings.DbcAssetId.Value != signal.DbcAsset.Id.Value ||
            settings.DbcAssetRevision != signal.DbcAsset.Revision.Value ||
            !string.Equals(settings.DbcAssetFingerprint,
                signal.DbcAsset.Fingerprint.Sha256, StringComparison.OrdinalIgnoreCase) ||
            settings.Bus != signal.Role || settings.CanId != signal.FrameId ||
            settings.SignalName != signal.SignalName || settings.Unit != signal.Unit)
            return new(false, "PROFILE_SIGNAL_MISMATCH", null, evidence.Evidence.ToString(),
                "Wave profile must refer to the exact captured DBC signal, revision, bus and unit.");
        if (_runProject is null &&
            _projects.Current?.ManifestPath != project.ManifestPath)
            throw new InvalidOperationException("Project changed during waveform analysis.");
        // The configured reference is frozen before run. A per-step name is
        // permitted only when it is the SAME approved reference.
        if (!_frozenReferences.TryGetValue(profile.Name, out var pinned) ||
            pinned.Name != settings.ReferenceName ||
            (referenceKey.Length > 0 && referenceKey != pinned.Name) ||
            pinned.Signal != signal ||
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
            _currentStep, _currentStepOccurrence);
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
        foreach (var key in _active.Keys.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            await StopAsync(key, ct);
        }
    }
}
