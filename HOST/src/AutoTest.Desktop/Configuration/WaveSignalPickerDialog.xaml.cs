using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AutoTest.Desktop.Testing;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Configuration;

public sealed record WaveSignalChoiceRow(MappingChoice Choice)
{
    public string Title => DbcSignalHierarchy.SignalTitle(Choice);
    public string Detail => DbcSignalHierarchy.SignalDetail(Choice);
}

/// <summary>
/// Choose exactly one pinned DBC signal for a waveform resource. The browser
/// groups by physical CAN frame, but returns the unchanged signal mapping.
/// </summary>
public partial class WaveSignalPickerDialog : Window
{
    private readonly IReadOnlyList<DbcSignalGroup> _groups;
    public ObservableCollection<DbcSignalGroup> Messages { get; } = new();
    public ObservableCollection<WaveSignalChoiceRow> Filtered { get; } = new();
    public TestTargetMapping? Selected { get; private set; }

    public WaveSignalPickerDialog(IReadOnlyList<MappingChoice> choices)
    {
        _groups = DbcSignalHierarchy.GroupSignals(
            choices ?? throw new ArgumentNullException(nameof(choices)));
        InitializeComponent();
        DataContext = this;
        Loaded += (_, _) =>
            AutoTest.Desktop.Shell.DesktopWindowSizing.FitToVisibleWorkspace(this);
        Refresh("");
    }

    private void Refresh(string query)
    {
        var previousKey = (MessageList.SelectedItem as DbcSignalGroup)?.Key;
        Messages.Clear();
        foreach (var group in _groups.Where(g =>
            DbcSignalHierarchy.VisibleSignals(g, query).Count > 0))
            Messages.Add(group);
        MessageList.SelectedItem = Messages.FirstOrDefault(x => x.Key == previousKey)
            ?? Messages.FirstOrDefault();
        RefreshSignals();
    }

    private void RefreshSignals()
    {
        var previousName = (SignalList.SelectedItem as WaveSignalChoiceRow)?
            .Choice.Mapping.Name;
        Filtered.Clear();
        if (MessageList.SelectedItem is DbcSignalGroup group)
            foreach (var choice in DbcSignalHierarchy.VisibleSignals(
                group, SearchBox.Text.Trim()))
                Filtered.Add(new WaveSignalChoiceRow(choice));

        // Merely browsing a message must not choose its first signal.
        SignalList.SelectedItem = previousName is null ? null :
            Filtered.FirstOrDefault(x => x.Choice.Mapping.Name == previousName);
        CountLabel.Text = Messages.Count + " 个匹配报文 · 当前报文 " +
            Filtered.Count + " 个信号";
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (MessageList is null || SignalList is null || CountLabel is null)
            return;
        Refresh(SearchBox.Text.Trim());
    }

    private void Message_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SignalList is not null && CountLabel is not null) RefreshSignals();
    }

    private void SignalList_DoubleClick(object sender, MouseButtonEventArgs e) =>
        Confirm();

    private void Confirm_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Confirm()
    {
        if (SignalList.SelectedItem is not WaveSignalChoiceRow row) return;
        Selected = row.Choice.Mapping;
        DialogResult = true;
    }
}
