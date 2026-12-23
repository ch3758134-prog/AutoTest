using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using AutoTest.Specialists.Flash;
using AutoTest.Contracts;
using AutoTest.Devices.Can;
using AutoTest.Devices.Usb;
using AutoTest.Devices.Station;

namespace AutoTest.Application.Production;

/// <summary>
/// One real WinUSB session and one CAN hub for the whole station.
/// Only read-only USB ping and CAN receiving are activated on connect.
/// No mock fallback, automatic CAN transmit, or physical actuation.
/// </summary>
public sealed partial class HardwareConnectionService : IAsyncDisposable, ICanObservationSource
{

    public HardwareConnectionService(bool physicalHardwareAccessAllowed = true) =>
        PhysicalHardwareAccessAllowed = physicalHardwareAccessAllowed;

    public bool PhysicalHardwareAccessAllowed { get; }

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _keyRequestGate = new();
    private uint? _acknowledgedKeyMask;
    private long _acknowledgedKeyEpoch;
    private bool _keyRequestUncertain = true;
    public event Action? KeyRequestStateChanged;

    /// <summary>
    /// Last KEY mask accepted by the USB controller in this connection epoch.
    /// This is NOT a measurement of the five analogue voltages.
    /// Null means no reliable request state is known.
    /// </summary>
    public uint? AcknowledgedKeyRequestMask
    {
        get
        {
            lock (_keyRequestGate)
                return !_keyRequestUncertain && IsConnected &&
                    _acknowledgedKeyEpoch == CurrentStationEpoch
                    ? _acknowledgedKeyMask : null;
        }
    }

    public string KeyRequestStatus
    {
        get
        {
            var mask = AcknowledgedKeyRequestMask;
            if (!mask.HasValue)
                return "KEY 状态未知 · 请重新设置组合";
            if (mask.Value == 0)
                return "KEY：全部断开（主控已确认）";
            var keys = string.Join(" + ", Enumerable.Range(1, 20)
                .Where(n => (mask.Value & (1u << (n - 1))) != 0)
                .Select(n => "K" + n.ToString("00")));
            return "KEY 保持：" + keys + "（主控已确认）";
        }
    }

    private static bool TryDecodeKeyRequest(CanFrame frame, out uint mask)
    {
        mask = 0;
        if (frame.Role != BusRole.KeypadCan ||
            frame.Id != KeypadCommandCodec.KeypadId || frame.Data.Length != 8)
            return false;
        if (frame.Data[0] == 0x80) return true;
        if (frame.Data[0] != 0x01) return false;
        mask = (uint)frame.Data[1] | ((uint)frame.Data[2] << 8) |
            ((uint)(frame.Data[3] & 0x0F) << 16);
        return true;
    }

    private void ReportKeyRequestState()
    {
        foreach (Action callback in KeyRequestStateChanged?.GetInvocationList()
                     .Cast<Action>() ?? Enumerable.Empty<Action>())
            try { callback(); } catch { /* UI must not affect WinUSB. */ }
    }

    private void MarkKeyRequestUnknown()
    {
        lock (_keyRequestGate)
        {
            _keyRequestUncertain = true;
            _acknowledgedKeyMask = null;
            _acknowledgedKeyEpoch = 0;
        }
        ReportKeyRequestState();
    }

    private void ConfirmKeyRequest(CanFrame frame)
    {
        if (!TryDecodeKeyRequest(frame, out var mask)) return;
        lock (_keyRequestGate)
        {
            _acknowledgedKeyMask = mask;
            _acknowledgedKeyEpoch = CurrentStationEpoch;
            _keyRequestUncertain = false;
        }
        ReportKeyRequestState();
    }
    private int _flashSecuritySensitive;
    public bool IsFlashSecuritySensitive => Volatile.Read(ref _flashSecuritySensitive) != 0;

    // The active firmware exposes ECU-only USB 0x42 SET / 0x43 GET.
    // Never infer the feature from unchanged GET_VERSION text: probe 0x43
    // in the actual USB session and bind every readback to station epoch.
    public sealed record EcuCanRateChoice(int Kbps, string Label);
    public static IReadOnlyList<EcuCanRateChoice> EcuCanRateChoices { get; } =
    [
        new(20, "20 kbit/s"), new(50, "50 kbit/s"),
        new(100, "100 kbit/s"), new(125, "125 kbit/s"),
        new(250, "250 kbit/s"), new(500, "500 kbit/s"),
        new(800, "800 kbit/s"), new(1000, "1 Mbit/s")
    ];
    private int _requestedEcuCanBitrateKbps = 500;
    private int _confirmedEcuCanBitrateKbps;
    private long _confirmedEcuCanBitrateEpoch;
    private int _legacyFixed500;
    public event Action<int>? EcuCanBitrateSelectionChanged;
    public int RequestedEcuCanBitrateKbps => Volatile.Read(ref _requestedEcuCanBitrateKbps);
    public int ConfirmedEcuCanBitrateKbps =>
        IsConnected && Interlocked.Read(ref _confirmedEcuCanBitrateEpoch) == CurrentStationEpoch
            ? Volatile.Read(ref _confirmedEcuCanBitrateKbps) : 0;
    public bool IsEcuCanBitrateApplied =>
        ConfirmedEcuCanBitrateKbps == RequestedEcuCanBitrateKbps;
    public string EcuCanBitrateStatus
    {
        get
        {
            var target = RequestedEcuCanBitrateKbps;
            if (!IsConnected) return "未连接 · 目标 " + target + "k";
            int actual = ConfirmedEcuCanBitrateKbps;
            if (actual == 0) return "状态未知 · 请点击应用/读回";
            if (actual != target)
                return "未生效 · 当前 " + actual + "k / 目标 " + target + "k";
            return Volatile.Read(ref _legacyFixed500) != 0
                ? "固件固定 500 kbit/s"
                : "已确认 " + actual + " kbit/s";
        }
    }

    private void PublishEcuCanBaudState()
    {
        foreach (Action<int> subscriber in EcuCanBitrateSelectionChanged?.GetInvocationList()
                     .Cast<Action<int>>() ?? Enumerable.Empty<Action<int>>())
            try { subscriber(RequestedEcuCanBitrateKbps); }
            catch { /* UI notifications must not affect hardware authorization. */ }
    }

    private void SetObservedEcuCanBaud(int kbps, long epoch, bool legacy)
    {
        Volatile.Write(ref _confirmedEcuCanBitrateKbps, kbps);
        Volatile.Write(ref _legacyFixed500, legacy ? 1 : 0);
        Interlocked.Exchange(ref _confirmedEcuCanBitrateEpoch, epoch);
        PublishEcuCanBaudState();
    }

    public void SelectRequestedEcuCanBitrate(int kbps)
    {
        _ = MainControllerCodec.EcuCanBaudCode(kbps);
        // CurrentCount alone is a stale observation: an async FLASH/TEST
        // grant may acquire the same station lock immediately afterwards.
        // Selection is synchronous UI intent, so fail fast rather than
        // waiting on (or blocking) an active physical operation.
        if (!_lifecycle.Wait(0))
            throw new InvalidOperationException(
                "工位正在执行硬件操作，禁止改变 ECU CAN 波特率设置。");
        try
        {
            if (_testRunApproved || _manualCanBatchApproved ||
                _manualKeyActionApproved || IsFlashSecuritySensitive ||
                HasManualCanRowLeases)
                throw new InvalidOperationException(
                    "工位正在执行硬件操作，禁止改变 ECU CAN 波特率设置。");
            Volatile.Write(ref _requestedEcuCanBitrateKbps, kbps);
        }
        finally { _lifecycle.Release(); }
        // Keep the protocol verification in ApplyRequestedEcuCanBitrateAsync.
        // Device readback remains required before DUT CAN is authorized.
        Record("ECU CAN 目标 " + kbps + " kbit/s · 待应用");
        PublishEcuCanBaudState();
    }

