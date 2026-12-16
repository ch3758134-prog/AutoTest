using System.ComponentModel;
using System.IO;
using System.Windows;
using AutoTest.Desktop.Shell;

namespace AutoTest.Production;

/// <summary>
/// A dedicated operator window. Closing must await real station cleanup;
/// dismissing WPF must never preempt ongoing IGN/fixture/FLASH operations.
/// </summary>
public partial class ProductionStationWindow : Window
{
    private readonly ProductionStationHostViewModel _host;
    private ProductionHidScanner? _hidScanner;
    private bool _closeInProgress;
    private bool _allowClose;

    public ProductionStationWindow(ProductionStationHostViewModel host)
    {
        InitializeComponent();
        _host = host;
        DataContext = host;
        Loaded += async (_, _) =>
        {
            DesktopWindowSizing.FitToVisibleWorkspace(this);
            try
            {
                // Restore the saved project first. Then attach the physical
                // USB HID Raw Input observer to this window's REAL HWND.
                // Both verified HID and COM use one scanner model; neither
                // scan starts physical work without the separate START gate.
                await _host.StartAsync();
                // An async project restore may complete only after the user
                // requested window shutdown. Never resurrect a listener on a
                // closing or already-disposed production station.
                if (!_host.CanObservePhysicalScanner || _closeInProgress ||
                    _allowClose || !IsLoaded)
                    return;
                _hidScanner = new ProductionHidScanner(
                    _host.PhysicalScanner,
                    () => _host.CanObservePhysicalScanner);
                try { _hidScanner.Attach(this); }
                catch (Exception hidError) when (hidError is not OutOfMemoryException
                    and not AccessViolationException)
                {
                    // COM must remain usable if no HID/Raw Input is available.
                    _hidScanner.Dispose();
                    _hidScanner = null;
                    _host.PhysicalScanner.ReportHidError(
                        "USB HID 扫码未启用；COM 扫码仍可使用：" +
                        hidError.Message);
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                MessageBox.Show(this, "生产工位启动或扫码枪接入失败：" + error.Message,
                    "设备连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        Closing += OnClosing;
    }

    private void OpenDataStorage_Click(object sender, RoutedEventArgs e)
    {
        if (_host.IsStationBusyForStorage)
        {
            MessageBox.Show(this, "请先结束本台检测，再调整保存位置。",
                "数据存储", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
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

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;

        // WPF is still running its synchronous Closing event here.
        // Never await and call Close() inside that same event: a fast no-device
        // cleanup can complete synchronously, re-entering Window.Close while
        // WPF still considers this window to be closing.
        e.Cancel = true;
        if (_closeInProgress) return;
        _closeInProgress = true;

        // Run all cleanup only after the cancelled Closing event has returned.
        _ = Dispatcher.BeginInvoke(new Action(() => _ = CompleteCloseAsync()),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task CompleteCloseAsync()
    {
        var cleanupCompleted = false;
        try
        {
            // One controlled physical stop; it must finish before closing the
            // window, releasing USB ownership, and allowing another station EXE.
            await _host.ShutdownAsync();
            // The device observer is owned by the production WINDOW, not a
            // second app-wide subscription. It must not survive window close.
            _hidScanner?.Dispose();
            _hidScanner = null;
            cleanupCompleted = true;
            _allowClose = true;
            Close();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _allowClose = false;
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                cleanupCompleted
                    ? "Production final window close"
                    : "Production station cleanup before close", error);
            MessageBox.Show(this,
                cleanupCompleted
                    ? "工位收尾已完成，但关闭窗口时发生异常：\n" + error.Message
                    : "无法确认工位设备或检测记录已安全收尾，窗口保持打开。\n" +
                      "请核对夹具、IGN 和主控的实际状态。\n" + error.Message,
                cleanupCompleted ? "生产窗口退出异常" : "不能确认安全退出",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _closeInProgress = false; }
    }
}
