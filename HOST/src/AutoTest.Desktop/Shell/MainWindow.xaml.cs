using System.ComponentModel;
using System.Collections.Specialized;
using AutoTest.Desktop.Testing;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// One WPF shell and one real device session. Chrome, keyboard focus, dock sizing and
/// shutdown are presentation concerns; service authorization remains in the VM.
/// </summary>
public partial class MainWindow : Window
{
    private readonly MainWindowViewModel _viewModel;
    private ProductionHidScanner? _hidScanner;
    private readonly DispatcherTimer _autosaveTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private DateTime _lastInteractionUtc = DateTime.UtcNow;
    private bool _autosaveTickActive;
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    private string? _productionExecutableAfterExit;
    private Task? _shutdownTask;
    private bool _closeAttemptPending;
    private bool _bottomVisible; // On entry: no real event rows => dock closed, tab remains recoverable.
    private bool _inspectorVisible; // Full-width test table first; inspector is opt-in.
    private bool _restoringDocumentTab;
    private bool _dockStateRestored;
    private bool _bottomManualLayout;
    private bool _treeAutoNarrow;
    private bool _treeUserSized;
    private double _savedTreeWidth = 238;
    private double _savedCanWidth = 400;
    private bool _canRequestedVisible = true;
    private TestEditorViewModel? _activeRunFacts;
    private bool _lastNavigationWasTestCase;

    public MainWindow(MainWindowViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        // Restore operator layout once, not on every TEST document activation.
        var layout = EngineeringWorkspaceLayoutStore.Load();
        if (layout is not null)
        {
            _savedTreeWidth = layout.TreeWidth;
            _savedCanWidth = layout.CanWidth;
            _canRequestedVisible = layout.CanVisible;
            _treeUserSized = true;
            TreeColumn.Width = new GridLength(_savedTreeWidth);
            EngineeringCanColumn.Width = new GridLength(_savedCanWidth);
        }
        EngineeringCanMonitor.BindSource(viewModel);
        // Restore only once after all stable docking children exist. Syncfusion
        // serializes by child Name; never recreate the live CAN or Inspector
        // views merely to switch between TEST cases.
        EngineeringToolDocks.Loaded += (_, _) =>
        {
            if (_dockStateRestored) return;
            _dockStateRestored = true;
            try
            {
                // A previous component version may have persisted a layout
                // that no longer matches the current two named dock children.
                if (!EngineeringToolDocks.LoadDockState())
                    EngineeringToolDocks.ResetState();
            }
            catch (IOException error) { Trace.TraceWarning("Dock state: " + error); EngineeringToolDocks.ResetState(); }
            catch (InvalidOperationException error) { Trace.TraceWarning("Dock state: " + error); EngineeringToolDocks.ResetState(); }
            // Restore happens before final measure. Reject an unusable
            // 90-pixel pane only after the dock has its actual workspace width.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (EngineeringToolDocks.ActualWidth < 600) return;
                if (EngineeringCanMonitor.Visibility == Visibility.Visible &&
                        EngineeringCanMonitor.ActualWidth < 230 ||
                    InspectorDock.Visibility == Visibility.Visible &&
                        InspectorDock.ActualWidth < 230)
                    EngineeringToolDocks.ResetState();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        };
        _viewModel.OpenEditors.CollectionChanged += OnOpenEditorsChanged;
        // The editor viewport is permanent. Each open document has an
        // attached view, and inactive views stay collapsed rather than being
        // removed from the visual tree on every TEST case click.
        RefreshDocumentSurface();
        SourceInitialized += OnSourceInitialized;
        SizeChanged += OnShellSizeChanged;
        Loaded += async (_, _) =>
        {
            // Fit initial normal-size workbench to the actual monitor, not
            // merely maximize bounds. Preserve the user's restored dock widths.
            DesktopWindowSizing.FitToVisibleWorkspace(this);
            // Studio restores the engineer's actual ECU project directly.
            // The separate production EXE owns its own station selection.
            await _viewModel.RestoreLastProjectAsync();
            _viewModel.StartAutomaticUsbConnection();
            _autosaveTimer.Start();
        };
        _autosaveTimer.Tick += OnAutosaveTick;
        PreviewMouseDown += (_, _) => _lastInteractionUtc = DateTime.UtcNow;
        PreviewKeyDown += (_, _) => _lastInteractionUtc = DateTime.UtcNow;
        PreviewTextInput += (_, _) => _lastInteractionUtc = DateTime.UtcNow;
        Closing += OnWindowClosing;
        _viewModel.PropertyChanged += OnVmPropertyChanged;
        Closed += (_, _) =>
        {
            _autosaveTimer.Stop();
            _hidScanner?.Dispose();
            _viewModel.PropertyChanged -= OnVmPropertyChanged;
            _viewModel.OpenEditors.CollectionChanged -= OnOpenEditorsChanged;
            EditorDocumentSurface.Children.Clear();
            if (_activeRunFacts is not null)
                _activeRunFacts.RunFacts.CollectionChanged -= OnRunFactsChanged;
        };
    }

