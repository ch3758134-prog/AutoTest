using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutoTest.Testing.Authoring;
using AutoTest.Desktop.Shell;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// CAN message first, then its signals. Used by TEST and manual bench.
/// The selected MappingChoice/DbcChoice is unchanged: browsing is UI only.
/// </summary>
public partial class DbcReferencePicker : UserControl
{
    public sealed record Option(MappingChoice? Choice, string Title, string Detail,
        string KindLabel, string SearchText, string FullDetail,
        ManualBenchViewModel.DbcChoice? BenchChoice = null)
    {
        // Prepared once per DBC load, not concatenated for every keystroke.
        public string GroupSearchText { get; init; } = "";
    }

    public sealed record MessageOption(string Key, string Title, string Detail,
        string SearchText, IReadOnlyList<Option> Entries);

    private readonly List<Option> _all = [];
    private readonly List<MessageOption> _messages = [];
    private MappingChoice? _current;
    private MappingChoice? _resolvedCurrent;
    private ManualBenchViewModel.DbcChoice? _benchCurrent;
    private bool _benchMode;
    private bool _signalMode;
    private bool _changing;

    public event EventHandler<DbcReferenceChosenEventArgs>? ChoiceCommitted;
    public event EventHandler<BenchDbcReferenceChosenEventArgs>? BenchChoiceCommitted;
    public MappingChoice? SelectedChoice => _current;

    public DbcReferencePicker()
    {
        InitializeComponent();
        MessagesList.ItemsSource = Array.Empty<MessageOption>();
        ResultsList.ItemsSource = Array.Empty<Option>();
    }

    public void SetChoices(IEnumerable<MappingChoice> source, MappingChoice? selected)
    {
        _changing = true;
        try
        {
            _all.Clear();
            // 只列出当前 DBC 中实际解析到的报文/信号。
            // 历史绑定不丢弃，但也不伪造成一个可选择的 CAN ID。
            _all.AddRange(source.Where(x =>
                    (x.Mapping.Kind is TestTargetKind.CanMessage or TestTargetKind.Signal) &&
                    x.Message is not null)
                .Select(ToOption));
            _benchMode = false;
            _signalMode = _all.Any(x => x.Choice?.Mapping.Kind == TestTargetKind.Signal);
            _benchCurrent = null;
            _current = selected;
            _resolvedCurrent = selected is null ? null :
                DbcCurrentSelection.Find(_all.Where(x => x.Choice is not null)
                    .Select(x => x.Choice!).ToArray(), selected.Mapping);
            RebuildGroups();
            RenderSelection();
            ApplyFilter();
        }
        finally { _changing = false; }
    }

    public void SetBenchChoices(
        IEnumerable<ManualBenchViewModel.DbcChoice> source,
        ManualBenchViewModel.DbcChoice? selected)
    {
        _changing = true;
        try
        {
            _all.Clear();
            _all.AddRange(source.Select(ToBenchOption));
            _benchMode = true;
            _signalMode = false;
            _current = null;
            _resolvedCurrent = null;
            _benchCurrent = selected;
            RebuildGroups();
            RenderSelection();
            ApplyFilter();
        }
        finally { _changing = false; }
    }

