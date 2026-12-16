using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Syncfusion.UI.Xaml.Grid;
using Syncfusion.UI.Xaml.Grid.Helpers;
using Syncfusion.UI.Xaml.ScrollAxis;
using System.Windows.Threading;
using AutoTest.Desktop.Shell;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// Narrow engineering CAN monitor; only presents the existing shared CAN
/// observations. It never owns a CAN reader, modifies hardware, or resets TEST.
/// </summary>
public partial class EngineeringCanMonitorView : UserControl
{
    private readonly DispatcherTimer _followTimer =
        new() { Interval = TimeSpan.FromMilliseconds(300) };
    private MainWindowViewModel? _source;
    private ListCollectionView? _liveRows;
    private ListCollectionView? _rows;
    private ObservableCollection<MainWindowViewModel.CanIdMonitorRow>? _frozenRows;
    private DateTimeOffset _lastPeriodicPoll = DateTimeOffset.MinValue;
    // "Follow" is a view gesture, not a 300ms forced scroll operation.
    private long _lastFollowedOrder = -1;

    public EngineeringCanMonitorView()
    {
        InitializeComponent();
        _followTimer.Tick += (_, _) => FollowCurrentObservation();
        Loaded += (_, _) => _followTimer.Start();
        Unloaded += (_, _) => _followTimer.Stop();
    }

    public void BindSource(MainWindowViewModel source)
    {
        if (_source is not null)
            throw new InvalidOperationException("CAN 监视数据源只允许初始化一次.");

        _source = source;
        _liveRows = new ListCollectionView(source.CanIdRecords);
        _rows = _liveRows;
        CanTable.ItemsSource = _rows;
        SignalDetailPanel.DataContext = source;
        ApplyFilters();
    }

    private string SelectedDirection =>
        (DirectionFilter.SelectedItem as ComboBoxItem)?.Tag as string ?? "RX";

    private void ApplyFilters()
    {
        if (_rows is null) return;
        _lastFollowedOrder = -1;
        var direction = SelectedDirection;
        var idQuery = IdSearch.Text.Trim();
        _rows.Filter = item => item is MainWindowViewModel.CanIdMonitorRow row &&
            row.Direction == direction &&
            (idQuery.Length == 0 ||
             row.Id.Contains(idQuery, StringComparison.OrdinalIgnoreCase));
        UpdateStatus();
        if (direction != "RX")
        {
            SignalDetailPanel.Visibility = Visibility.Collapsed;
            SignalDetailPanel.IsExpanded = false;
        }
    }

