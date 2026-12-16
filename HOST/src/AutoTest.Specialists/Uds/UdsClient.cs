using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Specialists.Uds;

public interface IUdsMessageChannel
{
    ValueTask SendPduAsync(ReadOnlyMemory<byte> data, CancellationToken ct);
    ValueTask<byte[]> ReceivePduAsync(TimeSpan timeout, CancellationToken ct);
}

public sealed class IsoTpUdsMessageChannel(IsoTpConversation conversation) : IUdsMessageChannel
{
    public ValueTask SendPduAsync(ReadOnlyMemory<byte> data, CancellationToken ct) => conversation.SendPduAsync(data,ct);
    public ValueTask<byte[]> ReceivePduAsync(TimeSpan timeout, CancellationToken ct) => conversation.ReceivePduAsync(timeout,ct);
}

// Read-only UDS boundary. State-changing requests remain denied until an explicitly
// reviewed physical programming transport and authorization path is integrated.
public sealed class UdsClient : IUdsClient
{
    private readonly IUdsMessageChannel _channel;
    private readonly UdsServiceCatalog _catalog;
    private readonly SemaphoreSlim _exchangeLock = new(1,1);
    public UdsTrace Trace { get; }
    public int MaxResponsePending { get; init; } = 16;
    public bool AllowConfiguredRequests { get; init; } = false;
    public UdsClient(IUdsMessageChannel channel, UdsServiceCatalog? catalog = null, UdsTrace? trace = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        _catalog = catalog ?? new UdsServiceCatalog(); Trace = trace ?? new UdsTrace();
    }
    public async ValueTask<UdsExchangeResult> RequestAsync(UdsRequest request,
        UdsEndpointProfile profile, CancellationToken ct)
    {
        UdsEndpointProfileValidator.ValidateAddressing(profile);
        if (request.Pdu.IsDefaultOrEmpty || request.CorrelationId == Guid.Empty)
            throw new ArgumentException("Nonempty UDS PDU and correlation ID required.");
        var pdu = request.Pdu.ToArray();
        var service = AllowConfiguredRequests ? _catalog.Resolve(pdu[0]) :
            _catalog.Get(pdu[0]);
        if (pdu.Length < service.MinimumRequestLength)
            throw new ArgumentException($"Malformed {service.Name} request.");
        if (MaxResponsePending < 0) throw new InvalidOperationException("Invalid pending limit.");
        // 默认 API 仍是只读。只有持有真实设备诊断请求权限的调用方，
        // 才能为已显式配置的 UDS 请求打开此选项。
        if (service.Risk != UdsRiskLevel.ReadOnly && !AllowConfiguredRequests)
            return Result(Outcome.Rejected,pdu,[],null);
        if (!await _exchangeLock.WaitAsync(0,ct).ConfigureAwait(false))
        {
            Trace.AppendError(request.CorrelationId,"UDS_ENDPOINT_BUSY");
            return Result(Outcome.Rejected,pdu,[],null);
        }
        try
        {
            Trace.AppendRequest(request.CorrelationId,pdu);
            await _channel.SendPduAsync(pdu,ct).ConfigureAwait(false);
            var timeout = profile.P2;
            for (int pending = 0; ;)
            {
                var response = await _channel.ReceivePduAsync(timeout,ct).ConfigureAwait(false);
                Trace.AppendResponse(request.CorrelationId,response);
                if (response.Length == 3 && response[0] == 0x7F && response[1] == pdu[0])
                {
                    if (response[2] == 0x78)
                    {
                        if (++pending > MaxResponsePending)
                            throw new TimeoutException("Exceeded bounded ResponsePending count.");
                        timeout = profile.P2Star;
                        continue;
                    }
                    return Result(Outcome.Rejected,pdu,response,response[2]);
                }
                // Suppressed positive responses require an explicit separate no-response
                // policy; never misinterpret timeout as an acknowledged ECU response.
                if (response.Length < 1 || response[0] != (byte)(pdu[0]+0x40))
                    throw new IsoTpProtocolException("Response SID/NRC does not match request.");
                ValidatePositiveEcho(pdu, response);
                return Result(Outcome.Accepted,pdu,response,null);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is TimeoutException or IOException or InvalidOperationException)
        {
            Trace.AppendError(request.CorrelationId,ex.GetType().Name + ": " + ex.Message);
            return Result(Outcome.Uncertain,pdu,[],null);
        }
        finally { _exchangeLock.Release(); }
    }
    /// <summary>
    /// 仅适用于明确抑制正响应的 TesterPresent（3E 80）。
    /// USB 发送成功不是 ECU 响应；结果刻意标记为 Uncertain，不伪造正响应。
    /// </summary>
    public async ValueTask<UdsExchangeResult> SendSuppressedTesterPresentAsync(
        UdsEndpointProfile profile, CancellationToken ct)
    {
        UdsEndpointProfileValidator.ValidateAddressing(profile);
        if (!AllowConfiguredRequests)
            throw new UnauthorizedAccessException("普通只读 UDS 客户端不可发送会话保持。");
        if (!await _exchangeLock.WaitAsync(0, ct).ConfigureAwait(false))
            throw new InvalidOperationException("诊断连接正忙，不能并发 TesterPresent。");
        var pdu = new byte[] { 0x3E, 0x80 };
        var correlation = Guid.NewGuid();
        try
        {
            Trace.AppendRequest(correlation, pdu);
            await _channel.SendPduAsync(pdu, ct).ConfigureAwait(false);
            Trace.AppendError(correlation, "SUPPRESSED_POSITIVE_RESPONSE_NOT_CONFIRMED");
            return Result(Outcome.Uncertain, pdu, [], null);
        }
        finally { _exchangeLock.Release(); }
    }

    // Validate only standard service-defined echoes; OEM services retain SID matching.
    // A positive SID by itself does not identify the requested operation.
    private static void ValidatePositiveEcho(byte[] request, byte[] response)
    {
        switch (request[0])
        {
            case 0x10: case 0x11: case 0x19: case 0x27: case 0x28:
            case 0x3E: case 0x85: case 0x87:
                if (response.Length < 2 || response[1] != (request[1] & 0x7F))
                    throw new IsoTpProtocolException("Response subfunction does not match request.");
                break;
            case 0x22: case 0x24: case 0x2E: case 0x2F:
                if (response.Length < 3 || request.Length < 3 ||
                    response[1] != request[1] || response[2] != request[2])
                    throw new IsoTpProtocolException("Response DID does not match request.");
                if (request[0] == 0x2F &&
                    (response.Length < 4 || response[3] != request[3]))
                    throw new IsoTpProtocolException("Response IO control parameter does not match request.");
                break;
            case 0x31:
                if (response.Length < 4 || response[1] != (request[1] & 0x7F) ||
                    response[2] != request[2] || response[3] != request[3])
                    throw new IsoTpProtocolException("Response routine identifier or subfunction does not match request.");
                break;
            case 0x36:
                if (response.Length < 2 || response[1] != request[1])
                    throw new IsoTpProtocolException("Response transfer block counter does not match request.");
                break;
        }
    }

    private static UdsExchangeResult Result(Outcome outcome, byte[] request, byte[] response, byte? nrc)
    {
        var point = TimePoint.FromHostArrival(DateTimeOffset.UtcNow, 0);
        return new(outcome, request.ToImmutableArray(), response.ToImmutableArray(), nrc,
            ImmutableArray<EvidenceRef>.Empty, point);
    }
}
