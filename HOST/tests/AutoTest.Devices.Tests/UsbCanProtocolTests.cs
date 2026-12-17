using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Usb;
using AutoTest.Devices.Can;
using AutoTest.Devices.Station;
using Xunit;
namespace AutoTest.Devices.Tests;

public sealed class UsbSessionContractTests
{
    [Fact] public void Verify_A1_T01()
    {
        Assert.Equal("A53412F000EA115A",Convert.ToHexString(MainControllerCodec.EncodePing(0x1234)));
        Assert.True(UsbWireCodec.TryDecodeResponse(Convert.FromHexString("A53412F00000908F5A"),out var resp));
        Assert.Equal((ushort)0x1234,resp.Sequence);
        Assert.True(UsbWireCodec.TryDecodeRequest(MainControllerCodec.EncodePing(0x1234),out var request));
        Assert.Equal((byte)0xF0,request.Command);
    }
    [Fact] public void Verify_A1_T02()
    {
        var expected=UsbWireCodec.EncodeResponse(0,0x41,0,new byte[]{0x11,0x22,0x33});
        var next=UsbWireCodec.EncodeResponse(3,0xF0,0,Array.Empty<byte>());
        var decoder=new UsbFrameDecoder(); var actual=new List<UsbResponse>();
        foreach(var byteValue in expected) actual.AddRange(decoder.Feed(new byte[]{byteValue}));
        actual.AddRange(decoder.Feed(next.Concat(next).ToArray()));
        Assert.Equal(new ushort[]{0,3,3},actual.Select(x=>x.Sequence));
    }
    [Fact] public void Verify_A1_T03()
    {
        var bad=UsbWireCodec.EncodeResponse(9,0xF0,0,Array.Empty<byte>());bad[6]^=0xFF;
        var good=UsbWireCodec.EncodeResponse(10,0xF0,0,Array.Empty<byte>());
        var decoder=new UsbFrameDecoder();var result=decoder.Feed(new byte[]{0xFF,0xAA}.Concat(bad).Concat(good).ToArray());
        Assert.Single(result);Assert.Equal((ushort)10,result[0].Sequence);
        Assert.True(decoder.InvalidCandidates>0);
    }
    [Fact] public void Verify_A1_T04()
    {
        var registry=new PendingRequestRegistry();var (seq,task)=registry.Register(1,0xF0);
        Assert.False(registry.TryComplete(1,new UsbResponse(0,0x41,0,Array.Empty<byte>())));
        Assert.True(registry.TryComplete(1,new UsbResponse(seq,0xF0,0,Array.Empty<byte>())));
        Assert.True(task.IsCompletedSuccessfully);
    }
    [Fact] public async Task Verify_A1_T05()
    {
        var pending=new PendingRequestRegistry();var (seq,task)=pending.Register(12,0x40);
        pending.FailGeneration(12,new TimeoutException());
        await Assert.ThrowsAsync<TimeoutException>(async()=>await task);
        Assert.False(pending.TryComplete(12,new UsbResponse(seq,0x40,0,Array.Empty<byte>())));
        var (next,newTask)=pending.Register(13,0x40);
        Assert.False(pending.TryComplete(12,new UsbResponse(next,0x40,0,Array.Empty<byte>())));
        Assert.True(pending.TryComplete(13,new UsbResponse(next,0x40,0,Array.Empty<byte>())));
        await newTask;
    }
}
public sealed class EcuCanBaudProtocolContractTests
{
    [Theory]
    [InlineData(20, 0)]
    [InlineData(50, 1)]
    [InlineData(100, 2)]
    [InlineData(125, 3)]
    [InlineData(250, 4)]
    [InlineData(500, 5)]
    [InlineData(800, 6)]
    [InlineData(1000, 7)]
    public void Mapping_ExactlyMatchesFirmwareEalEnum(int kbps, byte code)
    {
        Assert.Equal(code, MainControllerCodec.EcuCanBaudCode(kbps));
        Assert.Equal(kbps, MainControllerCodec.EcuCanBaudKbps(code));
    }

