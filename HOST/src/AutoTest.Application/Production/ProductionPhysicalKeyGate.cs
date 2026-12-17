using System.IO;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Devices.Usb;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Hardware;

/// <summary>
/// Three independent production inputs: KEY1 green START/RESUME,
/// KEY2 yellow PAUSE and KEY3 red STOP. These are unrelated to KEY_SIM.
/// The MCU reports debounced GPIO edges. The resting level is inferred
/// from a stable station snapshot; the host assumes no fixed polarity.
/// Red STOP is not an independent hardware emergency-stop circuit.
/// </summary>
public sealed class ProductionPhysicalKeyGate : IDisposable
{
    private readonly HardwareConnectionService _hardware;
    private readonly Action<string, byte?> _requestStop;
    private readonly Action _requestPause;
    private readonly Action _requestResume;
    private readonly byte _startKey, _pauseKey, _stopKey;
    private readonly long _stationEpoch;
    private readonly object _sync = new();
    private readonly TaskCompletionSource<bool> _start =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<ExternalKeyInputEvent> _receivedDuringSnapshot = new();
    private ushort _sequence;
    private bool _snapshotOverflow;
    private byte _startBaseline, _pauseBaseline, _stopBaseline;
    private bool _armed, _waiting, _runAccepted, _failed, _disposed;

    public ProductionPhysicalKeyGate(HardwareConnectionService hardware,
        string startInput, string pauseInput, string stopInput,
        long stationEpoch, Action<string, byte?> requestStop,
        Action requestPause, Action requestResume)
    {
        _hardware = hardware ?? throw new ArgumentNullException(nameof(hardware));
        _requestStop = requestStop ?? throw new ArgumentNullException(nameof(requestStop));
        _requestPause = requestPause ?? throw new ArgumentNullException(nameof(requestPause));
        _requestResume = requestResume ?? throw new ArgumentNullException(nameof(requestResume));
        _stationEpoch = stationEpoch > 0 ? stationEpoch :
            throw new InvalidOperationException("未建立主控实体按键的有效 USB 会话。");
        // One confirmed physical order is used for this station's inputs.
        _startKey = ParseInput(startInput);
        _pauseKey = ParseInput(pauseInput);
        _stopKey = ParseInput(stopInput);
        if (_startKey != 1 || _pauseKey != 2 || _stopKey != 3)
            throw new InvalidDataException(
                "本工位实体按键固定为 KEY1 绿色开始、KEY2 黄色暂停、KEY3 红色中止。");
    }

    public static byte ParseInput(string name) => name switch
    {
        "MCU:KEY1" => 1,
        "MCU:KEY2" => 2,
        "MCU:KEY3" => 3,
        _ => throw new InvalidDataException("当前工位实体按键必须为 KEY1、KEY2、KEY3。")
    };

    public bool HasPhysicalStart => true; // A real MCU KEY1 input is required.

    // Software START may arrive while the initial two real GPIO snapshots
    // are in flight. An unarmed gate must NEVER be transferred to an active
    // inspection; the run can arm a fresh observer before station actuation.
    public bool IsReadyForRun
    {
        get
        {
            lock (_sync)
                return _armed && !_failed && !_disposed &&
                    _hardware.IsConnected &&
                    _hardware.CurrentStationEpoch == _stationEpoch;
        }
    }