    private void RebuildGroups()
    {
        _messages.Clear();
        if (_signalMode)
        {
            var options = _all.Where(x =>
                x.Choice?.Mapping.Kind == TestTargetKind.Signal).ToArray();
            // A large DBC can have thousands of signals. Never perform one
            // full-list scan for every row while constructing the picker.
            var byChoice = new Dictionary<MappingChoice, Option>();
            foreach (var option in options)
                byChoice.TryAdd(option.Choice!, option);
            foreach (var group in DbcSignalHierarchy.GroupSignals(
                options.Select(x => x.Choice!)))
            {
                var entries = group.Signals.Select(signal =>
                    byChoice[signal] with
                    {
                        GroupSearchText = group.SearchText + " " +
                            byChoice[signal].SearchText
                    }).ToArray();
                _messages.Add(new MessageOption(group.Key, group.Title,
                    group.Detail, group.SearchText, entries));
            }
        }
        else
        {
            foreach (var option in _all)
            {
                if (_benchMode && option.BenchChoice is { } bench)
                {
                    var msg = bench.Message;
                    _messages.Add(new MessageOption(
                        bench.AssetId + "/" + msg.Id,
                        DbcPresentation.FrameTitle(msg.ArbitrationId, option.Title),
                        DbcPresentation.FrameDetail(msg.IsExtended, msg.Dlc,
                            msg.Name, option.Title),
                        option.SearchText, [option]));
                }
                else if (option.Choice is { } choice)
                {
                    var msg = choice.Message;
                    var id = DbcPresentation.CanId(choice.Mapping.CanId);
                    _messages.Add(new MessageOption(
                        choice.Mapping.Asset + "/" + id + "/" +
                            choice.Mapping.Extended + "/" + (msg?.Name ?? ""),
                        DbcPresentation.FrameTitle(choice.Mapping.CanId, option.Title),
                        DbcPresentation.FrameDetail(choice.Mapping.Extended,
                            msg!.Dlc, msg.Name, option.Title),
                        option.SearchText, [option]));
                }
            }
        }
        _messages.Sort((a, b) =>
        {
            // Use the underlying CAN ID, not the translated title, as order.
            var aId = a.Entries[0].Choice?.Mapping.CanId ??
                a.Entries[0].BenchChoice?.Message.ArbitrationId ?? 0;
            var bId = b.Entries[0].Choice?.Mapping.CanId ??
                b.Entries[0].BenchChoice?.Message.ArbitrationId ?? 0;
            var compare = aId.CompareTo(bId);
            return compare != 0 ? compare :
                StringComparer.CurrentCultureIgnoreCase.Compare(a.Title, b.Title);
        });
        SignalColumn.Width = _signalMode ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        PickerGapColumn.Width = _signalMode ? new GridLength(8)
            : new GridLength(0);
        SignalHeader.Visibility = _signalMode ? Visibility.Visible : Visibility.Collapsed;
        ResultsList.Visibility = _signalMode ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Option ToBenchOption(ManualBenchViewModel.DbcChoice choice)
    {
        var message = choice.Message;
        var title = DbcPresentation.MessageName(message, choice.DisplayNames);
        var id = DbcPresentation.CanId(message.ArbitrationId);
        var detail = id + " · " + (message.IsExtended ? "扩展帧" : "标准帧") +
            " · DLC " + message.Dlc + " · " + choice.AssetName;
        var source = title + " " + message.Name + " " + detail + " " +
            choice.AssetName + " " +
            message.ArbitrationId.ToString(CultureInfo.InvariantCulture) +
            " " + choice.Purpose;
        return new Option(null, title, detail, "CAN 报文",
            source, title + "\n" + detail + "\n" + choice.Purpose, choice);
    }

    private static Option ToOption(MappingChoice choice)
    {
        var mapping = choice.Mapping;
        var message = choice.Message;
        var id = DbcPresentation.CanId(mapping.CanId);
        var frameType = mapping.Extended ? "扩展帧" : "标准帧";
        var title = mapping.Kind == TestTargetKind.Signal
            ? DbcSignalHierarchy.SignalTitle(choice)
            : message is null ? mapping.Name.Split('.').Last()
            : DbcPresentation.MessageName(message, choice.DisplayNames);
        var kind = mapping.Kind == TestTargetKind.Signal ? "信号" : "CAN 报文";
        var detail = mapping.Kind == TestTargetKind.Signal
            ? DbcSignalHierarchy.SignalDetail(choice)
            : frameType + " · DLC " +
              (message?.Dlc.ToString(CultureInfo.InvariantCulture) ?? "?");
        var full = title + "\n" + detail + "\n" + mapping.Name + "\n" + choice.Label;
        var search = title + " " + detail + " " + mapping.Name + " " +
            choice.Label + " " + (message?.Name ?? "") + " " +
            (mapping.SignalName ?? "") + " " + id + " " +
            mapping.CanId.ToString(CultureInfo.InvariantCulture);
        return new Option(choice, title, detail, kind, search, full);
    }

    public void OpenWithSearch(string query = "")
    {
        if (!IsEnabled) return;
        // Float above the inspector instead of consuming the narrow
        // parameter scroll area. Browsing never commits a reference.
        // Size to the monitor hosting the active editor, not the primary
        // display. A secondary DPI-scaled monitor may have a much smaller
        // visible work area than SystemParameters.WorkArea reports.
        var work = DesktopWindowSizing.VisibleWorkArea(SelectionButton);
        // The old fixed 350x310 minimum can exceed a small remote desktop
        // or narrow secondary monitor even after selecting the right screen.
        // Leave room for the popup shadow and Windows working-area edges.
        ChoicePanel.Width = Math.Min(800, Math.Max(180, work.Width - 36));
        ChoicePanel.Height = Math.Min(520, Math.Max(200, work.Height - 72));
        SearchBox.Text = query;
        ApplyFilter();
        ChoicePopup.IsOpen = true;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!ChoicePopup.IsOpen) return;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void RenderSelection()
    {
        var option = _benchMode
            ? _benchCurrent is null ? null : ToBenchOption(_benchCurrent)
            : _current is null ? null : ToOption(_current);
        var resolved = _resolvedCurrent;
        if (resolved is not null) option = ToOption(resolved);
        var missingDefinition = !_benchMode && _current is not null && resolved is null;
        CurrentTitle.Text = option?.Title ?? (_benchMode
            ? "CAN DATA 字节直编" : "选择 DBC 对象");
        CurrentDetail.Text = missingDefinition
            ? "当前 DBC 中找不到此报文或信号，请重新选择"
            : option?.Detail ?? (_benchMode
                ? "DBC 报文辅助可选 · DATA 始终可直接编辑"
                : "按 CAN ID 或中文名称查找报文与信号");
        SelectionButton.ToolTip = missingDefinition
            ? CurrentTitle.Text + " · " + CurrentDetail.Text
            : option?.FullDetail ?? CurrentDetail.Text;
    }

    private void ApplyFilter()
    {
        if (SearchBox is null || MessagesList is null) return;
        var query = SearchBox.Text.Trim();
        var terms = DbcSignalHierarchy.SearchTerms(query);
        var currentKey = (MessagesList.SelectedItem as MessageOption)?.Key;
        var options = _messages.Where(message =>
            DbcSignalHierarchy.MatchesTerms(message.SearchText, terms) ||
            message.Entries.Any(entry =>
                DbcSignalHierarchy.MatchesTerms(entry.GroupSearchText, terms)))
            .ToArray();
        MessagesList.ItemsSource = options;
        MessageOption? preferred = options.FirstOrDefault(group =>
            group.Key == currentKey);
        var current = _resolvedCurrent;
        preferred ??= options.FirstOrDefault(group =>
            group.Entries.Any(entry => _benchMode
                ? Equals(entry.BenchChoice, _benchCurrent)
                : entry.Choice?.Mapping == (current?.Mapping ?? _current?.Mapping)));
        MessagesList.SelectedItem = preferred;
        RefreshSignalResults();
        ResultCount.Text = options.Length == 0
            ? "没有匹配的 CAN 报文或信号"
            : options.Length + " 个报文 · " +
                (_signalMode ? "选择报文后选择信号" : "点击报文即可选择");
        SearchPlaceholder.Visibility = query.Length == 0
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshSignalResults()
    {
        var group = MessagesList.SelectedItem as MessageOption;
        if (group is null || !_signalMode)
        {
            ResultsList.ItemsSource = Array.Empty<Option>();
            return;
        }
        var terms = DbcSignalHierarchy.SearchTerms(SearchBox.Text);
        var entries = DbcSignalHierarchy.MatchesTerms(group.SearchText, terms)
            ? group.Entries
            : group.Entries.Where(option =>
                DbcSignalHierarchy.MatchesTerms(option.GroupSearchText, terms))
                .ToArray();
        ResultsList.ItemsSource = entries;
        var current = _resolvedCurrent;
        ResultsList.SelectedItem = entries.FirstOrDefault(x =>
            x.Choice?.Mapping == (current?.Mapping ?? _current?.Mapping));
    }

    private void MessagesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_changing) RefreshSignalResults();
    }

