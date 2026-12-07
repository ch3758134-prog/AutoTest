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
    /// <summary>
    /// Find one motor-current activity: the first sustained departure from
    /// zero through the final return to zero. Intermediate returns do NOT
    /// split the wave. No guessed actuator duration or TEST verdict is used.
    /// If either boundary is unclear, the caller retains the full capture.
    /// </summary>
    public static WaveCropSuggestion Suggest(IReadOnlyList<WaveSeries> signals,
        IReadOnlyList<WaveActionMarker> markers)
    {
        // A capture case records one signal. Other wave types and multi-lane
        // sessions may still be examined or manually cropped in full.
        if (signals is not { Count: 1 } ||
            signals[0] is not { } signal ||
            signal.Samples.Length < 8 ||
            !WaveTimeQuality.Describe(signal).CanJudge)
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        var samples = signal.Samples;
        var peak = samples.Max(sample => Math.Abs(sample.Sample.Value));
        if (!double.IsFinite(peak) || peak <= 1e-8)
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        // The current value is interpreted relative to physical zero, not
        // to the first reading (which may already be within an action).
        // 4% of observed peak removes small zero-level jitter without fixed
        // device-specific amperage thresholds.
        var threshold = Math.Max(1e-8, peak * 0.04);
        var active = samples.Select(sample =>
            Math.Abs(sample.Sample.Value) > threshold).ToArray();

        // Consecutive samples suppress isolated CAN noise. Keep all
        // intervening low/zero sections between the first and last runs.
        const int stableSamples = 3;
        int firstActive = -1;
        int lastActive = -1;
        for (var i = 0; i <= active.Length - stableSamples; i++)
        {
            if (!active[i] || !active[i + 1] || !active[i + 2])
                continue;
            if (firstActive < 0) firstActive = i;
            lastActive = i + stableSamples - 1;
        }

        // Auto-boundaries require actual zero-level samples both BEFORE the
        // departure and AFTER the final return. Otherwise use the full range.
        if (firstActive < stableSamples ||
            lastActive < 0 || active.Length - lastActive - 1 < stableSamples)
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        var origin = signal.Origin.Utc;
        var first = (samples[0].Sample.Time.Utc - origin).TotalSeconds;
        var last = (samples[^1].Sample.Time.Utc - origin).TotalSeconds;
        // A little physical baseline either side avoids cutting the edges.
        var sampleSpacing = (last - first) / Math.Max(1, samples.Length - 1);
        var padding = Math.Clamp(sampleSpacing * 2, 0.04, 0.20);
        var depart = (samples[firstActive].Sample.Time.Utc - origin).TotalSeconds;
        var returned = (samples[lastActive + 1].Sample.Time.Utc - origin).TotalSeconds;
        var begin = Math.Max(first, depart - padding);
        var end = Math.Min(last, returned + padding);
        if (!double.IsFinite(begin) || !double.IsFinite(end) || end <= begin)
            return new(null, null, "保留完整波形，可直接调整 A/B。");

        return new(begin, end, "已截取电流离开零点至回到零点的完整区间。");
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
