using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AutoTest.Desktop.Testing;
using Prism.Mvvm;

namespace AutoTest.Desktop.Shell;

/// <summary>Temporary checklist state; never changes the actual track list before Apply.</summary>
public sealed class WavePickerSignalItem : BindableBase
{
    private bool _isSelected;
    public MappingChoice Choice { get; }
    public string SignalName => Choice.Mapping.SignalName;
    public string Detail => Choice.Label;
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
/// Searchable, multi-select DBC signal picker. Reuses the current project's
/// pinned MappingChoice entries. No independent DBC parsing or USB access.
/// </summary>
public partial class WaveAcquisitionSignalPickerDialog : Window
{
    private const int MaxSignals = 12;
    private readonly WavePickerSignalItem[] _all;
    private bool _ready;
    public ObservableCollection<WavePickerSignalItem> Filtered { get; } = new();
    public IReadOnlyList<MappingChoice> SelectedChoices { get; private set; } = [];

    public WaveAcquisitionSignalPickerDialog(
        IReadOnlyList<MappingChoice> signals, IEnumerable<string> selectedNames)
    {
        var selected = selectedNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _all = signals
            .OrderBy(x => x.Mapping.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new WavePickerSignalItem(x, selected.Contains(x.Mapping.Name)))
            .ToArray();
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

    private void Signal_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || sender is not CheckBox { DataContext: WavePickerSignalItem item })
            return;
        if (item.IsSelected && _all.Count(x => x.IsSelected) > MaxSignals)
        {
            item.IsSelected = false;
            MessageBox.Show(this, "一次最多采集 12 路 DBC 信号。", "选择采集信号",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        UpdateCount();
        if (SelectedOnlyBox.IsChecked == true && !item.IsSelected)
            _ = Dispatcher.BeginInvoke(new Action(Filter));
    }

    private void UpdateCount()
    {
        CountLabel.Text = "已选 " + _all.Count(x => x.IsSelected) + "/" + MaxSignals +
            " 路 · 匹配 " + Filtered.Count + " 项（共 " + _all.Length + " 个 DBC 信号）";
    }

    private void Filter()
    {
        var terms = (SearchBox.Text ?? "").Trim()
            .Split([' ', '\t', '，', ','], StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries);
        var onlySelected = SelectedOnlyBox.IsChecked == true;
        var active = _all.Where(x => (!onlySelected || x.IsSelected) &&
            terms.All(term =>
                x.Choice.Label.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                x.Choice.Mapping.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                x.Choice.Mapping.SignalName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                ("0x" + x.Choice.Mapping.CanId.ToString("X", CultureInfo.InvariantCulture))
                    .Contains(term, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        Filtered.Clear();
        foreach (var item in active) Filtered.Add(item);
        UpdateCount();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var result = _all.Where(x => x.IsSelected).Select(x => x.Choice).ToArray();
        if (result.Length > MaxSignals)
        {
            MessageBox.Show(this, "一次最多采集 12 路 DBC 信号。", "选择采集信号",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        SelectedChoices = result;
        DialogResult = true;
    }
}
