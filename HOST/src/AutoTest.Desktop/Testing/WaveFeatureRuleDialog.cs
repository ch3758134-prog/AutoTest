using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutoTest.Contracts;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// 每次只编辑一条有物理意义的波形判据，完整参数随检测类型变化。
/// 限值是工程师确认的 TEST 规则，不在对话框里静默修改其他规则。
/// </summary>
internal static class WaveFeatureRuleDialog
{
    private sealed record WindowChoice(string Value, string Label);
    private static readonly WindowChoice[] Windows =
    [
        new("Entire", "完整有效波形"),
        new("Percent", "有效波形百分比"),
        new("FromStartMs", "动作开始后毫秒"),
        new("BeforeEndMs", "动作结束前毫秒")
    ];
    public static WaveFeatureRule? Edit(Window? owner, WaveFeatureRule initial)
    {
        var type = WaveFeatureRules.Describe(initial.Kind);
        var window = new Window
        {
            Title = "波形判据 · " + type.Label,
            Width = 555, Height = type.UsesReference ? 545 : type.UsesSecondWindow ? 560 : 475,
            MinWidth = 460, MinHeight = 380,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, ResizeMode = ResizeMode.CanResize,
            Background = Brushes.White
        };
        if (owner is not null) window.Owner = owner;
        var root = new DockPanel { Margin = new Thickness(18) };
        window.Content = root;
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        var list = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        root.Children.Add(new ScrollViewer
        {
            Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        list.Children.Add(new TextBlock
        {
            Text = type.Group + "  /  " + type.Label,
            FontWeight = FontWeights.SemiBold, FontSize = 15,
            Foreground = new SolidColorBrush(Color.FromRgb(42, 70, 103)),
            Margin = new Thickness(0, 0, 0, 15)
        });
        static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        static string Optional(double? value) => value.HasValue ? Number(value.Value) : "";
        static TextBlock Caption(string text) => new()
        {
            Text = text, Width = 205, VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromRgb(64, 84, 107)),
            FontSize = 12, TextWrapping = TextWrapping.Wrap
        };
        TextBox AddText(string label, string value, string hint = "")
        {
            var box = new TextBox
            {
                Text = value, MinHeight = 32, Width = 205,
                Padding = new Thickness(7, 4, 7, 4),
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = hint
            };
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 9)
            };
            line.Children.Add(Caption(label));
            line.Children.Add(box);
            list.Children.Add(line);
            return box;
        }
        ComboBox AddWindow(string label, string initialMode)
        {
            var input = new ComboBox
            {
                Width = 205, MinHeight = 32, ItemsSource = Windows,
                DisplayMemberPath = nameof(WindowChoice.Label),
                HorizontalAlignment = HorizontalAlignment.Left,
                SelectedItem = Windows.FirstOrDefault(x => x.Value == initialMode)
                    ?? Windows[0]
            };
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 9)
            };
            line.Children.Add(Caption(label));
            line.Children.Add(input);
            list.Children.Add(line);
            return input;
        }
        var area = AddWindow("分析区间", initial.Window);
        var from = AddText("开始（% 或 ms）", Number(initial.Start));
        var to = AddText("结束（% 或 ms）", Number(initial.End));
        var areaB = type.UsesSecondWindow
            ? AddWindow("对比区间 B", initial.OtherWindow) : null;
        var fromB = type.UsesSecondWindow
            ? AddText("B 起点（% 或 ms）", Number(initial.OtherStart)) : null;
        var toB = type.UsesSecondWindow
            ? AddText("B 终点（% 或 ms）", Number(initial.OtherEnd)) : null;
        // Complete-wave measurements do not need empty start/end fields.
        void UpdateRangeRows(ComboBox picker, TextBox begin, TextBox finish)
        {
            var visible = (picker.SelectedItem as WindowChoice)?.Value != "Entire"
                ? Visibility.Visible : Visibility.Collapsed;
            if (begin.Parent is UIElement beginRow) beginRow.Visibility = visible;
            if (finish.Parent is UIElement finishRow) finishRow.Visibility = visible;
        }
        area.SelectionChanged += (_, _) => UpdateRangeRows(area, from, to);
        UpdateRangeRows(area, from, to);
        if (areaB is not null && fromB is not null && toB is not null)
        {
            areaB.SelectionChanged += (_, _) =>
                UpdateRangeRows(areaB, fromB, toB);
            UpdateRangeRows(areaB, fromB, toB);
        }

        var groupNumber = AddText("条件组",
            initial.Group.ToString(CultureInfo.InvariantCulture),
            "组 1～8。相同组号的条件全部满足，不同组号表示可选的替代方案。");
        var lower = !type.UsesReference
            ? AddText("下限（可留空）", Optional(initial.Minimum)) : null;
        var upper = !type.UsesReference
            ? AddText("上限（可留空）", Optional(initial.Maximum)) : null;
        var threshold = type.UsesThreshold
            ? AddText("活动阈值（信号实际单位）", Number(initial.Threshold)) : null;
        var hold = type.UsesThreshold && initial.Kind != "ReturnZero"
            ? AddText("最短持续时间（ms）", Number(initial.HoldMs)) : null;
        var filter = !type.UsesReference
            ? AddText("中值滤波点数",
                initial.FilterSamples.ToString(CultureInfo.InvariantCulture),
                "仅对当前判据计算，不修改采集的原始数据。") : null;
        var tolerance = type.UsesReference
            ? AddText("绝对幅值允许偏差", Number(initial.AbsoluteTolerance)) : null;
        var relative = type.UsesReference
            ? AddText("相对允许偏差（0～1）", Number(initial.RelativeTolerance)) : null;
        var ratio = type.UsesReference
            ? AddText("合格时间比例（0～1）", Number(initial.MinimumPassRatio)) : null;
        var outside = type.UsesReference
            ? AddText("允许超差累计时间（ms）", Number(initial.MaximumOutsideMs)) : null;
        var shift = type.UsesReference
            ? AddText("固定时间偏移（ms，可为负值）", initial.FixedTimeOffsetMs is { } offset ? Number(offset) : "") : null;
        var error = new TextBlock
        {
            Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 2)
        };
        list.Children.Add(error);
        var cancel = new Button { Content = "取消", Width = 85, Height = 34,
            IsCancel = true, Margin = new Thickness(0, 0, 10, 0) };
        var confirm = new Button
        {
            Content = "确定", Width = 100, Height = 34, IsDefault = true,
            Background = new SolidColorBrush(Color.FromRgb(41, 107, 181)),
            Foreground = Brushes.White
        };
        actions.Children.Add(cancel);
        actions.Children.Add(confirm);
        WaveFeatureRule? output = null;
        confirm.Click += (_, _) =>
        {
            try
            {
                double Parse(TextBox? x, double fallback) => x is null ? fallback :
                    double.Parse(x.Text.Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture);
                double? Range(TextBox? x, double? fallback) => x is null ? fallback :
                    string.IsNullOrWhiteSpace(x.Text) ? null :
                    Parse(x, 0);
                var adjusted = initial with
                {
                    Group = int.Parse(groupNumber.Text.Trim(),
                        CultureInfo.InvariantCulture),
                    Window = ((WindowChoice)area.SelectedItem).Value,
                    Start = ((WindowChoice)area.SelectedItem).Value == "Entire"
                        ? 0 : Parse(from, 0),
                    End = ((WindowChoice)area.SelectedItem).Value == "Entire"
                        ? 100 : Parse(to, 100),
                    OtherWindow = areaB is null ? initial.OtherWindow :
                        ((WindowChoice)areaB.SelectedItem).Value,
                    OtherStart = areaB?.SelectedItem is WindowChoice { Value: "Entire" }
                        ? 0 : Parse(fromB, initial.OtherStart),
                    OtherEnd = areaB?.SelectedItem is WindowChoice { Value: "Entire" }
                        ? 100 : Parse(toB, initial.OtherEnd),
                    Minimum = Range(lower, initial.Minimum),
                    Maximum = Range(upper, initial.Maximum),
                    Threshold = Parse(threshold, initial.Threshold),
                    HoldMs = Parse(hold, initial.HoldMs),
                    FilterSamples = filter is null ? initial.FilterSamples :
                        int.Parse(filter.Text.Trim(), CultureInfo.InvariantCulture),
                    AbsoluteTolerance = Parse(tolerance, initial.AbsoluteTolerance),
                    RelativeTolerance = Parse(relative, initial.RelativeTolerance),
                    MinimumPassRatio = Parse(ratio, initial.MinimumPassRatio),
                    MaximumOutsideMs = Parse(outside, initial.MaximumOutsideMs),
                    FixedTimeOffsetMs = shift is null ? initial.FixedTimeOffsetMs :
                        double.Parse(shift.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture)
                };
                WaveFeatureRules.Validate([adjusted]);
                output = adjusted;
                window.DialogResult = true;
            }
            catch (Exception ex) when (ex is FormatException or OverflowException or
                                       ArgumentException)
            {
                error.Text = ex.Message;
            }
        };
        return window.ShowDialog() == true ? output : null;
    }
}
