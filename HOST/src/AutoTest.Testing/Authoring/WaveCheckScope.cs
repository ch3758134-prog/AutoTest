using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using AutoTest.Core;
using AutoTest.Contracts;

namespace AutoTest.Testing.Authoring;

/// <summary>
/// One TEST waveform judgement: an immutable standard, an earlier ordinary
/// step marking its recording start, and per-reference absolute tolerances.
/// No authored WaveStart/WaveStop, extra test plan or waveform profile required.
/// </summary>
public static class WaveCheckScope
{
    public const int DefaultCaptureDurationMs = 10000;
    public const int MaximumCaptureDurationMs = 600000;
    public const int MaximumSampleGapMs = 10000;

    /// <summary>
    /// An editable, conservative starting value for newly selected standard
    /// channels. This is never a passed verdict or a device-specific limit.
    /// A and mA are the same physical allowance in different DBC units.
    /// For unknown signal units, use strict comparison instead of inventing
    /// an engineering tolerance.
    /// </summary>
    public static double DefaultAbsoluteTolerance(string unit) => unit switch
    {
        "A" => 0.05,
        "mA" => 50,
        _ => 0
    };

    public sealed record Binding(StepNode Check, StepId Start, Guid StandardId,
        IReadOnlyDictionary<Guid, double> Tolerances, int FixedTimeOffsetMs,
        int CaptureDurationMs, int DurationToleranceMs, int MaximumSampleGapMs,
        string FeatureRulesJson);
    public sealed record StartOption(StepId Id, string Name);

    public static IReadOnlyDictionary<Guid, double> ReadTolerances(string text)
    {
        Dictionary<string, double>? encoded;
        try { encoded = JsonSerializer.Deserialize<Dictionary<string, double>>(text); }
        catch (JsonException error)
        {
            throw new ArgumentException("波形容差格式无效。", error);
        }
        if (encoded is null || encoded.Count is < 1 or > 12)
            throw new ArgumentException("必须为标准中的每一路波形设置允许偏差。");
        var result = new Dictionary<Guid, double>();
        foreach (var (key, value) in encoded)
        {
            if (!Guid.TryParse(key, out var id) || id == Guid.Empty ||
                !double.IsFinite(value) || value < 0 || value > 1_000_000 ||
                !result.TryAdd(id, value))
                throw new ArgumentException("波形容差必须对应有效的参考通道，且为非负有限数值。");
        }
        return result;
    }

    public static IReadOnlyList<StartOption> EligibleStarts(TestDocument document, StepId checkId)
    {
        foreach (var phase in Enum.GetValues<TestPhase>())
        {
            var found = Find(document.Get(phase), checkId);
            if (found is not null) return found;
        }
        return [];
    }

    private static IReadOnlyList<StartOption>? Find(
        ImmutableArray<StepNode> nodes, StepId checkId)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            if (nodes[i].Id == checkId)
                return nodes.Take(i)
                    .Where(StepExecutionPolicy.IsEnabled)
                    .Select(x => new StartOption(x.Id, x.Name)).ToArray();
            foreach (var children in nodes[i].Slots.Values)
            {
                var match = Find(children, checkId);
                if (match is not null) return match;
            }
        }
        return null;
    }

    public static IReadOnlyList<Binding> Bindings(TestDocument document)
    {
        var bindings = new List<Binding>();
        foreach (var phase in Enum.GetValues<TestPhase>())
            Visit(document.Get(phase));
        return bindings;

        void Visit(ImmutableArray<StepNode> nodes)
        {
            for (var i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                if (!StepExecutionPolicy.IsEnabled(node)) continue;
                if (node.Type == "WaveCheck")
                {
                    if (!Guid.TryParse(node.Properties.GetValueOrDefault("standardId", ""), out var standard) ||
                        standard == Guid.Empty)
                        throw new ArgumentException("步骤「" + node.Name + "」未选择有效标准波形。");
                    if (!StepId.TryParse(node.Properties.GetValueOrDefault("startStepId", ""), out var anchor) ||
                        !nodes.Take(i).Any(x => x.Id == anchor && StepExecutionPolicy.IsEnabled(x)))
                        throw new ArgumentException("步骤「" + node.Name +
                            "」采集起点必须是当前执行序列里早于判定步骤的有效步骤。");
                    var offsetText = node.Properties.GetValueOrDefault("fixedOffsetMs", "");
                    // An old zero search range is equivalent to a fixed zero offset.
                    // Other legacy ranges require an explicit engineering choice.
                    if (string.IsNullOrEmpty(offsetText) &&
                        node.Properties.GetValueOrDefault("shiftMs", "") == "0")
                        offsetText = "0";
                    if (!int.TryParse(offsetText, NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out var offset) || offset is < -10000 or > 10000)
                        throw new ArgumentException("步骤「" + node.Name +
                            "」请明确设置固定时间偏移（-10000～10000ms）。");
                    if (!int.TryParse(node.Properties.GetValueOrDefault(
                            "captureDurationMs", DefaultCaptureDurationMs.ToString(
                                CultureInfo.InvariantCulture)),
                            NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var captureMs) ||
                        captureMs is < 1000 or > MaximumCaptureDurationMs)
                        throw new ArgumentException("步骤「" + node.Name +
                            "」采集时长必须为 1000～600000ms。");
                    if (!int.TryParse(node.Properties.GetValueOrDefault(
                            "durationToleranceMs", "500"),
                            NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var durationToleranceMs) ||
                        durationToleranceMs is < 0 or > MaximumCaptureDurationMs)
                        throw new ArgumentException("步骤「" + node.Name +
                            "」持续时间允许偏差必须为 0～600000ms。");
                    if (!int.TryParse(node.Properties.GetValueOrDefault(
                            "maximumSampleGapMs", "0"),
                            NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var maximumGapMs) ||
                        maximumGapMs is < 0 or > MaximumSampleGapMs)
                        throw new ArgumentException("步骤「" + node.Name +
                            "」最大采样间隔必须为 0～10000ms（0 为自动）。");
                    var featureRules = node.Properties.GetValueOrDefault(
                        "featureRules", "");
                    // A feature-enabled TEST no longer needs the strict
                    // point-by-point tolerances previously required by WaveCheck.
                    if (!string.IsNullOrWhiteSpace(featureRules))
                        _ = WaveFeatureRules.Parse(featureRules);
                    var tolerances = string.IsNullOrWhiteSpace(featureRules)
                        ? ReadTolerances(node.Properties.GetValueOrDefault("tolerances", ""))
                        : new Dictionary<Guid, double>();
                    bindings.Add(new Binding(node, anchor, standard,
                        tolerances, offset, captureMs, durationToleranceMs,
                        maximumGapMs, featureRules));
                }
                foreach (var children in node.Slots.Values) Visit(children);
            }
        }
    }

    public static IReadOnlyList<string> Validate(TestDocument document, bool incomplete = false)
    {
        // An unfinished new-step draft may be temporarily blank in the editor.
        if (incomplete) return [];
        try { _ = Bindings(document); return []; }
        catch (ArgumentException error) { return [error.Message]; }
    }
}
