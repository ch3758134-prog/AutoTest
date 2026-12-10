using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AutoTest.Contracts;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Testing;

public sealed class WaveRuleRow
{
    public WaveRuleRow(WaveFeatureRule rule) => Rule = rule;
    public WaveFeatureRule Rule { get; }
    public string Title => "组 " + Rule.Group + " · " +
        WaveFeatureRules.Describe(Rule.Kind).Label;
    public string Group => WaveFeatureRules.Describe(Rule.Kind).Group;
    public string Detail
    {
        get
        {
            var limits = Rule.Kind == "Reference"
                ? "幅值 ±" + Rule.AbsoluteTolerance.ToString("0.###",
                    CultureInfo.InvariantCulture) + " · 最低合格 " +
                    (Rule.MinimumPassRatio * 100).ToString("0.#",
                        CultureInfo.InvariantCulture) + "%"
                : (Rule.Minimum?.ToString("0.###",
                    CultureInfo.InvariantCulture) ?? "−∞") + " ～ " +
                    (Rule.Maximum?.ToString("0.###",
                    CultureInfo.InvariantCulture) ?? "+∞");
            var window = Rule.Window switch
            {
                "Percent" => Rule.Start + "%～" + Rule.End + "%",
                "FromStartMs" => "开始后 " + Rule.Start + "～" + Rule.End + " ms",
                "BeforeEndMs" => "结束前 " + Rule.Start + "～" + Rule.End + " ms",
                _ => "全程"
            };
            return window + " · " + limits;
        }
    }
}

/// <summary>
/// TEST 波形规则的单一编辑路径。每种测量都有独立的可编辑参数；
/// 只用已保存真实标准提供候选范围和历史试算，不主动发 CAN。
/// </summary>
public partial class TestStepInspector
{
    public ObservableCollection<WaveRuleRow> WaveRuleItems { get; } = new();
    public IReadOnlyList<WaveFeatureKind> WaveRuleKinds => WaveFeatureRules.Kinds;
    public ObservableCollection<WaveStandardGroup> WavePreviewChoices { get; } = new();
    public Func<WaveStandardGroup, WaveSeries>? LoadWaveReferenceRequested { get; set; }
    private bool _waveRulesHaveInvalidSavedJson;
    private int _waveAnalysisVersion;

