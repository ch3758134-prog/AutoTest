using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AutoTest.Application.WebUi;
using AutoTest.Desktop.Projects;
using AutoTest.Contracts;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace AutoTest.OperatorUI.WebUi;

/// <summary>Native station controls remain available when the web renderer fails.</summary>
public sealed record ProductionWebHost(Func<Task> StartAsync, Func<Task> ShutdownAsync,
    Func<ProductionUiSnapshot> Snapshot, ICommand Start, Func<bool> CanStart, ICommand Stop,
    ICommand Import, ICommand Scanner, ICommand Bindings, ICommand Pause, ICommand Reset,
    ICommand Storage, ICommand History, Action<Window> AttachScanner, Action DetachScanner);

/// <summary>Native engineering controls remain available independently of the renderer.</summary>
public sealed record DesktopWebHost(ICommand Connect, object StatusSource,
    Func<Task<bool>> PrepareCloseAsync, Func<Task> ShutdownAsync, Action BeginClose, Action CancelClose);

/// <summary>One local web workspace per host window. The native shell owns
/// navigation and the file picker; web messages never carry filesystem paths.</summary>
public sealed class WebWorkspaceWindow : Window
{
    private const string Host = "autotest.example";
    private readonly string _role;
    private readonly ProjectWorkspaceService _workspace;
    private readonly Func<ICanFrameHub?>? _canHub;
    private WebView2 _view = new();
    private readonly TextBlock _status = new() { Text = "正在加载工作区…", Margin = new Thickness(12) };
    private WebUiSession? _session;
    private string _entry = "";
    private bool _closed;
    private bool _allowNavigation, _recovering, _recoveryAttempted;
    private string _folder = "";
    private readonly ProductionWebHost? _production;
    private readonly DesktopWebHost? _desktop;
    private readonly AutoTest.Desktop.Testing.RealTestWorkbenchService? _realTest;
    private readonly Func<AutoTest.Desktop.Hardware.LiveDbcSignalService>? _createWaveSignals;
    private DispatcherTimer? _controlsTimer;
    private bool _shutdownInProgress, _shutdownComplete, _captureClosing;

