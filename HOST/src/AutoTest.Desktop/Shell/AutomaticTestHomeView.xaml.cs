using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Data;
using System.Windows.Media;
using System.Globalization;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Read-only production operator hierarchy. Clicking a node displays
/// authoring structure only; no step is executed or modified by selection.
/// </summary>
public partial class AutomaticTestHomeView : UserControl
{
    private AutomaticTestHomeViewModel? _observedModel;
    private DispatcherOperation? _caseFollowOperation;
    private DispatcherOperation? _timelineFollowOperation;

    public AutomaticTestHomeView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AttachCaseChanges();
        };
        Unloaded += (_, _) =>
        {
            DetachCaseChanges();
        };
        DataContextChanged += (_, _) => AttachCaseChanges();
    }

    // TEST cases remain visible without exposing low-level execution logs.

    private void AttachCaseChanges()
    {
        if (!IsLoaded) return;
        var next = DataContext as AutomaticTestHomeViewModel;
        if (ReferenceEquals(_observedModel, next)) return;
        DetachCaseChanges();
        _observedModel = next;
        if (_observedModel is not null)
        {
            _observedModel.Cases.CollectionChanged += OnCasePresentationChanged;
            _observedModel.ProductionStepTimeline.CollectionChanged += OnTimelineChanged;
        }
    }

    private void DetachCaseChanges()
    {
        // Cancel queued callbacks for an old window/model: they must not
        // scroll a newly selected project or survive the view's Unloaded.
        if (_caseFollowOperation?.Status == DispatcherOperationStatus.Pending)
            _caseFollowOperation.Abort();
        if (_timelineFollowOperation?.Status == DispatcherOperationStatus.Pending)
            _timelineFollowOperation.Abort();
        _caseFollowOperation = null;
        _timelineFollowOperation = null;
        if (_observedModel is not null)
        {
            _observedModel.Cases.CollectionChanged -= OnCasePresentationChanged;
            _observedModel.ProductionStepTimeline.CollectionChanged -= OnTimelineChanged;
        }
        _observedModel = null;
    }

    private void OnCasePresentationChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsLoaded || OperatorFollowExecution.IsChecked != true) return;
        if (e.Action != NotifyCollectionChangedAction.Replace) return;
        // One pending scroll is enough even if hundreds of step statuses
        // arrive before the dispatcher finishes its current UI frame.
        if (_caseFollowOperation?.Status == DispatcherOperationStatus.Pending)
            return;
        _caseFollowOperation = Dispatcher.BeginInvoke(new Action(() =>
        {
            _caseFollowOperation = null;
            FollowActualExecution();
        }), DispatcherPriority.Loaded);
    }

    private void OnTimelineChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsLoaded || OperatorFollowExecution.IsChecked != true ||
            e.Action is not (NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Replace))
            return;
        if (_timelineFollowOperation?.Status == DispatcherOperationStatus.Pending)
            return;
        _timelineFollowOperation = Dispatcher.BeginInvoke(new Action(() =>
        {
            _timelineFollowOperation = null;
            ScrollTimelineToLatest();
        }), DispatcherPriority.Loaded);
    }

    private void ScrollTimelineToLatest()
    {
        if (!IsLoaded || OperatorFollowExecution.IsChecked != true ||
            _observedModel is null || _observedModel.ProductionStepTimeline.Count == 0)
            return;
        ExecutionTimeline.ScrollIntoView(_observedModel.ProductionStepTimeline[^1]);
    }

    private static bool ContainsRunningStep(AutomaticTestStep step) =>
        step.State == "执行中" || step.Children.Any(ContainsRunningStep);

    private static bool HasExecutionActivity(AutomaticTestStep step) =>
        step.State is not ("未执行" or "步骤已禁用（不执行）") ||
        step.Children.Any(HasExecutionActivity);

    private static bool ScrollToActiveStep(ItemsControl parent,
        IReadOnlyList<AutomaticTestStep> steps)
    {
        var target = steps.FirstOrDefault(ContainsRunningStep);
        target ??= steps.LastOrDefault(HasExecutionActivity);
        if (target is null ||
            parent.ItemContainerGenerator.ContainerFromItem(target) is not TreeViewItem row)
            return false;
        if (target.Children.Any(HasExecutionActivity))
        {
            row.SetCurrentValue(TreeViewItem.IsExpandedProperty, true);
            row.UpdateLayout();
            if (ScrollToActiveStep(row, target.Children)) return true;
        }
        row.BringIntoView();
        return true;
    }

    private void FollowActualExecution()
    {
        if (!IsLoaded || OperatorFollowExecution.IsChecked != true ||
            _observedModel is null) return;
        var active = _observedModel.Cases.FirstOrDefault(item => item.State == "执行中");
        active ??= _observedModel.Cases.LastOrDefault(item =>
            item.State is not ("未执行" or "引用需修复"));
        if (active is null ||
            CasesTree.ItemContainerGenerator.ContainerFromItem(active) is not TreeViewItem caseRow)
            return;
        caseRow.SetCurrentValue(TreeViewItem.IsExpandedProperty, true);
        caseRow.UpdateLayout();
        if (!ScrollToActiveStep(caseRow, active.Children))
            caseRow.BringIntoView();
    }

    private void CasesTree_SelectedItemChanged(object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        if (DataContext is AutomaticTestHomeViewModel vm)
            vm.SelectOperatorNode(e.NewValue);
    }
}