    private void Message_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_signalMode && sender is ListBoxItem { DataContext: MessageOption group } &&
            group.Entries.Count == 1)
        {
            Commit(group.Entries[0]);
            e.Handled = true;
        }
    }

    private void SelectionButton_Click(object sender, RoutedEventArgs e)
    {
        if (ChoicePopup.IsOpen) ChoicePopup.IsOpen = false;
        else OpenWithSearch();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_changing) ApplyFilter();
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void ChoicePopup_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        ChoicePopup.IsOpen = false;
        e.Handled = true;
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ChoicePopup.IsOpen = false;
            e.Handled = true;
        }
        else if (e.Key == Key.Right && _signalMode && ResultsList.Items.Count > 0)
        {
            FocusSignalList();
            e.Handled = true;
        }
        else if ((e.Key is Key.Down or Key.Up) &&
            MessagesList.Items.Count > 0)
        {
            var direction = e.Key == Key.Down ? 1 : -1;
            MessagesList.SelectedIndex = Math.Clamp(
                MessagesList.SelectedIndex + direction, 0,
                MessagesList.Items.Count - 1);
            MessagesList.ScrollIntoView(MessagesList.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (_signalMode)
            {
                if (ResultsList.SelectedItem is Option selected)
                    Commit(selected);
                else if (ResultsList.Items.Count == 1 &&
                    ResultsList.Items[0] is Option only)
                    Commit(only);
            }
            else if (MessagesList.SelectedItem is MessageOption group &&
                group.Entries.Count == 1)
                Commit(group.Entries[0]);
            e.Handled = true;
        }
    }

    private void FocusSignalList()
    {
        if (ResultsList.Items.Count == 0) return;
        if (ResultsList.SelectedIndex < 0) ResultsList.SelectedIndex = 0;
        ResultsList.ScrollIntoView(ResultsList.SelectedItem);
        ResultsList.Focus();
    }

    private void ChoiceList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            ChoicePopup.IsOpen = false;
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Enter) return;
        if (ReferenceEquals(sender, MessagesList) &&
            MessagesList.SelectedItem is MessageOption group)
        {
            if (_signalMode) FocusSignalList();
            else if (group.Entries.Count == 1) Commit(group.Entries[0]);
            e.Handled = true;
        }
        else if (ReferenceEquals(sender, ResultsList) &&
            ResultsList.SelectedItem is Option selected)
        {
            Commit(selected);
            e.Handled = true;
        }
    }

    private void Result_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: Option option })
        {
            Commit(option);
            e.Handled = true;
        }
    }

    private void Commit(Option option)
    {
        ChoicePopup.IsOpen = false;
        if (_benchMode)
        {
            if (option.BenchChoice is not { } bench ||
                Equals(_benchCurrent, bench)) return;
            _benchCurrent = bench;
            RenderSelection();
            BenchChoiceCommitted?.Invoke(this,
                new BenchDbcReferenceChosenEventArgs(bench));
            return;
        }
        if (option.Choice is not { } choice ||
            _current?.Mapping == choice.Mapping) return;
        _current = choice;
        _resolvedCurrent = choice;
        RenderSelection();
        ChoiceCommitted?.Invoke(this, new DbcReferenceChosenEventArgs(choice));
    }
}

public sealed class DbcReferenceChosenEventArgs : EventArgs
{
    public MappingChoice Choice { get; }
    public DbcReferenceChosenEventArgs(MappingChoice choice) => Choice = choice;
}
public sealed class BenchDbcReferenceChosenEventArgs : EventArgs
{
    public ManualBenchViewModel.DbcChoice Choice { get; }
    public BenchDbcReferenceChosenEventArgs(ManualBenchViewModel.DbcChoice choice)
        => Choice = choice;
}
