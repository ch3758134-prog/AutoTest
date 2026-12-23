using System.Collections.Immutable;
using System.Globalization;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Specialists.Wave;

/// <summary>独立可复算的单条判据测量结果；Measured 的单位由该判据确定。</summary>
public sealed record WaveFeatureFinding(Guid RuleId, string Kind, Verdict Verdict,
    double? Measured, string Unit, double? Minimum, double? Maximum, string Reason);

public sealed record WaveFeatureEvaluation(Verdict Verdict, string Code,
    IReadOnlyList<WaveFeatureFinding> Findings, int? PassingGroup = null)
{
    public string Summary => (PassingGroup is { } group
        ? "通过条件组 " + group + "；" : "") +
        string.Join("；", Findings.Select(x =>
        WaveFeatureRules.Describe(x.Kind).Label + "：" + x.Verdict +
        (x.Measured is { } value ? " " + value.ToString("0.###",
            CultureInfo.InvariantCulture) + " " + x.Unit : "") +
        (x.Verdict == AutoTest.Core.Verdict.Pass ? "" :
            "（" + x.Reason + "）")));
}

/// <summary>
/// 真正的测试测量：先以真实时间轴截取区域并提取指标，再按每条规则判限。
/// 不修改原始采样、不能使用显示下采样，也不把缺失的阶段当成合格。
/// </summary>
public static class WaveFeatureAnalysis
{
    public static WaveFeatureEvaluation Evaluate(WaveSeries actual,
        WaveSeries? reference, IReadOnlyList<WaveFeatureRule> rules,
        bool verifiedEquivalentDbc = false)
    {
        WaveFeatureRules.Validate(rules);
        var quality = WaveTimeQuality.Describe(actual);
        if (!quality.CanJudge)
            return new(Verdict.Inconclusive, "INVALID_WAVE_DATA",
                rules.Select(r => new WaveFeatureFinding(r.Id, r.Kind,
                    Verdict.Inconclusive, null, "", r.Minimum, r.Maximum,
                    quality.Code + " " + quality.Reason)).ToArray());
        var findings = new List<WaveFeatureFinding>(rules.Count);
        foreach (var rule in rules)
        {
            var label = WaveFeatureRules.Describe(rule.Kind);
            var samples = Select(actual, rule.Window, rule.Start, rule.End);
            if (samples.Length < (rule.Kind is "Slope" or "Integral" ? 3 : 2))
            {
                findings.Add(new(rule.Id, rule.Kind, Verdict.Inconclusive, null,
                    actual.Signal.Unit, rule.Minimum, rule.Maximum,
                    "所选区间没有足够的真实采样点。"));
                continue;
            }
            if (label.UsesReference)
            {
                if (rule.FixedTimeOffsetMs is null)
                {
                    findings.Add(new(rule.Id, rule.Kind, Verdict.Inconclusive, null, "",
                        null, null, "旧判据使用时间偏移搜索，请明确设置固定时间偏移后保存。"));
                    continue;
                }
                if (reference is null)
                {
                    findings.Add(new(rule.Id, rule.Kind, Verdict.Inconclusive, null, "",
                        null, null, "尚未选择有效参考波形。"));
                    continue;
                }
                var refSamples = Select(reference, rule.Window, rule.Start, rule.End);
                if (refSamples.Length < 2)
                {
                    findings.Add(new(rule.Id, rule.Kind, Verdict.Inconclusive, null, "",
                        null, null, "参考波形在选定区间没有数据。"));
                    continue;
                }
                var selectedActual = actual with
                {
                    Samples = samples.ToImmutableArray(),
                    InputEvidence = samples.Select(s => s.SourceEvidence)
                        .Distinct().ToImmutableArray()
                };
                var selectedReference = reference with
                {
                    Samples = refSamples.ToImmutableArray(),
                    InputEvidence = refSamples.Select(s => s.SourceEvidence)
                        .Distinct().ToImmutableArray()
                };
                var config = new WaveComparisonConfig(rule.AbsoluteTolerance,
                    rule.RelativeTolerance, 0.90, rule.MinimumPassRatio,
                    0, 8,
                    rule.MaximumOutsideMs / 1000.0, 0)
                {
                    FixedTimeOffsetSeconds = rule.FixedTimeOffsetMs.Value / 1000.0
                };
                var cmp = WaveComparator.Compare(selectedActual,
                    selectedReference, config, verifiedEquivalentDbc);
                findings.Add(new(rule.Id, rule.Kind, cmp.Verdict,
                    cmp.Rmse, actual.Signal.Unit, null, null,
                    cmp.Code + "；覆盖 " + (cmp.Coverage * 100).ToString("0.#",
                        CultureInfo.InvariantCulture) + "%；合格时间 " +
                    (cmp.PassRatio * 100).ToString("0.#", CultureInfo.InvariantCulture) +
                    "%；最大差值 " + cmp.MaximumAbsoluteError.ToString("0.###",
                        CultureInfo.InvariantCulture)));
                continue;
            }
            var times = samples.Select(s =>
                (s.Sample.Time.Utc - actual.Samples[0].Sample.Time.Utc).TotalSeconds).ToArray();
            var values = MedianFilter(samples.Select(s => s.Sample.Value).ToArray(),
                rule.FilterSamples);
            var (measurement, unit, problem) = Measure(rule, times, values,
                actual.Signal.Unit, actual);
            if (problem is not null)
            {
                findings.Add(new(rule.Id, rule.Kind, Verdict.Fail, null,
                    unit, rule.Minimum, rule.Maximum, problem));
                continue;
            }
            if (measurement is null || !double.IsFinite(measurement.Value))
            {
                findings.Add(new(rule.Id, rule.Kind, Verdict.Inconclusive, null,
                    unit, rule.Minimum, rule.Maximum, "测量值不可用。"));
                continue;
            }
            var number = measurement.Value;
            var pass = (rule.Minimum is null || number >= rule.Minimum.Value - 1e-10) &&
                (rule.Maximum is null || number <= rule.Maximum.Value + 1e-10);
            findings.Add(new(rule.Id, rule.Kind, pass ? Verdict.Pass : Verdict.Fail,
                number, unit, rule.Minimum, rule.Maximum, pass ? "符合范围" :
                "实测 " + number.ToString("0.###", CultureInfo.InvariantCulture) +
                "，允许 " + (rule.Minimum?.ToString("0.###",
                    CultureInfo.InvariantCulture) ?? "−∞") + " ～ " +
                (rule.Maximum?.ToString("0.###",
                    CultureInfo.InvariantCulture) ?? "+∞") + " " + unit));
        }
        // Rules within a numbered group are AND; alternative groups are OR.
        // An incomplete alternate group cannot be considered a passing group.
        var alternatives = rules.Zip(findings, (rule, finding) =>
            (rule.Group, finding.Verdict)).GroupBy(x => x.Group).ToArray();
        var passing = alternatives.FirstOrDefault(group =>
            group.All(x => x.Verdict == Verdict.Pass));
        var validPass = passing is not null;
        var unresolved = alternatives.Any(group =>
            group.All(x => x.Verdict is Verdict.Pass or Verdict.Inconclusive) &&
            group.Any(x => x.Verdict == Verdict.Inconclusive));
        var verdict = validPass ? Verdict.Pass :
            unresolved ? Verdict.Inconclusive : Verdict.Fail;
        return new(verdict, verdict switch
        {
            Verdict.Pass => "FEATURE_PASS",
            Verdict.Fail => "FEATURE_OUT_OF_LIMIT",
            _ => "FEATURE_INCONCLUSIVE"
        }, findings, passing?.Key);
    }

