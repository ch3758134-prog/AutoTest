using System.Collections.Immutable;
using System.IO;
using AutoTest.Contracts;
using AutoTest.Devices.Usb;

namespace AutoTest.Application.Production;

/// <summary>
/// Main controller owns CAN periodic timing. HOST sends only the original
/// 0x50 SET, 0x51 START, 0x52 STOP and 0x53 STATUS USB commands.
/// No additional MCU firmware or command is required for ordinary sending.
/// The requested table is scoped to the current USB session, not a TEST case.
/// </summary>
public sealed partial class HardwareConnectionService
{
    // Only HOST-acknowledged 0x50 configurations, never an invented
    // physical readback. This cache survives independent TEST case closures.
    private readonly List<StationBroadcastProtocol.Entry> _configuredBroadcast = new();
    private long _configuredBroadcastEpoch = -1;

    private void EnsureCurrentBroadcastSession()
    {
        var epoch = CurrentStationEpoch;
        if (_configuredBroadcastEpoch == epoch) return;
        _configuredBroadcast.Clear();
        _configuredBroadcastEpoch = epoch;
    }

    private readonly object _mcuTimedStopGate = new();
    private readonly Dictionary<(bool Extended, uint Id), CancellationTokenSource>
        _mcuTimedStops = new();
    private readonly Dictionary<(bool Extended, uint Id), long> _broadcastRevisions = new();
    private long _nextBroadcastRevision;

    // Identical bytes and periods can still represent a new task. A late
    // deadline must identify its own configuration, including after an update
    // that changed only the requested duration.
    private long ReplaceBroadcastRevision(bool extended, uint id)
    {
        lock (_mcuTimedStopGate)
        {
            var key = (extended, id);
            if (_mcuTimedStops.Remove(key, out var old)) old.Cancel();
            var revision = checked(++_nextBroadcastRevision);
            _broadcastRevisions[key] = revision;
            return revision;
        }
    }

    private bool IsCurrentBroadcastRevision(bool extended, uint id, long revision)
    {
        lock (_mcuTimedStopGate)
            return _broadcastRevisions.TryGetValue((extended, id), out var current) &&
                current == revision;
    }

    private void CancelTimedMcuStop(bool extended, uint id)
    {
        lock (_mcuTimedStopGate)
        {
            _broadcastRevisions.Remove((extended, id));
            if (_mcuTimedStops.Remove((extended, id), out var old)) old.Cancel();
        }
    }

    private void CancelAllTimedMcuStops()
    {
        lock (_mcuTimedStopGate)
        {
            foreach (var old in _mcuTimedStops.Values) old.Cancel();
            _mcuTimedStops.Clear();
            _broadcastRevisions.Clear();
        }
    }

    // Frames describes what this HOST successfully configured during the
    // current USB session; Running is the real MCU 0x53 status. Do not
    // pretend the host cache is a firmware readback or count actual TX.
    public sealed record McuBroadcastSnapshot(
        bool Running, IReadOnlyList<StationBroadcastProtocol.Entry> Frames)
    {
        public long TargetRevision { get; init; }
        public long StationEpoch { get; init; }
    }