    private void Filter_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_rows is null || _source is null) return;
        ApplyFilters();
        if (SelectedDirection == "MCU" && _frozenRows is null)
        {
            _lastPeriodicPoll = DateTimeOffset.UtcNow;
            _ = _source.RefreshMcuBroadcastMonitorAsync();
        }
        FollowCurrentObservation();
    }

    private void IdSearch_TextChanged(object sender, TextChangedEventArgs e) =>
        ApplyFilters();

    private void AutoFollow_Changed(object sender, RoutedEventArgs e)
    {
        _lastFollowedOrder = -1;
        // XAML can raise Checked/Unchecked while InitializeComponent is
        // still assigning named fields. No live source exists at that point.
        if (_source is not null && AutoFollow?.IsChecked == true)
            FollowCurrentObservation();
    }

    private void Pause_Changed(object sender, RoutedEventArgs e)
    {
        if (_source is null || _liveRows is null) return;
        if (PauseDisplay.IsChecked == true)
        {
            _frozenRows = new ObservableCollection<MainWindowViewModel.CanIdMonitorRow>(
                _source.CanIdRecords.Select(row => row.Snapshot()));
            _rows = new ListCollectionView(_frozenRows);
            PauseDisplay.Content = "继续";
        }
        else
        {
            _frozenRows = null;
            _rows = _liveRows;
            PauseDisplay.Content = "暂停";
        }
        CanTable.ItemsSource = _rows;
        ApplyFilters();
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_source is null) return;
        // Only the monitor display is cleared; all background CAN receiving
        // and evidence recording continue uninterrupted.
        _source.ClearCanIdMonitorDisplay();
        _frozenRows?.Clear();
        CanTable.SelectedItem = null;
        SignalDetailPanel.Visibility = Visibility.Collapsed;
        SignalDetailPanel.IsExpanded = false;
        UpdateStatus();
    }

    private void CanTable_PreviewMouseRightButtonDown(
        object sender, MouseButtonEventArgs e)
    {
        // Copy the row the user right-clicked, not a previously selected ID.
        // SfDataGrid virtualizes GridRows; lookup from the clicked cell's
        // DataContext instead of assuming a WPF DataGridRow exists.
        if (e.OriginalSource is not DependencyObject origin) return;
        for (DependencyObject? current = origin; current is not null;
             current = current is Visual or System.Windows.Media.Media3D.Visual3D
                 ? VisualTreeHelper.GetParent(current)
                 : LogicalTreeHelper.GetParent(current))
        {
            if (current is FrameworkElement { DataContext:
                MainWindowViewModel.CanIdMonitorRow row })
            {
                CanTable.SelectedItem = row;
                return;
            }
        }
    }

    private void CopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (CanTable.SelectedItem is not MainWindowViewModel.CanIdMonitorRow row) return;
        CopyText(row.Time + "\t" + row.Id + "\t" +
            row.CompactData + "\t" + row.CountDisplay);
    }

    private void CopyData_Click(object sender, RoutedEventArgs e)
    {
        if (CanTable.SelectedItem is MainWindowViewModel.CanIdMonitorRow row)
            CopyText(row.CompactData);
    }

    private void CopyText(string text)
    {
        try { Clipboard.SetText(text); }
        catch (ExternalException error)
        {
            FeedStatus.Text = "复制失败";
            FeedStatus.ToolTip = error.Message;
        }
    }

    private void UpdateStatus()
    {
        if (_rows is null) return;
        var status = _frozenRows is null
            ? _rows.Count + " 个 ID"
            : "已暂停 · " + _rows.Count + " ID";
        if (!string.Equals(FeedStatus.Text, status, StringComparison.Ordinal))
            FeedStatus.Text = status;
        var help = SelectedDirection == "MCU"
            ? _source?.McuBroadcastMonitorStatus
            : "次数是监视期间实际接收或确认的数量，清空后重新累计";
        if (!Equals(FeedStatus.ToolTip, help))
            FeedStatus.ToolTip = help;
    }

    private void CanTable_SelectionChanged(object sender, GridSelectionChangedEventArgs e)
    {
        if (_source is null) return;
        var selected = CanTable.SelectedItem as MainWindowViewModel.CanIdMonitorRow;
        // The selected RX frame drives the existing DBC signal panel, but
        // switching a filter never clears specialist monitor selections.
        if (selected is not null &&
            !ReferenceEquals(_source.SelectedCanMonitorFrame, selected))
            _source.SelectCanMonitorFrame(selected);
        var hasRx = selected is { Direction: "RX" };
        SignalDetailPanel.Visibility = hasRx ? Visibility.Visible : Visibility.Collapsed;
        SignalDetailPanel.IsExpanded = hasRx;
    }

    private void FollowCurrentObservation()
    {
        if (_source is null || !IsVisible) return;
        // USB 0x53 is an active controller request, not a passive CAN
        // observation. Only poll it when the operator is actually viewing
        // the MCU periodic-task tab. Ordinary RX monitoring must not issue
        // gratuitous transactions during UDS, TEST or FLASH activity.
        if (SelectedDirection == "MCU" && _frozenRows is null &&
            DateTimeOffset.UtcNow - _lastPeriodicPoll >=
                TimeSpan.FromMilliseconds(2000))
        {
            _lastPeriodicPoll = DateTimeOffset.UtcNow;
            _ = _source.RefreshMcuBroadcastMonitorAsync();
        }
        UpdateStatus();
        if (_frozenRows is not null || AutoFollow.IsChecked != true ||
            _rows is null || _rows.IsEmpty)
            return;

        var latest = _rows.Cast<MainWindowViewModel.CanIdMonitorRow>()
            .MaxBy(row => row.LastOrder);
        if (latest is not null && latest.LastOrder != _lastFollowedOrder)
        {
            var rowIndex = CanTable.ResolveToRowIndex(latest);
            if (rowIndex >= 0)
            {
                _lastFollowedOrder = latest.LastOrder;
                CanTable.ScrollInView(new RowColumnIndex(rowIndex, 1));
            }
        }
    }
}
