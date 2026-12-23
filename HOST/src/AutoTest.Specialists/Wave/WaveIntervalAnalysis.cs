namespace AutoTest.Specialists.Wave;

public sealed record WaveIntervalResult(bool Available, string Code, string Reason,
    double? DurationSeconds, double? Minimum, double? Maximum, double? PeakToPeak,
    double? TimeWeightedMean, double? Integral, string Unit);

/// <summary>Calculates on the original ordered samples, with linear endpoint
/// interpolation only inside an explicitly bounded valid sample interval.</summary>
public static class WaveIntervalAnalysis
{
    public static WaveIntervalResult Calculate(WaveSeries series, double startSeconds,
        double endSeconds, double maximumGapSeconds)
    {
        WaveIntervalResult Missing(string code, string reason) =>
            new(false, code, reason, null, null, null, null, null, null, series.Signal.Unit);
        if (!double.IsFinite(startSeconds) || !double.IsFinite(endSeconds) ||
            endSeconds <= startSeconds || !double.IsFinite(maximumGapSeconds) ||
            maximumGapSeconds <= 0)
            return Missing("INVALID_INTERVAL", "区间及最大有效采样间隔必须明确且有效。");
        var quality = WaveTimeQuality.Describe(series);
        if (!quality.CanJudge) return Missing(quality.Code, quality.Reason);
        var samples = series.Samples;
        var times = samples.Select(s => (s.Sample.Time.Utc - series.Origin.Utc).TotalSeconds).ToArray();
        if (startSeconds < times[0] || endSeconds > times[^1])
            return Missing("INSUFFICIENT_COVERAGE", "原始样本没有覆盖完整 A/B 区间。");
        double ValueAt(double time)
        {
            var index = Array.BinarySearch(times, time);
            if (index >= 0) return samples[index].Sample.Value;
            var high = ~index;
            var low = high - 1;
            var fraction = (time - times[low]) / (times[high] - times[low]);
            return samples[low].Sample.Value +
                fraction * (samples[high].Sample.Value - samples[low].Sample.Value);
        }
        for (var i = 1; i < times.Length; i++)
            if (times[i] > startSeconds && times[i - 1] < endSeconds &&
                times[i] - times[i - 1] > maximumGapSeconds + 1e-12)
                return Missing("SAMPLING_GAP", "所选区间包含超过配置上限的采样间隔。");
        var previousTime = startSeconds;
        var previousValue = ValueAt(startSeconds);
        var min = previousValue;
        var max = previousValue;
        var integral = 0d;
        void Add(double time, double value)
        {
            integral += (previousValue + value) * (time - previousTime) / 2;
            min = Math.Min(min, value);
            max = Math.Max(max, value);
            previousTime = time;
            previousValue = value;
        }
        for (var i = 0; i < times.Length; i++)
            if (times[i] > startSeconds && times[i] < endSeconds)
                Add(times[i], samples[i].Sample.Value);
        Add(endSeconds, ValueAt(endSeconds));
        var duration = endSeconds - startSeconds;
        if (!double.IsFinite(integral) || !double.IsFinite(max - min) ||
            !double.IsFinite(integral / duration))
            return Missing("NUMERIC_OVERFLOW", "区间计算超出有限数值范围。");
        return new(true, "OK", "由原始样本计算。", duration, min, max, max - min,
            integral / duration, integral, series.Signal.Unit);
    }
}