    [Fact]
    public void BaudSetter_RequiresExactOneShotPhysicalFence()
    {
        var fence = new PhysicalCommandFence();
        var set = UsbWireCodec.EncodeRequest(21, MainControllerCodec.SetEcuCanBaud,
            new byte[] { 4 });
        var wrong = UsbWireCodec.EncodeRequest(22, MainControllerCodec.SetEcuCanBaud,
            new byte[] { 3 });
        var read = UsbWireCodec.EncodeRequest(23, MainControllerCodec.GetEcuCanBaud,
            ReadOnlySpan<byte>.Empty);
        fence.AssertAllowedAndConsume(read, 51);
        Assert.Throws<UnauthorizedAccessException>(() => fence.AssertAllowedAndConsume(set, 51));
        fence.AuthorizeSingleEcuCanBaud(4, 51);
        Assert.Throws<UnauthorizedAccessException>(() => fence.AssertAllowedAndConsume(set, 52));
        Assert.Throws<UnauthorizedAccessException>(() => fence.AssertAllowedAndConsume(wrong, 51));
        fence.AssertAllowedAndConsume(set, 51);
        Assert.Throws<UnauthorizedAccessException>(() => fence.AssertAllowedAndConsume(set, 51));
        fence.AuthorizeSingleEcuCanBaud(4, 51);
        fence.Reset();
        Assert.Throws<UnauthorizedAccessException>(() => fence.AssertAllowedAndConsume(set, 51));
    }

    [Fact]
    public void EcuCanBaud_UsesFirmwarePublishedUsbCommands()
    {
        Assert.Equal((byte)0x42, MainControllerCodec.SetEcuCanBaud);
        Assert.Equal((byte)0x43, MainControllerCodec.GetEcuCanBaud);
        var set = UsbWireCodec.EncodeRequest(10, MainControllerCodec.SetEcuCanBaud,
            new byte[] { MainControllerCodec.EcuCanBaudCode(250) });
        Assert.Equal("A50A004201041C465A", Convert.ToHexString(set));
        var get = UsbWireCodec.EncodeRequest(12, MainControllerCodec.GetEcuCanBaud,
            ReadOnlySpan<byte>.Empty);
        Assert.Equal("A50C00430032445A", Convert.ToHexString(get));
        Assert.Equal(250, MainControllerCodec.ParseEcuCanBaud("250K"));
        Assert.Equal(500, MainControllerCodec.ParseEcuCanBaud("500000"));
        Assert.Throws<ArgumentOutOfRangeException>(() => MainControllerCodec.EcuCanBaudCode(333));
        Assert.Throws<InvalidDataException>(() => MainControllerCodec.EcuCanBaudKbps(8));
    }
}

