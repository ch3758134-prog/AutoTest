using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using AutoTest.Desktop.Testing;
using Prism.Mvvm;

namespace AutoTest.Desktop.Shell;

/// <summary>Temporary selection; apply is the only operation that changes tracks.</summary>
public sealed class WavePickerSignalItem : BindableBase
{
    private bool _isSelected;
    public MappingChoice Choice { get; }
    public string SignalName => Choice.Mapping.SignalName ?? "";
    public string DisplayName => DbcSignalHierarchy.SignalTitle(Choice);
    public string Detail => DbcSignalHierarchy.SignalDetail(Choice);
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public WavePickerSignalItem(MappingChoice choice, bool selected)
    {
        Choice = choice;
        _isSelected = selected;
    }
}

/// <summary>
/// One signal per capture. Browse many CAN IDs, choose one exact signal.
/// The selection changes only after the engineer confirms this dialog.
/// </summary>
public partial class WaveAcquisitionSignalPickerDialog : Window
{
    private const int MaxSignals = 1;
    private readonly WavePickerSignalItem[] _all;
    private readonly IReadOnlyList<DbcSignalGroup> _groups;
    private readonly Dictionary<MappingChoice, WavePickerSignalItem> _items;
    private bool _ready;
    public ObservableCollection<DbcSignalGroup> Messages { get; } = new();
    public ObservableCollection<WavePickerSignalItem> Filtered { get; } = new();
    public IReadOnlyList<MappingChoice> SelectedChoices { get; private set; } = [];

    public WaveAcquisitionSignalPickerDialog(
        IReadOnlyList<MappingChoice> signals, IEnumerable<string> selectedNames)
    {
        // Older saved acquisition recipes may contain multiple signals.
        // In the simplified workflow, restore only the first requested one.
        var selected = selectedNames.Take(1)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _groups = DbcSignalHierarchy.GroupSignals(signals);
        _all = _groups.SelectMany(g => g.Signals)
            .OrderBy(x => x.Mapping.Name, StringComparer.OrdinalIgnoreCase)
            .Select(x => new WavePickerSignalItem(x, selected.Contains(x.Mapping.Name)))
            .ToArray();
        _items = _all.ToDictionary(x => x.Choice);

        InitializeComponent();
        DataContext = this;
        _ready = true;
        Filter();
        Loaded += (_, _) =>
        {
            DesktopWindowSizing.FitToVisibleWorkspace(this);
            SearchBox.Focus();
            System.Windows.Input.Keyboard.Focus(SearchBox);
        };
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (_ready) Filter();
    }

    private void SelectedOnly_Changed(object sender, RoutedEventArgs e)
    {
        if (_ready) Filter();
    }

    private void Message_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ready) RefreshSignals();
    }

    private void Signal_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not CheckBox { DataContext: WavePickerSignalItem item })
            return;
        if (item.IsSelected)
        {
            // Selecting a new signal replaces the previous selection rather
            // than requiring extra deselection or showing a warning dialog.
            foreach (var other in _all.Where(x => !ReferenceEquals(x, item) && x.IsSelected))
                other.IsSelected = false;
        }
        if (SelectedOnlyBox.IsChecked == true)
            _ = Dispatcher.BeginInvoke(new Action(Filter));
        else UpdateCount();
    }

    private void Filter()
    {
        var priorKey = (MessageList.SelectedItem as DbcSignalGroup)?.Key;
        var onlySelected = SelectedOnlyBox.IsChecked == true;
        var query = SearchBox.Text.Trim();

        var filteredGroups = _groups.Where(g =>
            DbcSignalHierarchy.VisibleSignals(g, query).Any(choice =>
                !onlySelected || _items[choice].IsSelected)).ToArray();
        Messages.Clear();
        foreach (var group in filteredGroups) Messages.Add(group);
        MessageList.SelectedItem = Messages.FirstOrDefault(g => g.Key == priorKey)
            ?? Messages.FirstOrDefault(g => g.Signals.Any(c => _items[c].IsSelected))
            ?? Messages.FirstOrDefault();
        RefreshSignals();
    }

    private void RefreshSignals()
    {
        Filtered.Clear();
        if (MessageList.SelectedItem is DbcSignalGroup group)
        {
            var choices = DbcSignalHierarchy.VisibleSignals(group, SearchBox.Text.Trim());
            foreach (var choice in choices)
            {
                var item = _items[choice];
                if (SelectedOnlyBox.IsChecked != true || item.IsSelected)
                    Filtered.Add(item);
            }
        }
        UpdateCount();
    }

    private void UpdateCount()
    {
        var selected = _all.Where(x => x.IsSelected).ToArray();
        CountLabel.Text = "已选 " + selected.Length +
            " 路 · " + Messages.Count + " 个匹配报文";
        SelectedSummary.Text = selected.Length == 0
            ? "已选：无"
            : "已选：" + string.Join("、", selected.Select(x => x.DisplayName));
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var result = _all.Where(x => x.IsSelected).Select(x => x.Choice).ToArray();
        if (result.Length != MaxSignals)
        {
            MessageBox.Show(this, "请选择一条要采集的 DBC 信号。", "选择采集信号",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SelectedChoices = result;
        DialogResult = true;
    }
}
