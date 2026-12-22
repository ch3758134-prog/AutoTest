using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using AutoTest.Application.Production;

namespace AutoTest.Desktop.Shell;

/// <summary>将实体 HID 键盘类扫描枪按键组合为条码；不依赖窗口焦点。</summary>
public sealed class HidBarcodeFrameAssembler
{
    private readonly StringBuilder _text = new();
    private DateTimeOffset? _last;
    public DateTimeOffset? StartedAt { get; private set; }
    private bool _shift;
    private bool _ctrl;
    private bool _alt;
    private bool _discardFrame;
    private string? _rejection;

    public int PendingLength => _text.Length;
    public string PendingText => _text.ToString();

    // A rejected frame is an observation, not a candidate barcode.
    public string? TakeRejection()
    {
        var reason = _rejection;
        _rejection = null;
        return reason;
    }

    private void RejectFrame(string reason, DateTimeOffset time)
    {
        _text.Clear();
        StartedAt = null;
        _discardFrame = true;
        _last = time;
        _rejection = reason;
    }

    public string? Push(ushort key, bool released, DateTimeOffset time)
    {
        // Clear a stale frame BEFORE modifier handling: a new shifted
        // uppercase first character must not lose its freshly pressed Shift.
        if (_last is { } last && time - last > TimeSpan.FromSeconds(2))
        {
            if (_text.Length > 0) _rejection = "HID_FRAME_GAP";
            Clear();
        }
        if (key is 0x10 or 0xA0 or 0xA1) { _shift = !released; return null; }
        if (key is 0x11 or 0xA2 or 0xA3) { _ctrl = !released; return null; }
        if (key is 0x12 or 0xA4 or 0xA5) { _alt = !released; return null; }
        if (released) return null;
        // A malformed scanner frame must be discarded WHOLE. Restarting
        // inside it would let its final bytes masquerade as another ECU.
        if (_discardFrame)
        {
            if (key is 0x0D or 0x09) Clear();
            else _last = time;
            return null;
        }
        // Enter/Tab only terminates a non-stale frame. The time gap was
        // already checked before handling this key or its modifier state.
        if (key is 0x0D or 0x09)
        {
            if ((_ctrl || _alt) && _text.Length > 0)
            {
                _rejection = "HID_FRAME_MODIFIED";
                Clear();
                return null;
            }
            return Finish();
        }
        if (_ctrl || _alt)
        {
            if (_text.Length > 0) RejectFrame("HID_FRAME_MODIFIED", time);
            return null;
        }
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
        if (character is null)
        {
            // Ignore idle keyboard events, but never silently remove an
            // unsupported key in the middle of a barcode.
            if (_text.Length > 0) RejectFrame("HID_FRAME_UNSUPPORTED_KEY", time);
            return null;
        }
        if (_text.Length == 512)
        {
            RejectFrame("HID_FRAME_TOO_LONG", time);
            return null;
        }
        StartedAt ??= time;
        _last = time;
        _text.Append(character.Value);
        return null;
    }

    public string? Flush(DateTimeOffset time)
    {
        if (_discardFrame)
        {
            // Ordinary inter-character idle cannot rehabilitate a malformed
            // frame; require terminator or a fresh 2s boundary.
            if (_last is { } last &&
                time - last >= TimeSpan.FromSeconds(2)) Clear();
            return null;
        }
        return _last is { } seen &&
            time - seen >= TimeSpan.FromMilliseconds(450)
                ? Finish() : null;
    }

    private string? Finish()
    {
        var value = _text.Length == 0 ? null : _text.ToString();
        Clear();
        return value;
    }

    private void Clear()
    {
        _text.Clear();
        _last = null;
        StartedAt = null;
        // Incomplete HID frames may lose a modifier key-up notification.
        // No modifier from a prior barcode can change the next ECU identity.
        _shift = false;
        _ctrl = false;
        _alt = false;
        _discardFrame = false;
    }
}

/// <summary>
/// Windows Raw Input 生产扫码。接受来自当前真实 USB VID/PID
/// 键盘接口及其本次 Raw Input 句柄的完整输入，不接受普通 WPF 注入文本。
/// USB HID 只能证明输入来自这台外设，不能单凭 VID/PID 证明它是特定品牌
/// 扫码枪；工程匹配与物理 START 仍是独立的授权关口。
/// 不改变主控 USB/CAN、夹具或 TEST 执行逻辑。
/// </summary>
public sealed class ProductionHidScanner : IDisposable
{
    private const int WmInput = 0xFF;
    private const int WmDeviceChange = 0xFE;
    private const uint RidInput = 0x10000003;
    private const uint RidiName = 0x20000007;
    private const uint KeyboardType = 1;
    private readonly SerialScannerWorkbenchViewModel _scanner;
    private readonly Func<bool> _captureEnabled;
    private readonly Dictionary<IntPtr, string> _devices = new();
    private readonly Dictionary<IntPtr, HidBarcodeFrameAssembler> _frames = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private HwndSource? _windowSource;
    private string? _activeDevice;
    // The Windows Raw Input handle, not just the PnP path, pins the
    // currently observed scanner connection. Replugging the same physical
    // scanner invalidates the prior DUT until it is scanned again.
    private IntPtr _activeHandle;
    private bool _disposed;
    private DateTimeOffset _lastScannerKeyAt = DateTimeOffset.MinValue;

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

