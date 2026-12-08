using System.ComponentModel;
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
    private bool _closeInProgress;
    private bool _allowClose;

    public ProductionStationWindow(ProductionStationHostViewModel host)
    {
        InitializeComponent();
        _host = host;
        DataContext = host;
        SourceInitialized += (_, _) =>
        {
            try { _host.AttachScanner(this); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                MessageBox.Show(this, "扫码枪 HID 启动失败：" + error.Message,
                    "设备连接", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        Loaded += async (_, _) =>
        {
            try { await _host.StartAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                MessageBox.Show(this, "生产工位启动失败：" + error.Message,
                    "启动异常", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        Closing += OnClosing;
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true;
        if (_closeInProgress) return;
        _closeInProgress = true;
        try
        {
            await _host.ShutdownAsync();
            _allowClose = true;
            Close();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            MessageBox.Show(this,
                "工位实际设备或检测记录尚未完成收尾，程序保持打开。\n" +
                "请检查夹具、IGN 和主控状态，不要强制结束进程。\n" +
                error.Message,
                "不能确认安全退出", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _closeInProgress = false; }
    }
}
