using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using AutoTest.Contracts;
using AutoTest.Desktop.Diagnostics;
using AutoTest.Devices.Can;
using AutoTest.Testing.Runtime;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// View-only collection. A batch emits one WPF Reset, not a notification per
/// physical frame. This is never the TEST, FLASH or RECORD evidence store.
/// </summary>
public sealed class MonitorDisplayCollection<T> : ObservableCollection<T>
{
    public void AppendBatch(IReadOnlyList<T> rows, int limit)
    {
        if (rows.Count == 0) return;
        foreach (var row in rows) Items.Add(row);
        while (Items.Count > limit) Items.RemoveAt(0);
        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(
            NotifyCollectionChangedAction.Reset));
    }
}

public sealed partial class MainWindowViewModel
{
    // Display pressure NEVER changes USB reception, TEST sampling, CAN analysis,
    // physical frame-loss facts, or durable evidence/RECORD authorization.
    private const int PendingCanLimit = 768;
    private const int PendingDecodedLimit = 384;
    private const int CanPerTick = 48;
    private const int DecodedPerTick = 24;
    private readonly object _monitorDisplayGate = new();
    private readonly record struct CanDisplayEvent(CanObservation? Rx, CanFrame? TxAck);
    private readonly Queue<CanDisplayEvent> _pendingCanUi = new();
    // Coalesce every live ECU RX/TX-ACK by ID BEFORE the 48-frame raw trace
    // display throttle. This view must never display a stale DATA value just
    // because many frames of the same ID arrived in one 125-ms interval.
    private readonly Dictionary<(string Direction, bool Extended, uint Id),
        (CanDisplayEvent Latest, long Count)> _pendingCanIdUi = new();
    private readonly Dictionary<(string Port, string Direction, string Format, string Id),
        CanIdMonitorRow> _canIdIndex = new();
    private long _canIdObservationOrder;
    private readonly Queue<(string Name, TestSignalResult Result)> _pendingDecodedUi = new();
    private DispatcherTimer? _canUiTimer;
    private bool _canUiStopped;
    private long _displaySkippedCan;
    private long _displaySkippedDecoded;
    private DateTimeOffset _lastMonitorStatusUpdate;
    private string? _pendingHardwareStatusUi;
    private string _canMonitorDisplayStatus = "RX / TX-ACK · 显示最多每秒刷新 8 次";

    public string CanMonitorDisplayStatus
    {
        get => _canMonitorDisplayStatus;
        private set => SetProperty(ref _canMonitorDisplayStatus, value);
    }

    // TEST editor has a stable one-row-per-ID view, while the separate
    // specialist CAN tool continues to show the original timestamped trace.
    private string _canIdMonitorDisplayStatus = "按 ID 实时更新";
    public string CanIdMonitorDisplayStatus
    {
        get => _canIdMonitorDisplayStatus;
        private set => SetProperty(ref _canIdMonitorDisplayStatus, value);
    }
    // MCU statistics are read only on demand from 0x53/54/55; never
    // synthesized from the 0x40 USB TX-ACK stream.
    private bool _mcuMonitorRefreshing;
    private string _mcuBroadcastMonitorStatus = "主控周期：查询中";
    public string McuBroadcastMonitorStatus
    {
        get => _mcuBroadcastMonitorStatus;
        private set => SetProperty(ref _mcuBroadcastMonitorStatus, value);
    }

    private void ClearMcuIdMonitor()
    {
        foreach (var row in CanIdRecords.Where(x => x.Direction == "MCU").ToArray())
        {
            _canIdIndex.Remove((row.Port, row.Direction, row.Format, row.Id));
            CanIdRecords.Remove(row);
        }
    }