public sealed class StationControlContractTests
{
    private static BusRoleMap Roles(int dut,int key)=>new(default,dut,key);
    [Fact]
    public void StationHarness_UsesFixedEcuAndKeyConnectorIdentities()
    {
        Assert.Equal("ECU CAN", StationCanWiring.DutDisplayName);
        Assert.Equal("KEY CAN", StationCanWiring.KeypadDisplayName);
        Assert.Equal("A1/A12", StationCanWiring.DutConnectorPins);
        Assert.Equal("B1/B11", StationCanWiring.KeypadConnectorPins);
        Assert.Equal((byte)1, StationCanWiring.DutPort);
        Assert.Equal((byte)0, StationCanWiring.KeypadPort);
        Assert.Equal(StationCanWiring.DutPort, StationCanWiring.PortFor(BusRole.DutCan));
        Assert.Equal(StationCanWiring.KeypadPort, StationCanWiring.PortFor(BusRole.KeypadCan));
        Assert.NotEqual(StationCanWiring.DutPort, StationCanWiring.KeypadPort);
        var ecuFrame = CanFrame.Create(BusRole.DutCan, true, 0x18FF5027,
            new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 });
        var keyFrame = KeypadCommandCodec.EncodeMask(0x1000);
        Assert.Equal(StationCanWiring.DutPort,
            CanFrameCodec.ToUsbPayload(ecuFrame, StationCanWiring.Current)[0]);
        Assert.Equal(StationCanWiring.KeypadPort,
            CanFrameCodec.ToUsbPayload(keyFrame, StationCanWiring.Current)[0]);
    }

    [Fact] public void Verify_A2_T01()
    {
        var frame=KeypadCommandCodec.EncodeMask(1);
        var payload=CanFrameCodec.ToUsbPayload(frame,StationCanWiring.Current);
        Assert.Equal(StationCanWiring.KeypadPort,payload[0]);
        Assert.True(CanFrameCodec.FromUsbPayload(payload,StationCanWiring.Current,out var decoded));
        Assert.Equal(BusRole.KeypadCan,decoded!.Role);
        Assert.Throws<InvalidOperationException>(()=>CanFrameCodec.ToUsbPayload(frame,Roles(0,0)));
    }
    [Fact] public async Task Verify_A2_T02()
    {
        Assert.Equal(PhysicalState.Unknown,OutputObservation.ClassifyEvidence(AckKind.DeviceAcknowledged,false,null));
        var service=new StationControlService();
        var result=await service.SetIgnAsync(true,null!);
        Assert.Equal(Outcome.Rejected,result.Outcome);
    }
    [Fact] public async Task Verify_A2_T03()
    {
        Assert.Equal(PhysicalState.Unknown,OutputObservation.ClassifyEvidence(AckKind.SimulatorAcknowledged,false,null));
        var result=await new StationControlService().OperateFixtureAsync(false,null!);
        Assert.Equal(Outcome.Rejected,result.Outcome);
    }
    [Fact] public void Verify_A2_T04()
    {
        var key=KeypadCommandCodec.EncodeMask(1);
        Assert.Equal("0101000000000000",Convert.ToHexString(key.Data.ToArray()));
        Assert.Equal("8000000000000000",Convert.ToHexString(KeypadCommandCodec.EncodeReleaseAll().Data.ToArray()));
        Assert.Equal("01FFFF0F00000000",Convert.ToHexString(KeypadCommandCodec.EncodeMask(0xFFFFF).Data.ToArray()));
        Assert.Throws<ArgumentOutOfRangeException>(()=>KeypadCommandCodec.EncodeMask(0x100000));
        var roles=StationCanWiring.Current;
        Assert.Equal(StationCanWiring.KeypadPort, CanFrameCodec.ToUsbPayload(key, roles)[0]);
        Assert.True(UsbWireCodec.TryDecodeRequest(
            MainControllerCodec.EncodeCan(0x37, CanFrameCodec.ToUsbPayload(key, roles)),
            out var request));
        Assert.Equal((byte)0x40, request.Command);
        Assert.Equal(StationCanWiring.KeypadPort, request.Payload[0]);
    }
}
public sealed class CanHubContractTests
{
    private static CanSubscriptionSpec Spec(int capacity=3)=>new(BusRole.DutCan,ImmutableArray<uint>.Empty,CanBackpressurePolicy.DropWithLossFact,capacity);
    private static CanObservation Obs(uint id=0x321) => new(CanFrame.Create(BusRole.DutCan,false,id,new byte[]{1}),TimePoint.FromSimulation(DateTimeOffset.UtcNow,0),EvidenceQuality.Derived,7,0,EvidenceRef.New());
    [Fact] public async Task Verify_A3_T01()
    {
        using var hub=new CanFrameHub();using var cancel=new CancellationTokenSource();
        var readers=Enumerable.Range(0,4).Select(_=>hub.SubscribeAsync(Spec(),cancel.Token).GetAsyncEnumerator()).ToArray();
        var moves=readers.Select(x=>x.MoveNextAsync().AsTask()).ToArray();
        Assert.Equal(4,hub.SubscriberCount);hub.Publish(Obs());
        foreach(var task in moves) Assert.True(await task.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.All(readers,x=>Assert.Equal((uint)0x321,x.Current.Frame.Id));
        foreach(var reader in readers) await reader.DisposeAsync();
        Assert.Equal(0,hub.SubscriberCount);
    }
    [Fact] public async Task Verify_A3_T02()
    {
        using var hub=new CanFrameHub();using var cancel=new CancellationTokenSource();
        var reader=hub.SubscribeAsync(Spec(1),cancel.Token).GetAsyncEnumerator();
        var move=reader.MoveNextAsync().AsTask();hub.Publish(Obs());await move.WaitAsync(TimeSpan.FromSeconds(3));
        hub.Publish(Obs());hub.Publish(Obs());
        Assert.Equal(1,hub.TotalDropped);
        Assert.True(await reader.MoveNextAsync());
        hub.Publish(Obs());Assert.True(await reader.MoveNextAsync());
        Assert.True(reader.Current.LostFrames>=1);
        await reader.DisposeAsync();
    }
    [Fact] public async Task Verify_A3_T03()
    {
        var gate=new CanTransmitGate(2);
        var first=await gate.AcquireAsync(BusRole.DutCan,"UDS",TimeSpan.FromSeconds(10),default);
        var second=await gate.AcquireAsync(BusRole.DutCan,"UI",TimeSpan.FromSeconds(10),default);
        Assert.Equal(Outcome.Accepted,first.Outcome);Assert.Equal(Outcome.Rejected,second.Outcome);
        Assert.True(gate.Validate(BusRole.DutCan,first.Value!));
        gate.Reset(3);Assert.False(gate.Validate(BusRole.DutCan,first.Value!));
    }
    [Fact]
    public void EcuRxDlcControlsRealDataAndNeverDisplaysUsbPadding()
    {
        // Actual firmware 0x41 CAN layout: physical port, IDE, 4-byte LE ID,
        // DLC, then eight USB payload bytes. Only DLC bytes are CAN DATA.
        var usb = new byte[]
        {
            StationCanWiring.DutPort, 0, 0x60, 0x01, 0, 0, 3,
            0xA5, 0x00, 0xFF, 0xEE, 0xEE, 0xEE, 0xEE, 0xEE
        };
        Assert.True(CanFrameCodec.FromUsbPayload(usb, StationCanWiring.Current, out var frame));
        Assert.NotNull(frame);
        Assert.Equal(BusRole.DutCan, frame.Role);
        Assert.Equal((uint)0x160, frame.Id);
        Assert.Equal((byte)3, frame.Dlc);
        Assert.Equal(new byte[] { 0xA5, 0x00, 0xFF }, frame.Data.ToArray());
        var sent = CanFrameCodec.ToUsbPayload(frame, StationCanWiring.Current);
        Assert.Equal((byte)3, sent[6]);
        Assert.Equal(new byte[] { 0xA5, 0x00, 0xFF }, sent.Skip(7).Take(3));
        Assert.All(sent.Skip(10), value => Assert.Equal((byte)0, value));
    }

    [Fact] public void Verify_A3_T04()
    {
        Assert.Throws<ArgumentOutOfRangeException>(()=>CanFrame.Create(BusRole.DutCan,false,0x800,new byte[]{1}));
        var roles=new BusRoleMap(default,0,1);
        var ext=CanFrame.Create(BusRole.DutCan,true,0x1FFFFFFF,new byte[]{1});
        var payload=CanFrameCodec.ToUsbPayload(ext,roles);
        Assert.True(CanFrameCodec.FromUsbPayload(payload,roles,out var decoded));Assert.True(decoded!.ExtendedId);
        payload[1]=0; Assert.False(CanFrameCodec.FromUsbPayload(payload,roles,out _));
    }
    [Fact] public async Task Verify_A3_T05()
    {
        using var hub=new CanFrameHub();var reader=hub.SubscribeAsync(Spec()).GetAsyncEnumerator();
        var next=reader.MoveNextAsync().AsTask();Assert.Equal(1,hub.SubscriberCount);
        hub.Disconnect();Assert.False(await next.WaitAsync(TimeSpan.FromSeconds(3)));
        await reader.DisposeAsync();Assert.Equal(0,hub.SubscriberCount);
    }
}

public sealed class FlashSecurityCanObserverBoundaryTests
{
    [Fact]
    public async Task OrdinaryCanHubCannotQueueSecurityStageUsbIndications()
    {
        // Exercise only the synchronous USB indication admission boundary.
        // No fake ECU, WinUSB session, FLASH ACK or production verdict exists.
        var session = new UsbSessionService(null!);
        using var hub = new CanFrameHub();
        var sensitive = true;
        await using var bridge = new HardwareCanReceiveBridge(session, hub,
            suppressObservation: () => sensitive);
        var receive = typeof(HardwareCanReceiveBridge).GetMethod(
            "OnAsyncResponse",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(receive);
        var indication = new UsbResponse(0, MainControllerCodec.CanRxIndication,
            0, Array.Empty<byte>());

        receive!.Invoke(bridge, [indication]);
        Assert.Equal(0, bridge.Queued);
        sensitive = false;
        receive.Invoke(bridge, [indication]);
        Assert.Equal(1, bridge.Queued);
        sensitive = true;
        receive.Invoke(bridge, [indication]);
        Assert.Equal(1, bridge.Queued);

        // The independent real FLASH bridge deliberately has no suppression
        // callback, so its UDS response path remains unaltered.
    }
}
