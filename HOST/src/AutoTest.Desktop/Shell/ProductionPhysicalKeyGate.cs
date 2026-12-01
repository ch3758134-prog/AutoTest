using System.IO;
using AutoTest.Desktop.Hardware;
using AutoTest.Devices.Usb;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// A single physical station epoch and two explicitly commissioned main-controller
/// external inputs. KEY_SIM CAN frames never trigger this gate. START requires
/// a complete debounced off-baseline and return-to-baseline pulse observed AFTER
/// successful barcode/project matching and BEFORE clamp/IGN actuation.
/// STOP cancels as soon as a fresh edge is
/// observed. All signals remain subject to physical commissioning on the bench.
/// </summary>
internal sealed class ProductionPhysicalKeyGate : IDisposable
{
    private readonly HardwareConnectionService _hardware;
    private readonly Action<string> _requestStop;
    private readonly byte _startKey;
    private readonly byte _stopKey;
    private readonly long _stationEpoch;
    private readonly object _sync = new();
    private readonly TaskCompletionSource<bool> _start =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ushort _sequence;
    private readonly List<ExternalKeyInputEvent> _receivedDuringSnapshot = new();
    private bool _snapshotOverflow;
    private byte _startBaseline;
    private byte _stopBaseline;
    private bool _armed;
    private bool _waiting;
    private bool _pressed;
    private bool _disposed;

    public ProductionPhysicalKeyGate(HardwareConnectionService hardware,
        string startInput, string stopInput, long stationEpoch, Action<string> requestStop)
    {
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _requestStop = requestStop ?? throw new ArgumentNullException(nameof(requestStop));
        _stationEpoch = stationEpoch > 0 ? stationEpoch :
            throw new InvalidOperationException("未建立主控实体按键的有效 USB 会话。");
        _startKey = ParseInput(startInput);
        _stopKey = ParseInput(stopInput);
        if (_startKey != 0 && _startKey == _stopKey)
            throw new InvalidDataException("实体 START 与 STOP 不得绑定同一主控 KEY。");
    }

    internal static byte ParseInput(string name) => name switch
    {
        "NOT_WIRED" => 0,
        "MCU:KEY1" => 1,
        "MCU:KEY2" => 2,
        "MCU:KEY3" => 3,
        _ => throw new InvalidDataException(
            "实体按键必须是 MCU:KEY1/KEY2/KEY3，未接线选择 NOT_WIRED。")
    };

    public bool HasPhysicalStart => _startKey != 0;

    public async Task ArmAsync(CancellationToken ct)
    {
        _hardware.ExternalKeyObserved += OnObserved;
        try
        {
            // Read the MCU 0x45 sequence and debounced levels on this USB epoch.
            // Never infer a press from an uncalibrated absolute high/low level.
            var first = await _hardware.ReadExternalKeyInputsAsync(ct);
            await Task.Delay(80, ct);
            var snapshot = await _hardware.ReadExternalKeyInputsAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (snapshot.Levels != first.Levels ||
                snapshot.Sequence != first.Sequence)
                throw new IOException(
                    "读取工位 START/STOP 初始电平时发现按键变化；请松开实体按键后重新扫码。");
            string? abort = null;
            lock (_sync)
            {
                if (_disposed || !_hardware.IsConnected ||
                    _hardware.CurrentStationEpoch != _stationEpoch)
                    throw new IOException("实体按键快照期间 USB 主控会话已改变。");
                if (_snapshotOverflow)
                    throw new IOException("实体按键初始化期间事件过多，无法证明 STOP 未丢失。");
                _sequence = snapshot.Sequence;
                _startBaseline = _startKey == 0 ? (byte)0 :
                    (byte)((snapshot.Levels >> (_startKey - 1)) & 1);
                _stopBaseline = _stopKey == 0 ? (byte)0 :
                    (byte)((snapshot.Levels >> (_stopKey - 1)) & 1);
                _armed = true;
                // Drain in sequence order WHILE holding the lock: otherwise a
                // new IRQ could overtake a buffered STOP and hide it.
                foreach (var observed in _receivedDuringSnapshot)
                    abort ??= ProcessObservedLocked(observed);
                _receivedDuringSnapshot.Clear();
            }
            if (abort is not null) _requestStop(abort);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public async Task WaitForStartAsync(CancellationToken ct)
    {
        if (!HasPhysicalStart)
            throw new InvalidOperationException("工位未配置实体 START，请使用界面开始检测。");
        lock (_sync)
        {
            if (!_armed || _disposed || _hardware.CurrentStationEpoch != _stationEpoch)
                throw new IOException("未能确认真实实体 START 输入会话。");
            _waiting = true;
            _pressed = false;
        }
        await _start.Task.WaitAsync(ct);
    }

    private void OnObserved(ExternalKeyInputEvent evt)
    {
        string? abort;
        lock (_sync)
        {
            if (_disposed || _hardware.CurrentStationEpoch != _stationEpoch) return;
            if (!_armed)
            {
                if (_receivedDuringSnapshot.Count >= 128)
                    _snapshotOverflow = true;
                else _receivedDuringSnapshot.Add(evt);
                return;
            }
            abort = ProcessObservedLocked(evt);
        }
        if (abort is not null) _requestStop(abort);
    }

    private string? ProcessObservedLocked(ExternalKeyInputEvent evt)
    {
        var forward = unchecked((ushort)(evt.Sequence - _sequence));
        if (forward == 0 || forward >= 0x8000) return null;
        _sequence = evt.Sequence;
        if (forward > 1)
        {
            const string error = "实体按键事件序号跳跃；不能确认是否丢失 STOP，已中断当前 ECU 检测。";
            _start.TrySetException(new IOException(error));
            return error;
        }
        if (evt.Key == _stopKey && evt.Level != _stopBaseline)
        {
            _start.TrySetCanceled();
            return "已收到实体 STOP 按下事件；取消正在执行的 FLASH/TEST，ECU 状态需要按实际阶段核查。";
        }
        if (_waiting && evt.Key == _startKey)
        {
            if (evt.Level != _startBaseline)
                _pressed = true;
            else if (_pressed)
            {
                _pressed = false;
                _waiting = false;
                _start.TrySetResult(true);
            }
        }
        return null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _waiting = false;
        }
        _hardware.ExternalKeyObserved -= OnObserved;
    }
}
