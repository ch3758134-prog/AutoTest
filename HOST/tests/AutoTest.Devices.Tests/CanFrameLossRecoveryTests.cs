using System.Collections.Immutable;
using System.Diagnostics;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using Xunit;

namespace AutoTest.Devices.Tests;

/// <summary>
/// Software-only regression of physical CAN receive quality semantics.
/// These tests cannot certify actual USB or ECU behavior.
/// </summary>
public sealed class CanFrameLossRecoveryTests
{
    private static readonly CanSubscriptionSpec Spec = new(
        BusRole.DutCan, ImmutableArray<uint>.Empty,
        CanBackpressurePolicy.DropWithLossFact, 1);

    private static CanObservation Frame(byte data, long lost = 0) =>
        new(CanFrame.Create(BusRole.DutCan, false, 0x123,
                new byte[] { data }),
            TimePoint.FromReplay(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp()),
            EvidenceQuality.HostObserved, 1, lost, EvidenceRef.New());

    [Fact]
    public async Task SingleOverflowIsReportedOnceThenHealthyFramesRecover()
    {
        using var hub = new CanFrameHub();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var enumerator = hub.SubscribeAsync(Spec, deadline.Token).GetAsyncEnumerator();

        var first = enumerator.MoveNextAsync().AsTask();
        hub.Publish(Frame(0x01));
        Assert.True(await first.WaitAsync(deadline.Token));
        Assert.Equal(0, enumerator.Current.LostFrames);

        hub.Publish(Frame(0x02)); // queued, capacity = 1
        hub.Publish(Frame(0x03)); // overflow while consumer is between reads
        Assert.Equal(1, hub.TotalDropped);
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal((byte)0x02, enumerator.Current.Frame.Data[0]);
        Assert.Equal(0, enumerator.Current.LostFrames);

        hub.Publish(Frame(0x04)); // the next delivered observation carries loss
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal((byte)0x04, enumerator.Current.Frame.Data[0]);
        Assert.Equal(1, enumerator.Current.LostFrames);

        hub.Publish(Frame(0x05)); // after that, normal signals must be valid again
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal((byte)0x05, enumerator.Current.Frame.Data[0]);
        Assert.Equal(0, enumerator.Current.LostFrames);
        Assert.Equal(1, hub.TotalDropped); // cumulative diagnosis is retained
    }

    [Fact]
    public async Task OptionalDisplayOverflowCannotInvalidateHealthyStationReceiver()
    {
        using var hub = new CanFrameHub();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var station = hub.SubscribeAsync(
            Spec with { Capacity = 8, EvidenceCritical = true },
            deadline.Token).GetAsyncEnumerator();
        await using var display = hub.SubscribeAsync(
            Spec, deadline.Token).GetAsyncEnumerator();
        var stationFirst = station.MoveNextAsync().AsTask();
        var displayFirst = display.MoveNextAsync().AsTask();
        hub.Publish(Frame(1));
        Assert.True(await stationFirst.WaitAsync(deadline.Token));
        Assert.True(await displayFirst.WaitAsync(deadline.Token));
        hub.Publish(Frame(2));
        hub.Publish(Frame(3)); // The optional one-row display overflows.
        Assert.Equal(1, hub.TotalDropped);
        Assert.Equal(0, hub.EvidenceDropped);
        Assert.True(await station.MoveNextAsync());
        Assert.Equal((byte)2, station.Current.Frame.Data[0]);
        Assert.Equal(0, station.Current.LostFrames);
        Assert.True(await station.MoveNextAsync());
        Assert.Equal((byte)3, station.Current.Frame.Data[0]);
        Assert.Equal(0, station.Current.LostFrames);
        Assert.True(await display.MoveNextAsync());
        Assert.Equal((byte)2, display.Current.Frame.Data[0]);
        hub.Publish(Frame(4));
        Assert.True(await display.MoveNextAsync());
        Assert.Equal(1, display.Current.LostFrames);
        Assert.True(await station.MoveNextAsync());
        Assert.Equal(0, station.Current.LostFrames);
        Assert.Equal(0, hub.EvidenceDropped);
    }

    [Fact]
    public async Task RealStationOverflowRemainsFailClosedEvenWithoutFollowupFrame()
    {
        using var hub = new CanFrameHub();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var station = hub.SubscribeAsync(
            Spec with { EvidenceCritical = true }, deadline.Token).GetAsyncEnumerator();
        var first = station.MoveNextAsync().AsTask();
        hub.Publish(Frame(1));
        Assert.True(await first.WaitAsync(deadline.Token));
        hub.Publish(Frame(2));
        hub.Publish(Frame(3)); // Lost at station before a later successful frame.
        Assert.Equal(1, hub.TotalDropped);
        Assert.Equal(1, hub.EvidenceDropped);
        Assert.True(await station.MoveNextAsync());
        Assert.Equal((byte)2, station.Current.Frame.Data[0]);
        hub.Publish(Frame(4));
        Assert.True(await station.MoveNextAsync());
        Assert.Equal((byte)4, station.Current.Frame.Data[0]);
        Assert.Equal(1, station.Current.LostFrames);
        Assert.Equal(1, hub.EvidenceDropped);
    }

    [Fact]
    public async Task CanHubReaderDoesNotDependOnAnUnpumpedUiSynchronizationContext()
    {
        using var hub = new CanFrameHub();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var enumerator = hub.SubscribeAsync(Spec, deadline.Token).GetAsyncEnumerator();
        var previous = SynchronizationContext.Current;
        Task<bool> next;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new NoMessagePumpContext());
            next = enumerator.MoveNextAsync().AsTask();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
        hub.Publish(Frame(0x06));
        Assert.True(await next.WaitAsync(deadline.Token));
        Assert.Equal((byte)0x06, enumerator.Current.Frame.Data[0]);
    }

    private sealed class NoMessagePumpContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state)
        {
            // A blocked WPF dispatcher must not own the CAN decoder's progress.
        }
    }
}
