using System.Collections.Immutable;
using System.IO;
using AutoTest.Contracts;
using AutoTest.Devices.Usb;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// The MCU, not Windows, schedules ECU CAN periodic frames. Persistent
/// broadcasts belong to the connected station, NOT a TEST case lifecycle.
/// 0x54 readback is required: older MCU firmware cannot be silently treated
/// as supporting the new atomic update contract.
/// </summary>
public sealed partial class HardwareConnectionService
{
    private readonly object _mcuTimedStopGate = new();
    private readonly Dictionary<(bool Extended, uint Id), CancellationTokenSource>
        _mcuTimedStops = new();

    private void CancelTimedMcuStop(bool extended, uint id)
    {
        lock (_mcuTimedStopGate)
            if (_mcuTimedStops.Remove((extended, id), out var old))
                old.Cancel();
    }

    private void CancelAllTimedMcuStops()
    {
        lock (_mcuTimedStopGate)
        {
            foreach (var old in _mcuTimedStops.Values) old.Cancel();
            _mcuTimedStops.Clear();
        }
    }

    public sealed record McuBroadcastSnapshot(
        bool Running, IReadOnlyList<StationBroadcastProtocol.Entry> Frames,
        IReadOnlyList<StationBroadcastProtocol.Counter> Counters);