    /// <summary>Actual MCU autonomous table + scheduler return counters.
    /// The accepted count is NOT a bus TX-complete or ECU RX measurement.</summary>
    public async Task RefreshMcuBroadcastMonitorAsync()
    {
        if (_mcuMonitorRefreshing) return;
        _mcuMonitorRefreshing = true;
        try
        {
            if (!_hardware.IsConnected)
            {
                ClearMcuIdMonitor();
                McuBroadcastMonitorStatus = "主控未连接";
                return;
            }
            var board = await _hardware.ReadMcuBroadcastAsync();
            var present = new HashSet<(string Port, string Direction, string Format, string Id)>();
            for (var i = 0; i < board.Frames.Count; i++)
            {
                var frame = board.Frames[i];
                var counter = board.Counters[i];
                var sample = new CanMonitorRow(
                    DateTimeOffset.Now.ToString("HH:mm:ss.fff"),
                    StationCanWiring.DutDisplayName,
                    "0x" + frame.Id.ToString("X"),
                    frame.Extended ? "扩展" : "标准",
                    (byte)frame.Data.Length,
                    string.Join(" ", frame.Data.Select(x => x.ToString("X2"))),
                    0, "MCU");
                var key = (sample.Port, sample.Direction, sample.Format, sample.Id);
                present.Add(key);
                var order = ++_canIdObservationOrder;
                if (_canIdIndex.TryGetValue(key, out var existing))
                    existing.UpdateMcuCounter(sample, order, counter.Accepted, frame.PeriodMs);
                else
                {
                    var row = new CanIdMonitorRow(sample, order, counter.Accepted);
                    row.UpdateMcuCounter(sample, order, counter.Accepted, frame.PeriodMs);
                    _canIdIndex.Add(key, row);
                    var position = 0;
                    while (position < CanIdRecords.Count &&
                        CompareCanIdentity(CanIdRecords[position], row) < 0)
                        position++;
                    CanIdRecords.Insert(position, row);
                }
            }
            foreach (var stale in CanIdRecords.Where(x => x.Direction == "MCU" &&
                !present.Contains((x.Port, x.Direction, x.Format, x.Id))).ToArray())
            {
                _canIdIndex.Remove((stale.Port, stale.Direction, stale.Format, stale.Id));
                CanIdRecords.Remove(stale);
            }
            var busy = board.Counters.Aggregate(0UL, (sum, c) => sum + c.Busy);
            var errors = board.Counters.Aggregate(0UL, (sum, c) => sum + c.Error);
            McuBroadcastMonitorStatus = board.Running
                ? "主控运行 " + board.Frames.Count + " 条 · BUSY " + busy +
                  " / 错误 " + errors
                : "主控周期未运行 · " + board.Frames.Count + " 条";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ClearMcuIdMonitor();
            McuBroadcastMonitorStatus = "主控周期状态不可用：" + ex.Message;
            UiExceptionReporter.Record("MCU broadcast monitor 0x53/54/55", ex);
        }
        finally { _mcuMonitorRefreshing = false; }
    }


