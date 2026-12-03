using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Devices.Usb;
using Xunit;

namespace AutoTest.Devices.Tests;

/// <summary>Existing TestCtr 0x50-0x53 protocol contract tests.
/// These validate HOST encoding, not the physical CAN bus.</summary>
public sealed class StationBroadcastProtocolTests
{
    private static StationBroadcastProtocol.Entry E(
        uint id, ushort ms = 65, params byte[] data) =>
        new(false, id, ms, ImmutableArray.CreateRange(data));

    [Fact]
    public void EncodeDecode_ExactlyMatchesMcuSixteenByteFrameLayout()
    {
        var frames = new[] { E(0x160, 65, 0xAB, 0x00, 0xFF),
            E(0x280, 100, 0x01, 0x02) };
        var bytes = StationBroadcastProtocol.Encode(frames);
        Assert.Equal(33, bytes.Length);
        Assert.Equal("020060010000410003AB00FF000000000000800200006400020102000000000000",
            Convert.ToHexString(bytes));
        var decoded = StationBroadcastProtocol.Decode(bytes);
        Assert.True(StationBroadcastProtocol.SameTable(frames, decoded));
        Assert.Equal("AB00FF", Convert.ToHexString(decoded[0].Data.ToArray()));
        Assert.Equal(3, decoded[0].Data.Length);
    }

    [Fact]
    public void ExactlyEightCanBytesReachOriginalMcuSetTableLayout()
    {
        // Original TestCtr 0x50: count(1), IDE(1), ID(4 LE),
        // period(2 LE), DLC(1), DATA(8). Do not reverse or truncate bytes.
        byte[] raw = [0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0xFF];
        var table = StationBroadcastProtocol.Encode([E(0x160, 65, raw)]);
        Assert.Equal(17, table.Length);
        Assert.Equal((byte)1, table[0]);
        Assert.Equal((byte)8, table[8]);
        Assert.Equal(raw, table.AsSpan(9, 8).ToArray());
        var item = Assert.Single(StationBroadcastProtocol.Decode(table));
        Assert.Equal(0x160u, item.Id);
        Assert.Equal((ushort)65, item.PeriodMs);
        Assert.Equal(raw, item.Data.ToArray());
    }

    [Fact]
    public void OriginalFirmwareAcceptsFiveAndTenMillisecondCanCycles()
    {
        var frame = CanFrame.Create(BusRole.DutCan, false, 0x160,
            new byte[] { 0, 1, 2, 3, 4, 5, 6, 7 });
        var min = StationBroadcastProtocol.Entry.FromFrame(frame, 5);
        var tenMs = StationBroadcastProtocol.Entry.FromFrame(frame, 10);
        Assert.Equal((ushort)5, min.PeriodMs);
        Assert.Equal((ushort)10, tenMs.PeriodMs);
        Assert.Equal((ushort)5,
            Assert.Single(StationBroadcastProtocol.Decode(
                StationBroadcastProtocol.Encode([min]))).PeriodMs);
        Assert.Throws<ArgumentException>(() =>
            StationBroadcastProtocol.Entry.FromFrame(frame, 4));
    }

    [Fact]
    public void EmptyTable_IsTheExplicitLastFrameRemoval_NotAnImplicitRunCleanup()
    {
        var empty = StationBroadcastProtocol.Encode([]);
        Assert.Equal(new byte[] { 0 }, empty);
        Assert.Empty(StationBroadcastProtocol.Decode(empty));
        Assert.Throws<InvalidDataException>(() =>
            StationBroadcastProtocol.Decode([1]));
    }

    [Fact]
    public void FrameTableRejectsDuplicateAndTooManyIds()
    {
        Assert.Throws<InvalidDataException>(() =>
            StationBroadcastProtocol.Encode([E(0x160, 65), E(0x160, 100)]));
        Assert.Throws<InvalidOperationException>(() =>
            StationBroadcastProtocol.Encode(
                Enumerable.Range(1, 9).Select(x => E((uint)x)).ToArray()));
        Assert.Throws<InvalidDataException>(() =>
            StationBroadcastProtocol.Encode([E(0x800, 65)]));
        Assert.Throws<InvalidDataException>(() =>
            StationBroadcastProtocol.Encode([E(0x160, 0)]));
    }

