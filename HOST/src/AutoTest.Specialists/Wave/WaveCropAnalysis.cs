using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Specialists.Wave;

/// <summary>
/// 实测波形建议截取。所有时间均相对同一次记录的最早 Origin.UTC；
/// 不改变原始证据、不推测 KEY 已物理释放、不产生 TEST 合格结论。
/// </summary>
public sealed record WaveActionMarker(double StartSeconds, double EndSeconds, string Label);
public sealed record WaveCropSuggestion(double? StartSeconds, double? EndSeconds,
    string Reason)
{
    public bool Reliable => StartSeconds.HasValue && EndSeconds.HasValue &&
        EndSeconds.Value > StartSeconds.Value;
}

public static class WaveCropAnalysis
{
    public static WaveCropSuggestion Suggest(IReadOnlyList<WaveSeries> signals,
        IReadOnlyList<WaveActionMarker> markers)
    {
        if (signals is null || signals.Count is < 1 or > 12 ||
            signals.Any(s => s is null || s.Samples.Length < 12 ||
                !WaveTimeQuality.Describe(s).CanJudge))
            return new(null, null, "采样数量或时间质量不足，已保留完整原始波形。");

        var origin = signals.Min(s => s.Origin.Utc);
        // Use the shared observed interval, never the union. A lane that
        // stopped reporting cannot silently be treated as settled just
        // because another lane continued to produce CAN messages.
        var first = signals.Max(s => s.Samples[0].Sample.Time.Utc);
        var last = signals.Min(s => s.Samples[^1].Sample.Time.Utc);
        if (last <= first)
            return new(null, null, "各路信号没有共同的真实采样时间段。");
        var seconds = (last - first).TotalSeconds;
        if (seconds < 0.6)
            return new(null, null, "记录时间太短，无法可靠识别完整 ECU 响应。");

        DateTimeOffset? firstChange = null;
        DateTimeOffset? lastChange = null;
        double maxInterval = 0;
        foreach (var signal in signals)
        {
            var samples = signal.Samples.Where(x =>
                x.Sample.Time.Utc >= first && x.Sample.Time.Utc <= last).ToArray();
            if (samples.Length < 12)
                return new(null, null, "共同采样窗口内部分信号数据不足。");
            var times = samples.Select(x => x.Sample.Time.Utc).ToArray();
            var values = samples.Select(x => x.Sample.Value).ToArray();
            var baseCount = Math.Min(15, Math.Max(3, values.Length / 8));
            var baseline = values.Take(baseCount).Order().ElementAt(baseCount / 2);
            var variation = values.Max() - values.Min();
            var noise = values.Take(baseCount)
                .Max(v => Math.Abs(v - baseline));
            var threshold = Math.Max(variation * 0.07, Math.Max(noise * 4, 1e-8));
            var significant = 0;
            for (var i = 1; i < values.Length; i++)
            {
                var interval = (times[i] - times[i - 1]).TotalSeconds;
                maxInterval = Math.Max(maxInterval, interval);
                // Absolute departure finds a steady plateau; a real transition
                // prevents ignoring a later reverse or return-to-baseline.
                var changed = Math.Abs(values[i] - values[i - 1]) > threshold;
                var active = Math.Abs(values[i] - baseline) > threshold;
                if (changed || (active && significant == 0))
                {
                    var when = times[i];
                    if (!firstChange.HasValue || when < firstChange) firstChange = when;
                    if (changed && (!lastChange.HasValue || when > lastChange))
                        lastChange = when;
                    significant++;
                }
            }
        }

        if (!firstChange.HasValue || !lastChange.HasValue)
            return new(null, null, "未识别到明确的有效电流变化，请检查信号或手动保留原始记录。");
        var quietWindow = Math.Max(0.35, maxInterval * 3);
        if ((last - lastChange.Value).TotalSeconds < quietWindow)
            return new(null, null, "记录末尾仍有变化或稳定观察时间不足，暂不自动截取。");

        var actionStart = markers is { Count: > 0 }
            ? markers.Min(m => m.StartSeconds) : double.NaN;
        var actionEnd = markers is { Count: > 0 }
            ? markers.Max(m => m.EndSeconds) : double.NaN;
        var responseStart = (firstChange.Value - origin).TotalSeconds;
        var responseEnd = (lastChange.Value - origin).TotalSeconds;
        var earliest = (first - origin).TotalSeconds;
        var latest = (last - origin).TotalSeconds;
        if (double.IsFinite(actionEnd) && actionEnd > latest - Math.Max(0.15, maxInterval))
            return new(null, null, "动作结束后没有足够的真实采样，不能确认响应已结束。");

        var begin = Math.Max(earliest,
            Math.Min(responseStart, double.IsFinite(actionStart) ? actionStart : responseStart) -
            Math.Max(0.15, maxInterval * 2));
        var end = Math.Min(latest,
            Math.Max(responseEnd, double.IsFinite(actionEnd) ? actionEnd : responseEnd) +
            Math.Max(0.20, maxInterval * 2));
        if (end <= begin || signals.Any(s => s.Samples.Count(v =>
            (v.Sample.Time.Utc - origin).TotalSeconds >= begin &&
            (v.Sample.Time.Utc - origin).TotalSeconds <= end) < 2))
            return new(null, null, "统一截取区间内部分信号不足两次采样，无法生成建议。");
        return new(begin, end, "已依据实测变化和动作时间确定建议区间，请核对两侧虚线光标。");
    }

    /// <summary>
    /// 用同一绝对 UTC 区间截取全部信号。保留原始来源、故障质量标记与样本证据；
    /// 新的共同 Origin 只用于标准波形的同步时间轴，不写回原始记录。
    /// </summary>
    public static WaveSeries[] ForStandard(IReadOnlyList<WaveSeries> signals,
        double beginSeconds, double endSeconds)
    {
        if (signals is null || signals.Count == 0 ||
            !double.IsFinite(beginSeconds) || !double.IsFinite(endSeconds) ||
            endSeconds <= beginSeconds)
            throw new InvalidDataException("截取光标范围无效。");
        if (signals.Any(s => !WaveTimeQuality.Describe(s).CanJudge) ||
            signals.Select(s => (s.Origin.Source, s.Origin.Quality)).Distinct().Count() != 1)
            throw new InvalidDataException("信号时间来源或质量不一致，不能形成统一标准波形。");

        var originUtc = signals.Min(s => s.Origin.Utc);
        var begin = originUtc.AddSeconds(beginSeconds);
        var end = originUtc.AddSeconds(endSeconds);
        var sections = signals.Select(s => s.Samples
            .Where(v => v.Sample.Time.Utc >= begin && v.Sample.Time.Utc <= end)
            .ToImmutableArray()).ToArray();
        if (sections.Any(s => s.Length < 2))
            throw new InvalidDataException("截取区间内存在样本不足的信号。");
        var sharedOrigin = sections.Select(s => s[0].Sample.Time)
            .OrderBy(t => t.Utc).First();
        if (sections.Any(s => s[0].Sample.Time.MonotonicTicks <
            sharedOrigin.MonotonicTicks))
            throw new InvalidDataException("多路信号的时钟不同步，不能裁剪成共同标准。");
        return signals.Select((source, i) => source with
        {
            Origin = sharedOrigin,
            Samples = sections[i],
            InputEvidence = sections[i].Select(v => v.SourceEvidence)
                .Distinct().ToImmutableArray()
        }).ToArray();
    }
}