    public WebWorkspaceWindow(ProjectWorkspaceService workspace, string role, Func<ICanFrameHub?>? canHub = null,
        ProductionWebHost? production = null,
        Func<AutoTest.Desktop.Hardware.LiveDbcSignalService>? createWaveSignals = null,
        DesktopWebHost? desktop = null, AutoTest.Desktop.Testing.RealTestWorkbenchService? realTest = null)
    {
        _workspace = workspace;
        _canHub = canHub;
        _role = role is "desktop" or "production" ? role : throw new ArgumentException("Invalid role.");
        _production = production;
        _desktop = desktop;
        _realTest = realTest;
        _createWaveSignals = createWaveSignals;
        if ((_role == "production") != (production is not null))
            throw new ArgumentException("Production requires its native station owner.");
        Title = role == "desktop" ? "AutoTest · 工程开发" : "AutoTest · 生产检测";
        WindowState = WindowState.Maximized;
        var grid = new Grid();
        if (desktop is not null)
        {
            if (role != "desktop") throw new ArgumentException("Engineering controls require desktop role.");
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var controls = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 5, 10, 5) };
            var connect = new Button { Command = desktop.Connect, Padding = new Thickness(12, 6, 12, 6) };
            connect.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding("ConnectionButtonText") { Source = desktop.StatusSource });
            controls.Children.Add(connect);
            var status = new TextBlock { Margin = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center };
            status.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("HardwareStatus") { Source = desktop.StatusSource });
            controls.Children.Add(status);
            var stop = new Button { Content = "停止本次 TEST", Foreground = System.Windows.Media.Brushes.DarkRed,
                Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(3, 0, 3, 0) };
            stop.Click += (_, _) => _session?.RequestRealTestStop();
            controls.Children.Add(stop);
            grid.Children.Add(controls);
            Grid.SetRow(_view, 1); Grid.SetRow(_status, 1);
        }
        if (production is not null)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var controls = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 5, 10, 5) };
            Button Add(string label, ICommand command)
            {
                var button = new Button { Content = label, Command = command, Padding = new Thickness(12, 6, 12, 6),
                    Margin = new Thickness(3, 0, 3, 0) };
                controls.Children.Add(button); return button;
            }
            Add("检测工程", production.Bindings);
            Add("导入工程", production.Import);
            Add("扫码枪", production.Scanner);
            Add("数据存储", production.Storage);
            Add("历史记录", production.History);
            Add("请求暂停", production.Pause);
            var start = Add("软件启动 / 继续", production.Start);
            var stop = Add("停止检测", production.Stop);
            stop.Foreground = System.Windows.Media.Brushes.DarkRed;
            Add("复位中止", production.Reset);
            _controlsTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background,
                (_, _) => { start.IsEnabled = _session?.IsReady == true && production.CanStart(); }, Dispatcher);
            start.IsEnabled = false;
            grid.Children.Add(controls);
            Grid.SetRow(_view, 1); Grid.SetRow(_status, 1);
        }
        grid.Children.Add(_view);
        grid.Children.Add(_status);
        Content = grid;
        Loaded += async (_, _) =>
        {
            try
            {
                _controlsTimer?.Start();
                if (_production is not null) await _production.StartAsync();
                if (!_closed) _production?.AttachScanner(this);
                if (!_closed) await InitializeAsync();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            { _status.Text = "工作区启动失败：" + error.Message; _status.Visibility = Visibility.Visible; }
        };
        Closing += (_, e) =>
        {
            if (_session?.HasPendingOperation == true)
            {
                e.Cancel = true;
                MessageBox.Show(this, "操作正在处理，请等待结果后关闭。", "关闭工作区",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_desktop is not null && !_shutdownComplete)
            {
                e.Cancel = true;
                if (_session?.HasActiveRealTest == true && MessageBox.Show(this,
                    "TEST 仍在运行。请求停止并等待现有工位流程收尾后关闭？", "关闭工程开发",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
                if (!_shutdownInProgress)
                {
                    _shutdownInProgress = true;
                    _ = Dispatcher.BeginInvoke(new Action(() => _ = ShutdownDesktopAsync()), DispatcherPriority.Background);
                }
                return;
            }
            if (_production is not null && !_shutdownComplete)
            {
                e.Cancel = true;
                if (!_shutdownInProgress)
                {
                    _shutdownInProgress = true;
                    _ = Dispatcher.BeginInvoke(new Action(() => _ = ShutdownProductionAsync()), DispatcherPriority.Background);
                }
                return;
            }
            if (_session?.HasActiveToolCapture == true)
            {
                e.Cancel = true;
                if (!_captureClosing && MessageBox.Show(this,
                    "波形采集仍在进行。关闭窗口前结束采集并保留已取得的原始证据？",
                    "结束波形采集", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                {
                    _captureClosing = true;
                    _ = Dispatcher.BeginInvoke(new Action(() => _ = CloseAfterCaptureAsync()), DispatcherPriority.Background);
                }
                return;
            }
            if (_session?.HasUnsavedChanges == true &&
                MessageBox.Show(this, "有文档尚未保存。是否放弃这些修改并关闭？", "关闭工作区",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                e.Cancel = true;
        };
        Closed += async (_, _) =>
        {
            _closed = true;
            _controlsTimer?.Stop();
            if (_session is { } session)
            {
                session.EventPublished -= OnEvent;
                await session.DisposeAsync();
            }
            _view.Dispose();
        };
    }

    private async Task CloseAfterCaptureAsync()
    {
        try { if (_session is { } session) await session.PrepareToolCaptureForCloseAsync(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { MessageBox.Show(this, "采集结清失败：" + error.Message, "关闭工作区", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { _captureClosing = false; }
        if (_session?.HasActiveToolCapture != true) Close();
    }

    private async Task ShutdownDesktopAsync()
    {
        try
        {
            _desktop!.BeginClose();
            if (_session is { } session)
            {
                await session.StopAndWaitForRealTestAsync();
                await session.PrepareToolCaptureForCloseAsync();
            }
            if (!await _desktop.PrepareCloseAsync()) return;
            if (_session?.HasUnsavedChanges == true && MessageBox.Show(this,
                "有文档尚未保存。是否放弃这些修改并关闭？", "关闭工作区",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await _desktop.ShutdownAsync();
            _shutdownComplete = true;
            Close();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, "工位收尾未确认，窗口保持打开。\n" + error.Message,
                "工程开发退出", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _shutdownInProgress = false;
            if (!_shutdownComplete) _desktop!.CancelClose();
        }
    }

    private async Task ShutdownProductionAsync()
    {
        try
        {
            await _production!.ShutdownAsync();
            _production.DetachScanner();
            _shutdownComplete = true;
            Close();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this, "无法确认工位已安全收尾，窗口保持打开。\n" + error.Message,
                "生产窗口退出", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _shutdownInProgress = false; }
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

    private async Task<string?> ChooseFolderAsync(CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFolderDialog { Title = "选择工程父目录" };
            return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        });
    }

    private async Task<string?> ChooseDbcAsync(CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFileDialog { Title = "选择 DBC", Filter = "DBC 文件 (*.dbc)|*.dbc",
                CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
    }

    private async Task<string?> ChooseWaveAsync(CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFileDialog { Title = "选择已记录的波形证据",
                Filter = "波形证据 (*.wave.json)|*.wave.json|JSON 文件 (*.json)|*.json",
                CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
    }

    private async Task<string?> ChooseFirmwareAsync(CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFileDialog { Title = "选择固件",
                Filter = "固件 (*.hex;*.s19;*.srec;*.bin)|*.hex;*.s19;*.srec;*.bin",
                CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
    }

    private async Task<string?> ChooseUdsAsync(CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFileDialog { Title = "打开 UDS 序列",
                Filter = "UDS 序列 (*.json)|*.json", CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
    }

    private async Task<string?> SaveUdsAsync(CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new SaveFileDialog { Title = "保存新的 UDS 序列", DefaultExt = ".json",
                Filter = "UDS 序列 (*.json)|*.json", AddExtension = true, OverwritePrompt = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
    }

    private async Task<string?> ChooseRecordsAsync(CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFileDialog { Title = "选择只读记录库", Filter = "记录库 (*.sqlite;*.db)|*.sqlite;*.db|所有文件 (*.*)|*.*",
                CheckFileExists = true, Multiselect = false };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        });
    }

    private async Task<string?> ChooseRecordFolderAsync(bool export, CancellationToken ct)
    {
        return await Dispatcher.InvokeAsync(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dialog = new OpenFolderDialog { Title = export ? "选择报告导出目录" : "选择生产档案目录" };
            return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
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
            _build = build;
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
            _folder = folder;
            _entry = "https://" + Host + "/" + _role + ".html";
            await AttachViewAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _status.Text = "无法加载本地工作区：" + error.Message;
            _status.Visibility = Visibility.Visible;
        }
    }

    private async Task AttachViewAsync()
    {
            var data = Path.Combine(Path.GetTempPath(), "AutoTest-WebView", _role,
                Environment.ProcessId.ToString(), Guid.NewGuid().ToString("N"));
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: data);
            await _view.EnsureCoreWebView2Async(environment);
            if (_closed) return;
            var core = _view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.SetVirtualHostNameToFolderMapping(Host, _folder, CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, e) =>
            {
                // A live editing session owns its in-memory documents. Reload
                // through a new window so an in-flight save cannot cross generations.
                if (!_allowNavigation || !string.Equals(e.Uri, _entry, StringComparison.Ordinal))
                { e.Cancel = true; return; }
                _allowNavigation = false;
                if (_session is not null) return;
                _session = new WebUiSession(_workspace, _role, _build, ChooseAsync, _canHub, ChooseFolderAsync,
                    ChooseDbcAsync, ChooseWaveAsync, ChooseFirmwareAsync, ChooseRecordsAsync,
                    ct => ChooseRecordFolderAsync(false, ct), ct => ChooseRecordFolderAsync(true, ct),
                    _production?.Snapshot, ChooseUdsAsync, SaveUdsAsync, _createWaveSignals, _realTest);
                _session.EventPublished += OnEvent;
            };
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.DownloadStarting += (_, e) => { e.Cancel = true; };
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.WebMessageReceived += OnMessage;
            core.ProcessFailed += (_, e) => OnProcessFailed(e.ProcessFailedKind);
            core.NavigationCompleted += (_, e) =>
            {
                _status.Text = e.IsSuccess ? "" : "界面加载失败：" + e.WebErrorStatus;
                _status.Visibility = e.IsSuccess ? Visibility.Collapsed : Visibility.Visible;
            };
            _allowNavigation = true;
            core.Navigate(_entry);
    }

    private string _build = "";

    private void OnProcessFailed(CoreWebView2ProcessFailedKind kind)
    {
        if (_closed || _recovering) return;
        // Auxiliary process failures do not invalidate the top-level document.
        if (kind is not (CoreWebView2ProcessFailedKind.RenderProcessExited or
            CoreWebView2ProcessFailedKind.RenderProcessUnresponsive or CoreWebView2ProcessFailedKind.BrowserProcessExited)) return;
        _recovering = true;
        _status.Text = "界面发生故障，正在隔离页面。原生停止入口仍可使用。";
        _status.Visibility = Visibility.Visible;
        _ = Dispatcher.BeginInvoke(new Action(() => _ = RecoverPageAsync(kind)));
    }

    private async Task RecoverPageAsync(CoreWebView2ProcessFailedKind kind)
    {
        try
        {
            // Wait for accepted work to settle before rotating the page identity.
            // The existing session retains documents and operation outcomes.
            if (_session is { } session) await session.ReplacePageAsync();
            if (_closed) return;
            if (_recoveryAttempted)
            {
                _status.Text = "界面再次发生故障。请核对操作结果并关闭窗口。";
                return;
            }
            _recoveryAttempted = true;
            if (kind == CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                _allowNavigation = true;
                _view.CoreWebView2.Reload();
            }
            else
            {
                // A browser process exit requires a new WebView. Use a distinct
                // profile so the replacement cannot attach to the failed process.
                var grid = (Grid)Content;
                var old = _view;
                var row = Grid.GetRow(old);
                grid.Children.Remove(old);
                old.Dispose();
                _view = new WebView2();
                Grid.SetRow(_view, row);
                grid.Children.Insert(0, _view);
                await AttachViewAsync();
            }
            _status.Text = "已重新加载界面，请核对最后输入和已受理操作。";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _status.Text = "界面恢复失败，请核对操作结果：" + error.Message;
            _status.Visibility = Visibility.Visible;
        }
        finally { _recovering = false; }
    }

    private void OnEvent(string json)
    {
        if (_closed) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_closed && _view.CoreWebView2 is { } core &&
                string.Equals(core.Source, _entry, StringComparison.Ordinal))
                core.PostWebMessageAsJson(json);
        });
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_closed || _recovering || _session is null || !string.Equals(e.Source, _entry, StringComparison.Ordinal) ||
            !string.Equals(_view.CoreWebView2.Source, _entry, StringComparison.Ordinal)) return;
        var session = _session;
        var sessionId = session.SessionId;
        try
        {
            var response = await session.HandleAsync(e.WebMessageAsJson);
            if (!_closed && !_recovering && ReferenceEquals(session, _session) && sessionId == session.SessionId && string.Equals(_view.CoreWebView2.Source, _entry, StringComparison.Ordinal))
                _view.CoreWebView2.PostWebMessageAsJson(response);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _status.Text = "界面通信失败：" + error.Message;
            _status.Visibility = Visibility.Visible;
        }
    }
}
