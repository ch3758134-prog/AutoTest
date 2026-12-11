using System.IO;
using System.Globalization;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;

namespace AutoTest.Desktop.Shell;

public sealed partial class WaveWorkbenchViewModel
{
    // Physical step timing comes from real TEST facts; no guessed KEY schedule.
    private sealed record PhysicalActionTime(DateTimeOffset StartUtc,
        DateTimeOffset EndUtc, string Label);
    private readonly List<PhysicalActionTime> _recordedActions = new();
    private bool _cropRunCompletedNormally;
    private WaveCropRecord? _currentCrop;
    private string _cropStatus = "";
    private readonly SemaphoreSlim _cropWriter = new(1, 1);
    private long _cropWriteVersion;
    private Task _lastCropWrite = Task.CompletedTask;
    private Exception? _cropPersistenceFailure;

    // Cursor edits are immediate in memory; only the most recent position
    // is persisted outside the WPF input event handler.
    private void QueuePersistCrop(string root, WaveCropRecord crop)
    {
        var version = Interlocked.Increment(ref _cropWriteVersion);
        _lastCropWrite = WriteAsync();

        async Task WriteAsync()
        {
            await _cropWriter.WaitAsync();
            try
            {
                if (version != Interlocked.Read(ref _cropWriteVersion)) return;
                await Task.Run(() => WaveCropStore.Save(root, crop));
                _cropPersistenceFailure = null;
                if (!_closed && SelectedSession?.Id == crop.SessionId &&
                    WaveSourceRoot == root &&
                    CropStatus.StartsWith("A/B 已调整，但保存位置失败", StringComparison.Ordinal))
                    CropStatus = "";
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                    "Wave crop persistence", error);
                if (version == Interlocked.Read(ref _cropWriteVersion))
                    _cropPersistenceFailure = error;
                if (!_closed && SelectedSession?.Id == crop.SessionId &&
                    WaveSourceRoot == root)
                    CropStatus = "A/B 已调整，但保存位置失败：" + error.Message;
            }
            finally { _cropWriter.Release(); }
        }
    }

    // The latest write waits behind any earlier queued saves on _cropWriter.
    // Closing the workbench must not discard a just-adjusted A/B interval.
    private async Task FlushCropWritesAsync()
    {
        await _lastCropWrite;
        if (_cropPersistenceFailure is { } failure)
            throw new IOException("A/B 光标调整未能保存；请检查波形目录后重试关闭。", failure);
    }

    internal WaveCropRecord? CurrentCrop => _currentCrop;
    public bool HasCropSelection => _currentCrop?.HasSelection == true;
    public bool CanPublishSelectedCrop => _currentCrop is
        { HasSelection: true } crop &&
        SelectedSession is not null && !_isSessionLoading &&
        _sessionSeries.Count is >= 1 and <= 12 &&
        WaveCropAnalysis.HasSamplesInInterval(_sessionSeries,
            crop.StartSeconds!.Value, crop.EndSeconds!.Value);


    public string CropStatus
    {
        get => _cropStatus;
        private set => SetProperty(ref _cropStatus, value);
    }
    public string CropRange => _currentCrop?.HasSelection == true
        ? "A " + _currentCrop.StartSeconds!.Value.ToString("F3",
            CultureInfo.InvariantCulture) + " s  —  B " +
            _currentCrop.EndSeconds!.Value.ToString("F3",
            CultureInfo.InvariantCulture) + " s"
        : "拖动 A/B 选择波形范围";
    public IReadOnlyList<WaveActionMarker> CropActionMarkers =>
        _currentCrop?.Actions ?? [];

    /// <summary>Record real execution timestamps without touching the wave bytes.</summary>
    private void RecordActualActionTimes(TestDocument program, RealRunResult result)
    {
        _recordedActions.Clear();
        // Walk the expanded TEST tree so nested IF/LOOP/public-flow actions
        // use their actual authored names rather than disappearing from A/B
        // annotations. Only TEST-phase runtime occurrences are action markers.
        var names = program.Walk().GroupBy(node => node.Id)
            .ToDictionary(group => group.Key, group => group.First().Name);
        foreach (var fact in result.Facts)
        {
            if (fact.Phase != TestPhase.Test ||
                fact.StartedUtc is not { } started ||
                fact.CompletedUtc is not { } completed ||
                completed < started || !names.TryGetValue(fact.Step, out var label) ||
                fact.Status == RealStepStatus.Skipped)
                continue;
            _recordedActions.Add(new PhysicalActionTime(started, completed, label));
        }
    }

    /// <summary>
    /// The measured samples, not a separate cut file, are the source of
    /// truth. Any valid recorded wave has an editable full-range selection.
    /// Automatic zero-current detection is only an optional default.
    /// </summary>
    private static WaveCropRecord BuildCrop(Guid sessionId, Guid[] evidenceIds,
        IReadOnlyList<WaveSeries> signals, IReadOnlyList<WaveActionMarker> markers)
    {
        if (signals.Count == 0 || signals.Any(x => x.Samples.Length < 2))
            return new WaveCropRecord(1, sessionId, evidenceIds, null, null,
                false, false, false, "", markers.ToArray(), DateTimeOffset.UtcNow);

        var origin = signals.Min(s => s.Origin.Utc);
        var suggestion = WaveCropAnalysis.Suggest(signals, markers);
        var first = signals.Min(s =>
            (s.Samples[0].Sample.Time.Utc - origin).TotalSeconds);
        var last = signals.Max(s =>
            (s.Samples[^1].Sample.Time.Utc - origin).TotalSeconds);
        var validBounds = double.IsFinite(first) && double.IsFinite(last) &&
            last > first;
        var automatic = suggestion.Reliable && validBounds &&
            WaveCropAnalysis.HasSamplesInInterval(signals, suggestion.StartSeconds!.Value,
                suggestion.EndSeconds!.Value);
        return new WaveCropRecord(1, sessionId, evidenceIds,
            !validBounds ? null : automatic ? suggestion.StartSeconds : first,
            !validBounds ? null : automatic ? suggestion.EndSeconds : last,
            automatic, false, true, "", markers.ToArray(), DateTimeOffset.UtcNow);
    }

    private static WaveCropRecord AnalyzeCapture(string root, Guid sessionId,
        Guid[] evidenceIds, IReadOnlyList<PhysicalActionTime> actionTimes)
    {
        var store = new WaveEvidenceStore(Path.Combine(root, "evidence"));
        var signals = evidenceIds.Select(id =>
            store.Read(new EvidenceRef(id)).Actual).ToArray();
        var origin = signals.Min(s => s.Origin.Utc);
        var markers = actionTimes.Select(a => new WaveActionMarker(
            (a.StartUtc - origin).TotalSeconds,
            (a.EndUtc - origin).TotalSeconds, a.Label)).ToArray();
        return BuildCrop(sessionId, evidenceIds, signals, markers);
    }

    // Persisting the current cursor positions is useful for revisiting a
    // session. Failure here cannot invalidate the actual wave or disable the
    // explicit Save Standard action.
    private static void TryPersistCrop(string root, WaveCropRecord crop)
    {
        try { WaveCropStore.Save(root, crop); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Text.Json.JsonException)
        {
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Wave crop cursor sidecar", error);
        }
    }

    /// <summary>Called only after the independent immutable capture and session
    /// index have been persisted. Failure leaves those sources intact.</summary>
    private async Task SaveAutomaticCropAsync(string root, Guid sessionId,
        Guid[] evidenceIds, bool complete)
    {
        var markers = _recordedActions.ToArray();
        var crop = await Task.Run(() => AnalyzeCapture(root, sessionId,
            evidenceIds, markers));
        if (!complete)
            crop = crop with { CaptureComplete = false };
        await Task.Run(() => TryPersistCrop(root, crop));
    }

    private static WaveCropRecord ReadOrBuildCrop(WaveSessionItem session,
        string root, IReadOnlyList<WaveSeries> actual)
    {
        // Prefer the engineer's previously adjusted A/B if readable.
        // An absent/corrupt cut sidecar never hides measured samples.
        WaveCropRecord? saved = null;
        try { saved = WaveCropStore.Read(root, session.Id, session.EvidenceIds); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or System.Text.Json.JsonException)
        {
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Wave crop metadata read", error);
        }

        // Preserve an explicit manual A/B. Otherwise always calculate the
        // current zero-to-zero recommendation from the real samples, instead
        // of accepting a stale suggestion from an older algorithm.
        return saved is { HasSelection: true, ManuallyAdjusted: true }
            ? saved
            : BuildCrop(session.Id, session.EvidenceIds, actual, saved?.Actions ?? []);
    }

    private void ApplyLoadedCrop(WaveCropRecord crop)
    {
        _currentCrop = crop;
        CropStatus = crop.HasSelection ? "" : "本次记录没有足够采样点。";
        NotifyCropChanged();
    }

    private void ClearCrop()
    {
        _currentCrop = null;
        CropStatus = "";
        NotifyCropChanged();
    }

    private void NotifyCropChanged()
    {
        RaisePropertyChanged(nameof(CurrentCrop));
        RaisePropertyChanged(nameof(HasCropSelection));
        RaisePropertyChanged(nameof(CanPublishSelectedCrop));
        RaisePropertyChanged(nameof(CropRange));
        RaisePropertyChanged(nameof(CropActionMarkers));
        SaveStandardCommand?.RaiseCanExecuteChanged();
        NotifyChartChanged();
    }

    /// <summary>
    /// Choose an A/B interval on the already recorded signal. The only saved
    /// change is the crop range, not the original ECU samples.
    /// </summary>
    /// <summary>Update A/B in memory first; metadata storage is optional.</summary>
    public void SelectCropInterval(double first, double second)
    {
        if (SelectedSession is not { } session ||
            _sessionSeries.Count is < 1 or > 12 ||
            IsCapturing || !double.IsFinite(first) || !double.IsFinite(second))
            return;

        if (_sessionSeries.Any(series => series.Samples.Length < 2)) return;
        var origin = _sessionSeries.Min(s => s.Origin.Utc);
        var min = _sessionSeries.Min(series =>
            (series.Samples[0].Sample.Time.Utc - origin).TotalSeconds);
        var max = _sessionSeries.Max(series =>
            (series.Samples[^1].Sample.Time.Utc - origin).TotalSeconds);
        var begin = Math.Max(min, Math.Min(first, second));
        var end = Math.Min(max, Math.Max(first, second));
        if (!double.IsFinite(min) || !double.IsFinite(max) || end <= begin)
            return;

        // Automatic and manual A/B use the same true-sample requirement.
        if (!WaveCropAnalysis.HasSamplesInInterval(_sessionSeries, begin, end))
        {
            CropStatus = "请调整 A/B，让每一路信号都包含至少两个采样点。";
            return;
        }

        _currentCrop = new WaveCropRecord(1, session.Id, session.EvidenceIds,
            begin, end, false, true, true, "",
            _currentCrop?.Actions ?? [], DateTimeOffset.UtcNow);
        CropStatus = "";
        NotifyCropChanged();
        if (WaveSourceRoot is { } root)
            QueuePersistCrop(root, _currentCrop);
    }

    public void PreviewCropCursor(bool startCursor, double seconds)
    {
        if (_currentCrop is not { HasSelection: true } crop ||
            _sessionSeries.Count == 0 || IsCapturing ||
            !double.IsFinite(seconds)) return;
        var origin = _sessionSeries.Min(s => s.Origin.Utc);
        var min = _sessionSeries.Min(s =>
            (s.Samples[0].Sample.Time.Utc - origin).TotalSeconds);
        var max = _sessionSeries.Max(s =>
            (s.Samples[^1].Sample.Time.Utc - origin).TotalSeconds);
        if (max - min < 0.02) return;
        var next = startCursor
            ? crop with { StartSeconds = Math.Clamp(seconds, min,
                Math.Min(max - 0.01, crop.EndSeconds!.Value - 0.01)) }
            : crop with { EndSeconds = Math.Clamp(seconds,
                Math.Max(min + 0.01, crop.StartSeconds!.Value + 0.01), max) };
        if (!WaveCropAnalysis.HasSamplesInInterval(_sessionSeries,
                next.StartSeconds!.Value, next.EndSeconds!.Value))
        {
            CropStatus = "请调整 A/B，让每一路信号都包含至少两个采样点。";
            return;
        }
        CropStatus = "";
        _currentCrop = next;
        // Update the small A/B overlay, not the entire evidence drawing.
        RaisePropertyChanged(nameof(CropRange));
    }

    public void CommitCropCursor()
    {
        if (_currentCrop is not { HasSelection: true } crop ||
            SelectedSession is null) return;
        if (!WaveCropAnalysis.HasSamplesInInterval(_sessionSeries,
                crop.StartSeconds!.Value, crop.EndSeconds!.Value))
        {
            CropStatus = "请调整 A/B，让每一路信号都包含至少两个采样点。";
            return;
        }
        _currentCrop = crop with
        {
            ManuallyAdjusted = true,
            AutomaticallyLocated = false,
            SavedUtc = DateTimeOffset.UtcNow
        };
        CropStatus = "";
        NotifyCropChanged();
        if (WaveSourceRoot is { } root)
            QueuePersistCrop(root, _currentCrop);
    }

    public void RestoreSuggestedCrop()
    {
        if (SelectedSession is not { } session ||
            _sessionSeries.Count is < 1 or > 12 || IsCapturing) return;
        _currentCrop = BuildCrop(session.Id, session.EvidenceIds,
            _sessionSeries, _currentCrop?.Actions ?? []);
        CropStatus = _currentCrop is { HasSelection: true }
            ? "" : "本次记录没有足够采样点。";
        NotifyCropChanged();
        if (_currentCrop is not null && WaveSourceRoot is { } root)
            QueuePersistCrop(root, _currentCrop);
    }

}
