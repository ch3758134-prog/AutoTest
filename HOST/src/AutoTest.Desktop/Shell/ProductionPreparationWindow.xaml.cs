using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AutoTest.Desktop.Projects;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// One device-only station editor. Project packages and barcode routing are
/// managed in the independent station barcode-to-ECU project settings, never duplicated here.
/// All edits are saved as an inactive draft, without granting physical START.
/// </summary>
public partial class ProductionPreparationWindow : Window
{
    private readonly SerialScannerWorkbenchViewModel _scanner;
    private readonly Func<bool> _mayEdit;
    private readonly Action _openScannerSettings;
    private readonly Func<string> _hardwareStatus;
    private readonly Func<Task<byte>> _readClampLevels;
    private readonly Action _configurationChanged;
    private readonly DispatcherTimer _autosave;
    private StationDeviceConfiguration _draft = StationDeviceConfiguration.New();
    private bool _ready;
    private bool _dirty;
    private bool _busy;
    private bool _allowClose;
    private bool _closeSavePending;
    private long _editGeneration;

    public ProductionPreparationWindow(
        SerialScannerWorkbenchViewModel scanner, Func<bool> mayEdit,
        Action openScannerSettings, Func<string> hardwareStatus,
        Func<Task<byte>> readClampLevels, Action configurationChanged)
    {
        _scanner = scanner;
        _mayEdit = mayEdit;
        _openScannerSettings = openScannerSettings;
        _hardwareStatus = hardwareStatus;
        _readClampLevels = readClampLevels;
        _configurationChanged = configurationChanged;
        InitializeComponent();
        _autosave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _autosave.Tick += async (_, _) =>
        {
            _autosave.Stop();
            await SaveAsync();
        };
        // Display any received raw text, even before parsing/matching.
        // The scanner owns one completed-barcode event for the production
        // workflow; this equipment view simply observes its LastRaw property.
        _scanner.PropertyChanged += OnScannerChanged;
        Loaded += async (_, _) =>
        {
            DesktopWindowSizing.FitToVisibleWorkspace(this);
            await LoadAsync();
        };
        Closed += (_, _) =>
        {
            _autosave.Stop();
            _scanner.PropertyChanged -= OnScannerChanged;
        };
        Closing += OnClosing;
    }

    private void Say(string message) => StatusText.Text = message;

