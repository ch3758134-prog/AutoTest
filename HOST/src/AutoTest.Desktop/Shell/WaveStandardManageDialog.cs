using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Shell;

/// <summary>Small focused standard-resource dialogs. All actual writes are
/// delegated to the verified project-management service.</summary>
internal static class WaveStandardManageDialog
{
    private sealed record CaptureOption(WaveSessionItem Session, string Label);

    private static (Window Window, StackPanel Content, StackPanel Buttons) Create(
        Window owner, string title, double height)
    {
        var window = new Window
        {
            Title = title,
            Owner = owner,
            Width = 490,
            Height = height,
            MinWidth = 400,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Background = Brushes.White
        };
        var root = new DockPanel { Margin = new Thickness(18, 16, 18, 16) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 15, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var content = new StackPanel();
        root.Children.Add(content);
        window.Content = root;
        return (window, content, buttons);
    }

    private static void AddActions(Window window, StackPanel buttons,
        Action commit, string actionLabel)
    {
        var cancel = new Button
        {
            Content = "取消", Width = 90, Height = 34,
            Margin = new Thickness(0, 0, 10, 0),
            IsCancel = true
        };
        var apply = new Button
        {
            Content = actionLabel, Width = 100, Height = 34,
            IsDefault = true,
            Background = new SolidColorBrush(Color.FromRgb(46, 113, 200)),
            Foreground = Brushes.White
        };
        cancel.Click += (_, _) => window.DialogResult = false;
        apply.Click += (_, _) => commit();
        buttons.Children.Add(cancel);
        buttons.Children.Add(apply);
    }

    public static string? Rename(Window owner, WaveStandardGroup standard)
    {
        var (window, content, buttons) = Create(owner, "重命名标准波形", 210);
        content.Children.Add(new TextBlock
        {
            Text = "标准波形名称", FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.DarkSlateGray,
            Margin = new Thickness(0, 0, 0, 9)
        });
        var name = new TextBox
        {
            Text = standard.Name, Height = 36,
            Padding = new Thickness(8, 6, 8, 6),
            MaxLength = 80
        };
        content.Children.Add(name);
        var error = new TextBlock
        {
            Foreground = Brushes.Firebrick, Margin = new Thickness(0, 7, 0, 0)
        };
        content.Children.Add(error);
        AddActions(window, buttons, () =>
        {
            var value = name.Text.Trim();
            if (value.Length is < 1 or > 80)
            {
                error.Text = "请输入 1～80 个字符的名称。";
                return;
            }
            window.DialogResult = true;
        }, "保存名称");
        window.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return window.ShowDialog() == true ? name.Text.Trim() : null;
    }

    public static WaveSessionItem? ChooseReplacement(Window owner,
        WaveStandardGroup standard, IReadOnlyList<WaveSessionItem> sessions)
    {
        var expected = standard.Channels.Select(c => c.Signal.SignalName)
            .ToHashSet(StringComparer.Ordinal);
        var candidates = sessions.Where(s =>
            s.Names.Length == expected.Count &&
            s.Names.ToHashSet(StringComparer.Ordinal).SetEquals(expected))
            .OrderByDescending(s => s.Started)
            .Select(s => new CaptureOption(s,
                s.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss") +
                "　·　" + string.Join("、", s.Names)))
            .ToArray();
        if (candidates.Length == 0)
        {
            MessageBox.Show(owner,
                "当前工程还没有同信号的历史采集。请先采集并保存一条有效波形。",
                "选择替换来源", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        var (window, content, buttons) = Create(owner,
            "选择替换标准的真实采集", 320);
        content.Children.Add(new TextBlock
        {
            Text = standard.Name + " · " + standard.Description,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 8)
        });
        content.Children.Add(new TextBlock
        {
            Text = "选择历史采集记录。采用该记录已保存的 A/B 截取，或可靠的自动截取。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.SlateGray,
            Margin = new Thickness(0, 0, 0, 9)
        });
        var list = new ListBox
        {
            Height = 153, ItemsSource = candidates,
            DisplayMemberPath = nameof(CaptureOption.Label),
            SelectedIndex = 0,
            FontSize = 12
        };
        content.Children.Add(list);
        AddActions(window, buttons, () =>
        {
            if (list.SelectedItem is CaptureOption)
                window.DialogResult = true;
        }, "替换标准");
        return window.ShowDialog() == true
            ? (list.SelectedItem as CaptureOption)?.Session : null;
    }
}