    public async Task ArmAsync(CancellationToken ct)
    {
        _hardware.ExternalKeyObserved += OnObserved;
        _hardware.ConnectionChanged += OnConnectionChanged;
        try
        {
            var first = await _hardware.ReadExternalKeyInputsAsync(ct);
            await Task.Delay(80, ct);
            var snapshot = await _hardware.ReadExternalKeyInputsAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (first.Levels != snapshot.Levels || first.Sequence != snapshot.Sequence)
                throw new IOException("实体按键采集期间发生变化；松开全部按钮后重新扫码。");
            string? abort = null;
            byte? stopLevel = null;
            lock (_sync)
            {
                if (_disposed || !_hardware.IsConnected ||
                    _hardware.CurrentStationEpoch != _stationEpoch)
                    throw new IOException("实体按键 USB 会话已切换。");
                if (_snapshotOverflow)
                    throw new IOException("实体按键初始化期间事件过多，拒绝继续。");
                _sequence = snapshot.Sequence;
                _startBaseline = Level(snapshot.Levels, _startKey);
                _pauseBaseline = Level(snapshot.Levels, _pauseKey);
                _stopBaseline = Level(snapshot.Levels, _stopKey);
                // The second snapshot is the freshness boundary. Any buffered
                // event with a later sequence is already a valid START candidate.
                _waiting = true;
                _armed = true;
                foreach (var evt in _receivedDuringSnapshot)
                {
                    var action = ProcessLocked(evt);
                    if (abort is null && action.Stop is not null)
                    {
                        abort = action.Stop;
                        stopLevel = action.StopLevel;
                    }
                }
                _receivedDuringSnapshot.Clear();
            }
            if (abort is not null) _requestStop(abort, stopLevel);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static byte Level(byte mask, byte key) =>
        key == 0 ? (byte)0 : (byte)((mask >> (key - 1)) & 1);

    public async Task WaitForStartAsync(CancellationToken ct)
    {
        lock (_sync)
        {
            if (!_armed || _disposed || _failed ||
                _hardware.CurrentStationEpoch != _stationEpoch)
                throw new IOException("实体 START 输入不可用。");
            // ArmAsync already entered the waiting state atomically.
            // Do not reset it: an immediately following press may have
            // completed _start before this continuation resumes.
        }
        await _start.Task.WaitAsync(ct);
    }

    /// <summary>After an accepted SOFTWARE or physical START the same live
    /// input observer remains available for pause/resume/red STOP.</summary>
    public void MarkRunAccepted()
    {
        lock (_sync)
        {
            if (_disposed || !_armed || _failed ||
                !_hardware.IsConnected ||
                _hardware.CurrentStationEpoch != _stationEpoch)
                throw new IOException("实体 KEY 会话不可用或 USB 已切换，不得继承按键事件。");
            _runAccepted = true;
            _waiting = false;
        }
    }

    private void OnConnectionChanged(long observedEpoch)
    {
        if (observedEpoch == _stationEpoch) return;
        bool wasAccepted;
        lock (_sync)
        {
            if (_disposed || _failed) return;
            _failed = true;
            wasAccepted = _runAccepted;
            // A physical START pending on a disconnected MCU must finish as
            // an explicit failure, not wait forever for a different reader's
            // GPIO sequence or silently inherit its baseline.
            _start.TrySetException(new IOException(
                "实体按键 USB 会话已断开或更换；本台必须重新扫码并读取按键状态。"));
        }
        if (wasAccepted)
            _requestStop(
                "实体按键所属 USB 主控已断开或更换，当前检测必须中止并受控收尾。",
                null);
    }

    private void OnObserved(ExternalKeyInputEvent evt)
    {
        (string? Stop, bool Pause, bool Resume, byte? StopLevel) action;
        lock (_sync)
        {
            if (_disposed || _failed ||
                _hardware.CurrentStationEpoch != _stationEpoch) return;
            if (!_armed)
            {
                if (_receivedDuringSnapshot.Count >= 128) _snapshotOverflow = true;
                else _receivedDuringSnapshot.Add(evt);
                return;
            }
            action = ProcessLocked(evt);
        }
        if (action.Stop is not null) _requestStop(action.Stop, action.StopLevel);
        else if (action.Pause) _requestPause();
        else if (action.Resume) _requestResume();
    }

    private (string? Stop, bool Pause, bool Resume, byte? StopLevel) ProcessLocked(ExternalKeyInputEvent evt)
    {
        var forward = unchecked((ushort)(evt.Sequence - _sequence));
        if (forward == 0 || forward >= 0x8000) return default;
        _sequence = evt.Sequence;
        if (forward > 1)
        {
            _failed = true;
            const string reason = "实体按键事件序号跳跃，无法证明红色停止未丢失；中止当前检测。";
            _start.TrySetException(new IOException(reason));
            return (reason, false, false, null);
        }
        // STOP acts on a fresh press edge, without waiting for its release.
        if (_stopKey != 0 && evt.Key == _stopKey && evt.Level != _stopBaseline)
        {
            _failed = true;
            _start.TrySetCanceled();
            return ("红色实体键已按下：请求立即中止 FLASH/TEST 并受控收尾。", false, false, evt.Level);
        }
        if (_pauseKey != 0 && evt.Key == _pauseKey &&
            evt.Level != _pauseBaseline && _runAccepted)
            return (null, true, false, null);
        // Green START/RESUME uses the same fresh press edge as PAUSE/STOP.
        // Never wait for release; the MCU has already debounced this edge.
        if (evt.Key == _startKey && evt.Level != _startBaseline)
        {
            if (_waiting)
            {
                _waiting = false;
                _runAccepted = true;
                _start.TrySetResult(true);
            }
            else if (_runAccepted)
            {
                return (null, false, true, null);
            }
        }
        return default;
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
        _hardware.ConnectionChanged -= OnConnectionChanged;
    }
}
