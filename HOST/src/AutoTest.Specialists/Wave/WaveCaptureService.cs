using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Specialists.Wave;

/// <summary>
/// Adapter boundary for one shared decoded-signal broadcast. Integration owns the actual
/// CAN/DBC subscription and clock mapping; Wave never opens an independent CAN receiver.
/// </summary>
public interface IWaveSignalSource
{
    ValueTask<WaveSignalSubscription> OpenAsync(SignalRef signal, CancellationToken ct);
}

public sealed record WaveSignalSubscription(TimePoint Origin,
    IAsyncEnumerable<SignalObservation> Observations);

public sealed class WaveCaptureException : IOException
{
    public string Code { get; }
    public WaveCaptureException(string code, string message) : base(message) => Code = code;
}

public sealed class WaveCaptureService : IWaveformService
{
    private const int MaxConcurrentSessions = 16;
    private readonly SemaphoreSlim _sessionSlots = new(MaxConcurrentSessions, MaxConcurrentSessions);
    private readonly IWaveSignalSource _source;
    private readonly WaveEvidenceStore _evidence;
    private readonly WaveReferenceRepository _references;
    private readonly ConcurrentDictionary<WaveCaptureId, CaptureSession> _sessions = new();

    private sealed record CaptureSession(WaveSampleBuffer Buffer,
        CancellationTokenSource StopSource, Task<WaveSeries> Completion,
        long StartedTimestamp, TimeSpan PlannedDuration);

