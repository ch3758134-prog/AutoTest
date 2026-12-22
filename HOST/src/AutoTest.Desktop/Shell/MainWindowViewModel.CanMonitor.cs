using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using AutoTest.Contracts;
using AutoTest.Desktop.Diagnostics;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Testing;
using AutoTest.Devices.Can;
using AutoTest.Testing.Authoring;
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
    private readonly record struct CanDisplayEvent(
        CanObservation? Rx, CanFrame? TxAck, DateTimeOffset? TxAckAtUtc);
    private readonly Queue<CanDisplayEvent> _pendingCanUi = new();
    // Coalesce every live ECU RX/TX-ACK by ID BEFORE the 48-frame raw trace
    // display throttle. This view must never display a stale DATA value just
    // because many frames of the same ID arrived in one 125-ms interval.
    private readonly Dictionary<(string Direction, bool Extended, uint Id),
        (CanDisplayEvent Latest, long Count)> _pendingCanIdUi = new();
    private readonly Dictionary<(string Port, string Direction, string Format, string Id),
        CanIdMonitorRow> _canIdIndex = new();
    private long _canIdObservationOrder;
    private long _displayUsbEpoch = -1;
    private readonly Queue<(string Name, TestSignalResult Result)> _pendingDecodedUi = new();
    private readonly Dictionary<(uint CanId, bool Extended),
        EngineeringCanMessageDisplay[]> _monitorMessagesByFrame = new();
    private readonly Dictionary<string, EngineeringCanSignalDisplay>
        _monitorSignalByMapping = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TestTargetMapping>
        _monitorMappingPins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string>
        _monitorDisplayLabelByMapping = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TestSignalResult> _monitorSignalLatest =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, MonitorDecodedSignalRow>
        _monitorSelectedSignalIndex = new(StringComparer.Ordinal);
    private CanIdMonitorRow? _monitorSelectedFrame;
    // Both engineering dock and specialist CAN tool observe the SAME
    // selected real frame, not two competing presentation states.
    public CanIdMonitorRow? SelectedCanMonitorFrame
    {
        get => _monitorSelectedFrame;
        set => SelectCanMonitorFrame(value);
    }
    private string _monitorSelectedFrameTitle = "选择一个 ECU CAN ID 查看 DBC 信号";
    public string MonitorSelectedFrameTitle
    {
        get => _monitorSelectedFrameTitle;
        private set => SetProperty(ref _monitorSelectedFrameTitle, value);
    }
    private string _monitorSelectedFrameDetail = "上方始终显示原始 DATA；信号为独立解码结果。";
    public string MonitorSelectedFrameDetail
    {
        get => _monitorSelectedFrameDetail;
        private set => SetProperty(ref _monitorSelectedFrameDetail, value);
    }
    public ObservableCollection<MonitorDecodedSignalRow> MonitorSelectedSignals { get; } = new();

    public sealed class MonitorDecodedSignalRow : BindableBase
    {
        private string _value = "—";
        private string _quality = "未收到";
        private string _time = "—";
        private DateTimeOffset? _lastSampleAt;
        public MonitorDecodedSignalRow(string mappingName, string name,
            string rawName, string unit)
        {
            MappingName = mappingName;
            Name = name;
            RawName = rawName;
            Unit = unit;
        }
        public string MappingName { get; }
        public string Name { get; }
        public string RawName { get; }
        public string Unit { get; }
        public string Value { get => _value; private set => SetProperty(ref _value, value); }
        public string Quality { get => _quality; private set => SetProperty(ref _quality, value); }
        public string Time { get => _time; private set => SetProperty(ref _time, value); }
        public void Update(TestSignalResult reading)
        {
            _lastSampleAt = reading.Observation?.Time.Utc;
            Value = reading.Observation?.Value?.ToString("G8",
                CultureInfo.InvariantCulture) ?? "—";
            Time = reading.Observation?.Time.Utc.ToLocalTime()
                .ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "—";
            Quality = SignalStatusLabel(reading.Status);
        }

        // No new CAN frame is not evidence that the ECU value is still
        // current. This is an explicit UI refresh age, not a hardware timeout
        // or a TEST verdict. Never leave a stopped signal marked as live.
        public void RefreshAge(DateTimeOffset now)
        {
            if (_lastSampleAt is { } observed &&
                now - observed > TimeSpan.FromSeconds(3) && Quality == "有效")
                Quality = "未更新";
        }
    }

    // One localized status vocabulary for both the live CAN/DBC table and
    // the selected-ID detail. Raw enums are an internal transport contract,
    // not text an operator should be required to interpret.
    private static string SignalStatusLabel(TestSignalStatus status) => status switch
    {
        TestSignalStatus.Valid => "有效",
        TestSignalStatus.NoFrame => "未收到",
        TestSignalStatus.Stale => "已过期",
        TestSignalStatus.LostFrames => "有缺口",
        TestSignalStatus.DecodeError => "解码失败",
        TestSignalStatus.Disconnected => "已断开",
        _ => "未知状态"
    };

    private void ClearCanDbcPresentation()
    {
        _monitorMessagesByFrame.Clear();
        _monitorSignalByMapping.Clear();
        _monitorMappingPins.Clear();
        _monitorDisplayLabelByMapping.Clear();
        _monitorSignalLatest.Clear();
        SelectCanMonitorFrame(_monitorSelectedFrame);
    }

    private void ApplyCanDbcPresentation(EngineeringCanCatalog catalog)
    {
        _monitorMessagesByFrame.Clear();
        _monitorSignalByMapping.Clear();
        _monitorMappingPins.Clear();
        foreach (var mapping in catalog.Mappings)
            _monitorMappingPins.TryAdd(mapping.Name, mapping);
        _monitorDisplayLabelByMapping.Clear();
        _monitorSignalLatest.Clear();
        foreach (var group in catalog.Messages.GroupBy(m =>
            (m.CanId, m.Extended)))
        {
            var messages = group.ToArray();
            _monitorMessagesByFrame[group.Key] = messages;
            foreach (var message in messages)
                foreach (var signal in message.Signals)
                {
                    _monitorSignalByMapping.TryAdd(signal.MappingName, signal);
                    _monitorDisplayLabelByMapping.TryAdd(signal.MappingName,
                        message.Title + " / " + signal.Name);
                }
        }
        SelectCanMonitorFrame(_monitorSelectedFrame);
    }

    // Selection only changes what is displayed; it does not subscribe to
    // hardware, reset the CAN monitor or affect any ongoing TEST step.
    public void SelectCanMonitorFrame(CanIdMonitorRow? row)
    {
        if (!ReferenceEquals(_monitorSelectedFrame, row))
        {
            _monitorSelectedFrame = row;
            RaisePropertyChanged(nameof(SelectedCanMonitorFrame));
        }
        MonitorSelectedSignals.Clear();
        _monitorSelectedSignalIndex.Clear();
        if (row is null)
        {
            MonitorSelectedFrameTitle = "选择一个 ECU CAN ID 查看 DBC 信号";
            MonitorSelectedFrameDetail = "原始帧按 ID 独立更新，不依赖测试用例。";
            return;
        }
        if (row.Direction != "RX")
        {
            MonitorSelectedFrameTitle = row.Id + " · " +
                (row.Direction == "MCU" ? "主控周期配置" : "发送 ACK");
            MonitorSelectedFrameDetail = "这不是 ECU 实际接收到或发出的信号测量。";
            return;
        }
        if (!uint.TryParse(row.Id.AsSpan(row.Id.StartsWith("0x",
            StringComparison.OrdinalIgnoreCase) ? 2 : 0),
            NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id))
        {
            MonitorSelectedFrameTitle = row.Id;
            MonitorSelectedFrameDetail = "CAN ID 格式不可识别。";
            return;
        }
        var extended = row.Format == "扩展";
        if (!_monitorMessagesByFrame.TryGetValue((id, extended), out var definitions) ||
            definitions.Length == 0)
        {
            MonitorSelectedFrameTitle = DbcPresentation.CanId(id) + " · 原始 CAN";
            MonitorSelectedFrameDetail = "工程 DBC 未定义此帧；8 字节 DATA 仍可正常查看。";
            return;
        }
        if (definitions.Length != 1)
        {
            MonitorSelectedFrameTitle = DbcPresentation.CanId(id) + " · 存在重复 DBC 定义";
            MonitorSelectedFrameDetail = "同一 ID 与帧格式对应多个报文，未擅自选择一个进行显示。";
            return;
        }
        var frame = definitions[0];
        MonitorSelectedFrameTitle = frame.Title;
        MonitorSelectedFrameDetail = frame.Detail + " · " +
            frame.Signals.Count + " 路信号";
        foreach (var signal in frame.Signals)
        {
            var live = new MonitorDecodedSignalRow(signal.MappingName,
                signal.Name, signal.RawName, signal.Unit);
            MonitorSelectedSignals.Add(live);
            _monitorSelectedSignalIndex.Add(signal.MappingName, live);
            if (_monitorSignalLatest.TryGetValue(signal.MappingName, out var reading))
                live.Update(reading);
        }
    }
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

    // Independent ID-indexed engineering CAN monitor; TEST documents never
    // own this data source. Specialist tools retain the full CAN trace.
    private string _canIdMonitorDisplayStatus = "0 个 ID";
    public string CanIdMonitorDisplayStatus
    {
        get => _canIdMonitorDisplayStatus;
        private set => SetProperty(ref _canIdMonitorDisplayStatus, value);
    }
    // The MCU 0x53 reports running/count; ID/DATA/period are from
    // HOST's acknowledged 0x50 configurations for the same USB session.
    private bool _mcuMonitorRefreshing;
    private string _mcuBroadcastMonitorStatus = "主控周期：查询中";
    public string McuBroadcastMonitorStatus
    {
        get => _mcuBroadcastMonitorStatus;
        private set => SetProperty(ref _mcuBroadcastMonitorStatus, value);
    }

    /// <summary>
    /// Only a real USB generation change invalidates displayed CAN facts.
    /// TEST case switches retain their live ID counts and period senders.
    /// This is strictly a WPF projection reset, not a CAN control request.
    /// </summary>
    private void ResetCanMonitorForUsbEpoch(long nextEpoch)
    {
        if (_displayUsbEpoch == nextEpoch) return;
        _displayUsbEpoch = nextEpoch;
        lock (_monitorDisplayGate)
        {
            _pendingCanUi.Clear();
            _pendingCanIdUi.Clear();
            _pendingDecodedUi.Clear();
            _displaySkippedCan = 0;
            _displaySkippedDecoded = 0;
            _pendingHardwareStatusUi = null;
        }
        CanRecords.Clear();
        DecodedCanRecords.Clear();
        _canIdIndex.Clear();
        CanIdRecords.Clear();
        _monitorSignalLatest.Clear();
        SelectCanMonitorFrame(null);
        CanIdMonitorDisplayStatus = "0 个 ID";
        CanMonitorDisplayStatus = nextEpoch <= 0
            ? "USB 已断开 · 等待新 CAN 会话"
            : "USB 已连接 · 等待当前会话的 CAN 帧";
        _lastMonitorStatusUpdate = DateTimeOffset.UtcNow;
        // Observation order is intentionally monotonic across reconnects.
        // An engineering auto-follow view must not confuse a new row with
        // an identically numbered previous-generation row.
    }

    /// <summary>
    /// Clear only this engineering CAN display. No USB command, CAN
    /// transmission, TEST step or durable RECORD is affected.
    /// The next physical frame repopulates its ID with a fresh count.
    /// </summary>
    public void ClearCanIdMonitorDisplay()
    {
        lock (_monitorDisplayGate)
            _pendingCanIdUi.Clear();
        _canIdIndex.Clear();
        CanIdRecords.Clear();
        SelectCanMonitorFrame(null);
        CanIdMonitorDisplayStatus = "0 个 ID";
    }

    private void ClearMcuIdMonitor()
    {
        foreach (var row in CanIdRecords.Where(x => x.Direction == "MCU").ToArray())
        {
            _canIdIndex.Remove((row.Port, row.Direction, row.Format, row.Id));
            CanIdRecords.Remove(row);
        }
    }

    // 0x53 is a real USB request. The engineering monitor may observe
    // continuous CAN without owning the MCU command stream while a manual
    // sender, KEY sequence, TEST or FLASH is operating.
    private bool StationBusyForOptionalMcuReadback =>
        _hardware.IsTestRunApproved ||
        _hardware.IsFlashSecuritySensitive ||
        _hardware.IsManualCanBatchApproved ||
        _hardware.HasManualCanRowLeases ||
        _hardware.IsManualKeyActionApproved;

    /// <summary>MCU running status from 0x53, configured IDs from HOST.
    /// Not evidence of a physical CAN transmission.</summary>
    public async Task RefreshMcuBroadcastMonitorAsync()
    {
        if (_mcuMonitorRefreshing) return;
        _mcuMonitorRefreshing = true;
        var requestedEpoch = _hardware.CurrentStationEpoch;
        try
        {
            if (!_hardware.IsConnected || requestedEpoch <= 0)
            {
                ClearMcuIdMonitor();
                McuBroadcastMonitorStatus = "主控未连接";
                return;
            }
            // Optional readback must not delay manual CAN/KEY transactions
            // either. This is display-only; periodic MCU senders persist.
            if (StationBusyForOptionalMcuReadback)
            {
                ClearMcuIdMonitor();
                McuBroadcastMonitorStatus = "工位正在执行任务，暂不查询主控周期状态";
                return;
            }
            var board = await _hardware.TryReadMcuBroadcastForMonitorAsync();
            if (board is null)
            {
                ClearMcuIdMonitor();
                McuBroadcastMonitorStatus = "工位正在执行任务，暂不查询主控周期状态";
                return;
            }
            // A delayed 0x53 response cannot install the old controller's
            // sender list after USB reconnect or when TEST/FLASH acquired
            // the physical MCU command stream while our query was pending.
            if (_hardware.CurrentStationEpoch != requestedEpoch ||
                !_hardware.IsConnected)
                return;
            if (StationBusyForOptionalMcuReadback)
            {
                ClearMcuIdMonitor();
                McuBroadcastMonitorStatus = "工位正在执行任务，暂不查询主控周期状态";
                return;
            }
            var present = new HashSet<(string Port, string Direction, string Format, string Id)>();
            for (var i = 0; i < board.Frames.Count; i++)
            {
                var frame = board.Frames[i];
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
                    existing.UpdateMcuConfiguration(sample, order, frame.PeriodMs);
                else
                {
                    var row = new CanIdMonitorRow(sample, order, 0);
                    row.UpdateMcuConfiguration(sample, order, frame.PeriodMs);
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
            McuBroadcastMonitorStatus = board.Running
                ? "主控 0x53：运行 " + board.Frames.Count + " 条"
                : "主控 0x53：未运行";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Ignore an old device's request failure; a reconnect might
            // already have populated this display with current facts.
            if (requestedEpoch <= 0 ||
                requestedEpoch != _hardware.CurrentStationEpoch)
                return;
            ClearMcuIdMonitor();
            McuBroadcastMonitorStatus = "主控周期状态不可用：" + ex.Message;
            UiExceptionReporter.Record("MCU broadcast status 0x53", ex);
        }
        finally { _mcuMonitorRefreshing = false; }
    }


    private void InitializeCanMonitorUi()
    {
        // Producers do O(1) bounded enqueue only. Hex conversion and WPF
        // projection happen after sampling on the UI dispatcher.
        _hardware.FrameObserved += observation =>
            QueueCanUi(new CanDisplayEvent(observation, null, null));
        _hardware.FrameTransmitAcknowledged += frame =>
            QueueCanUi(new CanDisplayEvent(null, frame, DateTimeOffset.UtcNow));
        _canMonitorSignals.SignalReceived += (name, value) =>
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
            // ConnectionChanged is dispatcher-posted and can be delayed by
            // a busy WPF frame. Check the live MCU generation at the same
            // boundary as the monitor batch, so old DATA or counters cannot
            // be republished after a fast unplug/reconnect transition.
            var currentEpoch = _hardware.CurrentStationEpoch;
            if (currentEpoch != _displayUsbEpoch)
                ResetCanMonitorForUsbEpoch(currentEpoch);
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
            // A decoder callback can arrive after its old catalog was retired.
            // Never label that observation with the new same-named DBC signal.
            var currentDecoded = decodedEvents.Where(entry =>
                _monitorMappingPins.TryGetValue(entry.Name, out var pin) &&
                EngineeringCanDecodeCatalog.MatchesObservation(pin, entry.Result)).ToArray();
            foreach (var entry in currentDecoded)
            {
                if (!_monitorSignalByMapping.ContainsKey(entry.Name)) continue;
                _monitorSignalLatest[entry.Name] = entry.Result;
                if (_monitorSelectedSignalIndex.TryGetValue(entry.Name, out var target))
                    target.Update(entry.Result);
            }
            var observedNow = DateTimeOffset.UtcNow;
            foreach (var row in MonitorSelectedSignals)
                row.RefreshAge(observedNow);
            DecodedCanRecords.AppendBatch(currentDecoded.Select(ToDecodedRow).ToArray(), 500);
            if (pendingHardwareStatus is not null)
            {
                HardwareStatus = pendingHardwareStatus;
                StatusMessage = pendingHardwareStatus;
            }
            var now = DateTimeOffset.UtcNow;
            if (now - _lastMonitorStatusUpdate >= TimeSpan.FromSeconds(1))
            {
                _lastMonitorStatusUpdate = now;
                CanMonitorDisplayStatus = _displayUsbEpoch <= 0 ||
                    !_hardware.IsConnected
                    ? "USB 已断开 · 等待新 CAN 会话"
                    : skippedCan + skippedDecoded == 0
                        ? "RX / TX-ACK · 8 次/秒 · 最近 500 条"
                        : "显示限流：CAN " + skippedCan + " / DBC " +
                          skippedDecoded + " 条未入列表（不代表硬件丢帧）";
                CanIdMonitorDisplayStatus = CanIdRecords.Count + " 个 ID";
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
        // engineering CAN monitor even with rapid changes across IDs.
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
        // Preserve one canonical HEX representation from the physical frame.
        // The view is responsible only for grouping bytes for human reading.
        // Never re-encode, pad or reinterpret DLC data in the ID index.
        var frame = ToMonitorRow(observed);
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
                (entry.TxAckAtUtc ?? throw new InvalidOperationException(
                    "发送 ACK 事件缺少当时的真实主机观察时间。")).ToLocalTime()
                    .ToString("HH:mm:ss.fff"),
                sent.Role == BusRole.DutCan
                    ? StationCanWiring.DutDisplayName
                    : StationCanWiring.KeypadDisplayName,
                "0x" + sent.Id.ToString("X"),
                sent.ExtendedId ? "扩展" : "标准",
                sent.Dlc, Convert.ToHexString(sent.Data.ToArray()), 0, "TX-ACK");
        throw new InvalidOperationException("CAN monitor event has neither RX nor TX-ACK.");
    }

    private DecodedCanRow ToDecodedRow((string Name, TestSignalResult Result) entry)
    {
        var reading = entry.Result;
        return new DecodedCanRow(
            reading.Observation?.Time.Utc.ToLocalTime().ToString("HH:mm:ss.fff") ?? "",
            _monitorDisplayLabelByMapping.TryGetValue(entry.Name, out var label)
                ? label : entry.Name,
            reading.Observation?.Value?.ToString("G8", CultureInfo.InvariantCulture) ?? "",
            reading.Observation?.Unit ?? "",
            SignalStatusLabel(reading.Status));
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