    private static WaveCapturedSample[] Select(WaveSeries series,
        string mode, double begin, double end)
    {
        var first = series.Samples[0].Sample.Time.Utc;
        var last = series.Samples[^1].Sample.Time.Utc;
        var duration = (last - first).TotalSeconds;
        var start = mode switch
        {
            "Percent" => begin * duration / 100,
            "FromStartMs" => begin / 1000,
            "BeforeEndMs" => duration - end / 1000,
            _ => 0
        };
        var stop = mode switch
        {
            "Percent" => end * duration / 100,
            "FromStartMs" => end / 1000,
            "BeforeEndMs" => duration - begin / 1000,
            _ => duration
        };
        return series.Samples.Where(s =>
        {
            var t = (s.Sample.Time.Utc - first).TotalSeconds;
            return t >= start - 1e-9 && t <= stop + 1e-9;
        }).ToArray();
    }

    private static double[] MedianFilter(double[] source, int points)
    {
        if (points == 1) return source;
        var radius = points / 2;
        var output = new double[source.Length];
        for (var i = 0; i < source.Length; i++)
        {
            var values = source.Skip(Math.Max(0, i - radius))
                .Take(Math.Min(source.Length - 1, i + radius) -
                    Math.Max(0, i - radius) + 1).Order().ToArray();
            output[i] = values[values.Length / 2];
        }
        return output;
    }