    private async Task<McuBroadcastSnapshot> ReadMcuBroadcastLockedAsync(
        CancellationToken ct)
    {
        var requestedEpoch = CurrentStationEpoch;
        var requestedUsb = _usb;
        if (requestedEpoch <= 0 || requestedUsb is null || !IsConnected)
            throw new IOException("主控 USB 未连接，不能读取周期 CAN 状态。");
        EnsureCurrentBroadcastSession();
        var response = await requestedUsb.RequestAsync(StationBroadcastProtocol.Status,
            ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
            .ConfigureAwait(false);
        // The lifecycle semaphore serializes manual disconnect, but an
        // asynchronous WinUSB RX fault may invalidate its epoch while the
        // 0x53 request is in flight. Never install that former controller's
        // schedule into the current logical station or TEST authorizer.
        if (requestedEpoch != CurrentStationEpoch ||
            !ReferenceEquals(_usb, requestedUsb) || !IsConnected)
            throw new IOException(
                "主控 0x53 查询期间 USB 会话失效或更换，周期任务状态不可确认。");
        var status = StationBroadcastProtocol.ParseStatus(response.Payload);
        if (!status.Running)
        {
            // A stopped MCU gives no active schedule. We can configure a new
            // table without reading any 0x54/0x55 extension.
            _link?.ObserveMcuBroadcastTable(StationBroadcastProtocol.Encode(
                Array.Empty<StationBroadcastProtocol.Entry>()));
            return new McuBroadcastSnapshot(false,
                Array.Empty<StationBroadcastProtocol.Entry>());
        }
        if (status.Count != _configuredBroadcast.Count)
            throw new IOException("主控有 " + status.Count +
                " 条周期 CAN，但本次 USB 会话没有对应的已配置报文表。" +
                "请明确停止周期发送后重新启动，不会自动覆盖已有报文。");
        // 0x53 verifies the MCU is running the expected number of tasks.
        // Exact DATA is the 0x50 request for which HOST obtained an ACK;
        // it has NOT been read back from the MCU firmware.
        var table = _configuredBroadcast.ToArray();
        _link?.ObserveMcuBroadcastTable(StationBroadcastProtocol.Encode(table));
        return new McuBroadcastSnapshot(true, table);
    }

    public async Task<McuBroadcastSnapshot> ReadMcuBroadcastAsync(
        CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try { return await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false); }
        finally { _lifecycle.Release(); }
    }

    // The engineering monitor is an optional observer, not a station task.
    // It must never queue a 0x53 read behind a real CAN/KEY/TEST/FLASH
    // operation or start probing once physical ownership is granted.
    // Production preflight and closeout continue to use the mandatory
    // ReadMcuBroadcastAsync path above.
    public async Task<McuBroadcastSnapshot?> TryReadMcuBroadcastForMonitorAsync(
        CancellationToken ct = default)
    {
        if (!await _lifecycle.WaitAsync(0, ct).ConfigureAwait(false))
            return null;
        try
        {
            if (_testRunApproved || _manualCanBatchApproved ||
                _manualKeyActionApproved || HasManualCanRowLeases ||
                IsFlashSecuritySensitive)
                return null;
            return await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
        }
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
        CancellationToken ct = default, long expectedStationEpoch = 0) =>
        UpsertMcuBroadcastCoreAsync(
            frame, periodMs, fingerprint, ct, expectedStationEpoch);

    public Task<McuBroadcastSnapshot> UpsertManualMcuBroadcastAsync(
        CanFrame frame, int periodMs, CancellationToken ct = default) =>
        UpsertMcuBroadcastCoreAsync(frame, periodMs, null, ct);

