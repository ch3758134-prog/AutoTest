using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using AutoTest.Devices.Diagnostics;
using AutoTest.Devices.Station;
using AutoTest.Devices.Usb;
using AutoTest.Specialists.Uds;
using AutoTest.Specialists.Flash;

namespace AutoTest.FlashLab.Hardware;

public sealed record DidReadResult(Outcome Outcome,string Request,string Response,string Detail,byte? Nrc)
{
    public string Display => Outcome==Outcome.Accepted
        ? $"ECU 确认回复：{Response}"
        : Outcome==Outcome.Rejected
            ? $"ECU 拒绝读取：{Detail}"
            : $"结果不确定：{Detail}";
}

/// <summary>Composition only: one existing real WinUSB link, CAN1 receive bridge,
/// CAN lease and AutoTest UDS/ISO-TP. Never creates a second protocol stack.</summary>
public sealed class FlashLabDeviceSession : IFlashLabDeviceSession
{
    private readonly SemaphoreSlim _operation = new(1,1);
    private WinUsbByteLink? _link;
    private UsbSessionService? _usb;
    private CanFrameHub? _hub;
    private CanTransmitGate? _gate;
    private HardwareCanReceiveBridge? _bridge;
    private HardwareTraceRecorder? _recorder;
    private string? _lastEvidencePath;
    private bool _disposed;
    private Guid _activeFlashPermit;
    private int _sensitiveTrace;
    private int _programmingActive;

    public bool IsHostOwned => false;
    public bool IsConnected => _usb?.State==UsbSessionState.Connected;
    // An offline window must not wait for native WinUSB/trace cleanup.
    public bool HasActiveResources => _usb is not null || _link is not null ||
        _bridge is not null || _recorder is not null;
    public string? EvidencePath => _recorder?.FilePath ?? _lastEvidencePath;
    public event Action<string>? Message;
    public sealed record Can1FrameEvent(DateTimeOffset Timestamp,string Direction,
        uint Id,int Dlc,string Data,string Result);
    public event Action<Can1FrameEvent>? Can1Frame;
    private void PublishCan1Frame(string direction,CanFrame frame,string result)
    {
        string data=Volatile.Read(ref _sensitiveTrace)!=0
            ? "[SecurityAccess 数据已隐藏]"
            : BitConverter.ToString(frame.Data.ToArray()).Replace("-", " ");
        try {Can1Frame?.Invoke(new(DateTimeOffset.Now,direction,frame.Id,
            frame.Dlc,data,result));}
        catch { /* visible monitoring never changes physical CAN operation */ }
    }
    private void Emit(string text)
    {
        try { Message?.Invoke($"{DateTimeOffset.Now:HH:mm:ss.fff}  {text}"); }
        catch { /* UI must not affect USB lifecycle */ }
    }
    public static IReadOnlyList<WinUsbCandidate> Discover() =>
        new WinUsbDiscovery().ListCandidates();