/// <summary>Reserve room for TreeView's expander and scrollbar while allowing
/// the full-width operator status column to align across every case row.</summary>
public sealed class OperatorRowWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value is double width && double.IsFinite(width)
            ? Math.Max(300d, width - 50d) : 600d;
    }
    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}

/// <summary>
/// Present stable executor states in operator language without changing the
/// underlying state keys used for execution, follow-navigation or evidence.
/// </summary>
public sealed class OperatorStateTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture) => value is string state ? state switch
    {
        "未执行" => "未开始",
        "执行中" => "进行中",
        "实测通过" => "通过",
        "实测失败" or "功能判定失败" => "失败",
        "数据不足 · 未得结论" => "未判定",
        "动作完成 · 无功能判定" => "动作完成（无判定）",
        "步骤已禁用（不执行）" => "已禁用",
        "引用需修复" => "资源需检查",
        "已停止" => "已停止",
        "执行异常" => "执行异常",
        _ => state
    } : "—";

    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Only an archived terminal verdict can be green. Pending, scanner
/// rejection and incomplete runs must not inherit the prior ECU's PASS color.</summary>
public sealed class OperatorVerdictColorConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture)
    {
        var text = value as string ?? "";
        return text switch
        {
            "PASS" => Brushes.ForestGreen,
            "FAIL" => Brushes.Firebrick,
            "当前扫码未检测" or "记录失败" or "检测未完成" => Brushes.Firebrick,
            _ => Brushes.DarkSlateGray
        };
    }
    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}


/// <summary>Decorative state symbol; only a real case verdict can get a PASS
/// checkmark. An executed action is not silently treated as a passed test.</summary>
public sealed class OperatorStateGlyphConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture) => value is string state ? state switch
    {
        "实测通过" => "✓",
        "执行中" => "●",
        "实测失败" or "功能判定失败" or "执行异常" => "×",
        "数据不足 · 未得结论" or "已停止" => "!",
        "未执行" => "○",
        _ => "·"
    } : "○";
    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Projection of the existing timestamped event string; never
/// rewrites, creates, or simulates operator events.</summary>
public sealed class OperatorEventTimeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture)
    {
        var line = value as string ?? "";
        return line.Length >= 14 && line[2] == ':' && line[5] == ':'
            ? line[..8] : "—";
    }
    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}

public sealed class OperatorEventMessageConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture)
    {
        var line = value as string ?? "";
        return line.Length >= 14 && line[2] == ':' && line[5] == ':'
            ? line[14..] : line;
    }
    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}


/// <summary>Collapse idle placeholders once real TEST step evidence exists.</summary>
public sealed class OperatorInverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter,
        CultureInfo culture) => value is bool shown && shown
            ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type targetType, object parameter,
        CultureInfo culture) => Binding.DoNothing;
}
