using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using AutoTest.Projects.Project;
using System.Threading;
using System.Windows;
using AutoTest.Specialists.Scan;
using AutoTest.Application.Production;
using Prism.Commands;
using Prism.Mvvm;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Real USB HID and virtual-COM barcode inputs. Raw capture has no dependency on
/// ECU projects, model catalogs, FLASH, or published production rules.
/// The authoritative station interpreter is elsewhere and is run only after
/// receiving an accepted physical barcode observation.
/// </summary>
public sealed class SerialScannerWorkbenchViewModel : BindableBase, IAsyncDisposable
{
    private readonly Action<string> _reportToShell;
    private readonly bool _physicalConnectionsAllowed;
    private readonly Func<bool> _canRouteBarcode;
    // Input handling is direct: decoded frame -> visible raw -> one event.
    // No parallel event queue or second consumer is involved.
    private readonly bool _keyboardCaptureEnabled;
    private readonly SemaphoreSlim _portGate = new(1, 1);
    private readonly System.Windows.Threading.DispatcherTimer _deviceWatch =
        new() { Interval = TimeSpan.FromSeconds(4) };
    private SerialPortBarcodeLineSource? _source;
    private CancellationTokenSource? _readStop;
    private Task? _readTask;
    private Action<string, string>? _sourcePartialHandler;
    // Every physical COM open owns a new generation. A delayed callback
    // from the previous reader must not deliver its barcode, clear the
    // successor's connection state or overwrite its partial-frame display.
    private long _connectionGeneration;
    private long _hidConnectionGeneration;
    // A source can disconnect and reconnect at the SAME COM number or PnP
    // device path. These physical-session generations are distinct from
    // display strings and cannot be reused for an earlier DUT START.
    public long PhysicalSourceGeneration =>
        Interlocked.Read(ref _connectionGeneration) +
        Interlocked.Read(ref _hidConnectionGeneration);
    public long CurrentSourceGeneration(string sourcePort) =>
        sourcePort.StartsWith("HID:", StringComparison.OrdinalIgnoreCase)
            ? Interlocked.Read(ref _hidConnectionGeneration)
            : Interlocked.Read(ref _connectionGeneration);
    private int _autoConnecting;
    private bool _autoConnectEnabled = true;
    private bool _disposed;
    private bool _isConnected;
    private bool _serialVerifiedByScan;
    private string _selectedPort = "";
    private string _connectedPort = "";
    private int _baudRate = 9600;
    private string _lastRaw = "";
    private string _lastHex = "";
    private string _lastBarcodePort = "";
    private string _hidDevicePath = "";
    private string _boundHidPath = "";
    private string _selectedHidPath = "";
    private bool _hidVerifiedByBarcode;
    private string _hidDeviceStatus = "正在识别 USB HID 扫码枪";
    private string _hidInputDiagnostic = "尚未收到 USB HID 输入事件";
    private int _hidInputCount;
    private string _status = "正在发现扫码枪设备";
    private string _deviceStatus = "串口设备尚未选择";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    // Prefer the previously working COM selection. Newer settings remain a fallback.
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "scanner-com.json");
    private static readonly string NewerSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "scanner-serial-v2.json");
    private static readonly string HidSettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "scanner-hid-binding.json");

    public SerialScannerWorkbenchViewModel(Action<string> reportToShell,
        bool keyboardCaptureEnabled = false, Func<bool>? canRouteBarcode = null,
        bool physicalConnectionsAllowed = true)
    {
        _reportToShell = reportToShell;
        _physicalConnectionsAllowed = physicalConnectionsAllowed;
        _canRouteBarcode = canRouteBarcode ?? (() => true);
        _keyboardCaptureEnabled = keyboardCaptureEnabled;
        RefreshPortsCommand = new DelegateCommand(RefreshPorts,
            () => _physicalConnectionsAllowed);
        ConnectCommand = new DelegateCommand(async () => await ConnectAsync(),
            () => _physicalConnectionsAllowed);
        DisconnectCommand = new DelegateCommand(async () => await DisconnectAsync());
        BindHidCommand = new DelegateCommand(() => SaveHidBinding(SelectedHidPath),
            () => _physicalConnectionsAllowed && !IsConnected &&
                AvailableHidDevices.Contains(SelectedHidPath));
        UnbindHidCommand = new DelegateCommand(() => SaveHidBinding(""),
            () => _physicalConnectionsAllowed && !string.IsNullOrEmpty(BoundHidPath));
        try
        {
            var existingSettings = File.Exists(SettingsPath)
                ? SettingsPath : NewerSettingsPath;
            if (File.Exists(existingSettings))
            {
                var settings = JsonSerializer.Deserialize<SerialScannerPortSettings>(
                    ProjectPathPolicy.ReadBoundedText(existingSettings, 64 * 1024), Json);
                settings?.Validate();
                if (settings is not null)
                {
                    _selectedPort = settings.PortName;
                    _baudRate = settings.BaudRate;
                }
            }
        }
        catch (Exception error) when (error is IOException or
            JsonException or ArgumentException or InvalidDataException or UnauthorizedAccessException)
        {
            DeviceStatus = "历史 COM 设置不可用，可直接选择串口：" + error.Message;
        }
        try
        {
            if (File.Exists(HidSettingsPath))
                _boundHidPath = JsonSerializer.Deserialize<string>(
                    ProjectPathPolicy.ReadBoundedText(HidSettingsPath, 64 * 1024), Json) ?? "";
            if (!ProductionScanSourcePolicy.IsBoundHidDevice(_boundHidPath, _boundHidPath))
                _boundHidPath = "";
        }
        catch (Exception error) when (error is IOException or JsonException or
            UnauthorizedAccessException or InvalidDataException)
        {
            _boundHidPath = "";
            DeviceStatus = "HID 绑定配置不可用，请重新绑定：" + error.Message;
        }
        if (!_physicalConnectionsAllowed)
        {
            DeviceStatus = "离线 UI 验收模式 · COM/HID 扫码已禁用";
            return;
        }
        RefreshPorts();
        _deviceWatch.Tick += async (_, _) =>
        {
            if (!_disposed && !IsConnected) await TryAutoConnectAsync();
        };
        _deviceWatch.Start();
        _ = TryAutoConnectAsync();
    }

    // Captured frames, including rejected frames, are observations only.
    public event Action<string>? IncompleteBarcodeObserved;
    public event Action<string>? UnboundBarcodeObserved;
    // A completed but invalid physical frame is distinct from an unbound source
    // or a partial preview. It must not leave an old DUT armed for START.
    public event Action<string>? RejectedBarcodeObserved;
    // One event per complete scan, independent of barcode interpretation.
    // A scan never grants physical START or authorizes a fixture operation.
    public event Action<PhysicalBarcodeObservation>? BarcodeReceived;

    public ObservableCollection<string> AvailablePorts { get; } = new();
    public ObservableCollection<string> AvailableHidDevices { get; } = new();
    public DelegateCommand BindHidCommand { get; }
    public DelegateCommand UnbindHidCommand { get; }
    public string BoundHidPath => _boundHidPath;
    public string HidBindingDisplay => string.IsNullOrEmpty(BoundHidPath)
        ? "尚未绑定 USB HID 扫码枪" : "已绑定：" + BoundHidPath;
    public string SelectedHidPath
    {
        get => _selectedHidPath;
        set
        {
            if (SetProperty(ref _selectedHidPath, value ?? ""))
                BindHidCommand.RaiseCanExecuteChanged();
        }
    }

    public void UpdateAvailableHidDevices(IEnumerable<string> devices)
    {
        var paths = devices.Where(d => ProductionScanSourcePolicy.IsBoundHidDevice(d, d))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        if (AvailableHidDevices.SequenceEqual(paths, StringComparer.OrdinalIgnoreCase)) return;
        AvailableHidDevices.Clear();
        foreach (var path in paths) AvailableHidDevices.Add(path);
        SelectedHidPath = paths.FirstOrDefault(p => string.Equals(p, BoundHidPath,
            StringComparison.OrdinalIgnoreCase)) ?? "";
        BindHidCommand.RaiseCanExecuteChanged();
    }

    private void SaveHidBinding(string path)
    {
        if (!_physicalConnectionsAllowed || IsConnected ||
            (path.Length > 0 && !AvailableHidDevices.Contains(path))) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(HidSettingsPath)!);
            var temp = HidSettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(path, Json));
            File.Move(temp, HidSettingsPath, overwrite: true);
            SetHidAvailability(null, "扫码枪绑定已更新，请使用已绑定设备扫码确认。");
            _boundHidPath = path;
            RaisePropertyChanged(nameof(BoundHidPath));
            RaisePropertyChanged(nameof(HidBindingDisplay));
            RaisePropertyChanged(nameof(CanEditConnection));
            BindHidCommand.RaiseCanExecuteChanged();
            UnbindHidCommand.RaiseCanExecuteChanged();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { DeviceStatus = "保存 HID 绑定失败：" + error.Message; }
    }
    public IReadOnlyList<int> SupportedBaudRates { get; } =
        [9600, 19200, 38400, 57600, 115200];
    public DelegateCommand RefreshPortsCommand { get; }
    public DelegateCommand ConnectCommand { get; }
    public DelegateCommand DisconnectCommand { get; }

    public string SelectedPort
    {
        get => _selectedPort;
        set => SetProperty(ref _selectedPort, value);
    }
    public int BaudRate
    {
        get => _baudRate;
        set => SetProperty(ref _baudRate, value);
    }
    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                RaisePropertyChanged(nameof(CanEditConnection));
                RaisePropertyChanged(nameof(IsInputAvailable));
                BindHidCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool CanEditConnection => !IsConnected && string.IsNullOrEmpty(BoundHidPath);
    public bool IsInputAvailable => IsHidConnected ||
        (IsConnected && _serialVerifiedByScan) || _keyboardCaptureEnabled;
    public bool IsHidConnected => _hidDevicePath.Length > 0 && _hidVerifiedByBarcode;
    public bool HasHidCandidate => _hidDevicePath.Length > 0;
    public string ConnectedHidPath => _hidDevicePath;
    public string HidDeviceStatus
    {
        get => _hidDeviceStatus;
        private set => SetProperty(ref _hidDeviceStatus, value);
    }
    public string HidInputDiagnostic
    {
        get => _hidInputDiagnostic;
        private set => SetProperty(ref _hidInputDiagnostic, value);
    }
    public void ObserveHidInput(string source, string observation)
    {
        _hidInputCount++;
        var id = source.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        var name = id < 0 ? "键盘类 HID" :
            source.Substring(id, Math.Min(17, source.Length - id));
        HidInputDiagnostic = DateTimeOffset.Now.ToString("HH:mm:ss") +
            " · 输入事件 " + _hidInputCount + " · " + name + " · " + observation;
    }
    public void ObserveUnboundHidFrame(string raw, string device)
    {
        LastRaw = raw;
        LastHex = Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(raw));
        ObserveHidInput(device, "收到完整条码，待确认设备");
        Status = "已收到编号，但输入来源无法确认。";
        try { UnboundBarcodeObserved?.Invoke(raw); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportSubscriberFailure("unbound HID barcode", error);
        }
    }

    public void SetHidAvailability(string? devicePath, string description)
    {
        if (devicePath is not null &&
            !ProductionScanSourcePolicy.IsBoundHidDevice(devicePath, BoundHidPath)) return;
        if (SetProperty(ref _hidDevicePath, devicePath ?? ""))
        {
            Interlocked.Increment(ref _hidConnectionGeneration);
            RaisePropertyChanged(nameof(PhysicalSourceGeneration));
            _hidVerifiedByBarcode = false;
            RaisePropertyChanged(nameof(HasHidCandidate));
            RaisePropertyChanged(nameof(ConnectedHidPath));
            RaisePropertyChanged(nameof(IsHidConnected));
            RaisePropertyChanged(nameof(IsInputAvailable));
        }
        HidDeviceStatus = description;
    }

    public void ReportHidError(string message)
    {
        HidDeviceStatus = message;
        Status = message;
    }

    public void ReportRejectedBarcode(string reason)
    {
        if (_disposed) return;
        LastRaw = "";
        LastHex = "";
        var detail = reason switch
        {
            "HID_FRAME_GAP" => "扫码中断",
            "HID_FRAME_TOO_LONG" => "编号过长",
            "HID_FRAME_MODIFIED" => "扫码包含异常组合键",
            "HID_FRAME_UNSUPPORTED_KEY" => "扫码包含无法识别的按键",
            _ => "数据帧无效"
        };
        Status = detail + "，请重新扫码。";
        try { RejectedBarcodeObserved?.Invoke(detail); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportSubscriberFailure("rejected HID barcode", error);
        }
    }

    public void AcceptHidBarcode(string raw, string devicePath)
    {
        if (_disposed || !HasHidCandidate ||
            !string.Equals(_hidDevicePath, devicePath, StringComparison.OrdinalIgnoreCase))
            return;
        if (!_hidVerifiedByBarcode)
        {
            _hidVerifiedByBarcode = true;
            RaisePropertyChanged(nameof(IsHidConnected));
            RaisePropertyChanged(nameof(IsInputAvailable));
            HidDeviceStatus = "USB HID 扫码枪已实际收到编号，设备通信已确认";
        }
        DeliverBarcode(raw, Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(raw)),
            "HID:" + devicePath);
    }
    public string LastBarcodePort => _lastBarcodePort;
    public bool MatchesSource(string source) =>
        source.StartsWith("HID:", StringComparison.OrdinalIgnoreCase)
            ? IsHidConnected && string.Equals(source[4..], ConnectedHidPath,
                StringComparison.OrdinalIgnoreCase)
            : string.Equals(source, "KEYBOARD", StringComparison.Ordinal)
                ? _keyboardCaptureEnabled
                : IsConnected && string.Equals(source, ConnectedPort,
                    StringComparison.OrdinalIgnoreCase);
    public string ConnectedPort
    {
        get => _connectedPort;
        private set => SetProperty(ref _connectedPort, value);
    }
    public string LastRaw
    {
        get => _lastRaw;
        private set => SetProperty(ref _lastRaw, value);
    }
    public string LastHex
    {
        get => _lastHex;
        private set => SetProperty(ref _lastHex, value);
    }
    public string DeviceStatus
    {
        get => _deviceStatus;
        private set => SetProperty(ref _deviceStatus, value);
    }
    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
            {
                // Shell status is secondary: an exception in its presentation
                // cannot prevent delivery of a real barcode.
                try { _reportToShell(value); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                        "Scanner shell status", error);
                }
            }
        }
    }

    private static void OnUi(Action action)
    {
        var dispatcher = global::System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }
    private void Say(string message) => OnUi(() => Status = message);

    private void ReportSubscriberFailure(string stage, Exception error)
    {
        // A broken consumer must never make a physical scan disappear.
        // Preserve the original bytes for diagnosis and show the actual
        // dispatch failure instead of silently swallowing the exception.
        AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
            "Scanner callback: " + stage, error);
        Status = "扫码已接收，但交给检测入口失败：" + error.Message;
    }

    public void RefreshPorts()
    {
        if (!_physicalConnectionsAllowed)
        {
            AvailablePorts.Clear();
            DeviceStatus = "离线 UI 验收模式 · COM/HID 扫码已禁用";
            return;
        }
        try
        {
            var ports = SerialPortBarcodeLineSource.GetAvailablePortNames();
            AvailablePorts.Clear();
            foreach (var port in ports) AvailablePorts.Add(port);
            // Only a previously selected COM can auto-reconnect.
            // An arbitrary COM device must not be reported as a scanner.
            var selected = ports.FirstOrDefault(port =>
                string.Equals(port, SelectedPort, StringComparison.OrdinalIgnoreCase));
            if (selected is not null) SelectedPort = selected;
            // A single unrelated COM port is not proof of a connected scanner.
            DeviceStatus = ports.Length == 0
                ? "未发现可用 COM 端口；请连接 USB 虚拟串口扫码枪并刷新端口。"
                : ports.Contains(SelectedPort, StringComparer.OrdinalIgnoreCase)
                    ? "已选择 COM " + SelectedPort + "，实际扫码后确认数据接收。"
                    : "请从 COM 列表选择实际扫码枪端口。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception
            or System.Security.SecurityException)
        { Say("串口枚举失败：" + error.Message); }
    }

    public async Task RetryAutoConnectAsync()
    {
        if (!_physicalConnectionsAllowed || _disposed || IsHidConnected) return;
        if (IsConnected) { DeviceStatus = "COM 已打开：" + ConnectedPort; return; }
        _autoConnectEnabled = true;
        RefreshPorts();
        await TryAutoConnectAsync();
    }

    private async Task TryAutoConnectAsync()
    {
        if (!_physicalConnectionsAllowed || !_autoConnectEnabled ||
            Interlocked.Exchange(ref _autoConnecting, 1) != 0)
            return;
        try
        {
            await Task.Yield();
            if (_disposed || IsConnected || IsHidConnected ||
                !string.IsNullOrEmpty(BoundHidPath)) return;
            RefreshPorts();
            if (!AvailablePorts.Contains(SelectedPort)) return;
            await ConnectAsync();
        }
        finally { Interlocked.Exchange(ref _autoConnecting, 0); }
    }

    private async Task ConnectAsync()
    {
        if (!_physicalConnectionsAllowed || !string.IsNullOrEmpty(BoundHidPath))
        {
            DeviceStatus = "离线 UI 验收模式 · COM/HID 扫码已禁用";
            return;
        }
        // Manual connect uses the selected COM directly, even if other COM
        // devices are connected to Windows.
        _autoConnectEnabled = true;
        await _portGate.WaitAsync();
        try
        {
            if (_disposed || !string.IsNullOrEmpty(BoundHidPath)) return;
            if (_source is not null) await StopInsideGateAsync();
            var settings = new SerialScannerPortSettings(SelectedPort, BaudRate);
            settings.Validate();
            var openedSource = SerialPortBarcodeLineSource.Open(settings);
            _source = openedSource;
            var generation = Interlocked.Increment(ref _connectionGeneration);
            RaisePropertyChanged(nameof(PhysicalSourceGeneration));
            _serialVerifiedByScan = false;
            RaisePropertyChanged(nameof(IsInputAvailable));
            _sourcePartialHandler = (preview, hex) =>
                OnPartialFrame(openedSource, generation, preview, hex);
            openedSource.IncompleteFrameObserved += _sourcePartialHandler;
            _readStop = new CancellationTokenSource();
            ConnectedPort = settings.PortName;
            IsConnected = true;
            _autoConnectEnabled = true;
            DeviceStatus = "COM " + settings.PortName + " 已打开，等待扫码数据。";
            var readToken = _readStop.Token;
            _readTask = Task.Run(() => ReadLoopAsync(
                openedSource, settings.PortName, generation, readToken));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                var temp = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
                File.Move(temp, SettingsPath, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { Say("扫码已连接；保存端口偏好失败：" + error.Message); }
            Say("COM " + settings.PortName + " 已打开；收到扫码后立即显示编号。");
        }
        catch (Exception error) when (error is ArgumentException or IOException or
            InvalidOperationException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception)
        {
            Say("连接失败：" + error.Message);
            if (_source is not null) await StopInsideGateAsync();
        }
        finally { _portGate.Release(); }
    }

    public void ObserveHidPartialFrame(string preview, string device) => OnUi(() =>
    {
        if (_disposed || !IsHidConnected ||
            !string.Equals(ConnectedHidPath, device, StringComparison.Ordinal)) return;
        try { IncompleteBarcodeObserved?.Invoke(preview); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportSubscriberFailure("incomplete HID barcode", error);
        }
    });

    private void OnPartialFrame(SerialPortBarcodeLineSource source,
        long generation, string preview, string hex) => OnUi(() =>
    {
        if (!IsCurrentComSession(source, generation)) return;
        LastRaw = preview;
        LastHex = hex;
        Status = "收到串口数据，但尚无 CR/LF 结束符；原文仅供诊断。";
        try { IncompleteBarcodeObserved?.Invoke(preview); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportSubscriberFailure("incomplete barcode", error);
        }
    });

    private bool IsCurrentComSession(
        SerialPortBarcodeLineSource source, long generation) =>
        !_disposed && IsConnected &&
        Interlocked.Read(ref _connectionGeneration) == generation &&
        ReferenceEquals(_source, source);

    /// <summary>
    /// Both physical inputs enter the same receive path. This method first
    /// updates observable raw text, then asks the operator to match a project.
    /// A project failure cannot make the input vanish.
    /// </summary>
    private void DeliverBarcode(string raw, string hex, string source,
        DateTimeOffset? receivedAtUtc = null)
    {
        LastRaw = raw;
        LastHex = hex;
        if (IsConnected && string.Equals(source, ConnectedPort,
                StringComparison.OrdinalIgnoreCase))
        {
            _serialVerifiedByScan = true;
            RaisePropertyChanged(nameof(IsInputAvailable));
        }
        _lastBarcodePort = source;
        RaisePropertyChanged(nameof(LastBarcodePort));
        // Raw scan data remains visible, even while the owning production
        // window is restoring its selected project or shutting down.
        // Only semantic routing is gated; no raw input is silently discarded.
        if (!_canRouteBarcode())
        {
            Status = "已收到编号，工位尚未就绪；请在启动完成后重新扫码。";
            return;
        }
        Status = "收到编号：" + raw;
        var observation = new PhysicalBarcodeObservation(
            raw, source, receivedAtUtc ?? DateTimeOffset.UtcNow);
        try { BarcodeReceived?.Invoke(observation); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            ReportSubscriberFailure("complete barcode", error);
        }
    }

    /// <summary>
    /// USB keyboard-wedge scanner: one completed text (terminated by Enter)
    /// is delivered exactly like a serial frame. Used only by the production
    /// window's dedicated focused input field.
    /// </summary>
    public void SubmitKeyboardBarcode(string raw)
    {
        if (!_keyboardCaptureEnabled || _disposed) return;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 512 ||
            raw.Any(char.IsControl))
        {
            OnUi(() =>
            {
                LastRaw = raw;
                Status = "已收到输入，但编号为空、过长或含控制字符。";
            });
            return;
        }
        OnUi(() => DeliverBarcode(raw, Convert.ToHexString(
            System.Text.Encoding.UTF8.GetBytes(raw)), "KEYBOARD"));
    }

    private async Task ReadLoopAsync(SerialPortBarcodeLineSource source,
        string port, long generation, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            string? complete;
            try { complete = await source.ReadLineAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            { break; }
            catch (InvalidDataException error)
            {
                var invalidRaw = source.LastFrameText ?? "";
                var invalidHex = source.LastFrameHex ?? "";
                OnUi(() =>
                {
                    if (!IsCurrentComSession(source, generation)) return;
                    LastHex = invalidHex;
                    LastRaw = invalidRaw;
                    Status = "收到串口数据，但数据帧不完整或无效：" +
                        error.Message;
                    try { RejectedBarcodeObserved?.Invoke(error.Message); }
                    catch (Exception subscriberError) when (subscriberError is not OutOfMemoryException)
                    {
                        ReportSubscriberFailure("rejected serial barcode", subscriberError);
                    }
                });
                continue;
            }
            catch (Exception error) when (error is IOException or
                InvalidOperationException or UnauthorizedAccessException or
                ObjectDisposedException)
            {
                if (!ct.IsCancellationRequested &&
                    Interlocked.Read(ref _connectionGeneration) == generation)
                    Say("扫码设备连接中断：" + error.Message);
                break;
            }

            if (complete is not null && !ct.IsCancellationRequested)
            {
                var hex = source.LastFrameHex ?? "";
                var receivedAtUtc = DateTimeOffset.UtcNow;
                // Capture source, timestamp and incarnation BEFORE the async UI
                // handoff. The _source and ConnectedPort fields may refer to
                // a different USB scanner by the time this runs.
                OnUi(() =>
                {
                    if (!IsCurrentComSession(source, generation)) return;
                    if (!string.Equals(ConnectedPort, port,
                            StringComparison.OrdinalIgnoreCase)) return;
                    DeliverBarcode(complete, hex, port, receivedAtUtc);
                });
            }
        }
        OnUi(() =>
        {
            if (!IsCurrentComSession(source, generation)) return;
            IsConnected = false;
        });
    }

    private async Task DisconnectAsync()
    {
        // Explicit disconnect stays disconnected until the operator connects.
        _autoConnectEnabled = false;
        await _portGate.WaitAsync();
        try
        {
            await StopInsideGateAsync();
            Say("扫码设备已断开。");
        }
        finally { _portGate.Release(); }
    }

    private async Task StopInsideGateAsync()
    {
        Interlocked.Increment(ref _connectionGeneration);
        RaisePropertyChanged(nameof(PhysicalSourceGeneration));
        _readStop?.Cancel();
        if (_readTask is not null)
        {
            try { await _readTask.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException) { }
            catch (TimeoutException) { Say("扫码串口停止超时，需检查设备。"); }
        }
        if (_source is not null)
        {
            if (_sourcePartialHandler is not null)
                _source.IncompleteFrameObserved -= _sourcePartialHandler;
            await _source.DisposeAsync();
        }
        _source = null;
        _sourcePartialHandler = null;
        _readStop?.Dispose();
        _readStop = null;
        _readTask = null;
        _serialVerifiedByScan = false;
        RaisePropertyChanged(nameof(IsInputAvailable));
        ConnectedPort = "";
        IsConnected = false;
    }

    public async ValueTask DisposeAsync()
    {
        await _portGate.WaitAsync();
        try
        {
            if (_disposed) return;
            _disposed = true;
            _deviceWatch.Stop();
            await StopInsideGateAsync();

        }
        finally { _portGate.Release(); }
    }
}