    public async Task ConnectAsync(WinUsbCandidate candidate,CancellationToken ct)
    {
        PhysicalHardwareRuntime.RequirePhysicalAccess("FLASH Lab 主控连接");
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(_disposed) throw new ObjectDisposedException(nameof(FlashLabDeviceSession));
            if(_usb is not null) throw new InvalidOperationException("请先断开现有 USB 会话。");
            if(!MainControllerUsbIdentity.IsControllerInstance(candidate.DeviceInstanceId))
                throw new UnauthorizedAccessException("只允许已识别的 AutoTest 主控板。");

            string folder=Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),"AutoTest","FlashLab","Evidence");
            string file=Path.Combine(folder,$"FlashLab_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{Guid.NewGuid():N}.jsonl");
            var recorder=new HardwareTraceRecorder(file);
            _recorder=recorder;
            _lastEvidencePath=recorder.FilePath;
            var link=new WinUsbByteLink(candidate.DeviceInstanceId);
            _link=link;
            link.OperationRecorded += e=>
            {
                recorder.Record(e);
                if(e.Operation=="CONNECT" || e.Outcome is "FAILED" or "BLOCKED")
                    Emit($"WINUSB {e.Operation}/{e.Stage} {e.Outcome} {e.NativeErrorHex} {e.Detail}");
            };
            var usb=new UsbSessionService(link);
            _usb=usb;
            usb.TraceRecorded += e =>
            {
                // SecurityAccess seed/key must never be persisted in raw USB traces.
                recorder.Record(Volatile.Read(ref _sensitiveTrace)!=0
                    ? e with { RawHex="[REDACTED_SECURITYACCESS]", Detail="SecurityAccess bytes redacted" }
                    : e);
                if(e.Kind is "REQUEST_TIMEOUT" or "REQUEST_ERROR" or "CONNECT_ERROR" or "READ_FAULT")
                    Emit($"USB {e.Kind} {e.Detail}");
            };
            recorder.RecordMessage("FLASH_SCOPE",
                "CanTool protocol -> existing ISO-TP -> real USB CAN1; write requires exact physical job consent.");
            Emit("打开主控：" +candidate.DisplayIdentity);
            await usb.ConnectAsync(ct).ConfigureAwait(false);
            var pong=await usb.RequestAsync(MainControllerCodec.Ping,ReadOnlyMemory<byte>.Empty,
                TimeSpan.FromSeconds(3),ct).ConfigureAwait(false);
            if(!FirmwareReadOnlyProtocol.ValidReadOnlyPayload(MainControllerCodec.Ping,pong.Payload))
                throw new IOException("主控 PING 响应内容不匹配，拒绝进入诊断状态。");
            var gate=new CanTransmitGate(usb.Generation);
            _gate=gate;
            // All CanTool requests and ECU response filtering now share exactly
            // one real CAN1 transport, regardless of APP 11-bit or BOOT 29-bit IDs.
            var transmitter=new CanToolCan1Transport(usb,link,gate,
                ()=>_activeFlashPermit,PublishCan1Frame);
            var hub=new CanFrameHub(transmitter.TransmitAsync);
            _hub=hub;
            var bridge=new HardwareCanReceiveBridge(usb,hub);
            _bridge=bridge;
            bridge.Trace += evt=>
            {
                recorder.Record(Volatile.Read(ref _sensitiveTrace)!=0
                    ? evt with { RawUsbPayloadHex="[REDACTED_SECURITYACCESS]" }
                    : evt);
                if(evt.PhysicalPort==1 && evt.Valid)
                {
                    if(CanFrameCodec.FromUsbPayload(Convert.FromHexString(evt.RawUsbPayloadHex),
                        new BusRoleMap(default,1,0),out var can) && can is not null)
                        PublishCan1Frame("RX",can,"主控 0x41 实际接收");
                }
                else if(!evt.Valid) Emit("CAN RX 数据异常：" +evt.Detail);
            };
            Emit("主控 PING 正常：CAN1=DUT，真实 CAN 报文监听已连接；实体烧录须按窗口确认。");
        }
        catch
        {
            await CloseCoreAsync().ConfigureAwait(false);
            throw;
        }
        finally { _operation.Release(); }
    }

    /// <summary>Separate on-site, exact typed operator approval is consumed by
    /// the physical USB fence. No approval is inferred from F1 implementation.</summary>
    public async Task<DidReadResult> ReadOneDidAsync(uint requestId,uint responseId,ushort did,
        string typedConfirmation,CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(_usb?.State!=UsbSessionState.Connected || _link is null ||
                _hub is null || _gate is null)
                throw new IOException("请先连接真实主控板。");
            var endpoint=new UdsEndpointProfile(BusRole.DutCan,requestId,responseId,
                TimeSpan.FromSeconds(2),TimeSpan.FromSeconds(5),"Normal");
            UdsEndpointProfileValidator.ValidateAddressing(endpoint);
            string expected=PhysicalCommandFence.ReadDidConfirmation(requestId,responseId,did);
            if(!string.Equals(typedConfirmation,expected,StringComparison.Ordinal))
                throw new UnauthorizedAccessException("现场诊断未获本次精确授权；没有发送 CAN 帧。");
            _link.AuthorizeReadOnlyDid(requestId,responseId,did,typedConfirmation);
            _recorder?.RecordMessage("DID_ONSITE_CONSENT",expected);
            Emit($"现场授权：CAN1 TX=0x{requestId:X} RX=0x{responseId:X} DID=0x{did:X4}，限一次读取。");
            try
            {
                int listenersBefore=_hub.SubscriberCount;
                await using var uds=await new UdsSessionService(_gate,_hub)
                    .StartSessionAsync(endpoint,"FlashLab-0x22-DID",ct).ConfigureAwait(false);
                // UDS link starts its RX pump asynchronously. Do not transmit before
                // the real CAN1 subscription exists or fast ECU frames can be lost.
                for(int attempts=0;attempts<100 && _hub.SubscriberCount<=listenersBefore;attempts++)
                    await Task.Delay(10,ct).ConfigureAwait(false);
                if(_hub.SubscriberCount<=listenersBefore)
                    throw new IOException("CAN1 UDS 接收订阅未就绪；未发送 DID。");
                byte[] pdu=[0x22,(byte)(did>>8),(byte)did];
                var result=await uds.RequestAsync(pdu,ct).ConfigureAwait(false);
                foreach(var trace in uds.Client.Trace.Snapshot())
                    _recorder?.RecordMessage("UDS_"+trace.Direction,
                        Convert.ToHexString(trace.Data)+(trace.Note=="REQUEST"||trace.Note=="RESPONSE"
                            ? "" : " "+trace.Note));
                string rx=Convert.ToHexString(result.ResponsePdu.ToArray());
                if(result.Outcome==Outcome.Accepted)
                {
                    if(result.ResponsePdu.Length<3 || result.ResponsePdu[0]!=0x62 ||
                        result.ResponsePdu[1]!=(byte)(did>>8) || result.ResponsePdu[2]!=(byte)did)
                    {
                        Emit("UDS 0x62 DID 回显不匹配，禁止判成功。");
                        return new(Outcome.Uncertain,Convert.ToHexString(pdu),rx,
                            "0x62 正响应 DID 回显不匹配",null);
                    }
                    Emit("DID 读取收到 ECU 正响应："+rx);
                    return new(Outcome.Accepted,Convert.ToHexString(pdu),rx,
                        "ECU 0x62 正响应（主机观测）",null);
                }
                string detail=result.NegativeResponseCode is byte nrc
                    ? $"NRC 0x{nrc:X2}" : "响应超时、链路异常或客户端拒绝；查看原始 USB/CAN/UDS 日志";
                Emit("DID 未成功："+detail);
                return new(result.Outcome,Convert.ToHexString(pdu),rx,detail,
                    result.NegativeResponseCode);
            }
            finally { _link.RevokeReadOnlyDid(); }
        }
        finally { _operation.Release(); }
    }


    /// <summary>One explicitly consented, immutable CanTool programming job on
    /// physical CAN1. Not invoked by importing XML or choosing a HEX file.</summary>
    public async Task<FlashExecutionResult> ProgramCanToolAsync(CanToolFlashJob job,
        string typedConsent,
        Action<long,long> progress,CancellationToken ct)
    {
        await _operation.WaitAsync(ct).ConfigureAwait(false);
        Guid permit=Guid.Empty;
        try
        {
            if(_usb?.State!=UsbSessionState.Connected || _link is null ||
                _hub is null || _gate is null || _recorder is null)
                throw new IOException("必须先建立独占 WinUSB/CAN1 主控会话。");
            // Keep a non-null recorder reference across awaits for mandatory F2 audit.
            var recorder=_recorder ?? throw new IOException("烧录审计记录器不存在。");
            // The XML is frozen in the job fingerprint; SET happens only
            // after exact typed FLASH consent and file/security revalidation.
            // No rate assumption is made from GET_VERSION.
            var configuredBitrateKbps =
                MainControllerCodec.ParseEcuCanBaud(job.ConfiguredBitrate);
            _ = MainControllerCodec.EcuCanBaudCode(configuredBitrateKbps);

            if(!string.Equals(typedConsent,job.Consent,StringComparison.Ordinal))
                throw new UnauthorizedAccessException(
                    "必须由现场人员输入与完整配置/固件/DLL SHA256 绑定的准确授权字符串。");
            // Hash the actual frozen firmware as a stream. An external file
            // must never force a full HEX/image allocation just to confirm
            // its identity before the destructive FLASH permission.
            using (var firmware = File.OpenRead(job.FirmwarePath))
            {
                var sourceSha = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(firmware));
                if (!string.Equals(sourceSha, job.FirmwareSha256,
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("烧录镜像在创建冻结任务后改变。");
            }
            var key=CanToolSecurityProvider.Inspect(job.SecurityLibraryPath);
            if(!string.Equals(key.Sha256,job.SecuritySha256,StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key.Kind.ToString(),job.SecurityProviderKind,StringComparison.Ordinal))
                throw new IOException("Key DLL 在创建冻结任务后改变。");
            long frames=(job.PlannedBytes/6L)*3L+5000L+job.Blocks.Length*50L;
            if(frames is < 1 or > 500000L)
                throw new FormatException("计划 CAN 帧预算超限；需拆分镜像和重新审批。");
            // Real ECU CAN hardware setup: read before changing, SET only
            // if necessary, then mandatory GET readback before authorizing
            // any destructive UDS/FLASH CAN transmission.
            int confirmedRate;
            try
            {
                int before;
                try
                {
                    before = await MainControllerCodec.ReadEcuCanBaudAsync(
                        _usb, ct).ConfigureAwait(false);
                }
                catch (UsbDeviceStatusException error)
                    when (error.Command == MainControllerCodec.GetEcuCanBaud &&
                          error.Status == 0x03 && configuredBitrateKbps == 500)
                {
                    before = 500; // Legacy firmware: fixed 500k only.
                    recorder.RecordMessage("ECU_CAN_BAUD_LEGACY",
                        "USB 0x43 not supported; legacy firmware fixed to 500k.");
                }
                if (before != configuredBitrateKbps)
                {
                    recorder.RecordMessage("ECU_CAN_BAUD_REQUEST",
                        "USB 0x42 SET=" + configuredBitrateKbps +
                        "k, previously read=" + before + "k.");
                    _link.AuthorizeOneEcuCanBaudChange(
                        MainControllerCodec.EcuCanBaudCode(configuredBitrateKbps));
                    confirmedRate = await MainControllerCodec.SetAndVerifyEcuCanBaudAsync(
                        _usb, configuredBitrateKbps, ct).ConfigureAwait(false);
                }
                else confirmedRate = before;

                // Never treat USB readback as independently measured CAN
                // waveform timing. KEY_CAN_PORT is not affected.
                recorder.RecordMessage("ECU_CAN_BAUD_CONFIRMED",
                    "XML target=" + configuredBitrateKbps + "k; controller 0x43=" +
                    confirmedRate + "k (or legacy fixed 500k); not a physical bus measurement.");
                Emit("ECU CAN 已核对：" + confirmedRate +
                    " kbit/s；KEY CAN 不变，开始真实烧录前授权。");
            }
            catch (Exception error)
            {
                recorder.RecordMessage("ECU_CAN_BAUD_REJECTED",
                    "ECU CAN 配置/读回失败：" + error.Message +
                    "；没有发出 ECU FLASH 许可。");
                throw;
            }
            permit=_link.AuthorizeFlashJob(job.Fingerprint,typedConsent,
                job.App.RequestCanId,job.Boot.RequestCanId,checked((int)frames));
            _activeFlashPermit=permit;
            Interlocked.Exchange(ref _programmingActive,1);
            recorder.RecordMessage("FLASH_PLAN_APPROVED",
                $"SHA={job.Fingerprint} target={job.TargetLabel} image={job.FirmwareSha256} "+
                $"securitySource={job.SecurityProviderKind} refFileSha={job.SecuritySha256} "+
                "ECU CAN bitrate=" + confirmedRate +
                "k (device readback or legacy fixed 500k; unmeasured bus) " +
                $"erase=0x{job.FlashStart:X8}..0x{job.FlashEndInclusive:X8}");
            Emit($"真实烧录许可已生效 SHA={job.Fingerprint}；CAN1；禁自动副作用重试。");
            try
            {
                var work=new CanToolFlashWorkflow(_hub,_gate,job,
                    line =>
                    {
                        // Protocol stage log intentionally excludes Seed/Key bytes.
                        _recorder?.RecordMessage("FLASH_STAGE",line);
                        Emit(line);
                    },
                    (tx,verified) =>
                    {
                        _recorder?.RecordMessage("FLASH_PROGRESS",
                            $"TransferAcked={tx} Verified={verified} Planned={job.PlannedBytes}");
                        progress(tx,verified);
                    },
                    isSensitive => Interlocked.Exchange(ref _sensitiveTrace,isSensitive?1:0));
                var outcome=await work.ExecuteAsync(ct).ConfigureAwait(false);
                recorder.RecordMessage("FLASH_TERMINAL",outcome.Outcome);
                return outcome;
            }
            catch(Exception ex)
            {
                _recorder?.RecordMessage("FLASH_UNCERTAIN",
                    ex.GetType().Name+" "+ex.Message+
                    "；可能已发生 ECU 擦写。禁止未经审查重复烧录。");
                Emit("烧录中止/失败，物理效果可能未知："+ex.Message);
                throw;
            }
        }
        finally
        {
            Interlocked.Exchange(ref _sensitiveTrace,0);
            Interlocked.Exchange(ref _programmingActive,0);
            _activeFlashPermit=Guid.Empty;
            if(permit!=Guid.Empty)_link?.RevokeFlashJob(permit);
            _operation.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        await _operation.WaitAsync().ConfigureAwait(false);
        try { await CloseCoreAsync().ConfigureAwait(false); }
        finally { _operation.Release(); }
    }
    private async Task CloseCoreAsync()
    {
        _link?.RevokeReadOnlyDid();
        if(_activeFlashPermit!=Guid.Empty) _link?.RevokeFlashJob(_activeFlashPermit);
        _activeFlashPermit=Guid.Empty;
        Interlocked.Exchange(ref _programmingActive,0);
        Interlocked.Exchange(ref _sensitiveTrace,0);
        if(_bridge is not null)
        {
            await _bridge.DisposeAsync().ConfigureAwait(false);
            _bridge=null;
        }
        _hub?.Dispose();_hub=null;_gate=null;
        if(_usb is not null)
        {
            try { await _usb.DisposeAsync().ConfigureAwait(false); }
            finally { _usb=null;_link=null; }
        }
        if(_recorder is not null)
        {
            _recorder.RecordMessage("DISCONNECTED","DID grants revoked and station USB session closed.");
            await _recorder.DisposeAsync().ConfigureAwait(false);
            Emit("原始证据已保存：" +_recorder.FilePath);
            _recorder=null;
        }
        Emit("USB 已断开，CAN1 发送许可撤销。");
    }
    public async ValueTask DisposeAsync()
    {
        if(_disposed) return;
        await DisconnectAsync().ConfigureAwait(false);
        _disposed=true;_operation.Dispose();
    }
}