    private void OpenDataStorage_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new InspectionStorageSettingsWindow { Owner = this };
            dialog.ShowDialog();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidDataException or ArgumentException)
        {
            MessageBox.Show(this, error.Message, "数据存储",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void OnAutosaveTick(object? sender, EventArgs e)
    {
        if (_autosaveTickActive || _shutdownStarted || _closeAttemptPending ||
            DateTime.UtcNow - _lastInteractionUtc < TimeSpan.FromSeconds(3))
            return;
        _autosaveTickActive = true;
        try { await _viewModel.AutoSaveOpenEditorsAsync(); }
        catch (Exception error) { Trace.TraceWarning("AutoSave WPF timer error: " + error); }
        finally { _autosaveTickActive = false; }
    }

    // WindowStyle=None + WindowChrome does not guarantee work-area maximization
    // on every DPI/taskbar configuration. Windows supplies physical monitor
    // coordinates here, so never convert them to WPF DIPs.
    private const int WmGetMinMaxInfo = 0x0024;
    private const int MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left; public int Top; public int Right; public int Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref NativeMonitorInfo info);

    private HwndSource? _windowSource;
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _windowSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _windowSource?.AddHook(WorkAreaWindowProc);
        try
        {
            _hidScanner = new ProductionHidScanner(_viewModel.ScannerSetupModel,
                () => _viewModel.CanObserveOperatorScan);
            _hidScanner.Attach(this);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _viewModel.ScannerSetupModel.ReportHidError(
                "扫码接收未启动：" + error.Message);
        }
    }

    private IntPtr WorkAreaWindowProc(IntPtr hwnd, int message, IntPtr wParam,
        IntPtr lParam, ref bool handled)
    {
        if (message != WmGetMinMaxInfo) return IntPtr.Zero;
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return IntPtr.Zero;
        var info = new NativeMonitorInfo { Size = Marshal.SizeOf<NativeMonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return IntPtr.Zero;
        var target = Marshal.PtrToStructure<NativeMinMaxInfo>(lParam);
        target.MaxPosition.X = info.Work.Left - info.Monitor.Left;
        target.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
        target.MaxSize.X = info.Work.Right - info.Work.Left;
        target.MaxSize.Y = info.Work.Bottom - info.Work.Top;
        Marshal.StructureToPtr(target, lParam, false);
        handled = true;
        return IntPtr.Zero;
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_shutdownComplete) return;
        e.Cancel = true;
        if (_closeAttemptPending) return;
        _closeAttemptPending = true;
        // A close guard must return from the original synchronous WPF Closing
        // notification before it starts async editor saves or station shutdown.
        // Fast/no-device cleanup can otherwise re-enter window shutdown.
        _ = Dispatcher.BeginInvoke(new Action(() => _ = FinishWindowCloseAsync()),
            DispatcherPriority.Background);
    }

    private async Task FinishWindowCloseAsync()
    {
        try
        {
            if (_shutdownTask is null)
            {
                _viewModel.BeginUsbShutdownPreparation();
                if (!await _viewModel.PrepareEditorsForCloseAsync()) return;
                if (!await _viewModel.PrepareToolWindowsForCloseAsync(exitingApplication: true)) return;
                _shutdownStarted = true;
                _autosaveTimer.Stop();
                // Keep ONE task. On a timeout a second click observes this same
                // shutdown, rather than trying to dispose the USB twice.
                _shutdownTask = _viewModel.ShutdownAsync();
            }
            try
            {
                await _shutdownTask.WaitAsync(TimeSpan.FromSeconds(6));
            }
            catch (TimeoutException error)
            {
                Trace.TraceError("AutoTest shutdown still pending after six seconds: " + error);
                MessageBox.Show(this,
                    "设备和日志清理尚未完成，不能确认 USB 已安全释放。\n" +
                    "主程序将保持打开，不会强制退出或冒称设备已经断开。\n" +
                    "请检查工位实际状态后，再点击关闭以继续等待同一收尾任务。",
                    "退出等待设备收尾", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.TraceError("AutoTest cleanup failed; exit blocked: " + error);
                MessageBox.Show(this,
                    "主控或日志收尾失败，设备状态 UNKNOWN；没有强制结束进程。\n" +
                    error.Message + "\n请先确认现场安全，保留错误日志供诊断。",
                    "无法确认安全退出", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            _shutdownComplete = true;
            if (_productionExecutableAfterExit is { } productionPath &&
                global::System.Windows.Application.Current is AutoTest.Desktop.App app)
                app.StartProductionAfterExit(productionPath);
            global::System.Windows.Application.Current.Shutdown(0);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.TraceError("AutoTest exit guard failure: " + error);
            MessageBox.Show(this, "退出检查发生异常，窗口未关闭：\n" + error.Message,
                "退出失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            if (_shutdownTask is null && !_shutdownStarted)
            {
                _viewModel.CancelUsbShutdownPreparation();
                // Closing can be cancelled by an editor. Do not launch production on
                // a later ordinary exit after an unsuccessful hand-off request.
                _productionExecutableAfterExit = null;
            }
            _closeAttemptPending = false;
        }
    }

    private void OpenProduction_Click(object sender, RoutedEventArgs e)
    {
        if (_shutdownStarted || _closeAttemptPending) return;

        // Source-tree Release operation, not Publish: build both EXEs from HOST.
        // Desktop/bin/Release/net10.0-windows/ -> HOST/src/ -> Production/bin/Release/...
        var executable = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "AutoTest.Production",
            "bin", "Release", "net10.0-windows", "AutoTest.Production.exe"));
        if (!File.Exists(executable))
        {
            MessageBox.Show(this,
                "未找到独立生产检测程序。请先在 HOST 目录 Release 编译 " +
                "AutoTest.Production.csproj。\n预期位置：" + executable,
                "无法打开生产检测", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // The other EXE needs the station mutex and USB session. It must only be
        // launched after the normal editor/fixture shutdown actually completes.
        _productionExecutableAfterExit = executable;
        Close();
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // The default automatic-test surface is read-only. Hidden engineer
        // Ctrl+N/O/S bindings must not create/open/write resources from here.
        // The full shortcut set continues to work after switching to Studio.
        if (_viewModel.IsProductionWorkspace &&
            ((Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
              e.Key is Key.N or Key.O or Key.S or Key.Z or Key.Y or Key.Space) ||
             e.Key is Key.F2 or Key.F9 or Key.Insert or Key.Delete))
        {
            e.Handled = true;
            return;
        }
        if (e.SystemKey == Key.F4 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
        {
            e.Handled = true;
            Close();
        }
    }

    private void ShowOverview_Click(object sender, RoutedEventArgs e) => _viewModel.ShowOverview();

    private void DocumentTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringDocumentTab || !ReferenceEquals(e.OriginalSource, DocumentTabs)) return;
        // Binding can optimistically change the selected TabItem even when
        // the edit session rejects navigation due to invalid pending input.
        // Restore the visual selection after WPF has completed its binding pass.
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (ReferenceEquals(DocumentTabs.SelectedItem, _viewModel.ActiveEditorTab)) return;
            _restoringDocumentTab = true;
            try { DocumentTabs.SelectedItem = _viewModel.ActiveEditorTab; }
            finally { _restoringDocumentTab = false; }
        }), DispatcherPriority.Background);
    }

    private async void CloseEditorTab_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Tag: EditorTabModel tab })
            await _viewModel.CloseEditorAsync(tab);
    }

    private void OnOpenEditorsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess()) RefreshDocumentSurface();
        else Dispatcher.BeginInvoke(new Action(RefreshDocumentSurface));
    }

    private void RefreshDocumentSurface()
    {
        var active = _viewModel.ActiveEditorTab?.View;
        var open = _viewModel.OpenEditors.Select(tab => tab.View).ToHashSet();
        // A closed document must not keep an invisible view, timer or event
        // listener alive just because the content presenter retained it.
        foreach (var child in EditorDocumentSurface.Children.OfType<UserControl>().ToArray())
            if (!open.Contains(child))
                EditorDocumentSurface.Children.Remove(child);
        foreach (var tab in _viewModel.OpenEditors)
        {
            if (EditorDocumentSurface.Children.Contains(tab.View)) continue;
            tab.View.Visibility = Visibility.Collapsed;
            EditorDocumentSurface.Children.Add(tab.View);
        }
        foreach (var child in EditorDocumentSurface.Children.OfType<UserControl>())
        {
            var desired = ReferenceEquals(child, active)
                ? Visibility.Visible : Visibility.Collapsed;
            if (child.Visibility != desired) child.Visibility = desired;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainWindowViewModel.ActiveEditorTab)) return;
        RefreshDocumentSurface();
        var nowIsCase = _viewModel.ActiveEditorTab?.Key.StartsWith(
            "test|", StringComparison.Ordinal) == true;
        var wasCase = _lastNavigationWasTestCase;
        _lastNavigationWasTestCase = nowIsCase;
        var current = _viewModel.ActiveEditorTab?.Editor as TestEditorViewModel;
        if (ReferenceEquals(_activeRunFacts, current))
        {
            // A TEST-to-TEST switch changes ONLY the middle document.
            if (!(wasCase && nowIsCase)) ApplyPanelLayout();
            return;
        }
        if (_activeRunFacts is not null)
            _activeRunFacts.RunFacts.CollectionChanged -= OnRunFactsChanged;
        _activeRunFacts = current;
        if (current is not null)
            current.RunFacts.CollectionChanged += OnRunFactsChanged;
        // The CAN panel and shell splitters belong to the workspace,
        // never a case. Even TEST's bottom observation dock stays unchanged.
        if (!(wasCase && nowIsCase))
            ApplyPanelLayout();
    }

    private void OnRunFactsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.CheckAccess()) OpenDockForRealEvents();
        else Dispatcher.BeginInvoke(new Action(OpenDockForRealEvents));
    }

    private void OpenDockForRealEvents()
    {
        if (_bottomManualLayout || _bottomVisible || ActualHeight < 690 ||
            _activeRunFacts?.RunFacts.Count is not > 0)
            return;
        // Open once on a NEW real runtime event; never fold the dock back
        // simply because the engineer selected another TEST case.
        _bottomVisible = true;
        ApplyPanelLayout();
    }

    private void OnShellSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Dynamic toolbar is optional chrome. Every command remains in the
        // native File/Edit/Run/Tools menu at high DPI or limited desktop height.
        _viewModel.SetCompactShell(ActualWidth < 1150 || ActualHeight < 625);
        // A WPF SizeChanged event also occurs during document remeasure.
        // Never treat it as permission to reset the inspector or run dock;
        // those panels are changed only by the explicit user action or a
        // newly recorded TEST execution event.
        if (!_treeUserSized)
        {
            var wanted = ActualWidth < 1280 ? 210 :
                ActualWidth < 1560 ? 228 : 238;
            if (Math.Abs(TreeColumn.Width.Value - wanted) > 0.5)
                TreeColumn.Width = new GridLength(wanted);
            _treeAutoNarrow = wanted < 238;
        }
        ApplyPanelLayout();
    }

    private void ApplyPanelLayout()
    {
        // Inspection preparation already contains its own full-width editors
        // (scanner, FLASH entry and fixture procedure). A redundant shell-side
        // Inspector would unnecessarily compress those configuration tabs.
        var content = _viewModel.ActiveEditorTab?.View;
        // Project home/resources are full-width task surfaces, not step editors.
        // They must not inherit an empty 410px inspector or an irrelevant CAN
        // observation tray from the last TEST editor.
        // The engineering explorer is stable while external tool windows are open.
        // No tool landing page can collapse the engineer's active document.
        if (EngineeringExplorer.Visibility != Visibility.Visible)
            EngineeringExplorer.Visibility = Visibility.Visible;
        if (EngineeringExplorerSplitter.Visibility != Visibility.Visible)
            EngineeringExplorerSplitter.Visibility = Visibility.Visible;
        SetColumnWidthIfDifferent(EngineeringExplorerSplitterColumn, 4);
        if (TreeColumn.Width.Value <= 0)
            TreeColumn.Width = new GridLength(_savedTreeWidth);

        // Fit side docks to the actual window, retaining the same CAN monitor
        // instance and stream when TEST cases are switched.
        var isProjectLanding = content is null or ProjectOverviewView or
            EngineeringResourcesView or ProjectConfigurationOverviewView;
        var showInspector = _inspectorVisible && !isProjectLanding &&
            (_viewModel.ActiveEditorTab?.Inspector is not null);
        // Landing pages and resources are tasks, not measurement dashboards.
        // Keep the single live monitor subscribed but reclaim its visual area.
        var showCan = _canRequestedVisible && !isProjectLanding;
        var showTools = showCan || showInspector;
        // The professional manager owns its *internal* CAN/Inspector layout.
        // The outer shell reserves only one tool region, avoiding three
        // competing widths when docking or restoring its panels.
        var desiredTools = showCan && showInspector
            ? Math.Max(650, _savedCanWidth)
            : showCan ? Math.Max(340, _savedCanWidth)
            : 350;
        var minimumEditor = ActualWidth < 1300 ? 390 : 490;
        var availableTools = Math.Max(275, ActualWidth -
            TreeColumn.Width.Value - 4 - minimumEditor - 5);
        SetColumnWidthIfDifferent(EngineeringCanColumn,
            showTools ? Math.Min(desiredTools, availableTools) : 0);
        SetColumnWidthIfDifferent(EngineeringCanSplitterColumn, showTools ? 5 : 0);
        var splitterVisibility = showTools ? Visibility.Visible : Visibility.Collapsed;
        if (EngineeringCanSplitter.Visibility != splitterVisibility)
            EngineeringCanSplitter.Visibility = splitterVisibility;
        var canVisibility = showCan ? Visibility.Visible : Visibility.Collapsed;
        if (EngineeringCanMonitor.Visibility != canVisibility)
            EngineeringCanMonitor.Visibility = canVisibility;
        var inspectorVisibility = showInspector
            ? Visibility.Visible : Visibility.Collapsed;
        if (InspectorDock.Visibility != inspectorVisibility)
            InspectorDock.Visibility = inspectorVisibility;
        var toolsVisibility = showTools ? Visibility.Visible : Visibility.Collapsed;
        if (EngineeringToolDocks.Visibility != toolsVisibility)
            EngineeringToolDocks.Visibility = toolsVisibility;
        var showObservation = _bottomVisible && !isProjectLanding;
        SetRowHeightIfDifferent(BottomRow, showObservation ? 180 : 0);
        SetRowHeightIfDifferent(BottomSplitterRow, showObservation ? 4 : 0);
    }

    // Avoid invalidating the WPF layout tree when only TEST content changes.
    private static void SetColumnWidthIfDifferent(ColumnDefinition column, double pixels)
    {
        var desired = new GridLength(pixels);
        if (!column.Width.Equals(desired)) column.Width = desired;
    }

    private static void SetRowHeightIfDifferent(RowDefinition row, double pixels)
    {
        var desired = new GridLength(pixels);
        if (!row.Height.Equals(desired)) row.Height = desired;
    }

    private void EngineeringCanSplitter_DragCompleted(object sender,
        DragCompletedEventArgs e)
    {
        if (EngineeringCanColumn.ActualWidth > 0)
            _savedCanWidth = EngineeringCanColumn.ActualWidth;
        SaveEngineeringLayout();
    }

    private void EngineeringTreeSplitter_DragCompleted(object sender,
        DragCompletedEventArgs e)
    {
        if (TreeColumn.ActualWidth > 0)
            _savedTreeWidth = TreeColumn.ActualWidth;
        _treeUserSized = true;
        SaveEngineeringLayout();
    }

    private async void StopStationPeriodic_Click(object sender, RoutedEventArgs e)
    {
        // Actual station write is owned by engineering control, not CAN RX.
        var button = sender as Button;
        if (button is not null) button.IsEnabled = false;
        try { await _viewModel.StopStationMcuPeriodicAsync(); }
        finally { if (button is not null) button.IsEnabled = true; }
    }

    private void ToggleEngineeringCan_Click(object sender, RoutedEventArgs e)
    {
        _canRequestedVisible = !_canRequestedVisible;
        ApplyPanelLayout();
        SaveEngineeringLayout();
    }

    private void ShowEngineeringCanFromMenu_Click(object sender, RoutedEventArgs e)
    {
        // This is the already running engineering CAN monitor. Do not create
        // a new editor tab, switch away from TEST, or reconnect the main USB.
        if (!_canRequestedVisible)
        {
            _canRequestedVisible = true;
            ApplyPanelLayout();
            SaveEngineeringLayout();
        }
        EngineeringCanMonitor.Focus();
    }

    private void SaveEngineeringLayout()
    {
        if (TreeColumn.Width.Value > 0 && TreeColumn.ActualWidth > 0)
            _savedTreeWidth = TreeColumn.ActualWidth;
        if (_canRequestedVisible && EngineeringCanColumn.Width.Value > 0 &&
            EngineeringCanColumn.ActualWidth > 0)
            _savedCanWidth = EngineeringCanColumn.ActualWidth;
        EngineeringWorkspaceLayoutStore.Save(new EngineeringWorkspaceLayout(
            _savedTreeWidth, _savedCanWidth, _canRequestedVisible));
    }

    private void ToggleBottom_Click(object sender, RoutedEventArgs e)
    {
        _bottomManualLayout = true;
        _bottomVisible = !_bottomVisible;
        ApplyPanelLayout();
    }
    private void ToggleInspector_Click(object sender, RoutedEventArgs e)
    {
        _inspectorVisible = !_inspectorVisible;
        ApplyPanelLayout();
    }
}
