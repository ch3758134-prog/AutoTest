using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// 工程编辑的统一鼠标滚轮约定：封闭的下拉框不能因为滚轮经过而改变值。
/// 展开后仍允许在候选列表内滚动；未展开时向外层页面传递滚动意图。
/// 只在 Desktop 工程程序中安装，生产检测独立入口不受影响。
/// </summary>
internal static class ComboBoxWheelGuard
{
    private static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        EventManager.RegisterClassHandler(typeof(ComboBox),
            UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnPreviewMouseWheel));
        _installed = true;
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox combo || combo.IsDropDownOpen) return;

        e.Handled = true;
        DependencyObject? parent = VisualTreeHelper.GetParent(combo);
        while (parent is not null)
        {
            if (parent is ScrollViewer scroll)
            {
                // 外层表单继续滚动；不得转发到 ComboBox 的选择逻辑。
                scroll.ScrollToVerticalOffset(Math.Clamp(
                    scroll.VerticalOffset - e.Delta / 3.0,
                    0, scroll.ScrollableHeight));
                return;
            }
            parent = VisualTreeHelper.GetParent(parent);
        }
    }
}
