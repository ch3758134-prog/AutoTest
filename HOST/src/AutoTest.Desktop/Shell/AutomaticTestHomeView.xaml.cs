using System.Collections.Specialized;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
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

    public AutomaticTestHomeView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AttachCaseChanges();
        };
        Unloaded += (_, _) => DetachCaseChanges();
        DataContextChanged += (_, _) => AttachCaseChanges();
    }

    // The independent production station has a deliberately stable layout.
    // Its TEST, live execution and event panels are always visible, with
    // local scrolling instead of automatic panel movement/resizing.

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
            _observedModel.OperatorEvents.CollectionChanged += OnOperatorEventAppended;
        }
    }

    private void DetachCaseChanges()
    {
        if (_observedModel is not null)
        {
            _observedModel.Cases.CollectionChanged -= OnCasePresentationChanged;
            _observedModel.OperatorEvents.CollectionChanged -= OnOperatorEventAppended;
        }
        _observedModel = null;
    }

    private void OnOperatorEventAppended(object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        if (!IsLoaded || e.Action is not NotifyCollectionChangedAction.Add ||
            OperatorFollowEvents.IsChecked != true) return;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            if (OperatorFollowEvents.IsChecked == true && OperatorTrace.Items.Count > 0)
                OperatorTrace.ScrollIntoView(OperatorTrace.Items[OperatorTrace.Items.Count - 1]);
        }), DispatcherPriority.Loaded);
    }

    private void OnCasePresentationChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!IsLoaded || OperatorFollowExecution.IsChecked != true) return;
        if (e.Action != NotifyCollectionChangedAction.Replace) return;
        _ = Dispatcher.BeginInvoke(new Action(FollowActualExecution),
            DispatcherPriority.Loaded);
    }

    private void FollowActualExecution()
    {
        if (!IsLoaded || OperatorFollowExecution.IsChecked != true ||
            _observedModel is null) return;
        var active = _observedModel.Cases.FirstOrDefault(
            item => item.State == "执行中");
        active ??= _observedModel.Cases.LastOrDefault(item =>
            item.State is "执行异常" or "已停止" ||
            item.State.StartsWith("实测", StringComparison.Ordinal) &&
            item.State != "实测通过");
        if (active is null) return;
        if (CasesTree.ItemContainerGenerator.ContainerFromItem(active)
            is not TreeViewItem caseRow) return;
        caseRow.IsExpanded = true;
        caseRow.BringIntoView();

        // The row hierarchy projects real authored StepId states. Only a
        // currently running step is focused; no result or CAN action occurs.
        static AutomaticTestStep? FindRunning(IEnumerable<AutomaticTestStep> source)
        {
            foreach (var item in source)
            {
                if (item.State == "执行中") return item;
                if (FindRunning(item.Children) is { } nested) return nested;
            }
            return null;
        }
        var target = FindRunning(active.Children);
        if (target is null) return;
        caseRow.UpdateLayout();
        static bool BringStep(ItemsControl parent,
            IEnumerable<AutomaticTestStep> children, AutomaticTestStep target)
        {
            foreach (var item in children)
            {
                var view = parent.ItemContainerGenerator.ContainerFromItem(item) as TreeViewItem;
                if (view is null) continue;
                if (ReferenceEquals(item, target))
                {
                    view.BringIntoView();
                    return true;
                }
                if (item.Children.Count == 0) continue;
                view.IsExpanded = true;
                view.UpdateLayout();
                if (BringStep(view, item.Children, target)) return true;
            }
            return false;
        }
        BringStep(caseRow, active.Children, target);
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
        "动作完成 · 无功能判定" => "动作完成",
        "步骤已禁用（不执行）" => "已禁用",
        "引用需修复" => "资源异常",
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