    public ProductionHidScanner(SerialScannerWorkbenchViewModel scanner,
        Func<bool>? captureEnabled = null)
    {
        _scanner = scanner;
        _captureEnabled = captureEnabled ?? (() => true);
        _scanner.PropertyChanged += ScannerPropertyChanged;
        _timer.Tick += (_, _) => FlushFrames();
    }

    private void ScannerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SerialScannerWorkbenchViewModel.BoundHidPath)) return;
        _frames.Clear();
        _activeDevice = null;
        _activeHandle = IntPtr.Zero;
        _lastScannerKeyAt = DateTimeOffset.MinValue;
    }

    public void Attach(Window window)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_windowSource is not null) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        _windowSource = HwndSource.FromHwnd(hwnd) ??
            throw new InvalidOperationException("生产窗口没有有效的消息句柄。");
        var registration = new[]
        {
            new RawRegistration { Page = 1, Usage = 6,
                Flags = 0x100 | 0x2000, Window = hwnd }
        };
        if (!RegisterRawInputDevices(registration, 1,
                (uint)Marshal.SizeOf<RawRegistration>()))
        {
            _windowSource = null;
            throw new Win32Exception(Marshal.GetLastWin32Error(), "注册扫码枪 HID 监听失败");
        }
        _windowSource.AddHook(WindowHook);
        InputManager.Current.PreProcessInput += SuppressLegacyScannerKeys;
        _timer.Start();
        DiscoverDevices();
    }

    private IntPtr WindowHook(IntPtr hwnd, int msg, IntPtr wp,
        IntPtr lp, ref bool handled)
    {
        try
        {
            if (msg == WmDeviceChange)
            {
                // GIDC_REMOVAL carries the actual retired Raw Input handle.
                // Process it even if enumeration already sees a replugged
                // device with the same PnP path (or a reused handle).
                if (wp.ToInt64() == 2) ForgetRemovedDevice(lp);
                DiscoverDevices();
            }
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
            key.Key is Key.Return or Key.Tab &&
            DateTimeOffset.UtcNow - _lastScannerKeyAt < TimeSpan.FromMilliseconds(250))
            key.Handled = true;
    }

    private void ForgetRemovedDevice(IntPtr handle)
    {
        _frames.Remove(handle);
        _devices.Remove(handle);
        if (_activeHandle != handle || handle == IntPtr.Zero) return;
        _activeDevice = null;
        _activeHandle = IntPtr.Zero;
        _lastScannerKeyAt = DateTimeOffset.MinValue;
        _scanner.SetHidAvailability(null, "USB 扫码连接已断开，请重新扫码。");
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
        var previousDevices = new Dictionary<IntPtr, string>(_devices);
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
        _scanner.UpdateAvailableHidDevices(_devices.Values);
        foreach (var stale in _frames.Keys.Where(handle =>
                     !_devices.TryGetValue(handle, out var currentPath) ||
                     !previousDevices.TryGetValue(handle, out var previousPath) ||
                     !string.Equals(previousPath, currentPath, StringComparison.Ordinal))
                 .ToArray())
            _frames.Remove(stale);

        if (_activeDevice is not null && _activeHandle != IntPtr.Zero &&
            _devices.TryGetValue(_activeHandle, out var stillConnected) &&
            string.Equals(stillConnected, _activeDevice, StringComparison.Ordinal))
            return;

        _activeDevice = null;
        _activeHandle = IntPtr.Zero;
        _lastScannerKeyAt = DateTimeOffset.MinValue;
        _scanner.SetHidAvailability(null, _devices.Values.Any(IsPhysicalUsb)
            ? "USB 输入设备已就绪，请直接扫码。"
            : "等待 USB 扫码枪连接。");
    }

    private static bool IsPhysicalUsb(string name) =>
        name.Contains("VID_", StringComparison.OrdinalIgnoreCase) &&
        name.Contains("PID_", StringComparison.OrdinalIgnoreCase);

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
            var copied = GetRawInputData(message, RidInput, memory, ref bytes, headerSize);
            if (copied == uint.MaxValue ||
                copied < headerSize + (uint)Marshal.SizeOf<RawKeyboard>()) return;
            var header = Marshal.PtrToStructure<RawHeader>(memory);
            if (header.Type != KeyboardType) return;
            if (!_devices.TryGetValue(header.Device, out var device))
            {
                // 热插拔时设备到达的先后顺序不保证先收到 DEVICE_CHANGE。
                DiscoverDevices();
                if (!_devices.TryGetValue(header.Device, out device)) return;
            }
            // A reused PnP path with a different Raw Input handle is a new
            // connection. Revoke the retired session before its first byte.
            if (_activeHandle != IntPtr.Zero && _activeHandle != header.Device &&
                ProductionScanSourcePolicy.IsBoundHidDevice(device, _scanner.BoundHidPath))
            {
                _activeHandle = IntPtr.Zero;
                _activeDevice = null;
                _scanner.SetHidAvailability(null, "USB 扫码连接已更新，请重新扫码。");
            }
            var key = Marshal.PtrToStructure<RawKeyboard>(
                IntPtr.Add(memory, (int)headerSize));
            if (!_captureEnabled())
            {
                _frames.Clear();
                return;
            }
            if ((key.Flags & 1) == 0)
                _scanner.ObserveHidInput(device, "Raw Input VK=" +
                    key.Key.ToString("X2"));
            if (!_frames.TryGetValue(header.Device, out var frame))
            {
                frame = new HidBarcodeFrameAssembler();
                _frames.Add(header.Device, frame);
            }
            var now = DateTimeOffset.UtcNow;
            var previousLength = frame.PendingLength;
            var barcode = frame.Push(key.Key, (key.Flags & 1) != 0, now);
            // Only the established reader may revoke its pending production
            // identity while a new frame is being assembled. Other keyboards
            // remain unbound until a complete physical frame is accepted.
            if (frame.PendingLength > previousLength &&
                header.Device == _activeHandle &&
                string.Equals(device, _activeDevice, StringComparison.Ordinal))
                _scanner.ObserveHidPartialFrame(frame.PendingText, device);
            // Only the active reader's malformed frame is meaningful here:
            // arbitrary USB keyboards may also produce Raw Input.
            if (frame.TakeRejection() is { } rejection &&
                header.Device == _activeHandle &&
                string.Equals(device, _activeDevice, StringComparison.Ordinal))
                _scanner.ReportRejectedBarcode(rejection);
            if (ProductionScanSourcePolicy.IsBoundHidDevice(device, _scanner.BoundHidPath) &&
                (device == _activeDevice || frame.PendingLength > 0))
                _lastScannerKeyAt = now;
            if (barcode is not null) AcceptFrame(header.Device, device, barcode);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private void FlushFrames()
    {
        if (!_captureEnabled())
        {
            _frames.Clear();
            return;
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var (handle, frame) in _frames.ToArray())
        {
            var barcode = frame.Flush(now);
            if (barcode is not null && _devices.TryGetValue(handle, out var device))
                AcceptFrame(handle, device, barcode);
        }
    }

    private void AcceptFrame(IntPtr handle, string device, string barcode)
    {
        if (barcode.Length == 0 || barcode.Length > 512 ||
            barcode.Any(char.IsControl))
            return;

        // Read actual USB-originated Raw Input. No device pairing,
        // filename write or length/speed heuristic may block a scan.
        if (!ProductionScanSourcePolicy.IsBoundHidDevice(device, _scanner.BoundHidPath))
        {
            _scanner.ObserveUnboundHidFrame(barcode, device);
            return;
        }
        if (!string.Equals(_activeDevice, device, StringComparison.Ordinal) ||
            _activeHandle != handle)
        {
            // A new Raw Input handle is a new device connection, even if
            // Windows reused the same PnP path string. Revoke a pending
            // START before publishing the first barcode of the new reader.
            if (_activeHandle != IntPtr.Zero && _activeHandle != handle)
                _scanner.SetHidAvailability(null, "USB 扫码连接已更新");
            _activeDevice = device;
            _activeHandle = handle;
            _scanner.SetHidAvailability(device, "USB 扫码已接收");
        }
        _lastScannerKeyAt = DateTimeOffset.UtcNow;
        _scanner.AcceptHidBarcode(barcode, device);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _scanner.PropertyChanged -= ScannerPropertyChanged;
        InputManager.Current.PreProcessInput -= SuppressLegacyScannerKeys;
        _windowSource?.RemoveHook(WindowHook);
        _windowSource = null;
        _frames.Clear();
        _activeDevice = null;
        _activeHandle = IntPtr.Zero;
        _scanner.SetHidAvailability(null, "HID 扫码接收已关闭");
    }
}