    private void OnScannerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SerialScannerWorkbenchViewModel.LastRaw))
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ScanRaw.Text = _scanner.LastRaw;
                ScanObservedAt.Text = "收到扫码输入 · " +
                    DateTime.Now.ToString("HH:mm:ss");
            }));
        }
        else if (e.PropertyName is nameof(SerialScannerWorkbenchViewModel.IsConnected) or
            nameof(SerialScannerWorkbenchViewModel.ConnectedPort) or
            nameof(SerialScannerWorkbenchViewModel.Status))
        {
            Dispatcher.BeginInvoke(new Action(RefreshDevices));
        }
    }

    private void RefreshDevices()
    {
        ScannerState.Text = _scanner.IsConnected
            ? "扫码枪已连接 · " + _scanner.ConnectedPort
            : "扫码枪未连接，请打开连接设置";
        MainBoardState.Text = _hardwareStatus();
        if (ScanRaw.Text == "等待扫码…" && !string.IsNullOrWhiteSpace(_scanner.LastRaw))
        {
            ScanRaw.Text = _scanner.LastRaw;
            ScanObservedAt.Text = "当前设备最近收到的内容";
        }
    }

    private async Task LoadAsync()
    {
        _ready = false;
        try
        {
            _draft = await StationDeviceConfigurationStore.LoadAsync();
            var fixture = _draft.Fixture;
            // One fixed two-actuator fixture; there is no user-created
            // clamp or mechanical-sensor admission configuration.
            SelectPhysicalKey(StartKeyInput, fixture.StartInput);
            SelectPhysicalKey(PauseKeyInput, fixture.PauseInput);
            SelectPhysicalKey(StopKeyInput, fixture.StopInput);
            _dirty = false;
            _ready = true;
            ResetOldConfig.Visibility = Visibility.Collapsed;
            RefreshFixture();
            RefreshDevices();
            Say("工位设备设置已加载，修改自动保存。");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ResetOldConfig.Visibility = Visibility.Visible;
            Say("本机工位设置无法读取。可重新设置，原文件将先备份。");
            System.Diagnostics.Trace.TraceError(
                "Cannot load station device settings: " + error);
        }
    }

    private static string DisplayInput(string value) =>
        value == "NOT_WIRED" ? "" : value;

    private static string InputValue(string value) =>
        string.IsNullOrWhiteSpace(value) ? "NOT_WIRED" : value.Trim();

    private void ConfigChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _dirty = true;
        _editGeneration++;
        RefreshFixture();
        _autosave.Stop();
        _autosave.Start();
    }

    private static void SelectPhysicalKey(ComboBox box, string value)
    {
        box.SelectedItem = box.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(x => string.Equals(x.Tag as string, value,
                StringComparison.Ordinal));
    }

    private static string SelectedPhysicalKey(ComboBox box) =>
        (box.SelectedItem as ComboBoxItem)?.Tag as string ?? "NOT_WIRED";

    private void PhysicalKeyChanged(object sender, SelectionChangedEventArgs e) =>
        ConfigChanged(sender, e);

    private void RefreshFixture()
    {
        FixtureSummary.Text = "固定夹具 1 · ECU CAN 通信反馈 · START " +
            SelectedPhysicalKey(StartKeyInput) + " · PAUSE " +
            SelectedPhysicalKey(PauseKeyInput) + " · STOP " +
            SelectedPhysicalKey(StopKeyInput);
        RefreshRecoveryStatus();
    }

    private void RefreshRecoveryStatus()
    {
        try
        {
            var pending = StationActuationRecoveryStore.ReadPending();
            FixtureRecoveryStatus.Visibility = pending is null ? Visibility.Collapsed : Visibility.Visible;
            RecoverStationButton.Visibility = FixtureRecoveryStatus.Visibility;
            FixtureRecoveryStatus.Text = pending is null ? "" :
                "上一台 ECU：" + pending.Dut + " · 夹具状态尚未确认；禁止继续自动检测。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
                                       UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            FixtureRecoveryStatus.Visibility = Visibility.Visible;
            RecoverStationButton.Visibility = Visibility.Collapsed;
            FixtureRecoveryStatus.Text = "工位状态文件异常，不能直接解除：" + error.Message;
        }
    }

    private async void RecoverStation_Click(object sender, RoutedEventArgs e)
    {
        if (!_mayEdit())
        {
            Say("设备仍被其他工位操作占用，不能恢复。");
            return;
        }
        try
        {
            var pending = StationActuationRecoveryStore.ReadPending();
            if (pending is null) { RefreshRecoveryStatus(); return; }
            if (MessageBox.Show(this,
                    "请现场核对上一台 ECU 和夹具 1 已真实松开，且运动区域无人。\\n" +
                    "仅点击确认或读取 MCU GPIO 并不能证明机械状态。\\n\\n" +
                    "已经人工检查机械释放，继续核对主控 GPIO 吗？",
                    "异常工位恢复", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                != MessageBoxResult.Yes) return;
            RecoverStationButton.IsEnabled = false;
            // A connected physical 0x19 GPIO readback is required, not a
            // remembered software state or user-controllable checkbox.
            var gpio = await _readClampLevels();
            StationActuationRecoveryStore.ConfirmManuallyRecovered(
                pending.AttemptId, gpio, physicalReleaseConfirmed: true);
            RefreshRecoveryStatus();
            _configurationChanged();
            Say("异常工位已恢复：夹具 1 实际机械释放已确认，主控夹具 1 GPIO 为 LOW。");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("不能解除工位异常：" + error.Message);
        }
        finally { RecoverStationButton.IsEnabled = true; }
    }

    private StationDeviceConfiguration CaptureDraft()
    {
        var fixture = _draft.Fixture with
        {
            AutoClampEnabled = true,
            UseClamp1 = true, UseClamp2 = false,
            FirstClamp = 1,
            Clamp1PressHigh = true, Clamp2PressHigh = true,
            StartInput = SelectedPhysicalKey(StartKeyInput),
            PauseInput = SelectedPhysicalKey(PauseKeyInput),
            StopInput = SelectedPhysicalKey(StopKeyInput)
        };
        var next = _draft with { Fixture = fixture, Revision = _draft.Revision + 1 };
        next.Validate();
        return next;
    }

    private async Task<bool> SaveAsync()
    {
        if (!_ready || !_dirty) return true;
        if (_busy) return false;
        if (!_mayEdit())
        {
            Say("工位正在执行设备操作，请完成后再修改设置。");
            return false;
        }
        StationDeviceConfiguration next;
        try { next = CaptureDraft(); }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            Say("请检查输入内容：" + error.Message);
            return false;
        }
        var generation = _editGeneration;
        _busy = true;
        try
        {
            await StationDeviceConfigurationStore.SaveAsync(next);
            _draft = next;
            _configurationChanged();
            _dirty = generation != _editGeneration;
            if (_dirty)
            {
                _autosave.Stop();
                _autosave.Start();
            }
            else Say("已保存工位设备设置。");
            return !_dirty;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("保存失败，当前修改仍在窗口中：" + error.Message);
            return false;
        }
        finally { _busy = false; }
    }

    private async void ResetOld_Click(object sender, RoutedEventArgs e)
    {
        if (_ready || !_mayEdit()) return;
        try
        {
            await StationDeviceConfigurationStore.ResetUnreadableAsync();
            await LoadAsync();
            if (_ready) Say("已重新设置，原文件已备份。请核对实际接线。");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Say("无法重新设置工位，原文件未主动覆盖：" + error.Message);
        }
    }

    private void ScannerSettings_Click(object sender, RoutedEventArgs e) =>
        _openScannerSettings();

    private async void RetryScanner_Click(object sender, RoutedEventArgs e)
    {
        await _scanner.RetryAutoConnectAsync();
        RefreshDevices();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        if (_busy)
        {
            e.Cancel = true;
            Say("正在保存设备设置，请完成当前操作。");
            return;
        }
        if (!_dirty) return;
        e.Cancel = true;
        if (_closeSavePending) return;
        _closeSavePending = true;
        _ = Dispatcher.BeginInvoke(new Action(() => _ = SaveAndCloseAsync()),
            DispatcherPriority.Background);
    }

    private async Task SaveAndCloseAsync()
    {
        try
        {
            if (await SaveAsync())
            {
                _allowClose = true;
                Close();
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _allowClose = false;
            Say("工位设置保存或关闭失败：" + error.Message);
        }
        finally { _closeSavePending = false; }
    }

}
