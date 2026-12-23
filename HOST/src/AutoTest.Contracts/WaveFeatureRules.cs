using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoTest.Contracts;

/// <summary>通用波形判据，独立于 ECU 型号。所有合格限值必须在 TEST 中明确保存。</summary>
public sealed record WaveFeatureRule
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// <summary>同组 AND，不同组 OR。默认全部在组 1。</summary>
    public int Group { get; init; } = 1;
    public string Kind { get; init; } = "Peak";
    public string Window { get; init; } = "Entire";
    public double Start { get; init; }
    public double End { get; init; } = 100;
    public string OtherWindow { get; init; } = "Percent";
    public double OtherStart { get; init; } = 80;
    public double OtherEnd { get; init; } = 95;
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public double Threshold { get; init; } = 0.3;
    public double HoldMs { get; init; } = 30;
    public int FilterSamples { get; init; } = 1;
    public double AbsoluteTolerance { get; init; } = 0.05;
    public double RelativeTolerance { get; init; }
    public double MinimumPassRatio { get; init; } = 0.90;
    public double MaximumOutsideMs { get; init; } = 50;
    // Legacy search range. Retained when reading older reviewed documents.
    public double MaximumShiftMs { get; init; } = 100;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FixedTimeOffsetMs { get; init; }
}
public sealed record WaveFeatureKind(string Kind, string Group, string Label,
    bool UsesSecondWindow = false, bool UsesThreshold = false, bool UsesReference = false)
{
    public string DisplayName => Group + " · " + Label;
}

/// <summary>波形判定的可编辑测量与限值目录。不得隐式猜测产品合格区间。</summary>
public static class WaveFeatureRules
{
    public static IReadOnlyList<WaveFeatureKind> Kinds { get; } =
    [
        new("Peak", "幅值与统计", "最大值"),
        new("Minimum", "幅值与统计", "最小值"),
        new("Mean", "幅值与统计", "平均值"),
        new("Median", "幅值与统计", "中位值"),
        new("Rms", "幅值与统计", "有效值 RMS"),
        new("PeakToPeak", "幅值与统计", "峰峰值"),
        new("StdDev", "幅值与统计", "标准差"),
        new("Integral", "幅值与统计", "电流积分"),
        new("ActivityDuration", "时间与事件", "电流活动时长", UsesThreshold: true),
        new("TimeAbove", "时间与事件", "高于阈值累计时间", UsesThreshold: true),
        new("FirstAbove", "时间与事件", "首次达到阈值时间", UsesThreshold: true),
        new("LastAbove", "时间与事件", "最后达到阈值时间", UsesThreshold: true),
        new("ReturnZero", "时间与事件", "末端回零保持时间", UsesThreshold: true),
        new("MedianDifference", "过程与阶段", "区间中位值差", UsesSecondWindow: true),
        new("MeanDifference", "过程与阶段", "区间平均值差", UsesSecondWindow: true),
        new("Slope", "过程与阶段", "趋势斜率"),
        new("Reference", "参考波形", "整体容差带", UsesReference: true)
    ];
    public static WaveFeatureKind Describe(string kind) =>
        Kinds.FirstOrDefault(x => x.Kind == kind) ??
        throw new ArgumentException("未知波形测量类型：" + kind);

    public static WaveFeatureRule New(string kind)
    {
        _ = Describe(kind);
        var r = new WaveFeatureRule { Kind = kind };
        return kind switch
        {
            "ActivityDuration" => r with { Minimum = 100, Maximum = 10000 },
            "TimeAbove" or "FirstAbove" or "LastAbove" =>
                r with { Minimum = 0, Maximum = 10000 },
            "ReturnZero" => r with { Minimum = 20 },
            "MedianDifference" or "MeanDifference" => r with
            {
                Window = "Percent", Start = 20, End = 35,
                OtherWindow = "Percent", OtherStart = 80, OtherEnd = 95,
                Minimum = -100, Maximum = 100, FilterSamples = 7
            },
            "Slope" => r with { Minimum = -100, Maximum = 100, FilterSamples = 7 },
            "Reference" => r with { FixedTimeOffsetMs = 0 },
            _ => r with { Minimum = 0, Maximum = 100 }
        };
    }
    public static string Serialize(IReadOnlyList<WaveFeatureRule> rules)
    {
        Validate(rules);
        return JsonSerializer.Serialize(rules);
    }
    public static IReadOnlyList<WaveFeatureRule> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("至少需要一条已配置的波形判据。");
        WaveFeatureRule[]? rules;
        try { rules = JsonSerializer.Deserialize<WaveFeatureRule[]>(text); }
        catch (JsonException ex) { throw new ArgumentException("波形判据格式无效。", ex); }
        Validate(rules);
        return rules!;
    }
    public static void Validate(IReadOnlyList<WaveFeatureRule>? rules)
    {
        if (rules is null || rules.Count is < 1 or > 32)
            throw new ArgumentException("一个波形步骤须包含 1～32 条判据。");
        var ids = new HashSet<Guid>();
        foreach (var r in rules)
        {
            if (r is null || r.Id == Guid.Empty || !ids.Add(r.Id) ||
                r.Group is < 1 or > 8)
                throw new ArgumentException("判据身份无效、重复，或条件组不在 1～8。");
            var type = Describe(r.Kind);
            CheckWindow(r.Window, r.Start, r.End);
            if (type.UsesSecondWindow)
                CheckWindow(r.OtherWindow, r.OtherStart, r.OtherEnd);
            if (r.Minimum is { } min && !double.IsFinite(min) ||
                r.Maximum is { } max && !double.IsFinite(max) ||
                r.Minimum is { } lo && r.Maximum is { } hi && lo > hi ||
                !type.UsesReference && r.Minimum is null && r.Maximum is null)
                throw new ArgumentException("判据上下限无效：" + type.Label);
            if (!double.IsFinite(r.Threshold) || r.Threshold < 0 ||
                !double.IsFinite(r.HoldMs) || r.HoldMs < 0 || r.HoldMs > 600000 ||
                r.FilterSamples is < 1 or > 101 || r.FilterSamples % 2 == 0 ||
                !double.IsFinite(r.AbsoluteTolerance) || r.AbsoluteTolerance < 0 ||
                !double.IsFinite(r.RelativeTolerance) || r.RelativeTolerance < 0 ||
                !double.IsFinite(r.MaximumShiftMs) || r.MaximumShiftMs is < 0 or > 10000 ||
                r.FixedTimeOffsetMs is { } offset && (!double.IsFinite(offset) || Math.Abs(offset) > 10000) ||
                !double.IsFinite(r.MinimumPassRatio) || r.MinimumPassRatio is <= 0 or > 1 ||
                !double.IsFinite(r.MaximumOutsideMs) ||
                r.MaximumOutsideMs is < 0 or > 600000)
                throw new ArgumentException("测量算法参数无效：" + type.Label);
        }
    }
    private static void CheckWindow(string mode, double begin, double end)
    {
        if (mode is not ("Entire" or "Percent" or "FromStartMs" or "BeforeEndMs") ||
            !double.IsFinite(begin) || !double.IsFinite(end) ||
            begin < 0 || end <= begin ||
            mode == "Percent" && end > 100 ||
            mode is "FromStartMs" or "BeforeEndMs" && end > 600000)
            throw new ArgumentException("分析区间无效。");
    }
}
