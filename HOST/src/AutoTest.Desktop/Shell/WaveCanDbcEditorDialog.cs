using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AutoTest.Desktop.Testing;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Optional DBC assistance for engineering waveform stimulus. The dialog
/// produces an exact raw CAN payload; the real executor never consults DBC.
/// No byte or partial signal set is committed before the operator applies.
/// </summary>
public sealed class WaveCanDbcEditorDialog : Window
{
    private readonly WaveStimulusRow _original;
    private readonly DbcSignalGroup[] _groups;
    private readonly List<(DbcSignal Signal, TextBox Editor)> _editors = [];
    private readonly ListBox _messages = new();
    private readonly StackPanel _signalFields = new();
    private readonly TextBox _search = new();
    private readonly TextBlock _preview = new();
    private readonly TextBlock _title = new();
    private DbcSignalGroup? _current;

    public MappingChoice? SelectedChoice { get; private set; }
    public byte[]? SelectedPayload { get; private set; }

    public WaveCanDbcEditorDialog(
        IReadOnlyList<MappingChoice> availableSignals, WaveStimulusRow original)
    {
        _original = original;
        _groups = DbcSignalHierarchy.GroupSignals(availableSignals).ToArray();
        Title = "引用 DBC 报文 · CAN 发送";
        Width = 890;
        Height = 640;
        MinWidth = 700;
        MinHeight = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = new SolidColorBrush(Color.FromRgb(247, 249, 252));
        Foreground = new SolidColorBrush(Color.FromRgb(35, 53, 73));
        FontSize = 13;

        var layout = new Grid { Margin = new Thickness(16) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var heading = new TextBlock
        {
            Text = "按报文配置 CAN DATA", FontSize = 18,
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12)
        };
        Grid.SetRow(heading, 0);
        layout.Children.Add(heading);

        _search.Height = 34;
        _search.Padding = new Thickness(9, 5, 9, 5);
        _search.Margin = new Thickness(0, 0, 0, 10);
        _search.ToolTip = "输入 CAN ID、报文中文名或信号英文名";
        _search.TextChanged += (_, _) => FilterMessages();
        Grid.SetRow(_search, 1);
        layout.Children.Add(_search);

        var panes = new Grid();
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(280) });
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        panes.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = Panel();
        var leftContent = new DockPanel();
        var leftTitle = new TextBlock
        {
            Text = "CAN 报文 · 先选 ID", FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(4, 2, 0, 8)
        };
        DockPanel.SetDock(leftTitle, Dock.Top);
        leftContent.Children.Add(leftTitle);
        _messages.BorderThickness = new Thickness(0);
        _messages.DisplayMemberPath = nameof(DbcSignalGroup.Title);
        _messages.SelectionChanged += (_, _) => ShowSignals();
        leftContent.Children.Add(_messages);
        left.Child = leftContent;
        Grid.SetColumn(left, 0);
        panes.Children.Add(left);

        var right = Panel();
        var rightContent = new DockPanel();
        _title.FontSize = 14;
        _title.FontWeight = FontWeights.SemiBold;
        _title.Margin = new Thickness(4, 2, 0, 9);
        _title.Text = "选择左侧 CAN 报文";
        DockPanel.SetDock(_title, Dock.Top);
        rightContent.Children.Add(_title);
        var fields = new ScrollViewer
        {
            Content = _signalFields,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        rightContent.Children.Add(fields);
        right.Child = rightContent;
        Grid.SetColumn(right, 2);
        panes.Children.Add(right);
        Grid.SetRow(panes, 2);
        layout.Children.Add(panes);

        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _preview.Text = "请先选择报文并填写信号值";
        _preview.VerticalAlignment = VerticalAlignment.Center;
        _preview.TextTrimming = TextTrimming.CharacterEllipsis;
        _preview.Foreground = new SolidColorBrush(Color.FromRgb(69, 96, 120));
        _preview.Margin = new Thickness(0, 0, 12, 0);
        footer.Children.Add(_preview);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(new Button
        {
            Content = "取消", Width = 80, Height = 34, IsCancel = true,
            Margin = new Thickness(0, 0, 9, 0)
        });
        var apply = new Button
        {
            Content = "应用 CAN DATA", MinWidth = 135, Height = 34,
            FontWeight = FontWeights.SemiBold, IsDefault = true
        };
        apply.Click += Apply_Click;
        buttons.Children.Add(apply);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);
        Grid.SetRow(footer, 3);
        layout.Children.Add(footer);
        Content = layout;

        FilterMessages();
        if (_original.DbcAssetId is { } asset &&
            _original.DbcMessageId is { } encodedId)
        {
            _messages.SelectedItem = _groups.FirstOrDefault(g =>
                g.Signals[0].Mapping.Asset.Value == asset &&
                g.Signals[0].Message?.Id == encodedId);
        }
        if (_messages.SelectedItem is null &&
            CanFrameIdentifier.TryParse(_original.Target, _original.Extended, out var id))
        {
            var matches = _groups.Where(g =>
                g.Signals[0].Mapping.CanId == id &&
                g.Signals[0].Mapping.Extended == _original.Extended).ToArray();
            if (matches.Length == 1) _messages.SelectedItem = matches[0];
        }
        Loaded += (_, _) => _search.Focus();
    }

    private static Border Panel() => new()
    {
        Background = Brushes.White,
        BorderBrush = new SolidColorBrush(Color.FromRgb(218, 228, 238)),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(9)
    };

    private void FilterMessages()
    {
        var selected = (_messages.SelectedItem as DbcSignalGroup)?.Key;
        var matches = _groups.Where(g =>
            DbcSignalHierarchy.VisibleSignals(g, _search.Text).Count > 0).ToArray();
        _messages.ItemsSource = matches;
        if (selected is not null)
            _messages.SelectedItem = matches.FirstOrDefault(x => x.Key == selected);
        if (_messages.SelectedItem is null && matches.Length == 1)
            _messages.SelectedItem = matches[0];
    }

    private void ShowSignals()
    {
        _current = _messages.SelectedItem as DbcSignalGroup;
        _signalFields.Children.Clear();
        _editors.Clear();
        if (_current is null)
        {
            _title.Text = "选择左侧 CAN 报文";
            _preview.Text = "选择报文后配置各信号的物理值";
            return;
        }
        var choice = _current.Signals[0];
        var message = choice.Message!;
        _title.Text = _current.Title + "  ·  DLC " + message.Dlc;
        if (message.Signals.Any(s => !string.IsNullOrEmpty(s.Multiplexer)))
        {
            _signalFields.Children.Add(new TextBlock
            {
                Text = "此报文包含多路复用信号，请使用 CAN DATA 原始字节编辑。",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(5)
            });
            _preview.Text = "多路复用报文不支持按物理值直接编码";
            return;
        }

        byte[]? originalBytes = null;
        if (CanFrameIdentifier.TryParse(_original.Target, _original.Extended, out var id) &&
            id == message.ArbitrationId && _original.Extended == message.IsExtended)
        {
            try
            {
                var hex = string.Concat(_original.Data.Where(ch =>
                    !char.IsWhiteSpace(ch) && ch != '-'));
                var bytes = Convert.FromHexString(hex);
                if (bytes.Length == message.Dlc) originalBytes = bytes;
            }
            catch (FormatException) { }
        }

        foreach (var signal in message.Signals)
        {
            var display = choice.DisplayNames?.SignalLabel(message, signal) ?? signal.Name;
            var title = display == signal.Name ? display : display + "  ·  " + signal.Name;
            var nameLabel = new TextBlock
            {
                Text = title + (signal.Unit.Length == 0 ? "" : "  (" + signal.Unit + ")"),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 8, 0, 4)
            };
            _signalFields.Children.Add(nameLabel);
            var editor = new TextBox
            {
                Height = 30, Padding = new Thickness(7, 4, 7, 4),
                Margin = new Thickness(4, 0, 12, 0),
                ToolTip = "物理值范围 " +
                    signal.Minimum.ToString("G", CultureInfo.InvariantCulture) + " ~ " +
                    signal.Maximum.ToString("G", CultureInfo.InvariantCulture)
            };
            if (originalBytes is not null)
            {
                try
                {
                    editor.Text = DbcSignalCodec.DecodePhysical(signal, originalBytes)
                        .ToString("R", CultureInfo.InvariantCulture);
                }
                catch (Exception ex) when (ex is ProjectDataException or
                    ArgumentException or InvalidDataException)
                {
                    editor.Text = "";
                }
            }
            editor.TextChanged += (_, _) => RefreshPreview();
            _signalFields.Children.Add(editor);
            _editors.Add((signal, editor));
        }
        RefreshPreview();
    }

    private string Specification() => string.Join(";",
        _editors.Select(x => x.Signal.Name + "=" + x.Editor.Text.Trim()));

    private byte[] Encode()
    {
        if (_current is not { } group)
            throw new InvalidDataException("请先选择 CAN 报文。");
        var message = group.Signals[0].Message!;
        if (message.Signals.IsDefaultOrEmpty ||
            message.Signals.Any(x => !string.IsNullOrEmpty(x.Multiplexer)) ||
            _editors.Count != message.Signals.Length ||
            _editors.Any(x => string.IsNullOrWhiteSpace(x.Editor.Text)))
            throw new InvalidDataException("请填写此报文全部可编辑信号值，或使用原始 HEX。");
        return DbcCanMessageEncoder.Encode(message, Specification());
    }

    private void RefreshPreview()
    {
        try
        {
            var payload = Encode();
            _preview.Text = "DATA  " + Convert.ToHexString(payload);
        }
        catch (Exception ex) when (ex is ProjectDataException or InvalidDataException or ArgumentException or FormatException)
        {
            _preview.Text = "填写完整且有效的信号物理值后显示 DATA";
        }
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bytes = Encode();
            SelectedChoice = _current!.Signals[0];
            SelectedPayload = bytes;
            DialogResult = true;
        }
        catch (Exception error) when (error is ProjectDataException or InvalidDataException or ArgumentException or FormatException)
        {
            MessageBox.Show(this, error.Message, "DBC 信号值无效",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
