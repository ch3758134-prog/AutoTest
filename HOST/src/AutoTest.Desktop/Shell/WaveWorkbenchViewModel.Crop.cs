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
    private string _cropStatus = "结束采集后自动截取；可以在图上拖动 A/B 光标。";

    internal WaveCropRecord? CurrentCrop => _currentCrop;
    public bool HasCropSelection => _currentCrop?.HasSelection == true;
    public bool CanPublishSelectedCrop => _currentCrop is
        { HasSelection: true } crop &&
        crop.CaptureComplete &&
        (crop.AutomaticallyLocated || crop.ManuallyAdjusted) &&
        SelectedSession is not null && _sessionSeries.Count == 1;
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
        : "未能可靠识别有效区间";
    public IReadOnlyList<WaveActionMarker> CropActionMarkers =>
        _currentCrop?.Actions ?? [];

    /// <summary>Record real execution timestamps without touching the wave bytes.</summary>
    private void RecordActualActionTimes(TestDocument program, RealRunResult result)
    {
        _recordedActions.Clear();
        var names = program.Phases[TestPhase.Test]
            .ToDictionary(node => node.Id, node => node.Name);
        foreach (var fact in result.Facts)
        {
            if (fact.StartedUtc is not { } started ||
                fact.CompletedUtc is not { } completed ||
                completed < started || !names.TryGetValue(fact.Step, out var label) ||
                fact.Status == RealStepStatus.Skipped)
                continue;
            _recordedActions.Add(new PhysicalActionTime(started, completed, label));
        }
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
        var suggestion = WaveCropAnalysis.Suggest(signals, markers);

        // If detection is uncertain, show the full range with editable
        // cursors, not a fabricated 'automatically found' response.
        var start = suggestion.StartSeconds;
        var end = suggestion.EndSeconds;
        if (!suggestion.Reliable)
        {
            start = signals.Min(s =>
                (s.Samples[0].Sample.Time.Utc - origin).TotalSeconds);
            end = signals.Max(s =>
                (s.Samples[^1].Sample.Time.Utc - origin).TotalSeconds);
            if (end <= start) { start = null; end = null; }
        }
        return new WaveCropRecord(1, sessionId, evidenceIds,
            start, end, suggestion.Reliable, false, true,
            suggestion.Reliable
                ? "已自动截取响应区间；可拖动 A/B 光标微调。"
                : "已保留完整采样区间；请拖动 A/B 光标微调后保存。",
            markers, DateTimeOffset.UtcNow);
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
        {
            crop = crop with
            {
                AutomaticallyLocated = false,
                ManuallyAdjusted = false,
                CaptureComplete = false,
                Note = "本次执行提前中止，仅保留原始记录。请检查完整响应后再调整光标。"
            };
        }
        await Task.Run(() => WaveCropStore.Save(root, crop));
    }

    private void LoadCrop(WaveSessionItem session, string root)
    {
        try
        {
            _currentCrop = WaveCropStore.Read(root, session.Id, session.EvidenceIds);
            if (_currentCrop is null)
            {
                // A previously recorded real session can also be opened
                // and cropped; its source evidence remains unchanged.
                var generated = AnalyzeCapture(root, session.Id,
                    session.EvidenceIds, []) with
                {
                    CaptureComplete = false,
                    AutomaticallyLocated = false,
                    Note = "此记录未保存完整响应的结束依据；可查看建议范围，"
                        + "但不能自动作为正式标准，请重新采集。"
                };
                WaveCropStore.Save(root, generated);
                _currentCrop = generated;
            }
            CropStatus = _currentCrop.AutomaticallyLocated
                    ? _currentCrop.ManuallyAdjusted
                        ? "截取区间已人工调整并保存。" : _currentCrop.Note
                    : _currentCrop.ManuallyAdjusted
                        ? "人工截取区间已保存。" : _currentCrop.Note;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
            System.Text.Json.JsonException)
        {
            _currentCrop = null;
            CropStatus = "截取信息无法读取：" + ex.Message +
                "；原始波形未受影响。";
        }
        NotifyCropChanged();
    }

    private void ClearCrop()
    {
        _currentCrop = null;
        CropStatus = "采集结束后自动识别响应区间。";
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
    public void SelectCropInterval(double first, double second)
    {
        if (SelectedSession is not { } session ||
            _sessionSeries.Count != 1 || WaveSourceRoot is not { } root ||
            IsCapturing || !double.IsFinite(first) || !double.IsFinite(second))
            return;

        var series = _sessionSeries[0];
        if (series.Samples.Length < 2)
        {
            CropStatus = "没有足够的真实采样点，无法截取波形。";
            return;
        }
        var min = (series.Samples[0].Sample.Time.Utc - series.Origin.Utc).TotalSeconds;
        var max = (series.Samples[^1].Sample.Time.Utc - series.Origin.Utc).TotalSeconds;
        var begin = Math.Max(min, Math.Min(first, second));
        var end = Math.Min(max, Math.Max(first, second));
        if (!double.IsFinite(min) || !double.IsFinite(max) || end - begin < 0.01)
        {
            CropStatus = "所选的时间范围内没有足够的采样，请重新选择。";
            return;
        }
        var selected = new WaveCropRecord(1, session.Id, session.EvidenceIds,
            begin, end, false, true, _currentCrop?.CaptureComplete == true,
            "已选取区间，原始采样保留。",
            _currentCrop?.Actions ?? [], DateTimeOffset.UtcNow);
        try
        {
            WaveCropStore.Save(root, selected);
            _currentCrop = selected;
            CropStatus = "已截取 " + begin.ToString("F3", CultureInfo.InvariantCulture) +
                "—" + end.ToString("F3", CultureInfo.InvariantCulture) +
                " 秒，可微调 A/B 光标后直接保存。";
            NotifyCropChanged();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException ||
            InvalidDataException)
        {
            CropStatus = "截取区间无法保存：" + error.Message;
        }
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
        _currentCrop = next;
        NotifyCropChanged();
    }

    public void CommitCropCursor()
    {
        if (_currentCrop is not { HasSelection: true } crop ||
            SelectedSession is null || WaveSourceRoot is not { } root)
            return;
        var updated = crop with
        {
            ManuallyAdjusted = true,
            AutomaticallyLocated = false,
            Note = "人工调整后的有效区间；完整原始采样仍保留。",
            SavedUtc = DateTimeOffset.UtcNow
        };
        try
        {
            WaveCropStore.Save(root, updated);
            _currentCrop = updated;
            CropStatus = updated.Note;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CropStatus = "截取区间尚未保存：" + ex.Message;
            return;
        }
        NotifyCropChanged();
    }

    public void RestoreSuggestedCrop()
    {
        if (SelectedSession is not { } session ||
            _sessionSeries.Count == 0 || WaveSourceRoot is not { } root ||
            IsCapturing) return;
        var markers = _currentCrop?.Actions ?? [];
        if (_currentCrop is { CaptureComplete: false })
        {
            CropStatus = "本次记录的采集过程未正常结束，不能自动标为完整响应。";
            return;
        }
        var suggestion = WaveCropAnalysis.Suggest(_sessionSeries, markers);
        if (!suggestion.Reliable)
        {
            CropStatus = suggestion.Reason;
            return;
        }
        var restored = new WaveCropRecord(1, session.Id, session.EvidenceIds,
            suggestion.StartSeconds, suggestion.EndSeconds, true, false, true,
            suggestion.Reason, markers.ToArray(), DateTimeOffset.UtcNow);
        try
        {
            WaveCropStore.Save(root, restored);
            _currentCrop = restored;
            CropStatus = suggestion.Reason;
            NotifyCropChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CropStatus = "恢复自动截取失败：" + ex.Message;
        }
    }
}
