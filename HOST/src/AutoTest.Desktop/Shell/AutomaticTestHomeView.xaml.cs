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
    private Window? _barcodeWindow;
    private DateTimeOffset _lastKeyboardCharacterAt;

    public AutomaticTestHomeView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            AttachCaseChanges();
            AttachBarcodeInput();
            if (IsVisible)
                _ = Dispatcher.BeginInvoke(new Action(() => BarcodeInput.Focus()),
                    DispatcherPriority.Loaded);
        };
        Unloaded += (_, _) =>
        {
            DetachCaseChanges();
            DetachBarcodeInput();
        };
        DataContextChanged += (_, _) => AttachCaseChanges();
    }

    // A USB keyboard-wedge scanner sends keyboard text plus Enter. The
    // production window captures it even after the operator clicked a button.
    // Other editable text controls remain unaffected.
    private void AttachBarcodeInput()
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(window, _barcodeWindow)) return;
        DetachBarcodeInput();
        _barcodeWindow = window;
        if (window is null) return;
        window.PreviewTextInput += OnBarcodeTextInput;
        window.PreviewKeyDown += OnBarcodeKeyDown;
    }

    private void DetachBarcodeInput()
    {
        if (_barcodeWindow is null) return;
        _barcodeWindow.PreviewTextInput -= OnBarcodeTextInput;
        _barcodeWindow.PreviewKeyDown -= OnBarcodeKeyDown;
        _barcodeWindow = null;
    }

    private void OnBarcodeTextInput(object sender, TextCompositionEventArgs e)
    {
        if (!IsVisible ||
            (!BarcodeInput.IsKeyboardFocusWithin &&
             Keyboard.FocusedElement is TextBoxBase)) return;
        var now = DateTimeOffset.UtcNow;
        if (BarcodeInput.Text.Length > 0 &&
            now - _lastKeyboardCharacterAt > TimeSpan.FromSeconds(2))
            BarcodeInput.Clear();
        _lastKeyboardCharacterAt = now;
        if (BarcodeInput.IsKeyboardFocusWithin) return;
        BarcodeInput.Text += e.Text;
        BarcodeInput.CaretIndex = BarcodeInput.Text.Length;
        e.Handled = true;
    }

    private void OnBarcodeKeyDown(object sender, KeyEventArgs e)
    {
        if (!IsVisible || e.Key != Key.Enter || BarcodeInput.Text.Length == 0)
            return;
        if (!BarcodeInput.IsKeyboardFocusWithin &&
            (Keyboard.FocusedElement is TextBoxBase ||
             DateTimeOffset.UtcNow - _lastKeyboardCharacterAt >
                 TimeSpan.FromMilliseconds(750)))
            return;
        var raw = BarcodeInput.Text;
        BarcodeInput.Clear();
        if (DataContext is AutomaticTestHomeViewModel model)
            model.SubmitKeyboardBarcode(raw);
        BarcodeInput.Focus();
        e.Handled = true;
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
        }
    }

    private void DetachCaseChanges()
    {
        if (_observedModel is not null)
        {
            _observedModel.Cases.CollectionChanged -= OnCasePresentationChanged;
        }
        _observedModel = null;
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
        // Follow only the case. Steps are intentionally collapsed in
        // production; a running action must not unfold the TEST source tree.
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