    private void InitializeWaveRules()
    {
        WaveRuleItems.Clear();
        _waveRulesHaveInvalidSavedJson = false;
        var json = _editing?.Properties.GetValueOrDefault("featureRules", "");
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                foreach (var rule in WaveFeatureRules.Parse(json))
                    WaveRuleItems.Add(new WaveRuleRow(rule));
            }
            catch (ArgumentException ex)
            {
                _waveRulesHaveInvalidSavedJson = true;
                WaveCheckStatus.Text = "当前步骤的波形判据无效：" + ex.Message +
                    "。请重新配置判据。";
            }
        }
        WaveRuleKindPicker.SelectedIndex = 0;
        RefreshWavePreviewChoices();
    }

    private static string AcquisitionSeries(string name) =>
        System.Text.RegularExpressions.Regex.Replace(name,
            @"_\d{8}_\d{6}$", "", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public void RefreshWavePreviewChoices()
    {
        if (_selected?.StepType != "WaveCheck") return;
        var selection = WaveStandardPicker.SelectedItem as WaveStandardGroup;
        var old = WavePreviewPicker.SelectedItem as WaveStandardGroup;
        WavePreviewChoices.Clear();
        if (selection is null || selection.Channels.Count != 1) return;
        var signal = selection.Channels[0].Signal;
        var seriesName = AcquisitionSeries(selection.Name);
        foreach (var group in WaveStandardChoices)
        {
            if (group.Channels.Count != 1) continue;
            var other = group.Channels[0].Signal;
            if (signal.Role == other.Role && signal.FrameId == other.FrameId &&
                signal.SignalName == other.SignalName && signal.Unit == other.Unit &&
                signal.DbcAsset == other.DbcAsset &&
                AcquisitionSeries(group.Name) == seriesName)
                WavePreviewChoices.Add(group);
        }
        WavePreviewPicker.SelectedItem =
            WavePreviewChoices.FirstOrDefault(x => ReferenceEquals(x, old)) ??
            WavePreviewChoices.FirstOrDefault(x =>
                ReferenceEquals(x, selection));
    }

    private static WaveFeatureRule CandidateRule(string kind,
        WaveStandardGroup? group, IReadOnlyList<WaveStandardGroup> candidates,
        Func<WaveStandardGroup, WaveSeries>? load)
    {
        var rule = WaveFeatureRules.New(kind);
        if (group?.Channels.Count != 1 || load is null)
            return rule;
        var series = load(group);
        var peak = series.Samples.Max(x => Math.Abs(x.Sample.Value));
        // The signal's own observed noise/scale is a starting suggestion,
        // never an ECU-family-wide approved electrical limit.
        var threshold = Math.Max(peak * 0.04, 1e-8);
        rule = rule with { Threshold = threshold };
        if (kind == "Reference" || kind == "ReturnZero") return rule;
        var wide = rule with { Minimum = -1e12, Maximum = 1e12 };
        var measurements = new List<double>();
        // Do not merge other actuator operations sharing this CAN signal.
        foreach (var candidate in candidates.Take(50))
        {
            var actual = load(candidate);
            var result = WaveFeatureAnalysis.Evaluate(actual, series, [wide]);
            if (result.Findings[0].Measured is { } measured &&
                double.IsFinite(measured))
                measurements.Add(measured);
        }
        if (measurements.Count == 0) return rule;
        var lowest = measurements.Min();
        var highest = measurements.Max();
        var margin = measurements.Count < 3
            ? Math.Max(Math.Abs(lowest) * 0.20, Math.Max(peak * 0.02, 0.01))
            : Math.Max((highest - lowest) * 0.35, Math.Max(peak * 0.05, 0.01));
        var increment = WaveFeatureRules.Describe(kind).UsesThreshold
            ? 10.0 : 0.1;
        return rule with
        {
            Minimum = Math.Round(Math.Floor((lowest - margin) / increment) *
                increment, 3),
            Maximum = Math.Round(Math.Ceiling((highest + margin) / increment) *
                increment, 3)
        };
    }

    private async void AddWaveRule_Click(object sender, RoutedEventArgs e)
    {
        if (WaveRuleItems.Count >= 32)
        {
            WaveCheckStatus.Text = "一个步骤最多配置 32 条判据。";
            return;
        }
        if (WaveRuleKindPicker.SelectedItem is not WaveFeatureKind kind) return;
        var standard = WaveStandardPicker.SelectedItem as WaveStandardGroup;
        var candidates = WavePreviewChoices.ToArray();
        var load = LoadWaveReferenceRequested;
        var version = ++_waveAnalysisVersion;
        try
        {
            WaveCheckStatus.Text = "正在计算建议参数…";
            var candidate = await Task.Run(() =>
                CandidateRule(kind.Kind, standard, candidates, load));
            if (!IsLoaded || version != _waveAnalysisVersion ||
                !ReferenceEquals(WaveStandardPicker.SelectedItem, standard))
                return;
            var edited = WaveFeatureRuleDialog.Edit(Window.GetWindow(this), candidate);
            if (edited is null) return;
            WaveRuleItems.Add(new WaveRuleRow(edited));
            _waveRulesHaveInvalidSavedJson = false;
            WaveCheckStatus.Text = "";
            MarkDraftChanged();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
                                   ArgumentException or InvalidOperationException)
        {
            WaveCheckStatus.Text = "无法创建判据：" + ex.Message;
        }
    }

    private void EditWaveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: WaveRuleRow item }) return;
        var edited = WaveFeatureRuleDialog.Edit(Window.GetWindow(this), item.Rule);
        if (edited is null) return;
        var index = WaveRuleItems.IndexOf(item);
        if (index < 0) return;
        WaveRuleItems[index] = new WaveRuleRow(edited);
        MarkDraftChanged();
    }

    private void RemoveWaveRule_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: WaveRuleRow item } &&
            WaveRuleItems.Remove(item))
            MarkDraftChanged();
    }

    private async void PreviewAllWaveRules_Click(object sender, RoutedEventArgs e)
    {
        var version = ++_waveAnalysisVersion;
        try
        {
            var standard = WaveStandardPicker.SelectedItem as WaveStandardGroup ??
                throw new ArgumentException("请选择标准波形。");
            var load = LoadWaveReferenceRequested ??
                throw new ArgumentException("当前没有可用于分析的波形数据。");
            if (WaveRuleItems.Count == 0)
                throw new ArgumentException("请先添加判据。");
            var rules = WaveRuleItems.Select(x => x.Rule).ToArray();
            var candidates = WavePreviewChoices.Take(50).ToArray();
            WavePreviewResult.Text = "正在试算历史波形…";
            var summary = await Task.Run(() =>
            {
                var reference = load(standard);
                var rows = candidates.Select(group =>
                {
                    var actual = load(group);
                    var result = WaveFeatureAnalysis.Evaluate(actual, reference, rules);
                    return (Name: group.Name, Result: result);
                }).ToArray();
                if (rows.Length == 0)
                    throw new InvalidOperationException("没有同组历史波形。");
                var accepted = rows.Count(x => x.Result.Verdict == AutoTest.Core.Verdict.Pass);
                var failed = rows.Count(x => x.Result.Verdict == AutoTest.Core.Verdict.Fail);
                var unavailable = rows.Length - accepted - failed;
                return rows.Length + " 条历史波形：" + accepted +
                    " 通过 · " + failed + " 不符合 · " + unavailable + " 无法判定" +
                    "\n" + string.Join("\n", rows.Take(12).Select(x =>
                        x.Name + " · " + x.Result.Verdict));
            });
            if (IsLoaded && version == _waveAnalysisVersion &&
                ReferenceEquals(WaveStandardPicker.SelectedItem, standard))
                WavePreviewResult.Text = summary;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
                                   ArgumentException or InvalidOperationException)
        {
            if (IsLoaded && version == _waveAnalysisVersion)
                WavePreviewResult.Text = "试算不可用：" + ex.Message;
        }
    }

    private async void PreviewWaveRules_Click(object sender, RoutedEventArgs e)
    {
        var version = ++_waveAnalysisVersion;
        try
        {
            if (WaveRuleItems.Count == 0)
                throw new ArgumentException("请先添加至少一条判据。");
            if (WaveStandardPicker.SelectedItem is not WaveStandardGroup standard ||
                WavePreviewPicker.SelectedItem is not WaveStandardGroup sample ||
                LoadWaveReferenceRequested is not { } load)
                throw new InvalidOperationException("当前工程没有可供试算的真实标准波形。");
            var rules = WaveRuleItems.Select(x => x.Rule).ToArray();
            WavePreviewResult.Text = "正在比较历史波形…";
            var summary = await Task.Run(() =>
            {
                var reference = load(standard);
                var actual = load(sample);
                var output = WaveFeatureAnalysis.Evaluate(actual, reference, rules);
                return "历史波形试算 · " + output.Verdict +
                    (output.PassingGroup is { } group ? "（通过组 " + group + "）" : "") +
                    "（非生产判定）\n" + output.Summary;
            });
            if (IsLoaded && version == _waveAnalysisVersion &&
                ReferenceEquals(WaveStandardPicker.SelectedItem, standard) &&
                ReferenceEquals(WavePreviewPicker.SelectedItem, sample))
                WavePreviewResult.Text = summary;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or
                                   ArgumentException or InvalidOperationException)
        {
            if (IsLoaded && version == _waveAnalysisVersion)
                WavePreviewResult.Text = "试算不可用：" + ex.Message;
        }
    }
}
