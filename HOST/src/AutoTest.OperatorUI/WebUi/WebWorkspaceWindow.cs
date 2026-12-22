using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AutoTest.Application.WebUi;
using AutoTest.Desktop.Projects;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace AutoTest.OperatorUI.WebUi;

/// <summary>One local web workspace per host window. The native shell owns
/// navigation and the file picker; web messages never carry filesystem paths.</summary>
public sealed class WebWorkspaceWindow : Window
{
    private const string Host = "autotest.example";
    private readonly string _role;
    private readonly ProjectWorkspaceService _workspace;
    private readonly WebView2 _view = new();
    private readonly TextBlock _status = new() { Text = "正在加载工作区…", Margin = new Thickness(12) };
    private WebUiSession? _session;
    private string _entry = "";
    private bool _closed;

    public WebWorkspaceWindow(ProjectWorkspaceService workspace, string role)
    {
        _workspace = workspace;
        _role = role is "desktop" or "production" ? role : throw new ArgumentException("Invalid role.");
        Title = role == "desktop" ? "AutoTest · 工程开发" : "AutoTest · 生产检测";
        WindowState = WindowState.Maximized;
        var grid = new Grid();
        grid.Children.Add(_view);
        grid.Children.Add(_status);
        Content = grid;
        Loaded += async (_, _) => await InitializeAsync();
        Closing += (_, e) =>
        {
            if (_session?.HasUnsavedChanges == true &&
                MessageBox.Show(this, "有用例尚未保存。是否放弃这些修改并关闭？", "关闭工作区",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
        Closed += (_, _) => { _closed = true; _view.Dispose(); };
    }

    private async Task<string?> ChooseAsync(CancellationToken ct)
    {
        // Schedule after the WebView2 callback returns to avoid nested
        // message loops inside WebMessageReceived.
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFileDialog
            {
                Filter = "AutoTest 工程 (*.autotest)|*.autotest",
                CheckFileExists = true,
                Multiselect = false
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
    }

    private async Task InitializeAsync()
    {
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "web");
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "manifest.json")));
            var root = manifest.RootElement;
            var build = root.GetProperty("buildId").GetString() ?? throw new InvalidDataException("缺少构建标识。");
            if (root.GetProperty("protocolVersion").GetInt32() != 1) throw new InvalidDataException("界面协议版本不匹配。");
            foreach (var file in root.GetProperty("files").EnumerateObject())
            {
                var relative = file.Name.Replace('/', Path.DirectorySeparatorChar);
                var path = Path.GetFullPath(Path.Combine(folder, relative));
                if (!path.StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("界面资源路径无效。");
                using var stream = File.OpenRead(path);
                var hash = Convert.ToHexString(SHA256.HashData(stream));
                if (!hash.Equals(file.Value.GetString(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("界面资源校验失败：" + file.Name);
            }
            _entry = "https://" + Host + "/" + _role + ".html";
            _session = new WebUiSession(_workspace, _role, build, ChooseAsync);
            var data = Path.Combine(Path.GetTempPath(), "AutoTest-WebView", _role, Environment.ProcessId.ToString());
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            await _view.EnsureCoreWebView2Async(environment);
            if (_closed) return;
            var core = _view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, folder, CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, e) => { if (!string.Equals(e.Uri, _entry, StringComparison.Ordinal)) e.Cancel = true; };
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => { e.Cancel = true; };
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += OnMessage;
            core.ProcessFailed += (_, _) => { _status.Text = "界面进程发生故障，请关闭并重新打开窗口。"; _status.Visibility = Visibility.Visible; };
            core.NavigationCompleted += (_, e) =>
            {
                _status.Text = e.IsSuccess ? "" : "界面加载失败：" + e.WebErrorStatus;
                _status.Visibility = e.IsSuccess ? Visibility.Collapsed : Visibility.Visible;
            };
            core.Navigate(_entry);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _status.Text = "无法加载本地工作区：" + error.Message;
            _status.Visibility = Visibility.Visible;
        }
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed || _session is null || !string.Equals(e.Source, _entry, StringComparison.Ordinal) ||
            !string.Equals(_view.CoreWebView2.Source, _entry, StringComparison.Ordinal)) return;
        try
        {
            var response = await _session.HandleAsync(e.WebMessageAsJson);
            if (!_closed && string.Equals(_view.CoreWebView2.Source, _entry, StringComparison.Ordinal))
                _view.CoreWebView2.PostWebMessageAsJson(response);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _status.Text = "界面通信失败：" + error.Message;
            _status.Visibility = Visibility.Visible;
        }
    }
}
