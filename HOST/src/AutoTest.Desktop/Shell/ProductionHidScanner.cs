using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;

namespace AutoTest.Desktop.Shell;

/// <summary>将实体 HID 键盘类扫描枪按键组合为条码；不依赖窗口焦点。</summary>
public sealed class HidBarcodeFrameAssembler
{
    private readonly StringBuilder _text = new();
    private DateTimeOffset? _first;
    private DateTimeOffset? _last;
    private bool _shift;
    private bool _ctrl;
    private bool _alt;

    public DateTimeOffset? Started => _first;
    public int PendingLength => _text.Length;

    public string? Push(ushort key, bool released, DateTimeOffset time)
    {
        if (key is 0x10 or 0xA0 or 0xA1) { _shift = !released; return null; }
        if (key is 0x11 or 0xA2 or 0xA3) { _ctrl = !released; return null; }
        if (key is 0x12 or 0xA4 or 0xA5) { _alt = !released; return null; }
        if (released) return null;
        if (key is 0x0D or 0x09) return Finish();
        if (_ctrl || _alt) return null;
        if (_last is { } last && time - last > TimeSpan.FromSeconds(2)) Clear();
        char? character = key switch
        {
            >= 0x41 and <= 0x5A => (char)(key + (_shift ? 0 : 32)),
            >= 0x30 and <= 0x39 => _shift ? ")!@#$%^&*("[key - 0x30] : (char)key,
            >= 0x60 and <= 0x69 => (char)('0' + key - 0x60),
            0x20 => ' ',
            0x6A => '*', 0x6B => '+', 0x6D => '-', 0x6E => '.', 0x6F => '/',
            0xBA => _shift ? ':' : ';', 0xBB => _shift ? '+' : '=',
            0xBC => _shift ? '<' : ',', 0xBD => _shift ? '_' : '-',
            0xBE => _shift ? '>' : '.', 0xBF => _shift ? '?' : '/',
            0xC0 => _shift ? '~' : (char)96,
            0xDB => _shift ? '{' : '[', 0xDC => _shift ? '|' : '\\',
            0xDD => _shift ? '}' : ']', 0xDE => _shift ? '"' : '\'',
            _ => null
        };
        if (character is null) return null;
        if (_text.Length == 512) { Clear(); return null; }
        _first ??= time;
        _last = time;
        _text.Append(character.Value);
        return null;
    }

    public string? Flush(DateTimeOffset time) =>
        _last is { } last && time - last >= TimeSpan.FromMilliseconds(450)
            ? Finish() : null;

    private string? Finish()
    {
        var value = _text.Length == 0 ? null : _text.ToString();
        Clear();
        return value;
    }

    private void Clear()
    {
        _text.Clear();
        _first = null;
        _last = null;
    }
}

/// <summary>
/// 基于实际按键节奏判断输入是否来自扫码枪，仅用于首次设备发现。
/// 不能据此认定任何普通 USB 键盘具有扫码枪身份。
/// </summary>
public static class HidScannerRecognition
{
    public static bool LooksLikeFastScan(string barcode, DateTimeOffset? began,
        DateTimeOffset finished) =>
        began is { } first && finished >= first &&
        finished - first <= TimeSpan.FromSeconds(2) &&
        barcode.Length >= 16 &&
        barcode.Count(char.IsLetterOrDigit) >= 12 &&
        barcode.Any(char.IsDigit);
}

