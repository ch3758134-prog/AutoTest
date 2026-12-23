using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO;
using System.Threading.Channels;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using AutoTest.Devices.Usb;
using AutoTest.Specialists.Uds;
using AutoTest.Specialists.Uds.Workbench;
using System.Diagnostics;

namespace AutoTest.Application.Production;

/// <summary>
/// A real, single 0x22 DID operation. Physical permission is an exact-frame
/// WinUSB fence, not a general UDS transmit lease or a new USB session.
/// </summary>
public sealed record StationDidRead(
    UdsExchangeResult Exchange,
    IReadOnlyList<string> CanFrames,
    string? UsbDeviceIdentity,
    long StationEpoch,
    string? Error);

/// <summary>真实诊断交换，不代表任何生产测试 PASS。</summary>
public sealed record StationUdsRead(UdsExchangeResult Exchange,
    IReadOnlyList<string> CanFrames, DateTimeOffset StartedUtc,
    long ElapsedMilliseconds, string? Error, long StationEpoch);

public sealed record StationUdsStepUpdate(int Index, bool Running,
    StationUdsRead? Result, string? Error);

public sealed partial class HardwareConnectionService
{
    /// <summary>
    /// 全序列持有同一把硬件锁；不会在两条请求间让 TEST、FLASH 或手动 CAN 抢占。
    /// 每条 PDU 单独授予一次物理权限，接收真实 ECU 响应后立刻撤销。
    /// </summary>
    public async Task<IReadOnlyList<StationUdsRead>> ExecuteUdsSequenceAsync(
        UdsToolProfile profile, IReadOnlyList<byte[]> requests,
        Func<StationUdsStepUpdate, Task>? report = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count is < 1 or > 200)
            throw new ArgumentException("UDS 序列必须包含 1～200 条请求。", nameof(requests));
        var endpoint = UdsToolDocumentStore.ToEndpoint(profile);
        var settings = profile.EffectiveTransport;
        settings.Validate();
        // 冻结操作员点击运行时的全部请求内容，执行中 UI 不得更改实际发送字节。
        var frozen = requests.Select(bytes => (bytes ?? throw new ArgumentException(
            "诊断请求不能为空。")).ToArray()).ToArray();
        foreach (var pdu in frozen)
        {
            if (pdu.Length is < 1 or > IsoTpFrameCodec.MaxClassicPdu)
                throw new InvalidDataException("UDS 请求 PDU 长度超过经典 CAN ISO-TP 限制。");
            var service = new UdsServiceCatalog().Resolve(pdu[0]);
            if (pdu.Length < service.MinimumRequestLength)
                throw new InvalidDataException("UDS 0x" + pdu[0].ToString("X2") +
                    " 请求参数不完整。");
            // 刷写事务属于独立 FLASH 工具，不能在普通诊断窗口中混入固件传输。
            if (pdu[0] is 0x34 or 0x35 or 0x36 or 0x37 or 0x38 or 0x3D)
                throw new NotSupportedException("固件传输服务请使用 FLASH 工具。");
        }
        if (!await _lifecycle.WaitAsync(0, ct))
            throw new InvalidOperationException("实体工位忙，不能并发启动 UDS 诊断。");
        try
        {
            ValidateUdsStationReady();
            var results = new List<StationUdsRead>();
            for (int i = 0; i < frozen.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (report is not null)
                    await report(new StationUdsStepUpdate(i, true, null, null));
                try
                {
                    var result = await ExecuteUdsCoreAsync(endpoint, settings, frozen[i], ct);
                    results.Add(result);
                    if (report is not null)
                        await report(new StationUdsStepUpdate(i, false, result, null));
                    // 3E 80 免正响应：发送成功不能认作 ECU ACK，但不必阻断下一项。
                    if (result.Exchange.Outcome != Outcome.Accepted &&
                        !(frozen[i] is [0x3E, 0x80] &&
                          result.Error == "SUPPRESSED_POSITIVE_RESPONSE_NOT_CONFIRMED"))
                        break;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    if (report is not null)
                        await report(new StationUdsStepUpdate(i, false, null, "已停止"));
                    throw;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    if (report is not null)
                        await report(new StationUdsStepUpdate(i, false, null, error.Message));
                    break;
                }
            }
            return results;
        }
        finally { _lifecycle.Release(); }
    }

    private void ValidateUdsStationReady(string? testFingerprint = null)
    {
        if (_usb?.State != UsbSessionState.Connected || _link is null ||
            _bridge is null || _hub is null || CurrentStationEpoch <= 0)
            throw new IOException("请先连接同一台真实 USB 主控板。");
        if ((_testRunApproved && (testFingerprint is null || _approvedPlan != testFingerprint)) ||
            (testFingerprint is not null && !_testRunApproved) ||
            _manualCanBatchApproved || _manualKeyActionApproved ||
            !_manualCanRows.IsEmpty || IsFlashSecuritySensitive)
            throw new InvalidOperationException("TEST、FLASH 或手动 CAN/KEY 正在占用工位。");
        RequireConfiguredEcuCanBitrate();
    }

    /// <summary>单条诊断共用上面的精确授权/通信实现，供主动 TesterPresent 使用。</summary>
    public async Task<StationUdsRead> ExecuteUdsRequestAsync(
        UdsToolProfile profile, byte[] request, CancellationToken ct = default)
    {
        var updates = await ExecuteUdsSequenceAsync(profile, [request], ct: ct);
        return updates.Count == 1 ? updates[0] :
            throw new IOException("诊断请求未能取得响应结果。");
    }

    public static TestDiagnosticScope CreateTestDiagnosticScope(UdsToolProfile profile, byte[] request)
    {
        _ = UdsToolDocumentStore.ToEndpoint(profile);
        var settings = profile.EffectiveTransport;
        settings.Validate();
        return new(profile.TxId, profile.RxId, Convert.ToHexString(request),
            settings.ReceiveBlockSize, settings.ReceiveStMin, settings.FlowControlDlc,
            settings.PadRequestToEight, settings.PaddingByte);
    }

    /// <summary>Uses the same live ISO-TP transport as the UDS tool, within the
    /// previously approved TEST scope and the original station generation.</summary>
    public async Task<StationUdsRead> ExecuteTestUdsAsync(UdsToolProfile profile,
        byte[] request, string fingerprint, long expectedStationEpoch, CancellationToken ct)
    {
        var scope = CreateTestDiagnosticScope(profile, request);
        var endpoint = UdsToolDocumentStore.ToEndpoint(profile);
        var service = new UdsServiceCatalog().Resolve(request[0]);
        if (request.Length < service.MinimumRequestLength ||
            request[0] is 0x27 or 0x34 or 0x35 or 0x36 or 0x37 or 0x38 or 0x3D)
            throw new UnauthorizedAccessException("该诊断服务不允许通过 TEST 执行。");
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (expectedStationEpoch <= 0 || CurrentStationEpoch != expectedStationEpoch ||
                !_testRunApproved || _approvedPlan != fingerprint)
                throw new UnauthorizedAccessException("TEST 工位会话或授权已经改变。");
            ValidateUdsStationReady(fingerprint);
            RefreshTestRunGrantIfNeeded(fingerprint);
            var result = await ExecuteUdsCoreAsync(endpoint, profile.EffectiveTransport,
                request, ct, fingerprint, scope);
            _testRunGrantUsed++;
            return result;
        }
        finally { _lifecycle.Release(); }
    }

    private async Task<StationUdsRead> ExecuteUdsCoreAsync(
        UdsEndpointProfile endpoint, UdsTransportSettings settings, byte[] request,
        CancellationToken ct, string? testFingerprint = null, TestDiagnosticScope? testScope = null)
    {
        ValidateUdsStationReady(testFingerprint);
        var epoch = CurrentStationEpoch;
        var generation = _usb!.Generation;
        var started = DateTimeOffset.UtcNow;
        var watch = Stopwatch.StartNew();
        using var link = new StationDidIsoTpLink(this, endpoint, settings, generation);
        var client = new UdsClient(new IsoTpUdsMessageChannel(
            new IsoTpConversation(link, settings.ToIsoTpOptions())))
        {
            AllowConfiguredRequests = true
        };
        var physicalLink = _link ?? throw new IOException("USB 诊断通路已断开。");
        if (testFingerprint is not null && testScope is not null)
            physicalLink.AuthorizeTestDiagnosticRequest(testFingerprint, testScope);
        else
            physicalLink.AuthorizeDiagnosticRequest(endpoint.RequestCanId, endpoint.ResponseCanId,
                request, settings.ReceiveBlockSize, settings.ReceiveStMin,
                settings.FlowControlDlc, settings.PadRequestToEight, settings.PaddingByte);
        try
        {
            UdsExchangeResult result;
            if (request.Length == 2 && request[0] == 0x3E && request[1] == 0x80)
                result = await client.SendSuppressedTesterPresentAsync(endpoint, ct);
            else
                result = await client.RequestAsync(
                    new UdsRequest(ImmutableArray.CreateRange(request), Guid.NewGuid()),
                    endpoint, ct);
            if (CurrentStationEpoch != epoch || _usb.Generation != generation ||
                link.HasLostFrames)
                throw new IOException("USB 连接状态变化或 CAN 丢帧；本次响应无效。");
            var error = client.Trace.Snapshot()
                .LastOrDefault(x => x.Direction == UdsTraceDirection.Error)?.Note;
            Record("UDS " + UdsHex.Format(request) + "，" + result.Outcome +
                "（工程诊断，非生产判定）");
            return new StationUdsRead(result, link.TraceSnapshot(), started,
                watch.ElapsedMilliseconds, error, epoch);
        }
        finally { physicalLink.RevokeDiagnosticRequest(); }
    }


    public async Task<StationDidRead> ReadOnlyDidAsync(
        UdsEndpointProfile endpoint, ushort did, string typedConfirmation,
        CancellationToken ct = default)
    {
        UdsEndpointProfileValidator.ValidateAddressing(endpoint);
        await _lifecycle.WaitAsync(ct);
        try
        {
            if (_usb?.State != UsbSessionState.Connected || _link is null ||
                _bridge is null || _hub is null || CurrentStationEpoch <= 0)
                throw new IOException("必须先在主窗口连接同一台真实主控板。");
            if (_testRunApproved || _manualCanBatchApproved || _manualKeyActionApproved ||
                !_manualCanRows.IsEmpty || IsFlashSecuritySensitive)
                throw new InvalidOperationException(
                    "TEST、FLASH、手动 CAN 或 KEY 正在占用实体工位；不能并发读取 DID。");
            RequireConfiguredEcuCanBitrate();
            var epoch = CurrentStationEpoch;
            var usbGeneration = _usb.Generation;
            using var transport = new StationDidIsoTpLink(this, endpoint, did, usbGeneration);
            var request = ImmutableArray.Create((byte)0x22, (byte)(did >> 8), (byte)did);
            var client = new UdsClient(new IsoTpUdsMessageChannel(
                new IsoTpConversation(transport)));
            try
            {
                // The device-side fence independently checks the exact request,
                // exact physical CAN1 ID, expected DID and authenticated RX before FC.
                _link.AuthorizeReadOnlyDid(endpoint.RequestCanId,
                    endpoint.ResponseCanId, did, typedConfirmation);
                var exchange = await client.RequestAsync(
                    new UdsRequest(request, Guid.NewGuid()), endpoint, ct);
                if (CurrentStationEpoch != epoch || _usb.Generation != usbGeneration)
                    throw new IOException("读取中主控 USB 会话已经变化，响应作废。");
                if (transport.HasLostFrames)
                    throw new IOException("DID 交换期间 CAN 接收丢帧，响应不能作为可信结果。");
                if (exchange.Outcome == Outcome.Accepted &&
                    (exchange.ResponsePdu.Length < 3 ||
                     exchange.ResponsePdu[0] != 0x62 ||
                     exchange.ResponsePdu[1] != (byte)(did >> 8) ||
                     exchange.ResponsePdu[2] != (byte)did))
                    throw new InvalidDataException(
                        "ECU 正响应的 DID 与所请求的标识不一致，拒绝确认成功。");
                var traceError = client.Trace.Snapshot()
                    .LastOrDefault(x => x.Direction == UdsTraceDirection.Error)?.Note;
                Record("UDS 0x22 / DID 0x" + did.ToString("X4") +
                    " 真实 CAN1 交换：" + exchange.Outcome +
                    (exchange.NegativeResponseCode is { } nrc
                        ? " NRC=0x" + nrc.ToString("X2") : "") +
                    "（仅工程诊断，不构成正式检测 PASS）");
                return new StationDidRead(exchange, transport.TraceSnapshot(),
                    ConnectedDeviceIdentity, epoch, traceError);
            }
            finally { _link.RevokeReadOnlyDid(); }
        }
        finally { _lifecycle.Release(); }
    }

    /// <summary>
    /// One-shot CAN source/sink. RX comes only from the existing authenticated
    /// USB 0x41 bridge, never synthesized or injected by the UI. TX still goes
    /// through the shared UsbSessionService and its PhysicalCommandFence.
    /// </summary>
    private sealed class StationDidIsoTpLink : IIsoTpFrameLink, IDisposable
    {
        private readonly HardwareConnectionService _owner;
        private readonly UdsEndpointProfile _endpoint;
        private readonly long _generation;
        private readonly long _stationEpoch;
        private readonly ushort _did;
        private readonly bool _generic;
        private readonly UdsTransportSettings? _transport;
        private int _requestIssued;
        private int _flowCount;
        private DateTimeOffset _requestStartedUtc;
        private readonly long _originalBridgeDrops;
        private readonly long _originalHubDrops;
        private readonly Channel<byte[]> _frames =
            Channel.CreateBounded<byte[]>(new BoundedChannelOptions(128)
            {
                SingleReader = true, SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
        private readonly ConcurrentQueue<string> _trace = new();
        private int _disposed;
        private int _failed;

        public StationDidIsoTpLink(HardwareConnectionService owner,
            UdsEndpointProfile endpoint, UdsTransportSettings transport, long usbGeneration)
            : this(owner, endpoint, 0, usbGeneration)
        {
            _generic = true;
            _transport = transport;
        }

        public StationDidIsoTpLink(HardwareConnectionService owner,
            UdsEndpointProfile endpoint, ushort did, long usbGeneration)
        {
            _owner = owner;
            _endpoint = endpoint;
            _did = did;
            _generation = usbGeneration;
            _stationEpoch = owner.CurrentStationEpoch;
            _originalBridgeDrops = owner._bridge!.DroppedBeforeDecode;
            _originalHubDrops = owner.CanSubscriptionDropped;
            // Subscribe before physical authorization/send. The long-lived
            // station monitor already consumes the real shared CAN hub.
            owner.FrameObserved += OnObserved;
            owner.ConnectionChanged += OnConnectionChanged;
        }

        public bool HasLostFrames => Volatile.Read(ref _failed) != 0 ||
            _owner._bridge?.DroppedBeforeDecode != _originalBridgeDrops ||
            _owner.CanSubscriptionDropped != _originalHubDrops;

        public IReadOnlyList<string> TraceSnapshot() => _trace.ToArray();

        private void Fail(string reason)
        {
            Interlocked.Exchange(ref _failed, 1);
            _frames.Writer.TryComplete(new IOException(reason));
        }

        private void OnConnectionChanged(long currentEpoch)
        {
            if (currentEpoch != _stationEpoch)
                Fail("UDS/DID 交换期间 USB 主控已断开或更换；旧会话响应无效。");
        }

        private void OnObserved(CanObservation observation)
        {
            if (Volatile.Read(ref _disposed) != 0 ||
                Volatile.Read(ref _requestIssued) == 0 ||
                observation.Time.Utc < _requestStartedUtc ||
                observation.Frame.Role != BusRole.DutCan ||
                observation.Frame.Id != _endpoint.ResponseCanId)
                return;
            if (observation.SessionGeneration != _generation ||
                observation.Frame.ExtendedId != (_endpoint.ResponseCanId > 0x7FF) ||
                observation.Frame.Data.Length != observation.Frame.Dlc ||
                HasLostFrames)
            {
                Fail("DID 接收期间发生会话切换、帧格式错误或 CAN 丢帧。");
                return;
            }
            var bytes = observation.Frame.Data.ToArray();
            _trace.Enqueue("RX ECU CAN 0x" + observation.Frame.Id.ToString("X") +
                " [" + bytes.Length + "] " + Convert.ToHexString(bytes) +
                " · USB 0x41 / HostArrival");
            if (!_frames.Writer.TryWrite(bytes))
                Fail("DID 接收数据队列溢出，已拒绝该次响应。");
        }

        public async ValueTask SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0 || HasLostFrames)
                throw new IOException("诊断发送通路已关闭或接收存在丢帧。");
            var raw = bytes.ToArray();
            if (_generic)
            {
                // 独立的 USB PhysicalCommandFence 验证每个真实帧；
                // 界面无法借此跳过第二道鉴权。
                if (Volatile.Read(ref _requestIssued) == 0)
                {
                    _requestStartedUtc = DateTimeOffset.UtcNow;
                    Volatile.Write(ref _requestIssued, 1);
                }
                var isFlow = (raw[0] & 0xF0) == 0x30;
                var length = isFlow ? _transport!.FlowControlDlc :
                    _transport!.PadRequestToEight ? 8 : raw.Length;
                if (length == 8 && raw.Length < 8)
                {
                    var padded = Enumerable.Repeat(_transport.PaddingByte, 8).ToArray();
                    raw.CopyTo(padded, 0);
                    raw = padded;
                }
            }
            else
            {
                if (Volatile.Read(ref _requestIssued) == 0)
                {
                    if (raw.Length != 4 || raw[0] != 3 || raw[1] != 0x22 ||
                        raw[2] != (byte)(_did >> 8) || raw[3] != (byte)_did)
                        throw new UnauthorizedAccessException("仅允许已经确认的单次 0x22 DID。");
                    _requestStartedUtc = DateTimeOffset.UtcNow;
                    Volatile.Write(ref _requestIssued, 1);
                }
                else if (raw.Length != 3 || raw[0] != 0x30 || raw[1] != 8 ||
                         raw[2] != 0 || ++_flowCount > 75)
                    throw new UnauthorizedAccessException("读取 DID 仅允许精确的响应流控。");
            }
            var frame = CanFrame.Create(BusRole.DutCan,
                _endpoint.RequestCanId > 0x7FF, _endpoint.RequestCanId, raw);
            var payload = CanFrameCodec.ToUsbPayload(frame, StationCanWiring.Current);
            var usb = _owner._usb ?? throw new IOException("USB 已断开。");
            if (usb.Generation != _generation ||
                _owner.CurrentStationEpoch != _stationEpoch ||
                usb.State != UsbSessionState.Connected)
                throw new IOException("诊断过程中 USB 会话已改变。");
            await usb.RequestAsync(MainControllerCodec.CanSend, payload,
                TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            if (_owner.CurrentStationEpoch != _stationEpoch ||
                !ReferenceEquals(_owner._usb, usb) ||
                usb.Generation != _generation ||
                usb.State != UsbSessionState.Connected || HasLostFrames)
                throw new IOException(
                    "UDS 0x40 回执到达时 USB 主控已断开或 CAN 接收丢失；" +
                    "原发送效果未知，禁止继续发送后续诊断帧。");
            _trace.Enqueue("TX ECU CAN 0x" + frame.Id.ToString("X") +
                " [" + frame.Dlc + "] " + Convert.ToHexString(raw) +
                " · USB ACK（不是 ECU ACK）");
        }

        public async ValueTask<ReadOnlyMemory<byte>> ReceiveAsync(CancellationToken ct)
        {
            if (Volatile.Read(ref _disposed) != 0 || HasLostFrames)
                throw new IOException("诊断接收通路已关闭或存在 CAN 丢帧。");
            try
            {
                return await _frames.Reader.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (ChannelClosedException failure)
            {
                throw new IOException("诊断 CAN 接收已结束或不可用。", failure);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _owner.FrameObserved -= OnObserved;
            _owner.ConnectionChanged -= OnConnectionChanged;
            _frames.Writer.TryComplete();
        }
    }
}
