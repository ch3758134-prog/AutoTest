using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using AutoTest.Desktop.Shell;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// One CAN monitoring view owned by the engineering shell, not a TEST case.
/// It observes the existing real USB/CAN stream, without a second reader.
/// </summary>
public partial class EngineeringCanMonitorView : UserControl
{
    private readonly DispatcherTimer _followTimer =
        new() { Interval = TimeSpan.FromMilliseconds(300) };
    private MainWindowViewModel? _source;
    private ListCollectionView? _rows;
    private DateTimeOffset _lastPeriodicPoll = DateTimeOffset.MinValue;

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
            throw new InvalidOperationException("CAN 监视数据源只允许初始化一次。");
        _source = source;
        _rows = new ListCollectionView(source.CanIdRecords)
        {
            Filter = item => item is MainWindowViewModel.CanIdMonitorRow row &&
                row.Direction == "RX"
        };
        CanTable.DataContext = source;
        CanTable.ItemsSource = _rows;
        SignalDetailPanel.DataContext = source;
        FeedStatus.DataContext = source;
        SetFeedStatusBinding(nameof(MainWindowViewModel.CanIdMonitorDisplayStatus));
    }

    private void SetFeedStatusBinding(string property)
    {
        FeedStatus.SetBinding(TextBlock.TextProperty, new Binding(property));
        FeedStatus.SetBinding(TextBlock.ToolTipProperty, new Binding(property));
    }

    private void CanTable_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Preserve one complete 8-byte data field before auxiliary counters.
        if (CanTable.Columns.Count < 4) return;
        // Prioritize complete 8-byte DATA in the narrow engineering dock.
        // Show the two auxiliary metrics together only when space permits.
        var showStatistics = e.NewSize.Width >= 505;
        CanTable.Columns[2].Visibility = showStatistics
            ? Visibility.Visible : Visibility.Collapsed;
        CanTable.Columns[3].Visibility = showStatistics
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        // WPF raises initial Checked before the shell supplies the source.
        if (_rows is null || _source is null ||
            sender is not RadioButton { Tag: string direction }) return;
        _rows.Filter = item => item is MainWindowViewModel.CanIdMonitorRow row &&
            row.Direction == direction;
        SetFeedStatusBinding(direction == "MCU"
            ? nameof(MainWindowViewModel.McuBroadcastMonitorStatus)
            : nameof(MainWindowViewModel.CanIdMonitorDisplayStatus));
        if (direction == "MCU")
        {
            _lastPeriodicPoll = DateTimeOffset.UtcNow;
            _ = _source.RefreshMcuBroadcastMonitorAsync();
        }
        FollowCurrentObservation();
    }

    private void CanTable_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_source is null) return;
        var selected = CanTable.SelectedItem as MainWindowViewModel.CanIdMonitorRow;
        // The dock is direction-filtered. It must not erase the common
        // selected frame when a specialist chooses a frame currently hidden
        // by this dock's RX / TX-ACK / MCU filter.
        if (selected is not null &&
            !ReferenceEquals(_source.SelectedCanMonitorFrame, selected))
            _source.SelectCanMonitorFrame(selected);
        // TX acknowledgements and MCU 0x53 are not real ECU measurements.
        var hasRx = selected is { Direction: "RX" };
        SignalDetailPanel.Visibility = hasRx ? Visibility.Visible : Visibility.Collapsed;
        SignalDetailPanel.IsExpanded = hasRx;
    }

    private void FollowCurrentObservation()
    {
        if (_source is null || !IsVisible) return;
        // Show 0x53 scheduler state even while monitoring actual RX frames.
        if (DateTimeOffset.UtcNow - _lastPeriodicPoll >=
                TimeSpan.FromMilliseconds(2000))
        {
            _lastPeriodicPoll = DateTimeOffset.UtcNow;
            _ = _source.RefreshMcuBroadcastMonitorAsync();
        }
        if (AutoFollow.IsChecked != true || _rows is null || _rows.IsEmpty)
            return;
        var latest = _rows.Cast<MainWindowViewModel.CanIdMonitorRow>()
            .MaxBy(row => row.LastOrder);
        if (latest is not null) CanTable.ScrollIntoView(latest);
    }
}
