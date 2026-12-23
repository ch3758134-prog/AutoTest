using System.Buffers.Binary;
using AutoTest.Devices.Usb;
using Xunit;

namespace AutoTest.Devices.Tests;

/// <summary>
/// 固定真实设备写入边界的行为契约：精确 CAN1/UDS PDU 才允许写入。
/// 未观察到来自 MCU 的 ECU FlowControl 时不允许发送请求 CF。
/// </summary>
public sealed class UdsDiagnosticFenceTests
{
    private static byte[] CanUsb(uint canId, params byte[] canData)
    {
        var result = new byte[15];
        result[0] = 1; // 只有 ECU CAN1
        result[1] = (byte)(canId > 0x7FF ? 1 : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2, 4), canId);
        result[6] = (byte)canData.Length;
        canData.CopyTo(result, 7);
        return result;
    }

    private static byte[] UsbTx(uint canId, params byte[] canData) =>
        UsbWireCodec.EncodeRequest(1, MainControllerCodec.CanSend,
            CanUsb(canId, canData));

    [Fact]
    public void OneExactDiagnosticFrameIsAuthorizedOnlyOnce()
    {
        var fence = new PhysicalCommandFence();
        var correct = UsbTx(0x7E0, 2, 0x10, 0x03);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(correct, 9));
        fence.AuthorizeDiagnosticRequest(0x7E0, 0x7E8, [0x10, 0x03],
            8, 0, 3, false, 0, 9);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, 2, 0x11, 0x03), 9));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E1, 2, 0x10, 0x03), 9));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(correct, 10));
        fence.AssertAllowedAndConsume(correct, 9);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(correct, 9));
        fence.RevokeDiagnosticRequest();
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(correct, 9));
    }

    [Fact]
    public void NoUnrelatedCanOrActuationCanBorrowDiagnosticScope()
    {
        var fence = new PhysicalCommandFence();
        fence.AuthorizeDiagnosticRequest(0x7E0, 0x7E8, [0x22, 0xF1, 0x90],
            8, 0, 8, false, 0, 42);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(
                UsbWireCodec.EncodeRequest(2, MainControllerCodec.SetIgn, [1]), 42));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, 2, 0x10, 0x03), 42));
        Assert.Throws<InvalidOperationException>(() =>
            fence.AuthorizeDiagnosticRequest(0x7E0, 0x7E8, [0x10, 0x03],
                8, 0, 8, false, 0, 42));
        fence.Reset();
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, 3, 0x22, 0xF1, 0x90), 42));
    }

    [Fact]
    public void LongRequestRequiresAuthenticatedReceiverFlowControl()
    {
        var fence = new PhysicalCommandFence();
        var pdu = Enumerable.Range(0, 20).Select(n => (byte)n).ToArray();
        pdu[0] = 0x2E;
        fence.AuthorizeDiagnosticRequest(0x7E0, 0x7E8, pdu,
            8, 0, 8, false, 0, 12);
        var ff = new byte[] { 0x10, 0x14 }
            .Concat(pdu.Take(6)).ToArray();
        fence.AssertAllowedAndConsume(UsbTx(0x7E0, ff), 12);
        var cf = new byte[] { 0x21 }.Concat(pdu.Skip(6).Take(7)).ToArray();
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, cf), 12));
        // 没有真实 ECU 0x41 数据，就不能伪造已经收到的流控。
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, 0x30, 8, 0, 0, 0, 0, 0, 0), 12));
    }

    [Fact]
    public void AuthenticatedCanFlowControlUnlocksOnlyTheRemainingRequestCF()
    {
        var fence = new PhysicalCommandFence();
        var pdu = Enumerable.Range(0, 20).Select(i => (byte)i).ToArray();
        pdu[0] = 0x2E;
        fence.AuthorizeDiagnosticRequest(0x7E0, 0x7E8, pdu,
            8, 0, 8, false, 0, 19);
        var ff = new byte[] { 0x10, 0x14 }.Concat(pdu.Take(6)).ToArray();
        fence.AssertAllowedAndConsume(UsbTx(0x7E0, ff), 19);

        // 只有真实 USB 0x41 观察入口能赋予下一批请求帧发送额度。
        fence.ObserveAuthenticatedCanRx(CanUsb(0x7E8, 0x30, 0x02, 0x00), 19);
        var cf1 = new byte[] { 0x21 }.Concat(pdu.Skip(6).Take(7)).ToArray();
        var cf2 = new byte[] { 0x22 }.Concat(pdu.Skip(13).Take(7)).ToArray();
        fence.AssertAllowedAndConsume(UsbTx(0x7E0, cf1), 19);
        fence.AssertAllowedAndConsume(UsbTx(0x7E0, cf2), 19);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, cf2), 19));
    }

    [Fact]
    public void ResponseFlowControlRequiresRealMatchingFirstFrame()
    {
        var fence = new PhysicalCommandFence();
        fence.AuthorizeDiagnosticRequest(0x7E0, 0x7E8, [0x22, 0xF1, 0x90],
            8, 0, 8, false, 0, 77);
        fence.AssertAllowedAndConsume(UsbTx(0x7E0, 3, 0x22, 0xF1, 0x90), 77);
        byte[] flow = [0x30, 8, 0, 0, 0, 0, 0, 0];
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, flow), 77));
        // 不属于当前 DID 的响应不能授权 FC。
        fence.ObserveAuthenticatedCanRx(
            CanUsb(0x7E8, 0x10, 0x14, 0x62, 0xF1, 0x91, 0x31, 0x32, 0x33), 77);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, flow), 77));
        fence.ObserveAuthenticatedCanRx(
            CanUsb(0x7E8, 0x10, 0x14, 0x62, 0xF1, 0x90, 0x31, 0x32, 0x33), 77);
        fence.AssertAllowedAndConsume(UsbTx(0x7E0, flow), 77);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, flow), 77));
    }

    [Fact]
    public void CanPaddingDlcMustAgreeWithAuthorizedSettings()
    {
        var fence = new PhysicalCommandFence();
        fence.AuthorizeDiagnosticRequest(0x7E0, 0x7E8, [0x22, 0xF1, 0x90],
            8, 0, 8, true, 0, 3);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, 4, 0x22, 0xF1, 0x90,
                0xAA, 0, 0, 0), 3));
        fence.AssertAllowedAndConsume(UsbTx(0x7E0, 3, 0x22, 0xF1, 0x90, 0, 0, 0, 0), 3);
    }

    [Fact]
    public void TestDiagnosticScopeIsExactAndRevokedWithTheRun()
    {
        // Pure fence validation vectors. No USB session or ECU is involved.
        var fence = new PhysicalCommandFence();
        var hash = new string('A', 64);
        var scope = new TestDiagnosticScope(0x7E0, 0x7E8, "22F190", 8, 0, 8, false, 0);
        var frame = UsbTx(0x7E0, 3, 0x22, 0xF1, 0x90);
        fence.AuthorizePhysicalRun(hash, "AUTHORIZE TEST RUN " + hash,
            [], false, 19, 2, [scope]);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeTestDiagnosticRequest(new string('B', 64), scope, 19));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeTestDiagnosticRequest(hash, scope, 20));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeTestDiagnosticRequest(hash, scope with { RequestHex = "22F191" }, 19));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeTestDiagnosticRequest(hash, scope with { Padding = 0xAA }, 19));
        fence.AuthorizeTestDiagnosticRequest(hash, scope, 19);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbTx(0x7E0, 3, 0x22, 0xF1, 0x91), 19));
        fence.AssertAllowedAndConsume(frame, 19);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(frame, 19));
        fence.RevokeDiagnosticRequest();
        fence.AuthorizeTestDiagnosticRequest(hash, scope, 19);
        fence.RevokePhysicalRun();
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(frame, 19));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeTestDiagnosticRequest(hash, scope, 19));
    }

    [Theory]
    [InlineData("2701")]
    [InlineData("3400")]
    [InlineData("3500")]
    [InlineData("3600")]
    [InlineData("3700")]
    [InlineData("3800")]
    [InlineData("3D00")]
    public void TestRunCannotGrantDedicatedSecurityOrProgrammingServices(string request)
    {
        var fence = new PhysicalCommandFence();
        var hash = new string('A', 64);
        var scope = new TestDiagnosticScope(0x7E0, 0x7E8, request, 8, 0, 8, false, 0);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizePhysicalRun(hash, "AUTHORIZE TEST RUN " + hash,
                [], false, 19, 1000, [scope]));
    }

}