    private static (double? Value, string Unit, string? Problem) Measure(
        WaveFeatureRule rule, double[] t, double[] values,
        string physicalUnit, WaveSeries actual)
    {
        var duration = t[^1] - t[0];
        if (duration <= 0) return (null, "", "没有有效持续时间。");
        var n = values.Length;
        var unit = physicalUnit;
        switch (rule.Kind)
        {
            case "Peak": return (values.Max(), unit, null);
            case "Minimum": return (values.Min(), unit, null);
            case "Mean": return (values.Average(), unit, null);
            case "Median": return (values.Order().ElementAt(n / 2), unit, null);
            case "Rms": return (Math.Sqrt(values.Average(x => x * x)), unit, null);
            case "PeakToPeak": return (values.Max() - values.Min(), unit, null);
            case "StdDev":
            {
                var mean = values.Average();
                return (Math.Sqrt(values.Average(x => (x - mean) * (x - mean))), unit, null);
            }
            case "Integral":
            {
                var area = 0.0;
                for (var i = 1; i < n; i++)
                    area += (values[i] + values[i - 1]) * (t[i] - t[i - 1]) / 2;
                return (area, unit + "·s", null);
            }
            case "Slope":
            {
                var meanT = t.Average();
                var meanV = values.Average();
                var variance = t.Sum(x => (x - meanT) * (x - meanT));
                if (variance <= 0) return (null, unit + "/s", "没有足够的时间跨度。");
                return (t.Zip(values, (x, v) => (x - meanT) * (v - meanV)).Sum() /
                    variance, unit + "/s", null);
            }
            case "MedianDifference":
            case "MeanDifference":
            {
                var second = Select(actual, rule.OtherWindow,
                    rule.OtherStart, rule.OtherEnd);
                if (second.Length < 2)
                    return (null, unit, "第二分析区间样本不足。");
                var other = MedianFilter(second.Select(x => x.Sample.Value).ToArray(),
                    rule.FilterSamples);
                double Stat(double[] series) => rule.Kind == "MedianDifference"
                    ? series.Order().ElementAt(series.Length / 2) : series.Average();
                return (Stat(other) - Stat(values), unit, null);
            }
            case "ActivityDuration":
            case "TimeAbove":
            case "FirstAbove":
            case "LastAbove":
            case "ReturnZero":
            {
                var active = values.Select(x => Math.Abs(x) > rule.Threshold).ToArray();
                if (rule.Kind == "ReturnZero")
                {
                    if (!active.Any(x => x))
                        return (null, "ms", "没有可确认的电流活动。");
                    var i = n - 1;
                    while (i >= 0 && !active[i]) i--;
                    if (i == n - 1) return (0, "ms", null);
                    return ((t[^1] - t[i + 1]) * 1000, "ms", null);
                }
                var indexes = Enumerable.Range(0, n).Where(i => active[i]).ToArray();
                if (indexes.Length == 0)
                    return (null, "ms", "没有观察到持续超过阈值的事件。");
                var runs = new List<(int Start, int End)>();
                var from = indexes[0];
                var to = from;
                foreach (var i in indexes.Skip(1))
                {
                    if (i != to + 1) { runs.Add((from, to)); from = i; }
                    to = i;
                }
                runs.Add((from, to));
                var confirmed = runs.Where(run =>
                    (t[run.End] - t[run.Start]) * 1000 >= rule.HoldMs - 1e-9).ToArray();
                if (confirmed.Length == 0)
                    return (null, "ms", "电流变化未满足设置的最小持续时间。");
                return rule.Kind switch
                {
                    "ActivityDuration" => ((t[confirmed[^1].End] -
                        t[confirmed[0].Start]) * 1000, "ms", null),
                    "TimeAbove" => (confirmed.Sum(run =>
                        (t[run.End] - t[run.Start]) * 1000), "ms", null),
                    "FirstAbove" => (t[confirmed[0].Start] * 1000, "ms", null),
                    _ => (t[confirmed[^1].End] * 1000, "ms", null)
                };
            }
            default: throw new ArgumentException("不支持的测量类型：" + rule.Kind);
        }
    }
}
