using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace AutoTest.UiHost.Core;

public class AutoTestWebWindow : Window
{
    private readonly string _application;
    private readonly string _title;
    private readonly TextBlock _status;
    private readonly WebView2 _webView;
    private readonly string _webRoot;
    private readonly string _userData;

    public AutoTestWebWindow(string application, string title)
    {
        _application = application;
        _title = title;
        Title = title;
        Width = 1480;
        Height = 960;
        MinWidth = 1040;
        MinHeight = 680;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = System.Windows.Media.Brushes.White;

        _webRoot = Path.Combine(AppContext.BaseDirectory, "web");
        _userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoTest", "UI-Rebuild", application);

        _status = new TextBlock
        {
            Text = "正在初始化独立 WebView2 配置…",
            Margin = new Thickness(12, 7, 12, 7),
            Foreground = System.Windows.Media.Brushes.DarkSlateGray
        };
        _webView = new WebView2();
        var layout = new DockPanel();
        DockPanel.SetDock(_status, Dock.Top);
        layout.Children.Add(_status);
        layout.Children.Add(_webView);
        Content = layout;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var index = Path.Combine(_webRoot, "index.html");
        if (!File.Exists(index))
        {
            _status.Text = $"前端文件未构建或未复制到宿主目录：{index}";
            return;
        }

        try
        {
            Directory.CreateDirectory(_userData);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: _userData);
            await _webView.EnsureCoreWebView2Async(environment);
            _webView.CoreWebView2.Settings.AreDevToolsEnabled = true;
            _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "autotest.local", _webRoot, CoreWebView2HostResourceAccessKind.DenyCors);
            _webView.CoreWebView2.ProcessFailed += (_, args) =>
                Dispatcher.Invoke(() => _status.Text = $"WebView2 进程异常：{args.ProcessFailedKind}");
            _webView.CoreWebView2.NavigationCompleted += (_, args) =>
                Dispatcher.Invoke(() => _status.Text = args.IsSuccess
                    ? $"{_title} · 独立本机数据目录"
                    : $"页面导航失败：{args.WebErrorStatus}");
            _webView.Source = new Uri("https://autotest.local/index.html");
        }
        catch (Exception error)
        {
            _status.Text = $"WebView2 初始化失败：{error.GetType().Name}: {error.Message}";
        }
    }
}