    public WaveCaptureService(IWaveSignalSource source, WaveEvidenceStore evidence,
        WaveReferenceRepository references)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _evidence = evidence ?? throw new ArgumentNullException(nameof(evidence));
        _references = references ?? throw new ArgumentNullException(nameof(references));
    }

    public async ValueTask<WaveCaptureId> StartAsync(SignalRef signal,
        WaveCaptureConfig config, CancellationToken ct)
    {
        WaveTimeQuality.ValidateSignal(signal);
        if (config is null || config.Duration <= TimeSpan.Zero ||
            config.Duration > TimeSpan.FromHours(1) ||
            config.MaxSamples is < 2 or > 5_000_000)
            throw new ArgumentOutOfRangeException(nameof(config), "Invalid waveform capture window or capacity.");
        ct.ThrowIfCancellationRequested();
        if (!_sessionSlots.Wait(0))
            throw new WaveCaptureException("TOO_MANY_CAPTURES", "Wave session capacity exhausted.");
        WaveSignalSubscription stream;
        try { stream = await _source.OpenAsync(signal, ct).ConfigureAwait(false); }
        catch { _sessionSlots.Release(); throw; }
        if (stream is null || stream.Observations is null)
        {
            _sessionSlots.Release();
            throw new WaveCaptureException("SIGNAL_SOURCE_UNAVAILABLE", "Shared decoded signal source unavailable.");
        }
        if (stream.Origin.Quality == TimeQuality.Unknown)
        {
            _sessionSlots.Release();
            throw new WaveCaptureException("UNKNOWN_CLOCK", "Shared signal clock quality is unknown.");
        }
        var buffer = new WaveSampleBuffer(signal, stream.Origin, config.MaxSamples);
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var startedTimestamp = Stopwatch.GetTimestamp();
        stop.CancelAfter(config.Duration);
        async Task<WaveSeries> CollectAsync()
        {
            try
            {
                await foreach (var item in stream.Observations.WithCancellation(stop.Token)
                    .ConfigureAwait(false))
                {
                    // Timestamp-window bound is deterministic for replay and independent of wall speed.
                    if (item.Time.Utc - stream.Origin.Utc > config.Duration) break;
                    buffer.Append(item);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                // Duration or an explicit StopAsync: retain the partial series as evidence.
            }
            return buffer.Snapshot();
        }
        var id = WaveCaptureId.New();
        var state = new CaptureSession(buffer, stop, CollectAsync(),
            startedTimestamp, config.Duration);
        if (!_sessions.TryAdd(id, state))
        {
            stop.Cancel(); stop.Dispose();
            _sessionSlots.Release();
            throw new InvalidOperationException("Wave capture identity collision.");
        }
        return id;
    }

    /// <summary>
    /// Wait only for the remainder of the configured capture window, measured
    /// since StartAsync with a monotonic clock. No extra delay is added when
    /// earlier TEST actions already consumed the configured duration.
    /// </summary>
    public async Task WaitForDurationAsync(WaveCaptureId id, CancellationToken ct)
    {
        if (!_sessions.TryGetValue(id, out var state))
            throw new KeyNotFoundException("Wave capture not active: " + id.Value);
        var remaining = state.PlannedDuration -
            Stopwatch.GetElapsedTime(state.StartedTimestamp);
        if (remaining > TimeSpan.Zero)
            await Task.Delay(remaining, ct).ConfigureAwait(false);
    }

    public (int Samples, bool Overflow, bool Gap, bool Ended, string? Error) Status(WaveCaptureId id)
    {
        if (!_sessions.TryGetValue(id, out var session))
            throw new KeyNotFoundException("Wave capture not active: " + id.Value);
        var status = session.Buffer.Status;
        return (status.Samples, status.Overflow, status.Gap, session.Completion.IsCompleted,
            session.Completion.Exception?.GetBaseException().Message);
    }

    public WaveSeries Observe(WaveCaptureId id) =>
        _sessions.TryGetValue(id, out var session)
            ? session.Buffer.Snapshot()
            : throw new KeyNotFoundException("Wave capture not active: " + id.Value);

    public ValueTask<WaveEvidenceRef> StopAsync(WaveCaptureId id, CancellationToken ct) =>
        FinishAsync(id, true, null, null, ct);

    /// <summary>Independent tool capture retains partial evidence on source failure,
    /// marked as interrupted so it cannot establish a complete judgement.</summary>
    public ValueTask<WaveEvidenceRef> StopToolCaptureAsync(WaveCaptureId id, CancellationToken ct) =>
        FinishAsync(id, true, null, null, ct, preserveInterrupted: true);

    /// <summary>TEST-owned capture: the run identity is written INTO immutable
    /// wave bytes, not inferred later from a report row or file name.</summary>
    public ValueTask<WaveEvidenceRef> StopForRunAsync(WaveCaptureId id,
        RunId run, CancellationToken ct) =>
        FinishAsync(id, true, run, null, ct);

    public ValueTask<WaveEvidenceRef> StopForRunAsync(WaveCaptureId id,
        RunId run, StepId originatingStep, Guid stepOccurrenceId, CancellationToken ct)
    {
        if (originatingStep.Value == Guid.Empty || stepOccurrenceId == Guid.Empty)
            throw new InvalidDataException("真实 TEST 波形采集必须具有有效 StepOccurrence。");
        return FinishAsync(id, true, run, originatingStep, ct, stepOccurrenceId);
    }

    public async ValueTask<WaveEvidenceRef> CaptureAsync(SignalRef signal,
        WaveCaptureConfig config, CancellationToken ct) =>
        await CaptureForRunAsync(signal, config, null, null, ct).ConfigureAwait(false);

    public async ValueTask<WaveEvidenceRef> CaptureForRunAsync(SignalRef signal,
        WaveCaptureConfig config, RunId? run, StepId? step, CancellationToken ct)
    {
        var id = await StartAsync(signal, config, ct).ConfigureAwait(false);
        return await FinishAsync(id, false, run, step, ct).ConfigureAwait(false);
    }

    private async ValueTask<WaveEvidenceRef> FinishAsync(WaveCaptureId id,
        bool stop, RunId? run, StepId? step, CancellationToken ct,
        Guid? stepOccurrenceId = null, bool preserveInterrupted = false)
    {
        if (!_sessions.TryRemove(id, out var state))
            throw new KeyNotFoundException("Wave capture session no longer exists.");
        try
        {
            if (stop) state.StopSource.Cancel();
            WaveSeries series;
            try { series = await state.Completion.WaitAsync(ct).ConfigureAwait(false); }
            catch (Exception error) when (preserveInterrupted && !ct.IsCancellationRequested &&
                error is not OutOfMemoryException)
            {
                state.Buffer.MarkInterrupted();
                series = state.Buffer.Snapshot();
            }
            ct.ThrowIfCancellationRequested();
            if (series.Samples.Length == 0)
                throw new WaveCaptureException("NO_SAMPLES", "Wave capture completed without valid samples.");
            var evidenceId = EvidenceRef.New();
            _evidence.Write(new WaveEvidenceDocument(evidenceId, "Capture", series,
                null, null, null, null, null, null, run, step, DateTimeOffset.UtcNow)
            {
                StepOccurrenceId = stepOccurrenceId
            });
            return new WaveEvidenceRef(evidenceId, series.SourceRevision, series.Signal.Unit,
                series.Origin.Quality);
        }
        finally
        {
            state.StopSource.Cancel();
            state.StopSource.Dispose();
            _sessionSlots.Release();
        }
    }

    public ValueTask<ComparisonResult> CompareAsync(WaveEvidenceRef evidence,
        ReferenceRef reference, CompareProfile profile) =>
        CompareForRunAsync(evidence, reference, profile, null, null);

    public ValueTask<ComparisonResult> CompareForRunAsync(WaveEvidenceRef evidence,
        ReferenceRef reference, CompareProfile profile, RunId? run, StepId? step)
    {
        if (profile is null) throw new ArgumentNullException(nameof(profile));
        return CompareWithConfigForRunAsync(evidence, reference,
            WaveComparisonConfig.FromContract(profile), run, step);
    }

    /// <summary>
    /// Use the complete authored waveform criteria (including time/coverage constraints)
    /// instead of flattening a wave configuration down to a two-field CompareProfile.
    /// The analysis and its criteria are persisted as separate evidence from the test verdict.
    /// </summary>
    public ValueTask<ComparisonResult> CompareWithConfigForRunAsync(WaveEvidenceRef evidence,
        ReferenceRef reference, WaveComparisonConfig config, RunId? run = null,
        StepId? step = null, Guid? stepOccurrenceId = null,
        bool verifiedEquivalentDbc = false, WaveSeries? comparisonSeries = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        WaveEvidenceDocument captured;
        WaveReference expected;
        try
        {
            captured = _evidence.Read(evidence.Evidence);
            if (captured.Kind != "Capture" ||
                !captured.Actual.SourceRevision.Matches(evidence.SourceRevision) ||
                captured.Actual.Signal.Unit != evidence.Unit ||
                captured.Actual.Origin.Quality != evidence.Quality)
                throw new InvalidDataException("Pinned capture identity/version/unit differs.");
            if (run.HasValue && captured.Run != run ||
                step.HasValue && !run.HasValue && captured.Step != step)
                throw new InvalidDataException("Run/step context differs from captured evidence.");
            // The WaveStart and WaveCompare are distinct real TEST steps and
            // have distinct StepOccurrence IDs. They must share the RunId
            // and the same immutable capture, not pretend to be one step.
            expected = _references.LoadReference(reference);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            return ValueTask.FromResult(new ComparisonResult(Verdict.Error, null,
                "WAVE_REFERENCE_OR_EVIDENCE_UNAVAILABLE: " + ex.Message,
                ImmutableArray.Create(evidence.Evidence)));
        }

        // A TEST crop is derived only from the full immutable capture by the
        // standard authoring algorithm. Never trust an arbitrary shorter
        // section passed by the caller as legitimate comparison evidence.
        if (comparisonSeries is not null &&
            !WaveCropAnalysis.IsCanonicalTestSection(captured.Actual, comparisonSeries))
            return ValueTask.FromResult(new ComparisonResult(Verdict.Error, null,
                "WAVE_CROP_NOT_VERIFIED: 自动截取数据与原始采集证据不一致。",
                ImmutableArray.Create(evidence.Evidence)));
        var compared = comparisonSeries ?? captured.Actual;
        var evaluation = WaveComparator.Compare(compared, expected.Series,
            config, verifiedEquivalentDbc);
        var comparisonId = EvidenceRef.New();
        _evidence.Write(new WaveEvidenceDocument(comparisonId, "Comparison", compared,
            expected.Series, reference, expected.Name, evidence.Evidence, config, evaluation,
            run ?? captured.Run, step ?? captured.Step, DateTimeOffset.UtcNow)
        {
            StepOccurrenceId = stepOccurrenceId ?? captured.StepOccurrenceId,
            VerifiedEquivalentDbc = verifiedEquivalentDbc
        });
        return ValueTask.FromResult(new ComparisonResult(evaluation.Verdict, evaluation.Coverage,
            evaluation.Code + ": " + evaluation.Reason,
            ImmutableArray.Create(evidence.Evidence, comparisonId)));
    }

    /// <summary>
    /// A feature verdict and its exact editable limits are append-only,
    /// independently re-computable evidence. This MUST NOT synthesize or
    /// replace any original ECU CAN samples.
    /// </summary>
    public ValueTask<ComparisonResult> EvaluateFeaturesForRunAsync(
        WaveEvidenceRef evidence, ReferenceRef reference,
        IReadOnlyList<WaveFeatureRule> rules, RunId run, StepId step,
        Guid occurrence, bool verifiedEquivalentDbc, WaveSeries section)
    {
        WaveFeatureRules.Validate(rules);
        var captured = _evidence.Read(evidence.Evidence);
        if (captured.Kind != "Capture" || captured.Run != run ||
            !captured.Actual.SourceRevision.Matches(evidence.SourceRevision) ||
            captured.Actual.Signal.Unit != evidence.Unit ||
            captured.Actual.Origin.Quality != evidence.Quality ||
            !WaveCropAnalysis.IsCanonicalTestSection(captured.Actual, section))
            throw new InvalidDataException("真实波形与自动截取的原始证据不匹配。");
        var expected = _references.LoadReference(reference);
        var result = WaveFeatureAnalysis.Evaluate(section, expected.Series, rules,
            verifiedEquivalentDbc);
        var id = EvidenceRef.New();
        _evidence.Write(new WaveEvidenceDocument(id, "Features", section,
            expected.Series, reference, expected.Name, evidence.Evidence, null,
            null, run, step, DateTimeOffset.UtcNow)
        {
            StepOccurrenceId = occurrence,
            VerifiedEquivalentDbc = verifiedEquivalentDbc,
            FeatureRules = rules.ToArray(),
            FeatureEvaluation = result
        });
        // Verify both the immutable checksum and independently recomputed
        // feature measurements before handing evidence to the TEST executor.
        _ = _evidence.Read(id);
        return ValueTask.FromResult(new ComparisonResult(result.Verdict, 1,
            result.Code + ": " + result.Summary,
            ImmutableArray.Create(evidence.Evidence, id)));
    }

    public WaveEvidenceDocument ReadEvidence(EvidenceRef id) => _evidence.Read(id);
}

