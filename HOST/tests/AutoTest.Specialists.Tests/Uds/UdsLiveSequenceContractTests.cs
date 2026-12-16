using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Specialists.Uds;
using AutoTest.Specialists.Uds.Workbench;
using Xunit;

namespace AutoTest.Specialists.Tests.Uds;

/// <summary>
/// 验证工作台中可复用的协议结果，不以模拟结果冒充实体 ECU 实测。
/// </summary>
public sealed class UdsLiveSequenceContractTests
{
    private static UdsEndpointProfile Endpoint => new(BusRole.DutCan, 0x7E0, 0x7E8,
        TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(200), "Normal");

    private sealed class Channel(params byte[][] responses) : IUdsMessageChannel
    {
        private readonly Queue<byte[]> _responses = new(responses);
        public List<byte[]> Sent { get; } = [];
        public int ReceiveCalls { get; private set; }
        public ValueTask SendPduAsync(ReadOnlyMemory<byte> pdu, CancellationToken ct)
        {
            Sent.Add(pdu.ToArray());
            return ValueTask.CompletedTask;
        }
        public ValueTask<byte[]> ReceivePduAsync(TimeSpan timeout, CancellationToken ct)
        {
            ReceiveCalls++;
            return _responses.Count == 0
                ? ValueTask.FromException<byte[]>(new TimeoutException("测试通道无响应"))
                : ValueTask.FromResult(_responses.Dequeue());
        }
    }

    private static UdsRequest Req(params byte[] pdu) =>
        new(ImmutableArray.CreateRange(pdu), Guid.NewGuid());

    [Fact]
    public async Task ExplicitDiagnosticClientCanChangeSessionThenReadData()
    {
        var channel = new Channel([0x50, 0x03], [0x62, 0xF1, 0x90, 0x41]);
        var client = new UdsClient(channel) { AllowConfiguredRequests = true };
        var first = await client.RequestAsync(Req(0x10, 0x03), Endpoint, default);
        var second = await client.RequestAsync(Req(0x22, 0xF1, 0x90), Endpoint, default);
        Assert.Equal(Outcome.Accepted, first.Outcome);
        Assert.Equal(Outcome.Accepted, second.Outcome);
        Assert.Equal(2, channel.Sent.Count);
        Assert.Equal(new byte[] { 0x10, 0x03 }, channel.Sent[0]);
        Assert.Equal(new byte[] { 0x22, 0xF1, 0x90 }, channel.Sent[1]);
    }

    [Fact]
    public async Task DefaultClientStillRejectsChangingECUState()
    {
        var channel = new Channel([0x50, 0x03]);
        var client = new UdsClient(channel);
        var result = await client.RequestAsync(Req(0x10, 0x03), Endpoint, default);
        Assert.Equal(Outcome.Rejected, result.Outcome);
        Assert.Empty(channel.Sent);
    }

    [Fact]
    public async Task SuppressedTesterPresentDoesNotForgePositiveResponse()
    {
        var channel = new Channel();
        var client = new UdsClient(channel) { AllowConfiguredRequests = true };
        var result = await client.SendSuppressedTesterPresentAsync(Endpoint, default);
        Assert.Equal(Outcome.Uncertain, result.Outcome);
        Assert.Empty(result.ResponsePdu);
        Assert.Equal(new byte[] { 0x3E, 0x80 }, Assert.Single(channel.Sent));
        Assert.Equal(0, channel.ReceiveCalls);
    }

    [Fact]
    public async Task WrongDidCannotBeReportedAsSuccessful()
    {
        var channel = new Channel([0x62, 0xF1, 0x91, 0x41]);
        var client = new UdsClient(channel);
        var result = await client.RequestAsync(Req(0x22, 0xF1, 0x90), Endpoint, default);
        Assert.Equal(Outcome.Uncertain, result.Outcome);
    }

    [Fact]
    public async Task IsoTpAndSessionSettingsRoundTripWithActualRequestDefinitions()
    {
        var temp = Path.Combine(Path.GetTempPath(), "uds-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var t = new UdsTransportSettings(FrameTimeoutMs: 600, ReceiveBlockSize: 0,
                ReceiveStMin: 5, FlowControlDlc: 8, PadRequestToEight: true,
                S3ClientMs: 1800, S3ServerMs: 5000, AutoTesterPresent: true,
                SuppressTesterPresentResponse: true);
            var doc = new UdsToolDocument(1,
                new UdsToolProfile("测试 UDS", "EPB", 0x18DADEF9, 0x18DAF9DE,
                    250, 2000, Transport: t),
                [
                    new UdsServiceDefinition("扩展会话", "10 03", ""),
                    new UdsServiceDefinition("读取 VIN", "22 F1 90", ""),
                    new UdsServiceDefinition("OEM 服务", "B1 20", "")
                ]);
            await UdsToolDocumentStore.SaveAsync(temp, doc);
            var opened = await UdsToolDocumentStore.LoadAsync(temp);
            Assert.Equal(t, opened.Profile.EffectiveTransport);
            Assert.Equal(doc.Services, opened.Services);
            Assert.Equal(doc.Profile, opened.Profile);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    [Theory]
    [InlineData("0", 0, "0")]
    [InlineData("5", 5, "5")]
    [InlineData("127", 127, "127")]
    [InlineData("F1", 241, "F1")]
    [InlineData("f4", 244, "F4")]
    [InlineData("0xF9", 249, "F9")]
    public void EditorRoundTripsStandardIsoTpStMinEncodings(
        string entry, int raw, string formatted)
    {
        var parsed = UdsTransportSettings.ParseReceiveStMin(entry);
        Assert.Equal((byte)raw, parsed);
        Assert.Equal(formatted, UdsTransportSettings.FormatReceiveStMin(parsed));
        var settings = new UdsTransportSettings(ReceiveStMin: parsed);
        settings.Validate();
        Assert.Equal(IsoTpFrameCodec.DecodeStMin((byte)raw),
            IsoTpFrameCodec.DecodeStMin(settings.ToIsoTpOptions().ReceiveStMin));
    }

    [Theory]
    [InlineData("128")]
    [InlineData("241")]
    [InlineData("F0")]
    [InlineData("FA")]
    [InlineData("0xFF")]
    [InlineData("-1")]
    [InlineData("")]
    public void EditorRejectsReservedOrAmbiguousIsoTpStMinValues(string input)
    {
        Assert.Throws<InvalidDataException>(() =>
            UdsTransportSettings.ParseReceiveStMin(input));
    }

    [Fact]
    public void InvalidTransportParametersCannotBeSaved()
    {
        Assert.Throws<InvalidDataException>(() =>
            new UdsTransportSettings(S3ClientMs: 5000, S3ServerMs: 2000).Validate());
        Assert.Throws<InvalidDataException>(() =>
            new UdsTransportSettings(FlowControlDlc: 5).Validate());
    }
}
