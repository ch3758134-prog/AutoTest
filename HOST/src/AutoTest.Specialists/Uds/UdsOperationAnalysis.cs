using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Specialists.Uds.Workbench;

namespace AutoTest.Specialists.Uds;

/// <summary>Protocol facts are separate from a functional test verdict.</summary>
public sealed record UdsOperationAssessment(string Kind, string Reason,
    bool ExpectedProtocolOutcome, byte? NegativeResponseCode, string ResponseHex)
{
    public IReadOnlyList<UdsDecodedField> Fields { get; init; } = [];
}

public static class UdsOperationAnalysis
{
    /// <summary>An expected negative response must name the requested SID and a
    /// terminal NRC. ResponsePending is an intermediate event, never a result.</summary>
    public static byte[]? ExpectedNegative(UdsServiceDefinition definition)
    {
        var request = UdsHex.Parse(definition.RequestHex);
        if (string.IsNullOrWhiteSpace(definition.ExpectedHex)) return null;
        var expected = UdsHex.Parse(definition.ExpectedHex);
        if (expected[0] != 0x7F) return null;
        if (expected.Length != 3 || expected[1] != request[0] || expected[2] == 0x78)
            throw new InvalidDataException("预期否定响应必须是当前服务的完整终结 NRC，不能使用 0x78。");
        return expected;
    }

    public static UdsOperationAssessment Assess(UdsServiceDefinition definition,
        UdsExchangeResult exchange, string? transportError = null)
    {
        var request = UdsHex.Parse(definition.RequestHex);
        var negative = ExpectedNegative(definition);
        var response = exchange.ResponsePdu.ToArray();
        var hex = UdsHex.Format(response);
        UdsOperationAssessment Unknown(string kind, string reason) =>
            new(kind, reason, false, null, hex);
        if (!exchange.RequestPdu.AsSpan().SequenceEqual(request))
            return Unknown("Uncorrelated", "响应不属于当前请求。");
        if (response.Length == 0)
        {
            if (request is [0x3E, 0x80] &&
                transportError == "SUPPRESSED_POSITIVE_RESPONSE_NOT_CONFIRMED")
                return Unknown("SentWithoutResponse", "发送已提交，未取得 ECU 正响应。");
            return Unknown(transportError?.Contains("Timeout", StringComparison.OrdinalIgnoreCase) == true
                ? "Timeout" : "Unknown", transportError ?? "没有完整响应。");
        }
        if (response[0] == 0x7F)
        {
            if (response.Length != 3 || response[1] != request[0])
                return Unknown("Incomplete", "否定响应长度或服务关联无效。");
            if (response[2] == 0x78)
                return Unknown("Pending", "响应挂起，尚无终结结果。");
            return new("Negative", "ECU 返回否定响应。", negative is not null &&
                response.AsSpan().SequenceEqual(negative) && exchange.Outcome == Outcome.Rejected,
                response[2], hex);
        }
        if (response[0] != unchecked((byte)(request[0] + 0x40)) ||
            exchange.Outcome != Outcome.Accepted)
            return Unknown("Uncorrelated", "正响应服务或传输结果与请求不匹配。");
        // Correlate the echoed subfunction or identifier when the service
        // defines one. No decoded output is available for a mismatched response.
        var echoLength = request[0] switch
        {
            0x10 or 0x11 or 0x19 or 0x28 or 0x3E or 0x85 => 1,
            0x22 or 0x2E or 0x2F => 2,
            0x31 => 3,
            _ => 0
        };
        if (request.Length < 1 + echoLength || response.Length < 1 + echoLength)
            return Unknown("Incomplete", "正响应缺少服务要求的关联字段。");
        for (var i = 1; i <= echoLength; i++)
        {
            var expectedByte = i == 1 && request[0] is 0x10 or 0x11 or 0x19 or 0x28 or 0x31 or 0x3E or 0x85
                ? (byte)(request[i] & 0x7F) : request[i];
            if (response[i] != expectedByte)
                return Unknown("Uncorrelated", "正响应的标识或子功能与请求不一致。");
        }
        var expected = string.IsNullOrWhiteSpace(definition.ExpectedHex)
            ? null : UdsHex.Parse(definition.ExpectedHex);
        // Expected bytes are exact, with no case folding, trimming or inferred
        // functional verdict. An empty expectation only asks for a positive PDU.
        return new("Positive", expected is null || response.AsSpan().SequenceEqual(expected)
            ? "收到完整肯定响应。" : "肯定响应与显式期望字节不同。",
            negative is null && (expected is null || response.AsSpan().SequenceEqual(expected)),
            null, hex)
        {
            Fields = UdsResponseFields.Decode(definition.ResponseFields, response)
        };
    }
}