    /// <summary>Explicitly set ECU CAN on an idle, connected real controller.
    /// Successful 0x42 ACK is not sufficient; 0x43 must confirm the target in
    /// the same USB session. Firmware 0x05 busy propagates without retrying.</summary>
    public async Task<int> ApplyRequestedEcuCanBitrateAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (_usb?.State != UsbSessionState.Connected ||
                CurrentStationEpoch <= 0)
                throw new IOException("先连接真实 USB 主控再应用 ECU CAN 波特率。");
            if (_testRunApproved || _manualCanBatchApproved ||
                _manualKeyActionApproved || IsFlashSecuritySensitive)
                throw new InvalidOperationException(
                    "TEST、CAN、KEY、FLASH 占用工位期间禁止切换 ECU CAN 波特率。");
            var epoch = CurrentStationEpoch;
            var target = RequestedEcuCanBitrateKbps;
            try
            {
                // Always re-read first, even if the UI previously confirmed a
                // value, to avoid configuring a different live controller.
                int before;
                try
                {
                    before = await MainControllerCodec.ReadEcuCanBaudAsync(_usb, ct);
                }
                catch (UsbDeviceStatusException error)
                    when (error.Command == MainControllerCodec.GetEcuCanBaud &&
                          error.Status == 0x03)
                {
                    if (target != 500)
                        throw new NotSupportedException(
                            "连接的主控固件不支持 ECU CAN 0x42/0x43；只能使用旧固件固定 500k。",
                            error);
                    SetObservedEcuCanBaud(500, epoch, legacy: true);
                    Record("主控不支持 USB 0x43；按旧固件启动固定 500k 使用，未作实际总线测速。");
                    return 500;
                }
                if (before != target)
                {
                    // Any unknown 0x42 outcome must revoke previous confidence.
                    SetObservedEcuCanBaud(0, 0, legacy: false);
                    Record("ECU CAN USB 0x42 申请 " + target +
                        "k；修改前主控 0x43=" + before + "k。");
                    _link!.AuthorizeOneEcuCanBaudChange(MainControllerCodec.EcuCanBaudCode(target));
                    await MainControllerCodec.SetAndVerifyEcuCanBaudAsync(_usb,
                        target, ct);
                }
                if (!_usb.State.Equals(UsbSessionState.Connected) ||
                    CurrentStationEpoch != epoch)
                    throw new IOException("设置 ECU CAN 速率时 USB 会话已变化，状态未知。");
                SetObservedEcuCanBaud(target, epoch, legacy: false);
                Record("ECU CAN 波特率已由主控 USB 0x43 确认 " + target +
                    "k；这不是总线分析仪测得的物理速率。KEY CAN 未修改。");
                return target;
            }
            catch (Exception error)
            {
                SetObservedEcuCanBaud(0, 0, legacy: false);
                Record("ECU CAN 设置/读回失败，已撤销确认，禁止 DUT CAN 发送：" +
                    error.Message);
                throw;
            }
        }
        finally { _lifecycle.Release(); }
    }

    public void RequireConfiguredEcuCanBitrate()
    {
        if (!IsConnected || CurrentStationEpoch <= 0 ||
            !IsEcuCanBitrateApplied)
            throw new InvalidOperationException(
                "ECU CAN 目标码率尚未确认应用：" + EcuCanBitrateStatus +
                "；请停止工位任务，点击“应用/读回”并核实状态后再进行真实 DUT CAN/TEST/FLASH。");
    }
    /// <summary>
    /// Validates the exact physical USB epoch and ECU CAN rate frozen by a
    /// production or full-cycle engineering attempt. Never silently selects
    /// or reconfigures a bitrate while physical operations are authorized.
    /// </summary>
    public void RequireFrozenEcuCanSession(
        long expectedEpoch, int expectedKbps, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (expectedEpoch <= 0 || expectedKbps <= 0 ||
            !IsConnected || CurrentStationEpoch != expectedEpoch ||
            !IsEcuCanBitrateApplied ||
            RequestedEcuCanBitrateKbps != expectedKbps ||
            ConfirmedEcuCanBitrateKbps != expectedKbps)
            throw new IOException(
                "ECU CAN 主控会话或波特率不再符合本次冻结的 " +
                expectedKbps + " kbit/s；停止本次真实执行，不能使用旧授权。");
    }

    private WinUsbByteLink? _link;
    private UsbSessionService? _usb;
    private CanFrameHub? _hub;
    private HardwareCanReceiveBridge? _bridge;
    private CancellationTokenSource? _monitorStop;
    private Task[] _monitorTasks = Array.Empty<Task>();
    public bool IsConnected => _usb?.State == UsbSessionState.Connected;
    public bool HasSession => _usb is not null;
    /// <summary>Discovery identity for the currently ping-confirmed USB session, not an ECU identity.</summary>
    public string? ConnectedDeviceIdentity { get; private set; }
    public string? ConnectedFirmwareVersion { get; private set; }
    private long _ledCapabilityEpoch;
    private long _clampCapabilityEpoch;
    // Capability is confirmed by a successful GET_LEDS response, not by
    // the unchanged v0.4-dev firmware version text.
    public bool HasLedGpioContract => IsConnected && CurrentStationEpoch > 0 &&
        Interlocked.Read(ref _ledCapabilityEpoch) == CurrentStationEpoch;
    /// <summary>
    /// Clamp capability is based on an actual, valid read-only USB 0x19 response
    /// in THIS connection, not on the firmware's display version. The
    /// version string was unchanged across different real firmware versions.
    /// </summary>
    public bool HasV02GpioContract => IsConnected && CurrentStationEpoch > 0 &&
        Interlocked.Read(ref _clampCapabilityEpoch) == CurrentStationEpoch;

    public static bool IsValidClampReadbackPayload(ReadOnlySpan<byte> payload) =>
        payload.Length == 1 && (payload[0] & 0xFC) == 0;
    public ICanFrameHub? ConnectedCanHub => IsConnected ? _hub : null;
    public event Action<string>? EvidenceRecorded;
    public event Action<CanObservation>? FrameObserved;
    /// <summary>Only decoded real USB 0x44 GPIO changes; not KEY_SIM CAN activity.</summary>
    public event Action<ExternalKeyInputEvent>? ExternalKeyObserved;
    /// <summary>
    /// Host-observed successful USB 0x40 ACK, NOT a physical CAN-bus transmit
    /// confirmation or ECU reception. Never expose sensitive FLASH traffic.
    /// </summary>
    public event Action<CanFrame>? FrameTransmitAcknowledged;
    private void PublishTransmitAck(CanFrame frame)
    {
        if (IsFlashSecuritySensitive) return;
        foreach (Action<CanFrame> handler in FrameTransmitAcknowledged?.GetInvocationList()
                     .Cast<Action<CanFrame>>() ?? Enumerable.Empty<Action<CanFrame>>())
        {
            try { handler(frame); }
            catch (Exception error) { Record("CAN TX 监视者异常：" + error.Message); }
        }
    }
    private long _canMonitorDelivered;
    private long _canMonitorObserverErrors;
    /// <summary>Stage-by-stage live RX diagnostics, including before any DBC parsing.
    /// USB 0x41 count is hardware notifications, not proof the DUT transmitted.</summary>
    public string CanReceiveStatus => !IsConnected ? "USB 未连接；无实时接收" :
        "USB 0x41=" + (_usb?.ReceivedCanIndications ?? 0) +
        " / CAN有效=" + (_bridge?.Published ?? 0) +
        " / 帧格式异常=" + (_bridge?.InvalidFrames ?? 0) +
        " / 桥接队列溢出=" + (_bridge?.DroppedBeforeDecode ?? 0) +
        " / USB解帧异常=" + (_usb?.BadUsbFrameCandidates ?? 0) +
        " / 接收订阅=" + (_hub?.SubscriberCount ?? 0) +
        " / 监视交付=" + Interlocked.Read(ref _canMonitorDelivered) +
        " / 视图处理异常=" + Interlocked.Read(ref _canMonitorObserverErrors);
    public long RawCanIndicationCount => _usb?.ReceivedCanIndications ?? 0;
    public long CanIngressDropped => _bridge?.DroppedBeforeDecode ?? 0;
    public long CanMalformedIndications => _bridge?.InvalidFrames ?? 0;
    // Only physical station observer loss invalidates Inspection/TEST.
    // Optional DBC tools and display subscribers own their independent
    // per-subscription loss facts and never poison another physical consumer.
    public long CanSubscriptionDropped => _hub?.EvidenceDropped ?? 0;
    private long _epochCounter;
    private long _currentEpoch;
    public long CurrentStationEpoch => Interlocked.Read(ref _currentEpoch);
    public event Action<long>? ConnectionChanged;

    private void PublishConnectionChanged(long epoch)
    {
        // A defective or already-disposed UI observer must never prevent the
        // physical STOP input or another workspace from seeing USB loss.
        // Each subscriber is independent; this is notification, not a USB
        // request or a new controller ownership path.
        foreach (Action<long> observer in ConnectionChanged?.GetInvocationList()
                     .Cast<Action<long>>() ?? Enumerable.Empty<Action<long>>())
        {
            try { observer(epoch); }
            catch (Exception error) when (error is not OutOfMemoryException and
                not AccessViolationException)
            {
                Record("USB 会话状态观察者异常：" + error.Message);
            }
        }
    }
    private volatile bool _testRunApproved;
    private string? _approvedPlan;
    private int _testRunGrantBudget;
    private int _testRunGrantUsed;
    private DateTimeOffset _testRunRefreshAt;
    private volatile bool _manualCanBatchApproved;
    private string? _manualBatchFingerprint;
    private readonly ConcurrentDictionary<Guid, string> _manualCanRows = new();
    private volatile bool _manualKeyActionApproved;
    private string? _manualKeyActionFingerprint;
    public bool IsManualKeyActionApproved => _manualKeyActionApproved;
    public bool IsManualCanBatchApproved => _manualCanBatchApproved;
    /// <summary>Outstanding manual CAN row leases belong to the actual bench;
    /// model/bitrate changes must wait until each lease is released.</summary>
    public bool HasManualCanRowLeases => !_manualCanRows.IsEmpty;
    public event Action<bool>? ManualCanBatchChanged;
    private void AnnounceManualBatch(bool active)
    {
        try { ManualCanBatchChanged?.Invoke(active); }
        catch (Exception ex) { Record("手动 CAN 任务状态通知失败：" + ex.Message); }
    }
    public bool IsTestRunApproved => _testRunApproved;
    public event Action<bool>? TestRunAuthorizationChanged;
    private void PublishTestRunAuthorization(bool isApproved)
    {
        try { TestRunAuthorizationChanged?.Invoke(isApproved); }
        catch (Exception ex) { Record("Test Run 授权状态通知失败：" + ex.Message); }
    }

    private void Record(string text)
    {
        var entry = DateTimeOffset.Now.ToString("HH:mm:ss.fff") + "  " + text;
        // An already-closed window must never bring down the USB or CAN receiver.
        foreach (Action<string> sink in EvidenceRecorded?.GetInvocationList()
                     .Cast<Action<string>>() ?? Enumerable.Empty<Action<string>>())
        {
            try { sink(entry); } catch { /* Diagnostic observers cannot stop the station. */ }
        }
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        if (!PhysicalHardwareAccessAllowed)
            throw new InvalidOperationException(
                "离线 UI 验收模式已禁用实体设备操作，未执行：主控 USB 连接。");
        await _lifecycle.WaitAsync(cancellationToken);
        UsbSessionService? pending = null;
        try
        {
            if (_usb is not null) throw new InvalidOperationException("请先断开现有连接。");
            var candidates = new WinUsbDiscovery().ListCandidates();
            if (candidates.Count != 1)
                throw new IOException("需要恰好一台已识别的主控板，实际发现 " + candidates.Count +
                    " 台；不会自动选择不明 USB 设备。");
            var candidate = candidates[0];
            Record("USB 发现：" + candidate.DisplayIdentity + "，驱动：" + (candidate.DriverService ?? "未知"));
            var link = new WinUsbByteLink(candidate.DeviceInstanceId);
            link.OperationRecorded += ev =>
                Record("USB " + ev.Operation + "/" + ev.Stage + " " + ev.Outcome +
                    (ev.NativeErrorHex is null ? "" : " " + ev.NativeErrorHex));
            pending = new UsbSessionService(link);
            var externalKeySession = pending;
            pending.AsynchronousResponse += response =>
            {
                if (response.Command != MainControllerCodec.ExternalKeyEvent ||
                    !ReferenceEquals(_usb, externalKeySession) || CurrentStationEpoch == 0)
                    return;
                try
                {
                    var keyEvent = MainControllerCodec.ParseExternalKeyEvent(response);
                    foreach (Action<ExternalKeyInputEvent> observer in ExternalKeyObserved?.GetInvocationList()
                                 .Cast<Action<ExternalKeyInputEvent>>() ??
                                 Enumerable.Empty<Action<ExternalKeyInputEvent>>())
                    {
                        try { observer(keyEvent); }
                        catch (Exception error) { Record("实体 KEY 视图处理失败：" + error.Message); }
                    }
                }
                catch (InvalidDataException error)
                {
                    Record("USB 外部 KEY 事件格式错误：" + error.Message);
                }
            };
            pending.StateChanged += state =>
            {
                if (state != UsbSessionState.Faulted) return;
                Interlocked.Exchange(ref _currentEpoch, 0);
                MarkKeyRequestUnknown();
                Interlocked.Exchange(ref _ledCapabilityEpoch, 0);
                Interlocked.Exchange(ref _clampCapabilityEpoch, 0);
                SetObservedEcuCanBaud(0, 0, legacy: false);
                _link?.RevokePhysicalTestRun();
                _link?.RevokeManualCanBatch();
                _link?.RevokeManualKeySequence();
                _manualKeyActionApproved = false;
                _manualKeyActionFingerprint = null;
                _manualCanBatchApproved = false;
                _manualBatchFingerprint = null;
                _manualCanRows.Clear();
                _link?.RevokeAllManualCanRows();
                AnnounceManualBatch(false);
                _testRunApproved = false;
                _approvedPlan = null;
                PublishTestRunAuthorization(false);
                Record("USB RX 已故障；实体状态 UNKNOWN，需断开旧会话后重新连接。");
                PublishConnectionChanged(0);
            };
            pending.TraceRecorded += trace =>
            {
                if (trace.Kind is "CONNECT_ERROR" or "READ_FAULT" or "REQUEST_TIMEOUT" or
                    "REQUEST_ERROR" or "CONNECTED" or "DISCONNECTED")
                    Record("SESSION " + trace.Kind + " G" + trace.Generation +
                        (trace.Detail is null ? "" : " " + trace.Detail));
            };
            await pending.ConnectAsync(cancellationToken);
            // An acknowledged F0 ping confirms the protocol path, not CAN bus/ECU power.
            var ping = await pending.RequestAsync(MainControllerCodec.Ping, ReadOnlyMemory<byte>.Empty,
                TimeSpan.FromSeconds(2), cancellationToken);
            if (!ping.Payload.AsSpan().SequenceEqual("PONG"u8))
                throw new InvalidDataException("USB PING returned an unexpected payload.");
            var version = await pending.RequestAsync(MainControllerCodec.GetVersion,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(2), cancellationToken);
            if (version.Payload.Length is < 1 or > 80 ||
                version.Payload.Any(value => value < 0x20 || value > 0x7E))
                throw new InvalidDataException("GET_VERSION did not return printable ASCII.");
            ConnectedFirmwareVersion = Encoding.ASCII.GetString(version.Payload);
            Record("GET_VERSION：" + ConnectedFirmwareVersion +
                "（设备自报版本，不是固件哈希或烧录内容证据）");
            // Probe the actual firmware. GET_VERSION is NOT a capability
            // discriminator; the old and new firmware use the same label.
            int observedRate = 0;
            bool legacy500 = false;
            try
            {
                observedRate = await MainControllerCodec.ReadEcuCanBaudAsync(
                    pending, cancellationToken);
                Record("ECU CAN 0x43 实际配置读回：" + observedRate + "k。");
            }
            catch (UsbDeviceStatusException error)
                when (error.Command == MainControllerCodec.GetEcuCanBaud &&
                      error.Status == 0x03)
            {
                // Only a proven command-not-supported response permits
                // compatibility with the pre-0x42 firmware's fixed 500k.
                observedRate = 500;
                legacy500 = true;
                Record("主控返回 ECU CAN 0x43 ERR_CMD：按旧版固定 500k 兼容。");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Record("ECU CAN 0x43 查询失败：" + error.Message +
                    "；状态未知，需重试应用/读回才能发送 DUT CAN。");
            }
            // Read-only feature discovery. A GET_VERSION label is not a
            // device capability: ask the real MCU for both clamp GPIO bits.
            // A failed read never breaks USB or forces fake fixture support;
            // the user can retry the read after connection.
            bool hasClampReadback = false;
            try
            {
                var clampReply = await pending.RequestAsync(
                    MainControllerCodec.GetClamps, ReadOnlyMemory<byte>.Empty,
                    TimeSpan.FromSeconds(2), cancellationToken);
                hasClampReadback = IsValidClampReadbackPayload(clampReply.Payload);
                Record(hasClampReadback
                    ? "夹具 0x19 GPIO 读回有效；本次连接可使用 0x18 双通道控制"
                    : "夹具 0x19 响应格式异常；不会发送夹具写入");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Record("夹具 0x19 GPIO 读取未成功：" + error.Message +
                    "；夹具写入暂不可用，可重新读取 GPIO。");
            }
            ConnectedDeviceIdentity = candidate.DisplayIdentity;
            _link = link;
            _usb = pending;
            _hub = new CanFrameHub();
            _bridge = new HardwareCanReceiveBridge(pending, _hub,
                suppressObservation: () => IsFlashSecuritySensitive);
            _bridge.Trace += trace =>
            {
                if (!trace.Valid) Record("CAN RX 异常：" + trace.Detail);
            };
            // Bind every CAN observer to the exact connected USB generation
            // BEFORE scheduling its asynchronous hub reader. Old buffered
            // frames may be drained by a canceled reader, but must never
            // reach a new station capture or the engineering CAN monitor.
            var observationEpoch = Interlocked.Increment(ref _epochCounter);
            Interlocked.Exchange(ref _currentEpoch, observationEpoch);
            _monitorStop = new CancellationTokenSource();
            _monitorTasks = new[]
            {
                ObserveBusAsync(_hub, BusRole.DutCan, observationEpoch, _monitorStop.Token),
                ObserveBusAsync(_hub, BusRole.KeypadCan, observationEpoch, _monitorStop.Token)
            };
            Interlocked.Exchange(ref _clampCapabilityEpoch,
                hasClampReadback ? CurrentStationEpoch : 0);
            MarkKeyRequestUnknown();
            SetObservedEcuCanBaud(observedRate,
                observedRate == 0 ? 0 : CurrentStationEpoch, legacy500);
            PublishConnectionChanged(CurrentStationEpoch);
            Record("主控连接确认；ECU CAN（A1/A12）、KEY CAN（B1/B11）；接收监视已启动。");
        }
        catch
        {
            if (_usb is null && pending is not null)
            {
                try { await pending.DisposeAsync(); }
                catch (Exception e) { Record("连接清理失败：" + e.Message); }
            }
            throw;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Real USB 0x45 request for current debounced PTC7/6/5 levels.</summary>
    public async Task<ExternalKeyInputSnapshot> ReadExternalKeyInputsAsync(
        CancellationToken cancellationToken = default)
    {
        var session = _usb;
        var epoch = CurrentStationEpoch;
        if (session is null || !IsConnected || epoch <= 0)
            throw new IOException("主控板未连接，无法读取实体 KEY 输入。");
        var snapshot = await MainControllerCodec.ReadExternalKeyInputsAsync(
            session, cancellationToken);
        if (CurrentStationEpoch != epoch || !ReferenceEquals(_usb, session))
            throw new IOException("主控连接已改变，实体 KEY 快照不可沿用。");
        return snapshot;
    }

    private async Task ObserveBusAsync(CanFrameHub hub, BusRole role,
        long observationEpoch, CancellationToken ct)
    {
        try
        {
            var spec = new CanSubscriptionSpec(role, ImmutableArray<uint>.Empty,
                CanBackpressurePolicy.DropWithLossFact, 1024)
            {
                EvidenceCritical = true
            };
            await foreach (var frame in hub.SubscribeAsync(spec, ct).ConfigureAwait(false))
            {
                // Canceled/old CAN traffic is neither a fresh ECU observation
                // nor evidence for the new inspection, even when the same
                // physical USB path reconnects with a different generation.
                if (ct.IsCancellationRequested ||
                    CurrentStationEpoch != observationEpoch ||
                    !ReferenceEquals(_hub, hub))
                    break;
                if (IsFlashSecuritySensitive) continue; // Do not publish raw Seed/Key frames.
                // A closed window or bad UI observer must never terminate the
                // long-lived CAN receiver for all tools and tests.
                foreach (Action<CanObservation> observer in FrameObserved?.GetInvocationList()
                             .Cast<Action<CanObservation>>() ?? Enumerable.Empty<Action<CanObservation>>())
                {
                    // Stop even within an already-enumerated observer list if
                    // a STOP, USB fault or handover changed the physical epoch
                    // after the hub supplied this observation.
                    if (ct.IsCancellationRequested ||
                        CurrentStationEpoch != observationEpoch ||
                        !ReferenceEquals(_hub, hub))
                        break;
                    try { observer(frame); Interlocked.Increment(ref _canMonitorDelivered); }
                    catch (Exception e)
                    {
                        var failures = Interlocked.Increment(ref _canMonitorObserverErrors);
                        if (failures == 1 || (failures & (failures - 1)) == 0)
                            Record("CAN 监视视图处理失败 #" + failures + "：" + e.Message);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { Record("CAN 监视异常：" + e.Message); }
    }

    /// <summary>One physically authorized classic CAN frame. The transport fence consumes
    /// the consent before native USB write; firmware ACK is not proof of DUT receipt.</summary>
    public async Task SendCanOnceAsync(CanFrame frame, string exactConfirmation,
        CancellationToken cancellationToken = default)
    {
        var requestedEpoch = CurrentStationEpoch;
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                session?.State != UsbSessionState.Connected || _link is null)
                throw new IOException("CAN 单发来自已失效 USB 会话，禁止向新主控发送。");
            if (frame.Role == BusRole.DutCan) RequireConfiguredEcuCanBitrate();
            if (_testRunApproved || (_manualKeyActionApproved && frame.Role == BusRole.KeypadCan) ||
                (_manualCanBatchApproved && frame.Role != BusRole.KeypadCan))
                throw new InvalidOperationException("ECU CAN 周期任务运行期间，仅允许同一工位已授权的 KEY CAN 按键命令。");
            var map = StationCanWiring.Current;
            var payload = CanFrameCodec.ToUsbPayload(frame, map);
            _link.AuthorizeOneCanTransmission(payload, exactConfirmation);
            Record("CAN TX 授权：" + frame.Role + " ID=0x" + frame.Id.ToString("X") +
                " data=" + Convert.ToHexString(frame.Data.ToArray()));
            if (TryDecodeKeyRequest(frame, out _)) MarkKeyRequestUnknown();
            await session.RequestAsync(MainControllerCodec.CanSend, payload,
                TimeSpan.FromSeconds(3), cancellationToken);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "CAN 单发 0x40 应答时 USB 会话发生变化，发送结果不能确认。");
            ConfirmKeyRequest(frame);
            PublishTransmitAck(frame);
            Record("CAN TX 设备 ACK；不能据此认定 DUT 已收到该帧。");
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>A complete KEY action is authorized once; writes are ordered at USB fence.</summary>
    public async Task AuthorizeManualKeyActionAsync(string fingerprint, string confirmation,
        IReadOnlyList<CanFrame> frames, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (_usb?.State != UsbSessionState.Connected || _link is null ||
                _testRunApproved || _manualKeyActionApproved)
                throw new InvalidOperationException("USB 未连接或 KEY/TEST 任务正在运行。");
            if (frames.Count is < 1 or > 512 || frames.Any(frame => frame.Role != BusRole.KeypadCan))
                throw new ArgumentException("KEY 动作只能使用 KEY CAN 发送帧。");
            var map = StationCanWiring.Current;
            var data = frames.Select(frame => CanFrameCodec.ToUsbPayload(frame, map)).ToArray();
            _link.AuthorizeManualKeySequence(fingerprint, confirmation, data);
            _manualKeyActionFingerprint = fingerprint;
            _manualKeyActionApproved = true;
            Record("KEY_SIM 序列授权，段数=" + frames.Count + " SHA=" + fingerprint);
        }
        finally { _lifecycle.Release(); }
    }

    public async Task SendManualKeyStepAsync(CanFrame frame, string fingerprint, CancellationToken ct = default)
    {
        var requestedEpoch = CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                !_manualKeyActionApproved || _manualKeyActionFingerprint != fingerprint ||
                session?.State != UsbSessionState.Connected || _testRunApproved ||
                frame.Role != BusRole.KeypadCan)
                throw new UnauthorizedAccessException("当前 USB 会话没有有效 KEY 序列授权。");
            var payload = CanFrameCodec.ToUsbPayload(frame,
                StationCanWiring.Current);
            if (TryDecodeKeyRequest(frame, out _)) MarkKeyRequestUnknown();
            await session.RequestAsync(MainControllerCodec.CanSend, payload,
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "手动 KEY_SIM 0x40 ACK 时 USB 会话变化，输出状态未知。");
            ConfirmKeyRequest(frame);
            Record("KEY CAN 主控 ACK：0x" + frame.Id.ToString("X") +
                " DATA=" + Convert.ToHexString(frame.Data.AsSpan()) +
                "（非五路电压或 ECU 识别确认）");
        }
        finally { _lifecycle.Release(); }
    }

    public async Task RevokeManualKeyActionAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            _link?.RevokeManualKeySequence();
            _manualKeyActionApproved = false;
            _manualKeyActionFingerprint = null;
            Record("KEY 序列授权撤销；未发送任何 KEY 释放帧。" + KeyRequestStatus);
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Permit one exact ECU CAN frame for this connection. Each row
    /// can stop without revoking any other row's authorization.</summary>
    public async Task<Guid> AuthorizeManualCanRowAsync(CanFrame frame, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (_usb?.State != UsbSessionState.Connected || _link is null ||
                _testRunApproved || _manualBatchFingerprint is not null ||
                IsFlashSecuritySensitive)
                throw new InvalidOperationException("USB 未连接或 TEST/FLASH 占用 ECU CAN。");
            if (frame.Role != BusRole.DutCan)
                throw new ArgumentException("只能在 ECU CAN 上发送手动报文。");
            RequireConfiguredEcuCanBitrate();
            var payload = CanFrameCodec.ToUsbPayload(frame, StationCanWiring.Current);
            var token = Guid.NewGuid();
            _link.AuthorizeManualCanRow(token, payload);
            if (!_manualCanRows.TryAdd(token, Convert.ToHexString(payload)))
            {
                _link.RevokeManualCanRow(token);
                throw new InvalidOperationException("CAN 发送授权标识冲突。");
            }
            if (!_manualCanBatchApproved)
            {
                _manualCanBatchApproved = true;
                AnnounceManualBatch(true);
            }
            return token;
        }
        finally { _lifecycle.Release(); }
    }

    public async Task SendManualCanRowAsync(CanFrame frame, Guid token, CancellationToken ct)
    {
        var requestedEpoch = CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                session?.State != UsbSessionState.Connected || _testRunApproved ||
                frame.Role != BusRole.DutCan)
                throw new IOException("当前主控连接不可发送 ECU CAN。");
            RequireConfiguredEcuCanBitrate();
            var payload = CanFrameCodec.ToUsbPayload(frame, StationCanWiring.Current);
            if (!_manualCanRows.TryGetValue(token, out var granted) ||
                !string.Equals(granted, Convert.ToHexString(payload), StringComparison.Ordinal))
                throw new UnauthorizedAccessException("报文授权已经失效或发送内容发生改变。");
            await session.RequestAsync(MainControllerCodec.CanSend, payload,
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "手动 ECU CAN 0x40 应答时 USB 主控已变化，发送结果不可确认。");
            PublishTransmitAck(frame);
        }
        finally { _lifecycle.Release(); }
    }

    public async Task RevokeManualCanRowAsync(Guid token)
    {
        await _lifecycle.WaitAsync();
        try
        {
            _link?.RevokeManualCanRow(token);
            _manualCanRows.TryRemove(token, out _);
            if (_manualCanRows.Count == 0 && _manualBatchFingerprint is null)
            {
                _manualCanBatchApproved = false;
                AnnounceManualBatch(false);
            }
        }
        finally { _lifecycle.Release(); }
    }

    public async Task SendManualBenchCanOnceAsync(CanFrame frame,
        CancellationToken ct = default)
    {
        var token = await AuthorizeManualCanRowAsync(frame, ct);
        try { await SendManualCanRowAsync(frame, token, ct); }
        finally { await RevokeManualCanRowAsync(token); }
    }

    /// <summary>Authorize a bounded snapshot of ECU CAN frames, not an open-ended raw CAN route.</summary>
    public async Task AuthorizeManualCanBatchAsync(string fingerprint, string confirmation,
        IReadOnlyList<CanFrame> frames, int? maxWrites = 3000, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (_usb?.State != UsbSessionState.Connected || _link is null ||
                _testRunApproved || _manualCanBatchApproved)
                throw new InvalidOperationException("USB 未连接或工位正在运行其他 CAN/TEST 任务。");
            RequireConfiguredEcuCanBitrate();
            var map = StationCanWiring.Current;
            var payloads = frames.Select(frame => CanFrameCodec.ToUsbPayload(frame, map)).ToArray();
            _link.AuthorizeManualCanBatch(fingerprint, confirmation, payloads, maxWrites);
            _manualBatchFingerprint = fingerprint;
            _manualCanBatchApproved = true;
            AnnounceManualBatch(true);
            Record("手动 ECU CAN 任务已授权：报文数=" + frames.Count + " SHA=" + fingerprint +
                (maxWrites.HasValue ? "，最多 " + maxWrites + " 次写入 / 5 分钟。" : "，持续发送至停止或当前 USB 会话结束。"));
        }
        finally { _lifecycle.Release(); }
    }

    public async Task SendManualBatchCanAsync(CanFrame frame, string fingerprint, CancellationToken ct = default)
    {
        var requestedEpoch = CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                !_manualCanBatchApproved || _manualBatchFingerprint != fingerprint ||
                session?.State != UsbSessionState.Connected || _testRunApproved ||
                frame.Role != BusRole.DutCan)
                throw new UnauthorizedAccessException("没有当前有效的 ECU CAN 手动发送授权。");
            RequireConfiguredEcuCanBitrate();
            var payload = CanFrameCodec.ToUsbPayload(frame,
                StationCanWiring.Current);
            await session.RequestAsync(MainControllerCodec.CanSend, payload,
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "手动 CAN 批量 0x40 ACK 时主控会话改变，不能确认本次发送。");
            PublishTransmitAck(frame);
        }
        finally { _lifecycle.Release(); }
    }

    public async Task RevokeManualCanBatchAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            _link?.RevokeManualCanBatch();
            // ECU CAN and KEY CAN are separate manual tasks.
            _manualCanBatchApproved = false;
            _manualBatchFingerprint = null;
            _manualCanRows.Clear();
            _link?.RevokeAllManualCanRows();
            AnnounceManualBatch(false);
            Record("ECU CAN 任务已停止；不代表 ECU 电气状态发生改变。");
        }
        finally { _lifecycle.Release(); }
    }

    private void RequireV02GpioContract()
    {
        if (!HasV02GpioContract)
            throw new InvalidOperationException(
                "主控夹具 GPIO 读取尚未成功。请连接 USB 并点“读夹具 GPIO”；" +
                "读取成功后可直接压紧/释放。未确认协议前不向未知硬件写入 0x18。");
    }

    /// <summary>Read MCU GPIO only; not J1 voltage or ECU ignition state.</summary>
    public async Task<bool> ReadIgnLevelAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (!IsConnected)
                throw new IOException("USB 主控未连接，无法读取 IGN GPIO。");
            var response = await _usb!.RequestAsync(MainControllerCodec.GetIgn,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct);
            if (response.Payload.Length != 1 || response.Payload[0] > 1)
                throw new InvalidDataException("GET_IGN must return a single GPIO bit.");
            Record("GET_IGN MCU GPIO=" + response.Payload[0] + "（非 J1 实测电压）");
            return response.Payload[0] == 1;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>
    /// This READ itself discovers/refreshes clamp capability, even if the
    /// initial connection probe failed. It never actuates a physical output.
    /// </summary>
    public async Task<byte> ReadClampLevelsAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (!IsConnected || _usb is null || CurrentStationEpoch <= 0)
                throw new IOException("主控 USB 未连接，请先连接设备。");
            try
            {
                var response = await _usb.RequestAsync(MainControllerCodec.GetClamps,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct);
                if (!IsValidClampReadbackPayload(response.Payload))
                    throw new InvalidDataException("GET_CLAMPS 返回格式不合法，应只有两路 GPIO 位。");
                Interlocked.Exchange(ref _clampCapabilityEpoch, CurrentStationEpoch);
                Record("夹具 GPIO 读回 0x" + response.Payload[0].ToString("X2"));
                return response.Payload[0];
            }
            catch
            {
                Interlocked.Exchange(ref _clampCapabilityEpoch, 0);
                throw;
            }
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Read six MCU LED GPIO levels through Main_Control 0x1B.
    /// A valid response proves command compatibility, not external LED voltage.</summary>
    public async Task<byte> ReadLedLevelsAsync(CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (!IsConnected)
                throw new IOException("USB 主控未连接，无法读取 LED GPIO。");
            try
            {
                var response = await _usb!.RequestAsync(MainControllerCodec.GetLeds,
                    ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct);
                if (response.Payload.Length != 1 || (response.Payload[0] & 0xC0) != 0)
                    throw new InvalidDataException("GET_LEDS must return 1 byte, bits 0..5 only.");
                Interlocked.Exchange(ref _ledCapabilityEpoch, CurrentStationEpoch);
                Record("GET_LEDS MCU GPIO 0x" + response.Payload[0].ToString("X2") +
                    "（非高边输出电压或 LED 实际点亮证明）");
                return response.Payload[0];
            }
            catch
            {
                Interlocked.Exchange(ref _ledCapabilityEpoch, 0);
                throw;
            }
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Individual LED GPIO request: 0x1A [index=1..6, level=0/1].
    /// Never writes the 0x1C group mask automatically or controls RL_DRV.</summary>
    public async Task SendManualLedAsync(byte index, bool on, string exactConfirmation,
        CancellationToken ct = default)
    {
        if (index is < 1 or > 6) throw new ArgumentOutOfRangeException(nameof(index));
        var requestedEpoch = CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                !IsConnected || session is null)
                throw new IOException("手动 LED 命令已失去原 USB 会话。");
            if (!HasLedGpioContract || _link is null || session is null)
                throw new InvalidOperationException(
                    "LED 控制尚未确认：请先在本次 USB 连接中读取六路 LED GPIO (0x1B)。");
            if (_testRunApproved)
                throw new InvalidOperationException("自动测试正在占用工位，禁止手动 LED 动作。");
            _link.AuthorizeOneLedChange(index, on, exactConfirmation);
            var payload = new byte[] { index, on ? (byte)1 : (byte)0 };
            Record("LED" + index + " 请求" + (on ? "开启" : "关闭") +
                " USB 0x1A " + Convert.ToHexString(payload));
            await session.RequestAsync(MainControllerCodec.SetLed, payload,
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException("手动 LED ACK 时 USB 会话已切换，不能确认状态。");
            Record("LED" + index + " 主控 USB ACK；实际端子电压、负载状态尚未验证。");
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>0x18 [clamp=1/2, state=0/1]. Other clamp is unchanged.
    /// Transport authorization consumes one exact request before USB writing.</summary>
    public async Task SendManualClampAsync(byte clamp, bool press, string exactConfirmation,
        CancellationToken ct = default)
    {
        if (clamp is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(clamp));
        var requestedEpoch = CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                !IsConnected || session is null)
                throw new IOException("手动夹具命令已失去原 USB 主控会话。");
            RequireV02GpioContract();
            if (_testRunApproved || _link is null)
                throw new InvalidOperationException("自动测试占用工位或无实体连接；禁止手动夹具动作。");
            _link.AuthorizeOneClampChange(clamp, press, exactConfirmation);
            var data = new byte[] { clamp, press ? (byte)1 : (byte)0 };
            Record("夹具" + clamp + " 请求" + (press ? "压紧" : "释放") +
                "，原始请求=" + Convert.ToHexString(data));
            await session.RequestAsync(MainControllerCodec.SetClamp, data,
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException("手动夹具 ACK 时主控已切换，实体状态待核查。");
            Record("夹具" + clamp + " 主控 USB ACK；实际夹具到位未测量。");
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>
    /// Arm the exact fixture channels for ONE explicitly approved engineering
    /// station run. This is not manual-bench consent, and is not a TEST/FLASH
    /// grant. It may only be used between the dedicated physical stages.
    /// </summary>
    public async Task AuthorizeStationFixtureRunAsync(string runFingerprint,
        byte allowedOutputMask, bool allowIgn, CancellationToken ct = default,
        long expectedStationEpoch = 0)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (requestedEpoch <= 0 || !IsConnected ||
                CurrentStationEpoch != requestedEpoch)
                throw new IOException(
                    "工位夹具授权请求的 USB 主控已发生切换；拒绝新会话继承。");
            // The 0x18/0x19 clamp protocol is version-gated. An IGN-only
            // engineering station uses the older independent 0x12/0x13 path.
            if (allowedOutputMask != 0) RequireV02GpioContract();
            if (_testRunApproved || _manualCanBatchApproved || _manualKeyActionApproved ||
                _usb?.State != UsbSessionState.Connected || _link is null)
                throw new InvalidOperationException(
                    "夹具运行作用域需要空闲、已验证固件协议的真实主控会话。");
            _link.AuthorizeStationFixtureScope(runFingerprint,
                "AUTHORIZE STATION FIXTURE " + runFingerprint, allowedOutputMask, allowIgn);
            Record("已授权本次工位装夹：" + runFingerprint +
                " · 输出掩码 0x" + allowedOutputMask.ToString("X2") +
                " · 有效期受限；正式机械到位未获确认。");
        }
        finally { _lifecycle.Release(); }
    }

    public async Task RevokeStationFixtureRunAsync(
        string runFingerprint, long expectedStationEpoch = 0)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync();
        try
        {
            if (requestedEpoch <= 0 || !IsConnected ||
                CurrentStationEpoch != requestedEpoch || _link is null)
                throw new IOException(
                    "夹具授权撤销期间 USB 主控会话已变化，原会话状态不能确认。");
            _link.RevokeStationFixtureScope(runFingerprint);
            Record("本次工位夹具输出授权已撤销；" +
                "不代表气缸已释放或机械位置安全。");
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>
    /// Send one station-owned 0x18 command and require fresh 0x19 GPIO
    /// readback. A GPIO echo is never a pneumatic/mechanical position sensor.
    /// A failed ACK/readback is UNKNOWN; do NOT retry actuation automatically.
    /// </summary>
    public async Task<byte> SendStationFixtureAsync(
        byte clamp, bool outputHigh, string runFingerprint,
        CancellationToken ct = default, bool? logicalPress = null,
        long expectedStationEpoch = 0)
    {
        if (clamp is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(clamp));
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            var lockedEpoch = CurrentStationEpoch;
            if (requestedEpoch <= 0 || lockedEpoch != requestedEpoch ||
                !IsConnected || session is null)
                throw new IOException(
                    "夹具命令已失去原 USB 会话，拒绝向其他主控发送 GPIO。");
            RequireV02GpioContract();
            if (_testRunApproved || _usb?.State != UsbSessionState.Connected ||
                _link is null || IsFlashSecuritySensitive)
                throw new InvalidOperationException(
                    "当前 FLASH/TEST 或主控连接状态不允许发送夹具动作。");
            _link.AuthorizeStationFixtureChange(runFingerprint, clamp, outputHigh);
            Record("工位夹具" + clamp + " " +
                (logicalPress is null ? "输出设定" : logicalPress.Value ? "请求压紧" : "请求释放") +
                " · GPIO " + (outputHigh ? "HIGH" : "LOW") +
                " · 本次冻结工位工艺，非手动授权");
            await session.RequestAsync(MainControllerCodec.SetClamp,
                new byte[] { clamp, outputHigh ? (byte)1 : (byte)0 },
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "夹具 0x18 应答期间 USB 会话改变；不能继续 0x19 并视为成功。");
            var answer = await session.RequestAsync(MainControllerCodec.GetClamps,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "夹具 0x19 回读期间 USB 会话改变；实体状态必须人工核查。");
            if (answer.Payload.Length != 1 || (answer.Payload[0] & 0xFC) != 0)
                throw new InvalidDataException("夹具 GPIO 回读帧不合法，实体状态 UNKNOWN。");
            var levels = answer.Payload[0];
            if (((levels >> (clamp - 1)) & 1) != (outputHigh ? 1 : 0))
                throw new IOException("夹具" + clamp + " MCU GPIO 回读与请求不一致，" +
                    "停止后续 FLASH/TEST，不能判定实际机械到位。");
            Record("工位夹具" + clamp + " USB ACK / MCU GPIO 回读一致 0x" +
                levels.ToString("X2") + "；实际气缸/阀位仍未测量。");
            return levels;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Station-owned IGN write, allowed only between FLASH/TEST
    /// scopes with a one-shot permission derived from the same frozen run.
    /// GPIO readback is never proof of ECU IGN rail voltage.</summary>
    public async Task<bool> SendStationIgnAsync(bool on, string runFingerprint,
        CancellationToken ct = default,
        Action? immediatelyBeforeDispatch = null,
        long expectedStationEpoch = 0)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || !IsConnected ||
                CurrentStationEpoch != requestedEpoch || session is null)
                throw new IOException(
                    "IGN 指令已失去原 USB 会话，拒绝向其他主控发送。");
            if (_testRunApproved || session.State != UsbSessionState.Connected ||
                _link is null || IsFlashSecuritySensitive)
                throw new InvalidOperationException("当前 FLASH/TEST 或主控会话不允许工位 IGN 动作。");
            _link.AuthorizeStationIgnChange(runFingerprint, on);
            // Attach the first-frame observation only after winning the
            // station lock and validating exact hardware authorization.
            // Arming earlier might accept pre-IGN CAN traffic as readiness.
            // Arming after the USB ACK can miss an ECU's one-shot boot frame.
            immediatelyBeforeDispatch?.Invoke();
            await session.RequestAsync(MainControllerCodec.SetIgn,
                new byte[] { on ? (byte)1 : (byte)0 },
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "IGN 0x12 应答期间主控会话改变，不能继续读取或确认输出。");
            var reply = await session.RequestAsync(MainControllerCodec.GetIgn,
                ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "IGN 0x13 回读期间 USB 会话改变，IGN 状态必须人工核查。");
            if (reply.Payload.Length != 1 || reply.Payload[0] > 1 ||
                (reply.Payload[0] == 1) != on)
                throw new IOException("工位 IGN USB ACK / GPIO 回读不一致；实际电气状态 UNKNOWN。");
            Record("工位 IGN " + (on ? "ON" : "OFF") +
                " USB ACK / MCU GPIO 一致；ECU IGN 端子电压未测量。");
            return reply.Payload[0] == 1;
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>One explicit manual IGN request. Transport consumes the exact
    /// confirmation before the USB write; ACK is not proof of ECU electrical state.</summary>
    public async Task SendManualIgnAsync(bool on, string exactConfirmation,
        CancellationToken cancellationToken = default)
    {
        var requestedEpoch = CurrentStationEpoch;
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                session?.State != UsbSessionState.Connected || _link is null)
                throw new IOException("手动 IGN 请求属于旧 USB 会话，禁止向新主控发送。");
            if (_testRunApproved)
                throw new InvalidOperationException("自动 TEST 占用工位，手动 IGN 被锁定。");
            // IGN 0x12 predates the experimental independent-clamp version string.
            // Do not couple established IGN control to the newer clamp payload contract.
            _link.AuthorizeOneIgnChange(on, exactConfirmation);
            Record("IGN 单次授权：" + (on ? "ON" : "OFF"));
            await session.RequestAsync(MainControllerCodec.SetIgn,
                new byte[] { on ? (byte)1 : (byte)0 },
                TimeSpan.FromSeconds(3), cancellationToken);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException("手动 IGN ACK 时 USB 会话变化，不能确认输出。");
            Record("IGN 设备 ACK：" + (on ? "ON" : "OFF") +
                "；实际 ECU 引脚电压及点火状态未测量。");
        }
        finally { _lifecycle.Release(); }
    }

    // Refresh the same operator-approved TEST scope under the device lifecycle
    // lock. Never add CAN IDs or any new output privileges.
    private void RefreshTestRunGrantIfNeeded(string fingerprint)
    {
        if (_link is null || _testRunGrantBudget <= 0) return;
        if (_testRunGrantUsed < _testRunGrantBudget * 3 / 4 &&
            DateTimeOffset.UtcNow < _testRunRefreshAt) return;
        _link.RefreshPhysicalTestRun(fingerprint, _testRunGrantBudget);
        _testRunGrantUsed = 0;
        _testRunRefreshAt = DateTimeOffset.UtcNow.AddMinutes(5);
        Record("TEST 运行许可已续期；授权 CAN ID 与运行范围未改变。");
    }

    /// <summary>Explicit operator approval for a pinned run; never issued on USB connect.</summary>
    public async Task AuthorizeTestRunAsync(string fingerprint, string confirmation,
        IReadOnlyCollection<(byte Port, bool Extended, uint Id)> allowedCan, bool allowIgn,
        CancellationToken ct = default, int maxWrites = 1000,
        long expectedStationEpoch = 0, IEnumerable<TestDiagnosticScope>? diagnostics = null)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                !IsConnected)
                throw new IOException(
                    "TEST 授权前 USB 会话已切换，不能把旧工程授权给新主控。");
            if (_testRunApproved || _manualCanBatchApproved || _manualKeyActionApproved ||
                _usb?.State != UsbSessionState.Connected || _link is null)
                throw new InvalidOperationException("Test run requires an idle connected session.");
            _link.AuthorizePhysicalTestRun(fingerprint, confirmation, allowedCan, allowIgn,
                maxWrites, diagnostics);
            _testRunApproved = true;
            _approvedPlan = fingerprint;
            _testRunGrantBudget = maxWrites;
            _testRunGrantUsed = 0;
            _testRunRefreshAt = DateTimeOffset.UtcNow.AddMinutes(5);
            PublishTestRunAuthorization(true);
            Record("已人工批准物理测试运行 SHA=" + fingerprint +
                "；最多 " + maxWrites + " 次授权写入 / 10 分钟 / 当前 USB 会话。");
        }
        finally { _lifecycle.Release(); }
    }

    public async Task RevokeTestRunAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            _link?.RevokePhysicalTestRun();
            _testRunApproved = false;
            _approvedPlan = null;
            _testRunGrantBudget = 0;
            _testRunGrantUsed = 0;
            PublishTestRunAuthorization(false);
            Record("物理测试运行授权已撤销。");
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>Only a run with a previous explicit typed operator authorization can write.</summary>
    public async Task SendTestCanAsync(CanFrame frame, string fingerprint,
        CancellationToken ct = default, long expectedStationEpoch = 0)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                !_testRunApproved || _approvedPlan != fingerprint ||
                session?.State != UsbSessionState.Connected)
                throw new UnauthorizedAccessException("No live approved test plan.");
            if (frame.Role == BusRole.DutCan) RequireConfiguredEcuCanBitrate();
            var payload = CanFrameCodec.ToUsbPayload(frame,
                StationCanWiring.Current);
            RefreshTestRunGrantIfNeeded(fingerprint);
            if (TryDecodeKeyRequest(frame, out _)) MarkKeyRequestUnknown();
            await session.RequestAsync(MainControllerCodec.CanSend, payload,
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "真实 TEST CAN 0x40 应答期间 USB 主控已切换；输出状态 UNKNOWN。");
            ConfirmKeyRequest(frame);
            _testRunGrantUsed++;
            PublishTransmitAck(frame);
            Record("测试 CAN 写入设备 ACK：CAN" + payload[0] + " 0x" +
                frame.Id.ToString("X") + "；尚不能证明 DUT 已响应。");
        }
        finally { _lifecycle.Release(); }
    }

    public async Task SendTestIgnAsync(bool on, string fingerprint,
        CancellationToken ct = default, long expectedStationEpoch = 0)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        try
        {
            var session = _usb;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                !_testRunApproved || _approvedPlan != fingerprint ||
                session?.State != UsbSessionState.Connected)
                throw new UnauthorizedAccessException("No live approved test plan.");
            // Real TEST IGN uses the established 0x12 path; the clamp-only
            // firmware identity check must not reject it.
            RefreshTestRunGrantIfNeeded(fingerprint);
            await session.RequestAsync(MainControllerCodec.SetIgn,
                new byte[] { on ? (byte)1 : (byte)0 },
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, session))
                throw new IOException(
                    "真实 TEST IGN 0x12 应答期间 USB 已切换，状态不能确认。");
            _testRunGrantUsed++;
            Record("测试 IGN " + (on ? "ON" : "OFF") +
                " 设备 ACK；实际 ECU 电气状态须另行观测。");
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>R1 Flash uses this exact connected WinUSB session and the existing
    /// CanTool/ISO-TP backend; it never creates a second USB connection.</summary>
    public async Task<FlashExecutionResult> ProgramTestFlashAsync(
        CanToolFlashJob job, string typedConsent, CancellationToken ct,
        long expectedStationEpoch = 0)
    {
        var requestedEpoch = expectedStationEpoch > 0
            ? expectedStationEpoch : CurrentStationEpoch;
        await _lifecycle.WaitAsync(ct);
        Guid permit = Guid.Empty;
        WinUsbByteLink? flashLink = null;
        CanFrameHub? flashHub = null;
        HardwareCanReceiveBridge? flashBridge = null;
        try
        {
            var usb = _usb;
            var link = _link;
            flashLink = link;
            if (requestedEpoch <= 0 || CurrentStationEpoch != requestedEpoch ||
                usb?.State != UsbSessionState.Connected || link is null ||
                _hub is null || _testRunApproved || _manualCanBatchApproved ||
                _manualKeyActionApproved || CurrentStationEpoch <= 0)
                throw new InvalidOperationException(
                    "FLASH 需要空闲的已连接主控；先撤销 TEST/CAN/KEY 实体授权。");
            RequireConfiguredEcuCanBitrate();
            // MCU periodic CAN survives independent TEST case completion.
            // It must NEVER continue into destructive ECU FLASH. Require an
            // explicit stop from the engineer/project, do not silently STOP.
            var broadcastState = await usb.RequestAsync(
                StationBroadcastProtocol.Status, ReadOnlyMemory<byte>.Empty,
                TimeSpan.FromSeconds(3), ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, usb) || !ReferenceEquals(_link, link))
                throw new IOException(
                    "FLASH 前 MCU 0x53 查询期间 USB 主控发生切换，拒绝烧录其他 ECU。");
            if (StationBroadcastProtocol.ParseStatus(broadcastState.Payload).Running)
                throw new InvalidOperationException(
                    "主控板仍在自主发送周期 CAN。请先明确点击「停止周期 CAN」或在 TEST 中执行 StopPeriodic，再开始 FLASH。");
            var jobKbps = MainControllerCodec.ParseEcuCanBaud(job.ConfiguredBitrate);
            if (jobKbps != RequestedEcuCanBitrateKbps)
                throw new InvalidOperationException(
                    "TEST 烧录 XML 要求 ECU CAN " + jobKbps +
                    "k，但本次工位确认速率为 " + ConfirmedEcuCanBitrateKbps +
                    "k。请先结束 TEST，在主界面应用/读回匹配的波特率。");
            if (!string.Equals(typedConsent, job.Consent, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("必须输入准确 ECU FLASH SHA256 授权。");
            // Hash large HEX/S19/firmware input as a stream. The immutable
            // FLASH job must never trigger an unbounded disk allocation.
            await using (var firmware = new FileStream(job.FirmwarePath,
                FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var digest = await SHA256.HashDataAsync(firmware, ct);
                if (!string.Equals(Convert.ToHexString(digest),
                        job.FirmwareSha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("固件内容变化，禁止烧录。");
            }
            var security = CanToolSecurityProvider.Inspect(job.SecurityLibraryPath);
            if (!string.Equals(security.Sha256, job.SecuritySha256,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(security.Kind.ToString(), job.SecurityProviderKind,
                    StringComparison.Ordinal))
                throw new IOException("安全算法与冻结计划不一致。");
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, usb) || !ReferenceEquals(_link, link))
                throw new IOException(
                    "固件/安全算法校验期间主控已变更，禁止把旧 FLASH 计划送往新设备。");
            long frames = (job.PlannedBytes / 6L) * 3L + 5000L + job.Blocks.Length * 50L;
            if (frames is < 1 or > 500000L)
                throw new FormatException("FLASH 帧预算超出安全上限。");
            var gate = new CanTransmitGate(usb.Generation);
            var transmitter = new CanToolCan1Transport(usb, link, gate,
                () => permit, (direction, frame, outcome) =>
                {
                    // FLASH callbacks may arrive after the synchronous
                    // 0x27 security window has closed. Never emit raw FLASH
                    // payloads from an asynchronous TX completion: retaining
                    // CAN ID, DLC and the actual ACK/error is sufficient for
                    // transport diagnostics and cannot reveal a late Key.
                    Record("FLASH CAN " + direction + " 0x" +
                        frame.Id.ToString("X") + " DLC=" + frame.Dlc +
                        " [PAYLOAD_REDACTED] " + outcome);
                });
            flashHub = new CanFrameHub(transmitter.TransmitAsync);
            flashBridge = new HardwareCanReceiveBridge(usb, flashHub);
            flashBridge.Trace += trace =>
            {
                // The dedicated FLASH ISO-TP receiver may publish queued
                // 0x27 Seed/Key frames AFTER the synchronous security stage
                // cleared its sensitive flag. Never dump raw FLASH RX bytes
                // to operator diagnostics at any stage. UDS step/ACK logs
                // and the real ISO-TP response checks remain unchanged.
                if (IsFlashSecuritySensitive) return;
                if (!trace.Valid) Record("FLASH RX 异常：" + trace.Detail);
            };
            permit = link.AuthorizeFlashJob(job.Fingerprint, typedConsent,
                job.App.RequestCanId, job.Boot.RequestCanId, checked((int)frames));
            Record("FLASH_PLAN_APPROVED SHA=" + job.Fingerprint +
                " ECU=" + job.TargetLabel + " IMAGE=" + job.FirmwareSha256);
            var workflow = new CanToolFlashWorkflow(flashHub, gate, job,
                line => Record("FLASH_STAGE " + line),
                (ack, verified) => Record("FLASH_PROGRESS ACK=" + ack +
                    " CHECKSUM_OK=" + verified + " TOTAL=" + job.PlannedBytes),
                sensitive =>
                {
                    Interlocked.Exchange(ref _flashSecuritySensitive, sensitive ? 1 : 0);
                    Record(sensitive ? "FLASH_SECURITY_REDACTED_BEGIN" :
                        "FLASH_SECURITY_REDACTED_END");
                });
            var result = await workflow.ExecuteAsync(
                verifyApplicationSession: true, ct: ct);
            if (!IsConnected || CurrentStationEpoch != requestedEpoch ||
                !ReferenceEquals(_usb, usb) || !ReferenceEquals(_link, link))
                throw new IOException(
                    "FLASH 传输期间 USB 主控会话变化；不能确认本台 ECU 烧录完成。");
            Record("FLASH_TERMINAL " + result.Outcome +
                (result.AppSessionObserved
                    ? "；APP 诊断会话已观察到，软件版本仍须通过 TEST 判据核对。"
                    : "；APP 会话未确认，不允许后续 TEST 写入。"));
            return result;
        }
        catch (Exception ex)
        {
            Record("FLASH_UNCERTAIN " + ex.GetType().Name + " " + ex.Message +
                "；ECU 擦写可能已发生，不会自动重试。");
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref _flashSecuritySensitive, 0);
            if (permit != Guid.Empty) flashLink?.RevokeFlashJob(permit);
            if (flashBridge is not null) await flashBridge.DisposeAsync();
            flashHub?.Dispose();
            _lifecycle.Release();
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            Interlocked.Exchange(ref _currentEpoch, 0);
            MarkKeyRequestUnknown();
            Interlocked.Exchange(ref _ledCapabilityEpoch, 0);
            Interlocked.Exchange(ref _clampCapabilityEpoch, 0);
            SetObservedEcuCanBaud(0, 0, legacy: false);
            PublishConnectionChanged(0);
            _link?.RevokePhysicalTestRun();
            _link?.RevokeManualCanBatch();
            _manualCanBatchApproved = false;
            _manualBatchFingerprint = null;
            _manualCanRows.Clear();
            _link?.RevokeAllManualCanRows();
            AnnounceManualBatch(false);
            _testRunApproved = false;
            _approvedPlan = null;
            _testRunGrantBudget = 0;
            _testRunGrantUsed = 0;
            PublishTestRunAuthorization(false);
            _monitorStop?.Cancel();
            if (_bridge is not null) await _bridge.DisposeAsync();
            _bridge = null;
            foreach (var task in _monitorTasks)
                try { await task; } catch (OperationCanceledException) { }
            _monitorTasks = Array.Empty<Task>();
            _monitorStop?.Dispose();
            _monitorStop = null;
            if (_usb is not null) await _usb.DisposeAsync();
            _usb = null;
            _link = null;
            ConnectedDeviceIdentity = null;
            ConnectedFirmwareVersion = null;
            _hub?.Dispose();
            _hub = null;
            Record("主控已断开；旧连接 CAN 订阅已失效。");
        }
        finally { _lifecycle.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _lifecycle.Dispose();
    }
}