    [Fact]
    public void OptionalFirmwareExtensionsAreNotPermittedByExistingControllerContract()
    {
        Assert.True(PhysicalCommandFence.IsReadOnly(
            StationBroadcastProtocol.Status, ReadOnlySpan<byte>.Empty));
        Assert.False(PhysicalCommandFence.IsReadOnly(
            0x54, ReadOnlySpan<byte>.Empty));
        Assert.False(PhysicalCommandFence.IsReadOnly(
            0x55, ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void BoardStatusIsOnlyRunningAndCount_NotTransmitProof()
    {
        Assert.Equal((true, 2), StationBroadcastProtocol.ParseStatus([1, 2]));
        Assert.Equal((false, 0), StationBroadcastProtocol.ParseStatus([0, 0]));
        Assert.Throws<InvalidDataException>(() =>
            StationBroadcastProtocol.ParseStatus([1, 0]));
    }

    [Fact]
    public void UnapprovedBroadcastUsbWriteIsBlockedAndGrantIsExactOneShot()
    {
        const string fingerprint =
            "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        const long epoch = 34;
        var fence = new PhysicalCommandFence();
        var table = StationBroadcastProtocol.Encode([E(0x160, 65, 0x11)]);
        var command = UsbWireCodec.EncodeRequest(1,
            StationBroadcastProtocol.SetTable, table);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(command, epoch));
        fence.AuthorizePhysicalRun(fingerprint,
            "AUTHORIZE TEST RUN " + fingerprint,
            [(StationCanWiring.DutPort, false, 0x160u)],
            false, epoch);
        fence.ObserveAuthenticatedBroadcastTable(
            StationBroadcastProtocol.Encode([]), epoch);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizePhysicalBroadcast(fingerprint,
                StationBroadcastProtocol.SetTable, table, epoch,
                (false, 0x161u)));
        // Current table was actually observed; only the explicitly approved
        // new CAN ID can be added by one exact SET request.
        fence.AuthorizePhysicalBroadcast(fingerprint,
            StationBroadcastProtocol.SetTable, table, epoch, (false, 0x160u));
        fence.AssertAllowedAndConsume(command, epoch);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(command, epoch));
        fence.AuthorizePhysicalBroadcast(fingerprint,
            StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty, epoch);
        fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(2,
            StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty), epoch);
        fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(3,
            StationBroadcastProtocol.Status, ReadOnlySpan<byte>.Empty), epoch);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(6,
                0x54, ReadOnlySpan<byte>.Empty), epoch));
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(7,
                0x55, ReadOnlySpan<byte>.Empty), epoch));
        fence.RevokePhysicalRun();
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(4,
                StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty), epoch));
        fence.AuthorizeOneBroadcastStop(epoch);
        fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(5,
            StationBroadcastProtocol.Stop, ReadOnlySpan<byte>.Empty), epoch);
    }

    [Fact]
    public void TimedReductionPermitCannotAddOrChangeAnExistingFrame()
    {
        var fence = new PhysicalCommandFence();
        const long epoch = 34;
        var existing = StationBroadcastProtocol.Encode(
            [E(0x160, 65, 0x11), E(0x280, 100, 0x22)]);
        fence.ObserveAuthenticatedBroadcastTable(existing, epoch);
        var changed = StationBroadcastProtocol.Encode(
            [E(0x280, 100, 0x33)]);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeOneBroadcastReduction(changed, epoch));
        var reduced = StationBroadcastProtocol.Encode(
            [E(0x280, 100, 0x22)]);
        fence.AuthorizeOneBroadcastReduction(reduced, epoch);
        fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(7,
            StationBroadcastProtocol.SetTable, reduced), epoch);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(8,
                StationBroadcastProtocol.SetTable, reduced), epoch));
    }
    [Fact]
    public void OriginalBroadcastStatusAlsoAcceptsStoppedFirmwareWithConfiguredFrames()
    {
        // Older 0x52 firmware may stop output but retain its configured table.
        Assert.Equal((false, 2), StationBroadcastProtocol.ParseStatus([0, 2]));
        Assert.Equal((true, 2), StationBroadcastProtocol.ParseStatus([1, 2]));
    }

    [Fact]
    public void TimedIdRemovalAllowsOneStartOfSurvivingFramesOnOriginalFirmware()
    {
        const long epoch = 40;
        var fence = new PhysicalCommandFence();
        fence.ObserveAuthenticatedBroadcastTable(
            StationBroadcastProtocol.Encode([E(0x160), E(0x280)]), epoch);
        var remaining = StationBroadcastProtocol.Encode([E(0x160)]);
        fence.AuthorizeOneBroadcastReduction(remaining, epoch);
        fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(
            1, StationBroadcastProtocol.SetTable, remaining), epoch);
        fence.AuthorizeOneBroadcastResume(epoch);
        var resume = UsbWireCodec.EncodeRequest(
            2, StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty);
        fence.AssertAllowedAndConsume(resume, epoch);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(resume, epoch));
    }

    [Fact]
    public void ManualCanCanAddOneIdWithoutStoppingOrAlteringExistingMcuTasks()
    {
        const long generation = 42;
        var fence = new PhysicalCommandFence();
        var existing = StationBroadcastProtocol.Encode([
            E(0x160, 65, 0x11), E(0x280, 100, 0x22)]);
        fence.ObserveAuthenticatedBroadcastTable(existing, generation);
        var changed = StationBroadcastProtocol.Encode([
            E(0x160, 65, 0x99), E(0x280, 100, 0x22),
            E(0x300, 150, 0x33)]);
        // Altering 0x160 while claiming only 0x300 is forbidden.
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
                changed, generation, (false, 0x300)));

        var approved = StationBroadcastProtocol.Encode([
            E(0x160, 65, 0x11), E(0x280, 100, 0x22),
            E(0x300, 150, 0x33)]);
        fence.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
            approved, generation, (false, 0x300));
        var request = UsbWireCodec.EncodeRequest(1,
            StationBroadcastProtocol.SetTable, approved);
        fence.AssertAllowedAndConsume(request, generation);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(request, generation));
        fence.AuthorizeManualBroadcast(StationBroadcastProtocol.Start,
            ReadOnlySpan<byte>.Empty, generation);
        fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(2,
            StationBroadcastProtocol.Start, ReadOnlySpan<byte>.Empty), generation);
        // After a window grant is consumed, the board continues independently.
        // No physical STOP is generated by a fence reset/revoke operation.
        fence.RevokePhysicalRun();
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AssertAllowedAndConsume(request, generation));
    }

    [Fact]
    public void ManualCanCannotSilentlyRemoveAnotherMcuId()
    {
        const long generation = 45;
        var fence = new PhysicalCommandFence();
        fence.ObserveAuthenticatedBroadcastTable(StationBroadcastProtocol.Encode([
            E(0x160, 65, 0x11), E(0x280, 100, 0x22)]), generation);
        var attempt = StationBroadcastProtocol.Encode([E(0x160, 65, 0x11)]);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
                attempt, generation, (false, 0x160)));
        fence.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
            attempt, generation, (false, 0x280));
        fence.AssertAllowedAndConsume(UsbWireCodec.EncodeRequest(1,
            StationBroadcastProtocol.SetTable, attempt), generation);
    }

    [Fact]
    public void ManualMcuCanIsBlockedWhileTestHasPhysicalControl()
    {
        const long epoch = 52;
        const string fingerprint =
            "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        var fence = new PhysicalCommandFence();
        fence.AuthorizePhysicalRun(fingerprint,
            "AUTHORIZE TEST RUN " + fingerprint,
            [(StationCanWiring.DutPort, false, 0x160u)],
            false, epoch);
        fence.ObserveAuthenticatedBroadcastTable(
            StationBroadcastProtocol.Encode([]), epoch);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fence.AuthorizeManualBroadcast(StationBroadcastProtocol.SetTable,
                StationBroadcastProtocol.Encode([E(0x300, 65)]),
                epoch, (false, 0x300)));
    }

}