    private void InitializeCanMonitorUi()
    {
        // Producers do O(1) bounded enqueue only. Hex conversion and WPF
        // projection happen after sampling on the UI dispatcher.
        _hardware.FrameObserved += observation =>
            QueueCanUi(new CanDisplayEvent(observation, null));
        _hardware.FrameTransmitAcknowledged += frame =>
            QueueCanUi(new CanDisplayEvent(null, frame));
        _liveSignals.SignalReceived += (name, value) =>
        {
            lock (_monitorDisplayGate)
            {
                if (_canUiStopped) return;
                if (_pendingDecodedUi.Count == PendingDecodedLimit)
                {
                    _pendingDecodedUi.Dequeue();
                    _displaySkippedDecoded++;
                }
                _pendingDecodedUi.Enqueue((name, value));
            }
        };
        _canUiTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(125)
        };
        _canUiTimer.Tick += (_, _) => FlushCanMonitorUi();
        _canUiTimer.Start();
    }

    private void QueueCanUi(CanDisplayEvent row)
    {
        lock (_monitorDisplayGate)
        {
            if (_canUiStopped) return;
            var frame = row.Rx?.Frame ?? row.TxAck;
            if (frame is not null && frame.Role == BusRole.DutCan)
            {
                var key = (row.Rx is not null ? "RX" : "TX-ACK",
                    frame.ExtendedId, frame.Id);
                if (_pendingCanIdUi.TryGetValue(key, out var previous))
                    _pendingCanIdUi[key] = (row, previous.Count + 1);
                else
                {
                    // Bound distinct IDs, not individual frames. Typical ECU
                    // traffic has tens of IDs, including at high frame rates.
                    if (_pendingCanIdUi.Count >= 512)
                        _pendingCanIdUi.Remove(_pendingCanIdUi.Keys.First());
                    _pendingCanIdUi[key] = (row, 1);
                }
            }
            if (_pendingCanUi.Count == PendingCanLimit)
            {
                _pendingCanUi.Dequeue();
                _displaySkippedCan++;
            }
            _pendingCanUi.Enqueue(row);
        }
    }

    private void FlushCanMonitorUi()
    {
        try
        {
            CanDisplayEvent[] canEvents;
            (CanDisplayEvent Latest, long Count)[] idEvents;
            (string Name, TestSignalResult Result)[] decodedEvents;
            string? pendingHardwareStatus;
            long skippedCan, skippedDecoded;
            lock (_monitorDisplayGate)
            {
                if (_canUiStopped) return;
                // Show the most recent frames instead of seconds-old backlog;
                // dropped monitor rows are NOT a claim of CAN hardware loss.
                while (_pendingCanUi.Count > CanPerTick)
                {
                    _pendingCanUi.Dequeue();
                    _displaySkippedCan++;
                }
                while (_pendingDecodedUi.Count > DecodedPerTick)
                {
                    _pendingDecodedUi.Dequeue();
                    _displaySkippedDecoded++;
                }
                canEvents = _pendingCanUi.ToArray();
                _pendingCanUi.Clear();
                idEvents = _pendingCanIdUi.Values.ToArray();
                _pendingCanIdUi.Clear();
                decodedEvents = _pendingDecodedUi.ToArray();
                _pendingDecodedUi.Clear();
                pendingHardwareStatus = _pendingHardwareStatusUi;
                _pendingHardwareStatusUi = null;
                skippedCan = _displaySkippedCan;
                skippedDecoded = _displaySkippedDecoded;
            }
            // DispatcherTimer owns this method: both WPF collections are
            // mutated only on the dispatcher, one Reset per nonempty batch.
            var rendered = canEvents.Select(ToMonitorRow).ToArray();
            CanRecords.AppendBatch(rendered, 500);
            foreach (var entry in idEvents)
                ApplyCanIdFrame(entry.Latest, entry.Count);
            DecodedCanRecords.AppendBatch(decodedEvents.Select(ToDecodedRow).ToArray(), 500);
            if (pendingHardwareStatus is not null)
            {
                HardwareStatus = pendingHardwareStatus;
                StatusMessage = pendingHardwareStatus;
            }
            var now = DateTimeOffset.UtcNow;
            if (now - _lastMonitorStatusUpdate >= TimeSpan.FromSeconds(1))
            {
                _lastMonitorStatusUpdate = now;
                CanMonitorDisplayStatus = skippedCan + skippedDecoded == 0
                    ? "RX / TX-ACK · 8 次/秒 · 最近 500 条"
                    : "显示限流：CAN " + skippedCan + " / DBC " + skippedDecoded +
                      " 条未入列表（不代表硬件丢帧）";
                CanIdMonitorDisplayStatus = CanIdRecords.Count +
                    " 个 ECU ID / 发送确认组合 · 实时 DATA";
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Stop only the defective WPF projection, not the USB/CAN worker.
            _canUiTimer?.Stop();
            UiExceptionReporter.Record("CAN monitor batch UI", error);
            StatusMessage = "CAN 监视刷新异常，显示已停止（不影响底层采集）：" +
                error.Message;
        }
    }

    private static int CompareCanIdentity(CanIdMonitorRow left, CanIdMonitorRow right)
    {
        var channel = string.Compare(left.Port, right.Port, StringComparison.Ordinal);
        if (channel != 0) return channel;
        var frameKind = string.Compare(left.Format, right.Format, StringComparison.Ordinal);
        if (frameKind != 0) return frameKind;
        // ID is a hex value. Sorting by numeric ID keeps rows stable in the
        // narrow TEST monitor even when data for several IDs arrives rapidly.
        var a = Convert.ToUInt32(left.Id[2..], 16);
        var b = Convert.ToUInt32(right.Id[2..], 16);
        var id = a.CompareTo(b);
        return id != 0 ? id :
            string.Compare(left.Direction, right.Direction, StringComparison.Ordinal);
    }

    private void ApplyCanIdFrame(CanDisplayEvent observed, long observations)
    {
        // Keep only actual ECU data (DLC bytes), not the eight-byte USB
        // padding or any decoded DBC value. TX-ACK is a separate display mode.
        var frame = ToMonitorRow(observed);
        var data = frame.Data;
        var spaced = string.Join(" ", Enumerable.Range(0, data.Length / 2)
            .Select(i => data.Substring(i * 2, 2)));
        frame = frame with { Data = spaced };
        var key = (frame.Port, frame.Direction, frame.Format, frame.Id);
        var order = ++_canIdObservationOrder;
        if (_canIdIndex.TryGetValue(key, out var existing))
        {
            existing.Update(frame, order, observations);
            return;
        }
        var entry = new CanIdMonitorRow(frame, order, observations);
        _canIdIndex.Add(key, entry);
        var position = 0;
        while (position < CanIdRecords.Count &&
               CompareCanIdentity(CanIdRecords[position], entry) < 0)
            position++;
        CanIdRecords.Insert(position, entry);

        // UI view cache only, not a CAN capture or an ECU evidence database.
        // Evict a stale identity rather than allowing an unbounded collection.
        if (CanIdRecords.Count > 500)
        {
            var oldest = CanIdRecords.OrderBy(x => x.LastOrder).First();
            _canIdIndex.Remove((oldest.Port, oldest.Direction, oldest.Format, oldest.Id));
            CanIdRecords.Remove(oldest);
        }
    }

    private static CanMonitorRow ToMonitorRow(CanDisplayEvent entry)
    {
        if (entry.Rx is { } observed)
        {
            var frame = observed.Frame;
            return new CanMonitorRow(
                observed.Time.Utc.ToLocalTime().ToString("HH:mm:ss.fff"),
                frame.Role == BusRole.DutCan
                    ? StationCanWiring.DutDisplayName
                    : StationCanWiring.KeypadDisplayName,
                "0x" + frame.Id.ToString("X"),
                frame.ExtendedId ? "扩展" : "标准",
                frame.Dlc, Convert.ToHexString(frame.Data.ToArray()),
                observed.LostFrames);
        }
        if (entry.TxAck is { } sent)
            return new CanMonitorRow(
                DateTimeOffset.Now.ToString("HH:mm:ss.fff"),
                sent.Role == BusRole.DutCan
                    ? StationCanWiring.DutDisplayName
                    : StationCanWiring.KeypadDisplayName,
                "0x" + sent.Id.ToString("X"),
                sent.ExtendedId ? "扩展" : "标准",
                sent.Dlc, Convert.ToHexString(sent.Data.ToArray()), 0, "TX-ACK");
        throw new InvalidOperationException("CAN monitor event has neither RX nor TX-ACK.");
    }

    private static DecodedCanRow ToDecodedRow((string Name, TestSignalResult Result) entry)
    {
        var reading = entry.Result;
        return new DecodedCanRow(
            reading.Observation?.Time.Utc.ToLocalTime().ToString("HH:mm:ss.fff") ?? "",
            entry.Name,
            reading.Observation?.Value?.ToString("R", CultureInfo.InvariantCulture) ?? "",
            reading.Observation?.Unit ?? "",
            reading.Status.ToString());
    }

    private void QueueHardwareStatusUi(string status)
    {
        lock (_monitorDisplayGate)
        {
            if (!_canUiStopped) _pendingHardwareStatusUi = status;
        }
    }

    /// <summary>Operator's explicit STOP_ALL for persistent MCU CAN,
    /// even if the separate case-run grant has already finished. No implicit
    /// stop occurs on navigation, editor close or normal case completion.</summary>
    public async Task StopStationMcuPeriodicAsync()
    {
        try
        {
            await _hardware.StopMcuBroadcastAllAsync();
            CanIdMonitorDisplayStatus = "主控周期 CAN 已明确停止 · 0 条";
        }
        catch (Exception error)
        {
            CanIdMonitorDisplayStatus = "主控周期 CAN 停止失败：" + error.Message;
            UiExceptionReporter.Record("Explicit MCU periodic CAN stop", error);
        }
    }

    private void StopCanMonitorUi()
    {
        _canUiTimer?.Stop();
        _canUiTimer = null;
        lock (_monitorDisplayGate)
        {
            _canUiStopped = true;
            _pendingCanUi.Clear();
            _pendingCanIdUi.Clear();
            _pendingDecodedUi.Clear();
            _pendingHardwareStatusUi = null;
        }
    }
}