    private async Task<McuBroadcastSnapshot> UpsertMcuBroadcastCoreAsync(
        CanFrame frame, int periodMs, string? fingerprint,
        CancellationToken ct, long expectedStationEpoch = 0)
    {
        // Capture before entering the async USB lifecycle lock; even manual
        // operations must not be redirected to a newly attached controller.
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        if (frame.Role != BusRole.DutCan)
            throw new ArgumentException("周期报文仅允许从 ECU CAN 发送。");
        var target = StationBroadcastProtocol.Entry.FromFrame(frame, periodMs);
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            void RequireOriginalSession()
            {
                if (requestedEpoch <= 0 || !IsConnected ||
                    CurrentStationEpoch != requestedEpoch)
                    throw new IOException(
                        "周期 CAN 发送前 USB 主控会话发生变化；拒绝向其他设备配置报文。");
            }
            RequireOriginalSession();
            if (fingerprint is null) RequireManualMcuBroadcast();
            else RequireApprovedMcuBroadcast(fingerprint);
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            RequireOriginalSession();
            var table = before.Running ? before.Frames.ToList() :
                new List<StationBroadcastProtocol.Entry>();
            var index = table.FindIndex(x =>
                x.Extended == target.Extended && x.Id == target.Id);
            if (index >= 0) table[index] = target;
            else table.Add(target);
            // Encode validates frame count and duplicate IDs BEFORE any write.
            var payload = StationBroadcastProtocol.Encode(table);
            RequireOriginalSession();
            if (fingerprint is null)
                _link!.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
                    payload, (target.Extended, target.Id));
            else
                _link!.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.SetTable, payload,
                    (target.Extended, target.Id));
            // Once a replacement may reach the controller, the old deadline
            // cannot safely act, even if SET/START/readback subsequently fails.
            CancelTimedMcuStop(target.Extended, target.Id);
            await _usb!.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            RequireOriginalSession();
            // 0x50 may stop a running table in earlier MCU firmware.
            // Always follow it with 0x51 (idempotent in current firmware).
            // Keep our session table after the acknowledged 0x50 so a
            // failed START leaves a known configured, but not running, state.
            _configuredBroadcast.Clear();
            _configuredBroadcast.AddRange(table);
            RequireOriginalSession();
            if (fingerprint is null)
                _link!.AuthorizeManualBroadcast(StationBroadcastProtocol.Start,
                    ReadOnlySpan<byte>.Empty, null);
            else
                _link!.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty);
            await _usb.RequestAsync(StationBroadcastProtocol.Start,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                .ConfigureAwait(false);
            RequireOriginalSession();
            var actual = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            RequireOriginalSession();
            if (!actual.Running || actual.Frames.Count != table.Count)
                throw new IOException("主控已应答 0x50/0x51，但 0x53 未确认预期的周期任务运行数量。");

            var revision = ReplaceBroadcastRevision(target.Extended, target.Id);
            Record("主控 ECU CAN 周期配置：0x50/0x51 ACK；0x53 RUNNING=" +
                actual.Running + "，COUNT=" + actual.Frames.Count +
                "；ID=0x" + frame.Id.ToString("X") +
                (frame.ExtendedId ? " EXT" : " STD") +
                "；DLC=" + frame.Dlc +
                "；DATA=" + string.Join(" ",
                    frame.Data.Select(value => value.ToString("X2"))) +
                "；周期=" + periodMs +
                "ms。主控运行状态不代表 CAN 物理发送完成或 ECU 收到。");
            return actual with { TargetRevision = revision, StationEpoch = requestedEpoch };
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Only an authored CanStopPeriodic All or explicit station STOP
    /// calls this. A normal TEST case ending MUST NOT call this method.</summary>
    public async Task<McuBroadcastSnapshot> StopMcuBroadcastAllAsync(
        string? fingerprint = null, CancellationToken ct = default,
        long expectedStationEpoch = 0)
    {
        // An explicit manual STOP also belongs to the controller present
        // when the operator requested it, not the one that connects later.
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_link is null || _usb is null || !IsConnected)
                throw new IOException("USB 已断开，无法确认 MCU 广播是否停止。");
            // The station cleanup enters this lifecycle lock with a pinned
            // controller epoch. A reconnect before lock acquisition must
            // NOT allow 0x52 to stop a newly attached controller.
            if (requestedEpoch <= 0 ||
                CurrentStationEpoch != requestedEpoch)
                throw new IOException(
                    "周期 CAN 停止前主控 USB 会话已变化；未向新设备发送 0x52。");
            if (fingerprint is not null)
            {
                RequireApprovedMcuBroadcast(fingerprint);
                _link.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.Stop, ReadOnlySpan<byte>.Empty);
            }
            else _link.AuthorizeOneBroadcastStop();
            // A STOP that might reach the MCU retires old deadlines even if
            // its ACK or subsequent status query is lost.
            CancelAllTimedMcuStops();
            await _usb.RequestAsync(StationBroadcastProtocol.Stop,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                .ConfigureAwait(false);
            if (requestedEpoch <= 0 || !IsConnected ||
                CurrentStationEpoch != requestedEpoch)
                throw new IOException("0x52 ACK 后 USB 会话改变，STOP 状态不可用于新设备。");
            // Older MCU firmware may retain a configured (but stopped)
            // table after 0x52. Only the running flag proves STOP.
            _configuredBroadcast.Clear();
            var result = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch)
                throw new IOException(
                    "周期 CAN 0x53 回读期间 USB 会话变化，原设备停止状态未确认。");
            if (result.Running)
                throw new IOException("主控 0x52 已应答，但 0x53 仍报告周期发送中。");
            Record("收到显式 MCU 周期 CAN STOP，所有广播已确认停止。");
            return result;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Remove ONE exact ID using an atomic 0x50 table update.
    /// Other IDs MUST remain running. Not the same as 0x52 STOP_ALL.</summary>
    public Task<McuBroadcastSnapshot> StopMcuBroadcastOneAsync(
        bool extended, uint id, string fingerprint, CancellationToken ct = default,
        long expectedStationEpoch = 0) =>
        StopMcuBroadcastOneCoreAsync(
            extended, id, fingerprint, ct, expectedStationEpoch);

    public Task<McuBroadcastSnapshot> StopManualMcuBroadcastOneAsync(
        bool extended, uint id, CancellationToken ct = default) =>
        StopMcuBroadcastOneCoreAsync(extended, id, null, ct);

    /// <summary>Stop only the exact acknowledged configuration generation.
    /// The revision check is inside the USB lifecycle lock.</summary>
    public Task<McuBroadcastSnapshot> StopMcuBroadcastTaskAsync(bool extended, uint id,
        string fingerprint, long revision, long stationEpoch, CancellationToken ct = default)
    {
        if (revision <= 0 || stationEpoch <= 0)
            throw new ArgumentOutOfRangeException(nameof(revision));
        return StopMcuBroadcastOneCoreAsync(extended, id, fingerprint, ct, stationEpoch, revision);
    }

    private async Task<McuBroadcastSnapshot> StopMcuBroadcastOneCoreAsync(
        bool extended, uint id, string? fingerprint, CancellationToken ct,
        long expectedStationEpoch = 0, long? expectedRevision = null)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Pin both TEST-authored and manual periodic changes to its original station.
            // A USB reconnect can occur while awaiting the device status.
            void RequireOriginalSession()
            {
                if (requestedEpoch <= 0 || !IsConnected ||
                    CurrentStationEpoch != requestedEpoch)
                    throw new IOException(
                        "周期 CAN 单 ID 停止时 USB 会话已变化，禁止操作其他主控。");
            }
            RequireOriginalSession();
            if (expectedRevision is long revision && !IsCurrentBroadcastRevision(extended, id, revision))
                throw new InvalidOperationException("周期任务已被替换或停止，禁止停止同 ID 的新任务。");
            if (fingerprint is null) RequireManualMcuBroadcast();
            else RequireApprovedMcuBroadcast(fingerprint);
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            RequireOriginalSession();
            if (!before.Running || !before.Frames.Any(x =>
                x.Extended == extended && x.Id == id))
                throw new InvalidOperationException("主控当前没有活动的周期 CAN 0x" +
                    id.ToString("X"));

            var remaining = before.Frames.Where(x =>
                x.Extended != extended || x.Id != id).ToArray();
            if (remaining.Length == 0)
            {
                RequireOriginalSession();
                // Old firmware may reject count=0 in 0x50. The last task
                // can simply use the already-supported explicit 0x52.
                if (fingerprint is null) _link!.AuthorizeOneBroadcastStop();
                else _link!.AuthorizePhysicalBroadcast(fingerprint,
                    StationBroadcastProtocol.Stop, ReadOnlySpan<byte>.Empty);
                CancelTimedMcuStop(extended, id);
                await _usb!.RequestAsync(StationBroadcastProtocol.Stop,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
                RequireOriginalSession();
            }
            else
            {
                RequireOriginalSession();
                var payload = StationBroadcastProtocol.Encode(remaining);
                if (fingerprint is null)
                    _link!.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
                        payload, (extended, id));
                else
                    _link!.AuthorizePhysicalBroadcast(fingerprint,
                        StationBroadcastProtocol.SetTable, payload);
                CancelTimedMcuStop(extended, id);
                await _usb!.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                    TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                RequireOriginalSession();
                // The old 0x50 handler stops the table while replacing it.
                // Explicit START restores the other configured IDs.
                _configuredBroadcast.Clear();
                _configuredBroadcast.AddRange(remaining);
                RequireOriginalSession();
                if (fingerprint is null)
                    _link!.AuthorizeManualBroadcast(StationBroadcastProtocol.Start,
                        ReadOnlySpan<byte>.Empty, null);
                else
                    _link!.AuthorizePhysicalBroadcast(fingerprint,
                        StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty);
                await _usb.RequestAsync(StationBroadcastProtocol.Start,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
                RequireOriginalSession();
            }

            if (remaining.Length == 0) _configuredBroadcast.Clear();
            var actual = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            RequireOriginalSession();
            if (actual.Running != (remaining.Length > 0) ||
                !StationBroadcastProtocol.SameTable(remaining, actual.Frames))
                throw new IOException("主控停止指定 CAN ID 后，0x53 状态不符。");
            Record("显式停止主控周期 CAN ID=0x" + id.ToString("X") +
                "；其它 ID 保留在配置表中。");
            return actual;
        }
        finally { _lifecycle.Release(); }
    }
    /// <summary>
    /// An authored finite duration is an explicit stop request. Windows only
    /// owns the stop deadline; MCU owns ALL periodic transmission timing.
    /// The scheduled task survives TEST case completion and grant revocation.
    /// </summary>
    public void ScheduleTimedMcuBroadcastStop(CanFrame frame, int periodMs,
        int durationMs, McuBroadcastSnapshot configured,
        Action<Exception> onFailure, Action onStopped)
    {
        if (durationMs is < 1 or > 1800000)
            throw new ArgumentOutOfRangeException(nameof(durationMs));
        var expected = StationBroadcastProtocol.Entry.FromFrame(frame, periodMs);
        var key = (expected.Extended, expected.Id);
        var generation = configured.StationEpoch;
        var revision = configured.TargetRevision;
        var cancel = new CancellationTokenSource();
        lock (_mcuTimedStopGate)
        {
            if (generation <= 0 || generation != CurrentStationEpoch ||
                !_broadcastRevisions.TryGetValue(key, out var current) || current != revision)
            {
                cancel.Dispose();
                return;
            }
            if (_mcuTimedStops.Remove(key, out var old)) old.Cancel();
            _mcuTimedStops[key] = cancel;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(durationMs, cancel.Token).ConfigureAwait(false);
                if (!IsConnected || CurrentStationEpoch != generation) return;
                if (await StopMcuBroadcastOneTimedAsync(expected, generation, revision,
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
        StationBroadcastProtocol.Entry expected, long generation, long revision,
        CancellationToken ct)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!IsCurrentBroadcastRevision(expected.Extended, expected.Id, revision) ||
                !IsConnected || CurrentStationEpoch != generation ||
                _usb is null || _link is null) return false;
            void RequireOriginalSession()
            {
                if (!IsConnected || CurrentStationEpoch != generation)
                    throw new IOException(
                        "周期 CAN 定时停止期间 USB 主控已重连，未确认原设备状态。");
            }
            var before = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            RequireOriginalSession();
            if (!before.Running) return false;
            var exists = before.Frames.Any(x =>
                x.Id == expected.Id && x.Extended == expected.Extended &&
                x.PeriodMs == expected.PeriodMs &&
                x.Data.AsSpan().SequenceEqual(expected.Data.AsSpan()));
            if (!exists) return false; // already stopped/replaced by a new request
            var remaining = before.Frames.Where(x =>
                x.Id != expected.Id || x.Extended != expected.Extended).ToArray();
            if (remaining.Length == 0)
            {
                RequireOriginalSession();
                _link.AuthorizeOneBroadcastStop();
                await _usb.RequestAsync(StationBroadcastProtocol.Stop,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
                RequireOriginalSession();
                _configuredBroadcast.Clear();
            }
            else
            {
                RequireOriginalSession();
                var payload = StationBroadcastProtocol.Encode(remaining);
                _link.AuthorizeOneBroadcastReduction(payload);
                await _usb.RequestAsync(StationBroadcastProtocol.SetTable, payload,
                    TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                RequireOriginalSession();
                _configuredBroadcast.Clear();
                _configuredBroadcast.AddRange(remaining);
                RequireOriginalSession();
                // The old 0x50 firmware stops its scheduler on SET. Restore
                // surviving IDs explicitly, while a new firmware treats
                // START as idempotent.
                _link.AuthorizeOneBroadcastResume();
                await _usb.RequestAsync(StationBroadcastProtocol.Start,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct)
                    .ConfigureAwait(false);
                RequireOriginalSession();
            }
            var actual = await ReadMcuBroadcastLockedAsync(ct).ConfigureAwait(false);
            RequireOriginalSession();
            if (actual.Running != (remaining.Length > 0) ||
                !StationBroadcastProtocol.SameTable(remaining, actual.Frames))
                throw new IOException("定时停止后主控帧表回读不符；不能宣称已停止。");
            CancelTimedMcuStop(expected.Extended, expected.Id);
            Record("按 TEST 显式持续时间停止 MCU 周期 CAN：0x" +
                expected.Id.ToString("X") + "；其他 ID 不受影响。");
            return true;
        }
        finally { _lifecycle.Release(); }
    }

}