/// <summary>
/// Windows Raw Input 生产扫码：已识别设备直接收码；未知 VID 设备先观察真实来源，
/// 对满足快速扫码特征的独立 USB HID 设备自动绑定，其他设备可手动绑定。
/// 不改变主控 USB/CAN、夹具或 TEST 执行逻辑。
/// </summary>
public sealed class ProductionHidScanner : IDisposable
{
    private const int WmInput = 0xFF;
    private const int WmDeviceChange = 0xFE;
    private const uint RidInput = 0x10000003;
    private const uint RidiName = 0x20000007;
    private const uint KeyboardType = 1;
    private const string HoneywellVid = "VID_0C2E";
    private readonly SerialScannerWorkbenchViewModel _scanner;
    private readonly Dictionary<IntPtr, string> _devices = new();
    private readonly Dictionary<IntPtr, HidBarcodeFrameAssembler> _frames = new();
    private readonly ProductionKeyboardWedgeCapture _keyboardFallback = new();
    private readonly HashSet<Window> _keyboardWindows = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "scanner-hid.json");
    private HwndSource? _windowSource;
    private string? _savedDevice;
    private string? _activeDevice;
    private bool _pairing;
    private bool _disposed;
    private DateTimeOffset _lastScannerKeyAt = DateTimeOffset.MinValue;
    private sealed record Binding(string DevicePath);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawRegistration
    {
        public ushort Page;
        public ushort Usage;
        public uint Flags;
        public IntPtr Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDevice
    {
        public IntPtr Handle;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard
    {
        public ushort MakeCode;
        public ushort Flags;
        public ushort Reserved;
        public ushort Key;
        public uint Message;
        public uint Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterRawInputDevices(
        [In] RawRegistration[] devices, uint count, uint entrySize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(
        [Out] RawDevice[]? list, ref uint count, uint entrySize);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(
        IntPtr device, uint command, StringBuilder? name, ref uint count);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(
        IntPtr input, uint command, IntPtr buffer, ref uint size, uint headerSize);

    public ProductionHidScanner(SerialScannerWorkbenchViewModel scanner)
    {
        _scanner = scanner;
        _scanner.BindHidScannerAction = BeginPairing;
        try
        {
            if (File.Exists(SettingsPath))
                _savedDevice = JsonSerializer.Deserialize<Binding>(
                    File.ReadAllText(SettingsPath))?.DevicePath.ToUpperInvariant();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _scanner.ReportHidError("读取已绑定扫码枪失败：" + ex.Message);
        }
        _timer.Tick += (_, _) =>
        {
            FlushFrames();
            FlushKeyboardFallback();
        };
    }

    public void Attach(Window window)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AttachKeyboardInputWindow(window);
        _timer.Start();
        if (_windowSource is not null) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        _windowSource = HwndSource.FromHwnd(hwnd);
        if (_windowSource is null)
        {
            _scanner.ReportHidError("HID 监听不可用；仍可使用 USB 键盘扫码。");
            return;
        }
        var registration = new[]
        {
            new RawRegistration { Page = 1, Usage = 6,
                Flags = 0x100 | 0x2000, Window = hwnd }
        };
        if (!RegisterRawInputDevices(registration, 1,
                (uint)Marshal.SizeOf<RawRegistration>()))
        {
            _windowSource = null;
            _scanner.ReportHidError("HID 设备监听未启动（Windows " +
                Marshal.GetLastWin32Error() + "）；可直接用 USB 键盘扫码。");
            return;
        }
        _windowSource.AddHook(WindowHook);
        InputManager.Current.PreProcessInput += SuppressLegacyScannerKeys;
        try { DiscoverDevices(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _scanner.ReportHidError("HID 设备枚举失败：" + error.Message +
                "；仍可使用 USB 键盘扫码。");
        }
    }

    /// <summary>Register keyboard-wedge fallback also in the separate scanner
    /// settings window. Raw Input remains the primary device-specific path.</summary>
    public void AttachKeyboardInputWindow(Window window)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_keyboardWindows.Add(window)) return;
        window.PreviewTextInput += CaptureKeyboardText;
        window.PreviewKeyDown += CaptureKeyboardTerminator;
        window.Closed += KeyboardWindowClosed;
    }

    private void KeyboardWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not Window window || !_keyboardWindows.Remove(window)) return;
        window.PreviewTextInput -= CaptureKeyboardText;
        window.PreviewKeyDown -= CaptureKeyboardTerminator;
        window.Closed -= KeyboardWindowClosed;
        _keyboardFallback.Clear();
    }

    private static bool IsEditingControl() =>
        Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false } or
            PasswordBox or ComboBox { IsEditable: true };

    private bool IgnoreKeyboardFallback()
    {
        if (_scanner.IsHidConnected || IsEditingControl() ||
            DateTimeOffset.UtcNow - _lastScannerKeyAt < TimeSpan.FromMilliseconds(250))
        {
            _keyboardFallback.Clear();
            return true;
        }
        return false;
    }

    private void CaptureKeyboardText(object sender, TextCompositionEventArgs e)
    {
        if (_disposed || e.Handled || IgnoreKeyboardFallback()) return;
        _keyboardFallback.PushText(e.Text, DateTimeOffset.UtcNow);
    }

    private void CaptureKeyboardTerminator(object sender, KeyEventArgs e)
    {
        if (_disposed || e.Handled || IgnoreKeyboardFallback()) return;
        if (e.Key is Key.Return or Key.Tab)
        {
            var hadScanCandidate = _keyboardFallback.PendingLength >= 6;
            var barcode = _keyboardFallback.Terminate(DateTimeOffset.UtcNow);
            if (barcode is not null)
                AcceptKeyboardFallback(barcode);
            // A scanner suffix must never click the focused START button.
            if (hadScanCandidate) e.Handled = true;
        }
        else if (e.Key is Key.Back or Key.Escape or Key.Delete ||
            Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ||
            Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            _keyboardFallback.Clear();
    }

    private void FlushKeyboardFallback()
    {
        if (_disposed || IgnoreKeyboardFallback()) return;
        var barcode = _keyboardFallback.Flush(DateTimeOffset.UtcNow);
        if (barcode is not null) AcceptKeyboardFallback(barcode);
    }

    private void AcceptKeyboardFallback(string barcode)
    {
        _pairing = false;
        _scanner.SubmitKeyboardBarcode(barcode);
        if (_windowSource is null || _activeDevice is null)
            _scanner.SetHidAvailability(_activeDevice,
                "USB 键盘扫码已接收，无需选择 COM 端口。");
    }

    public void BeginPairing()
    {
        if (_windowSource is null)
        {
            _scanner.ReportHidError("HID 监听尚未启动；USB 键盘模式可直接扫码。");
            return;
        }
        _pairing = true;
        _frames.Clear();
        _scanner.SetHidAvailability(_activeDevice,
            "识别中：请用扫码枪扫一次编号（不需要点击输入框）。");
    }

    private IntPtr WindowHook(IntPtr hwnd, int msg, IntPtr wp,
        IntPtr lp, ref bool handled)
    {
        try
        {
            if (msg == WmDeviceChange) DiscoverDevices();
            else if (msg == WmInput) ReceiveInput(lp);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _scanner.ReportHidError("HID 扫码读取失败：" + ex.Message);
        }
        // 保留 Windows 常规键盘输入，不劫持系统按键。
        return IntPtr.Zero;
    }

    private void SuppressLegacyScannerKeys(object? sender, PreProcessInputEventArgs e)
    {
        // HID 键盘接口也会产生 WPF 传统按键事件；扫码尾部的 Enter
        // 不能误触发当前焦点上的“开始检测”或“识别扫码枪”等按钮。
        if (e.StagingItem.Input is KeyEventArgs key &&
            DateTimeOffset.UtcNow - _lastScannerKeyAt < TimeSpan.FromMilliseconds(250))
            key.Handled = true;
    }

    private void DiscoverDevices()
    {
        uint count = 0;
        var size = (uint)Marshal.SizeOf<RawDevice>();
        if (GetRawInputDeviceList(null, ref count, size) == uint.MaxValue)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法查询 HID 设备");
        var devices = new RawDevice[checked((int)count)];
        if (count > 0 && GetRawInputDeviceList(devices, ref count, size) == uint.MaxValue)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法枚举 HID 设备");
        _devices.Clear();
        foreach (var device in devices)
        {
            if (device.Type != KeyboardType) continue;
            uint chars = 0;
            _ = GetRawInputDeviceInfo(device.Handle, RidiName, null, ref chars);
            if (chars is 0 or > 2048) continue;
            var name = new StringBuilder((int)chars + 1);
            if (GetRawInputDeviceInfo(device.Handle, RidiName, name, ref chars) == uint.MaxValue)
                continue;
            _devices[device.Handle] = name.ToString().ToUpperInvariant();
        }
        foreach (var stale in _frames.Keys.Where(x => !_devices.ContainsKey(x)).ToArray())
            _frames.Remove(stale);

        var bound = _savedDevice is null ? null :
            _devices.Values.FirstOrDefault(x => x == _savedDevice);
        var vendor = _devices.Values.Where(x => x.Contains(HoneywellVid))
            .Distinct(StringComparer.Ordinal).ToArray();
        _activeDevice = bound ?? (vendor.Length == 1 ? vendor[0] : null);
        _scanner.SetHidAvailability(_activeDevice, _activeDevice is not null
            ? "USB HID 扫码枪已识别 · " + DeviceLabel(_activeDevice)
            : _devices.Values.Any(IsPhysicalUsb)
                ? "检测到 USB 输入设备；点击“识别扫码枪”并扫一次完成绑定。"
                : "未检测到 USB HID 扫码设备。");
    }

    private static bool IsPhysicalUsb(string name) =>
        name.Contains("VID_", StringComparison.OrdinalIgnoreCase) &&
        name.Contains("PID_", StringComparison.OrdinalIgnoreCase);

    private static string DeviceLabel(string name)
    {
        var index = name.IndexOf("VID_", StringComparison.Ordinal);
        return index < 0 ? "已绑定设备" :
            name.Substring(index, Math.Min(17, name.Length - index)).Replace('&', ' ');
    }

    private void ReceiveInput(IntPtr message)
    {
        uint bytes = 0;
        var headerSize = (uint)Marshal.SizeOf<RawHeader>();
        if (GetRawInputData(message, RidInput, IntPtr.Zero, ref bytes,
                headerSize) == uint.MaxValue ||
            bytes < headerSize + (uint)Marshal.SizeOf<RawKeyboard>() ||
            bytes > 65536) return;
        var memory = Marshal.AllocHGlobal((int)bytes);
        try
        {
            if (GetRawInputData(message, RidInput, memory, ref bytes,
                    headerSize) == uint.MaxValue) return;
            var header = Marshal.PtrToStructure<RawHeader>(memory);
            if (header.Type != KeyboardType) return;
            if (!_devices.TryGetValue(header.Device, out var device))
            {
                // 热插拔时设备到达的先后顺序不保证先收到 DEVICE_CHANGE。
                DiscoverDevices();
                if (!_devices.TryGetValue(header.Device, out device)) return;
            }
            var key = Marshal.PtrToStructure<RawKeyboard>(
                IntPtr.Add(memory, (int)headerSize));
            // 原始证据不能被“猜测中的扫码枪 VID”或旧设备绑定过滤。
            if ((key.Flags & 1) == 0)
                _scanner.ObserveHidInput(device, "Raw Input VK=" +
                    key.Key.ToString("X2"));
            if (!_pairing && _scanner.IsHidConnected && device != _activeDevice)
                return;
            if (_pairing && !IsPhysicalUsb(device)) return;
            if (_pairing || device == _activeDevice)
                _lastScannerKeyAt = DateTimeOffset.UtcNow;
            if (!_frames.TryGetValue(header.Device, out var frame))
            {
                frame = new HidBarcodeFrameAssembler();
                _frames.Add(header.Device, frame);
            }
            var began = frame.Started;
            var now = DateTimeOffset.UtcNow;
            var barcode = frame.Push(key.Key, (key.Flags & 1) != 0, now);
            // 首次自动发现时，只有明显的高速按键串才临时拦截 WPF Enter。
            if (_activeDevice is null && IsPhysicalUsb(device) &&
                frame.PendingLength >= 5 && frame.Started is { } first &&
                now - first <= TimeSpan.FromMilliseconds(400))
                _lastScannerKeyAt = now;
            if (barcode is not null) AcceptFrame(device, barcode, began);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private void FlushFrames()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (handle, frame) in _frames.ToArray())
        {
            var began = frame.Started;
            var barcode = frame.Flush(now);
            if (barcode is not null && _devices.TryGetValue(handle, out var device))
                AcceptFrame(device, barcode, began);
        }
    }

    private void AcceptFrame(string device, string barcode, DateTimeOffset? began)
    {
        if (barcode.Length == 0 || barcode.Length > 512 ||
            barcode.Any(char.IsControl))
            return;

        var autoLearn = !_pairing &&
            (_activeDevice is null ||
             (!_scanner.IsHidConnected && device != _activeDevice)) &&
            IsPhysicalUsb(device) &&
            HidScannerRecognition.LooksLikeFastScan(barcode, began,
                DateTimeOffset.UtcNow);
        var manualLearn = _pairing && IsPhysicalUsb(device) &&
            barcode.Length >= 6 && began is { } first &&
            DateTimeOffset.UtcNow - first <= TimeSpan.FromSeconds(3);
        if (autoLearn || manualLearn)
        {
            if (!BindDevice(device)) return;
            _pairing = false;
            _frames.Clear();
            _scanner.SetHidAvailability(device,
                "USB HID 扫码枪已识别并绑定 · " + DeviceLabel(device));
        }

        if (device != _activeDevice)
        {
            // 不丢弃未绑定来源的真实观测，但它不能激活 ECU 检测。
            _scanner.ObserveUnboundHidFrame(barcode, device);
            return;
        }
        _scanner.AcceptHidBarcode(barcode, device);
    }

    private bool BindDevice(string device)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var tmp = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp,
                    JsonSerializer.Serialize(new Binding(device)));
                File.Move(tmp, SettingsPath, true);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _scanner.ReportHidError("已识别扫码来源，但保存设备绑定失败：" + ex.Message);
            return false;
        }

        _savedDevice = device;
        _activeDevice = device;
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        foreach (var window in _keyboardWindows.ToArray()) KeyboardWindowClosed(window, EventArgs.Empty);
        _keyboardFallback.Clear();
        InputManager.Current.PreProcessInput -= SuppressLegacyScannerKeys;
        _windowSource?.RemoveHook(WindowHook);
        _windowSource = null;
        _frames.Clear();
        _scanner.BindHidScannerAction = null;
        _scanner.SetHidAvailability(null, "HID 扫码接收已关闭");
    }
}