/// <summary>
/// Fixed synthetic replay: deterministic SignalObservation sequence. It cannot claim physical CAN.
/// The fixture must explicitly declare Replay or Simulation time provenance.
/// </summary>
public sealed class WaveReplaySignalSource : IWaveSignalSource
{
    private readonly SignalRef _signal;
    private readonly TimePoint _origin;
    private readonly ImmutableArray<SignalObservation> _observations;

    public WaveReplaySignalSource(SignalRef signal, TimePoint origin,
        IEnumerable<SignalObservation> observations)
    {
        WaveTimeQuality.ValidateSignal(signal);
        if (!((origin.Source == TimeSource.Replay && origin.Quality == TimeQuality.ReplayDerived) ||
              (origin.Source == TimeSource.Simulation && origin.Quality == TimeQuality.Simulated)))
            throw new ArgumentException("Mock source must preserve Replay/Simulation provenance.");
        _signal = signal;
        _origin = origin;
        _observations = observations?.ToImmutableArray() ??
            throw new ArgumentNullException(nameof(observations));
    }

    public ValueTask<WaveSignalSubscription> OpenAsync(SignalRef signal, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (signal != _signal)
            throw new WaveCaptureException("SIGNAL_NOT_FOUND", "Replay SignalRef differs from fixture.");
        return ValueTask.FromResult(new WaveSignalSubscription(_origin, Enumerate(ct)));
    }

    private async IAsyncEnumerable<SignalObservation> Enumerate(
        [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var observation in _observations)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return observation;
        }
    }
}