    private async Task<McuBroadcastSnapshot> ReadMcuBroadcastLockedAsync(
        CancellationToken ct)
    {
        if (_usb is null || !IsConnected)
            throw new IOException("主控 USB 未连接，不能读取周期 CAN 状态。");
        var statusFrame = await _usb.RequestAsync(StationBroadcastProtocol.Status,
            ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
            .ConfigureAwait(false);
        var tableFrame = await _usb.RequestAsync(StationBroadcastProtocol.ReadTable,
            ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
            .ConfigureAwait(false);
        var status = StationBroadcastProtocol.ParseStatus(statusFrame.Payload);
        var table = StationBroadcastProtocol.Decode(tableFrame.Payload);
        var countersFrame = await _usb.RequestAsync(
            StationBroadcastProtocol.ReadCounters, ReadOnlyMemory<byte>.Empty,
            TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        var counters = StationBroadcastProtocol.ParseCounters(countersFrame.Payload);
        if (table.Count != status.Count || counters.Count != table.Count)
            throw new IOException("主控周期 CAN 状态/帧表/调度计数不一致，不能继续 TEST。");
        // Only a complete, consistent REAL MCU response may establish the
        // current table for an exact one-shot timed removal authorization.
        _link?.ObserveMcuBroadcastTable(tableFrame.Payload);
        return new McuBroadcastSnapshot(status.Running, table, counters);
    }

    public async Task<McuBroadcastSnapshot> ReadMcuBroadcastAsync(
        CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    private void RequireApprovedMcuBroadcast(string fingerprint)
    {
        if (!_testRunApproved || _approvedPlan != fingerprint ||
            _link is null || !IsConnected)
            throw new UnauthorizedAccessException("只有正在执行的真实 TEST 可以新增/修改主控周期 CAN。");
        RequireConfiguredEcuCanBitrate();
    }

    private void RequireManualMcuBroadcast()
    {
        if (_link is null || _usb?.State != UsbSessionState.Connected ||
            !IsConnected || _testRunApproved || _manualCanBatchApproved ||
            IsFlashSecuritySensitive)
            throw new InvalidOperationException("主控未连接或 TEST/FLASH 正占用 ECU CAN。");
        RequireConfiguredEcuCanBitrate();
    }

    /// <summary>Both manual bench and TEST use ONE MCU scheduler and readback;
    /// only their USB one-shot authorization differs.</summary>
    public Task<McuBroadcastSnapshot> UpsertMcuBroadcastAsync(
        CanFrame frame, int periodMs, string fingerprint,
        CancellationToken ct = default) =>
        UpsertMcuBroadcastCoreAsync(frame, periodMs, fingerprint, ct);

    public Task<McuBroadcastSnapshot> UpsertManualMcuBroadcastAsync(
        CanFrame frame, int periodMs, CancellationToken ct = default) =>
        UpsertMcuBroadcastCoreAsync(frame, periodMs, null, ct);

    private async Task<McuBroadcastSnapshot> UpsertMcuBroadcastCoreAsync(
        CanFrame frame, int periodMs, string? fingerprint,
        CancellationToken ct)
    {
        if (frame.Role != BusRole.DutCan)
            throw new ArgumentException("周期报文仅允许从 ECU CAN 发送。");
        var target = StationBroadcastProtocol.Entry.FromFrame(frame, periodMs);
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (fingerprint is null) RequireManualMcuBroadcast();
            else RequireApprovedMcuBroadcast(fingerprint);
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            var table = before.Running ? before.Frames.ToList() :
                new List<StationBroadcastProtocol.Entry>();
            var index = table.FindIndex(x =>
                x.Extended == target.Extended && x.Id == target.Id);
            if (index >= 0) table[index] = target;
            else table.Add(target);
            // Encode validates frame count and duplicate IDs BEFORE any write.
            var payload = StationBroadcastProtocol.Encode(table);
            if (fingerprint is null)
                _link!.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
                    payload, (target.Extended, target.Id));
            else
                _link!.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.SetTable, payload,
                    (target.Extended, target.Id));
            await _usb!.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            if (!before.Running)
            {
                if (fingerprint is null)
                    _link.AuthorizeManualBroadcast(StationBroadcastProtocol.Start,
                        ReadOnlySpan<byte>.Empty, null);
                else
                    _link.AuthorizePhysicalBroadcast(fingerprint,
                        StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty);
                await _usb.RequestAsync(StationBroadcastProtocol.Start,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
            }
            var actual = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (!actual.Running || !StationBroadcastProtocol.SameTable(table, actual.Frames))
                throw new IOException("主控 0x50/0x51 已返回，但实际周期表未保持运行或 DATA 不符。");
            // A running flag alone could hide a stalled MCU CAN scheduler.
            // For short periodic frames (including the reported 65ms), verify
            // that the actual MCU EAL_CAN_Send accepted counter advances.
            // This is controller-driver evidence, NOT ECU bus reception.
            if (periodMs <= 1000)
            {
                var observedIndex = actual.Frames.ToList().FindIndex(x =>
                    x.Extended == target.Extended && x.Id == target.Id);
                if (observedIndex < 0) throw new IOException("主控周期 CAN 新报文未进入实际帧表。");
                var acceptedBefore = actual.Counters[observedIndex].Accepted;
                await Task.Delay(Math.Max(120, periodMs * 3), ct)
                    .ConfigureAwait(false);
                var sampled = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
                var afterIndex = sampled.Frames.ToList().FindIndex(x =>
                    x.Extended == target.Extended && x.Id == target.Id);
                if (!sampled.Running || afterIndex < 0 ||
                    sampled.Counters[afterIndex].Accepted == acceptedBefore)
                {
                    var failures = afterIndex < 0 ? "已丢失" :
                        "BUSY=" + sampled.Counters[afterIndex].Busy +
                        ",ERR=" + sampled.Counters[afterIndex].Error;
                    throw new IOException("主控周期 CAN 0x" + frame.Id.ToString("X") +
                        " 已配置但 MCU 发送驱动成功计数没有增长（" + failures +
                        "）；不得视为周期已启动。");
                }
                actual = sampled;
            }
            CancelTimedMcuStop(target.Extended, target.Id);
            Record("MCU ECU CAN 周期任务已配置/回读并核对主控调度：0x" +
                frame.Id.ToString("X") + " / " + periodMs +
                "ms；其他 CAN ID 不停止。");
            return actual;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Only an authored CanStopPeriodic All or explicit station STOP
    /// calls this. A normal TEST case ending MUST NOT call this method.</summary>
    public async Task<McuBroadcastSnapshot> StopMcuBroadcastAllAsync(
        string? fingerprint = null, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_link is null || _usb is null || !IsConnected)
                throw new IOException("USB 已断开，无法确认 MCU 广播是否停止。");
            if (fingerprint is not null)
            {
                RequireApprovedMcuBroadcast(fingerprint);
                _link.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.Stop, ReadOnlySpan<byte>.Empty);
            }
            else _link.AuthorizeOneBroadcastStop();
            await _usb.RequestAsync(StationBroadcastProtocol.Stop,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                .ConfigureAwait(false);
            var result = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (result.Running || result.Frames.Count != 0)
                throw new IOException("MCU STOP 已应答，但周期表未清空；状态不可信。");
            CancelAllTimedMcuStops();
            Record("收到显式 MCU 周期 CAN STOP，所有广播已确认停止。");
            return result;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Remove ONE exact ID using an atomic 0x50 table update.
    /// Other IDs MUST remain running. Not the same as 0x52 STOP_ALL.</summary>
    public Task<McuBroadcastSnapshot> StopMcuBroadcastOneAsync(
        bool extended, uint id, string fingerprint, CancellationToken ct = default) =>
        StopMcuBroadcastOneCoreAsync(extended, id, fingerprint, ct);

    public Task<McuBroadcastSnapshot> StopManualMcuBroadcastOneAsync(
        bool extended, uint id, CancellationToken ct = default) =>
        StopMcuBroadcastOneCoreAsync(extended, id, null, ct);

    private async Task<McuBroadcastSnapshot> StopMcuBroadcastOneCoreAsync(
        bool extended, uint id, string? fingerprint, CancellationToken ct)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (fingerprint is null) RequireManualMcuBroadcast();
            else RequireApprovedMcuBroadcast(fingerprint);
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (!before.Running || !before.Frames.Any(x =>
                x.Extended == extended && x.Id == id))
                throw new InvalidOperationException("主控当前没有活动的周期 CAN 0x" +
                    id.ToString("X"));
            var table = before.Frames.Where(x =>
                x.Extended != extended || x.Id != id).ToArray();
            var payload = StationBroadcastProtocol.Encode(table);
            if (fingerprint is null)
                _link!.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
                    payload, (extended, id));
            else
                _link!.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.SetTable, payload);
            await _usb!.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            var result = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (result.Running != (table.Length > 0) ||
                !StationBroadcastProtocol.SameTable(table, result.Frames))
                throw new IOException("主控删除指定周期 CAN 后，其他广播未保持预期状态。");
            CancelTimedMcuStop(extended, id);
            Record("显式停止 MCU 周期 CAN：0x" + id.ToString("X") +
                "；其他报文持续发送。");
            return result;
        }
        finally { _lifecycle.Release(); }
    }
    /// <summary>
    /// An authored finite duration is an explicit stop request. Windows only
    /// owns the stop deadline; MCU owns ALL periodic transmission timing.
    /// The scheduled task survives TEST case completion and grant revocation.
    /// </summary>
    public void ScheduleTimedMcuBroadcastStop(CanFrame frame, int periodMs,
        int durationMs, Action<Exception> onFailure, Action onStopped)
    {
        if (durationMs is < 1 or > 1800000)
            throw new ArgumentOutOfRangeException(nameof(durationMs));
        var expected = StationBroadcastProtocol.Entry.FromFrame(frame, periodMs);
        var key = (expected.Extended, expected.Id);
        var generation = CurrentStationEpoch;
        var cancel = new CancellationTokenSource();
        lock (_mcuTimedStopGate)
        {
            if (_mcuTimedStops.Remove(key, out var old)) old.Cancel();
            _mcuTimedStops[key] = cancel;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(durationMs, cancel.Token).ConfigureAwait(false);
                if (!IsConnected || CurrentStationEpoch != generation) return;
                if (await StopMcuBroadcastOneTimedAsync(expected, generation,
                    cancel.Token).ConfigureAwait(false))
                    onStopped();
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            catch (Exception error)
            {
                Record("主控周期 CAN 定时停止失败：0x" +
                    expected.Id.ToString("X") + " · " + error.Message);
                onFailure(error);
            }
            finally
            {
                lock (_mcuTimedStopGate)
                    if (_mcuTimedStops.TryGetValue(key, out var still) &&
                        ReferenceEquals(still, cancel))
                        _mcuTimedStops.Remove(key);
                cancel.Dispose();
            }
        });
    }

    private async Task<bool> StopMcuBroadcastOneTimedAsync(
        StationBroadcastProtocol.Entry expected, long generation,
        CancellationToken ct)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsConnected || CurrentStationEpoch != generation ||
                _usb is null || _link is null) return false;
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (!before.Running) return false;
            var exists = before.Frames.Any(x =>
                x.Id == expected.Id && x.Extended == expected.Extended &&
                x.PeriodMs == expected.PeriodMs &&
                x.Data.AsSpan().SequenceEqual(expected.Data.AsSpan()));
            if (!exists) return false; // already stopped/replaced by a new request
            var remaining = before.Frames.Where(x =>
                x.Id != expected.Id || x.Extended != expected.Extended).ToArray();
            var payload = StationBroadcastProtocol.Encode(remaining);
            _link.AuthorizeOneBroadcastReduction(payload);
            await _usb.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            var actual = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (actual.Running != (remaining.Length > 0) ||
                !StationBroadcastProtocol.SameTable(remaining, actual.Frames))
                throw new IOException("定时停止后主控帧表回读不符；不能宣称已停止。");
            Record("按 TEST 显式持续时间停止 MCU 周期 CAN：0x" +
                expected.Id.ToString("X") + "；其他 ID 不受影响。");
            return true;
        }
        finally { _lifecycle.Release(); }
    }

}
