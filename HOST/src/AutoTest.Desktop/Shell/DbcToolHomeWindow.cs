using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// The DBC tool opens before asking the engineer to choose a file.
/// All create/open actions live inside this specialist workspace, not in
/// the application menu and not in a modal prompt on entry.
/// </summary>
public sealed class DbcToolHomeWindow : Window
{
    public DbcToolHomeWindow(
        Func<Task> newFile, Func<Task> openFile, Func<Task>? newProjectDbc)
    {
        Title = "AutoTest · DBC 编辑器";
        Width = 690;
        Height = newProjectDbc is null ? 360 : 425;
        MinWidth = 560;
        MinHeight = 310;
        Background = new SolidColorBrush(Color.FromRgb(247, 249, 252));
        FontFamily = new FontFamily("Microsoft YaHei UI");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        var content = new StackPanel
        {
            Margin = new Thickness(34, 27, 34, 24)
        };
        Content = content;

        content.Children.Add(new TextBlock
        {
            Text = "DBC 编辑器",
            FontSize = 23,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(30, 57, 80))
        });
        content.Children.Add(new TextBlock
        {
            Text = "在这里新建、打开或编辑 CAN 数据库。已有工程的 DBC 可直接从工程资源进入。",
            Margin = new Thickness(0, 8, 0, 23),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Foreground = new SolidColorBrush(Color.FromRgb(96, 118, 139))
        });

        void AddAction(string title, string detail, Func<Task> action)
        {
            var button = new Button
            {
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(17, 12, 17, 12),
                Margin = new Thickness(0, 0, 0, 10),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(218, 228, 238)),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var labels = new StackPanel();
            labels.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(33, 70, 103))
            });
            labels.Children.Add(new TextBlock
            {
                Text = detail,
                Margin = new Thickness(0, 4, 0, 0),
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromRgb(104, 123, 141))
            });
            button.Content = labels;
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action(); }
                finally { button.IsEnabled = true; }
            };
            content.Children.Add(button);
        }

        AddAction("新建 DBC", "新建一个独立的 DBC 文件", newFile);
        AddAction("打开 DBC 文件", "打开已有文件进行编辑", openFile);
        if (newProjectDbc is not null)
            AddAction("新建当前工程 DBC", "创建并绑定到当前 ECU 工程", newProjectDbc);
    }
}
