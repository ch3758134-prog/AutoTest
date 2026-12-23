using AutoTest.Application.WebUi;
using AutoTest.Contracts;
using AutoTest.Core;
using Xunit;

namespace AutoTest.Application.Tests;

// Explicit observation vectors exercise the display window without a device.
public sealed class CanObservationWindowTests
{
    private static CanObservation Observation(uint id, int ms, long generation = 1,
        BusRole role = BusRole.DutCan, bool extended = false) =>
        new(CanFrame.Create(role, extended, id, [0x12, 0x34]),
            TimePoint.FromHostArrival(DateTimeOffset.UnixEpoch.AddMilliseconds(ms), ms),
            EvidenceQuality.HostObserved, generation, 0, EvidenceRef.New());

    [Fact]
    public void AggregateAndFramesKeepRolesFormatsAndArrivalOrderSeparate()
    {
        var window = new CanObservationWindow();
        window.Observe(Observation(0x123, 10));
        window.Observe(Observation(0x123, 30));
        window.Observe(Observation(0x123, 40, role: BusRole.KeypadCan));
        window.Observe(Observation(0x123, 50, extended: true));
        var aggregate = window.Page("aggregate", "0x123", 0, 10);
        Assert.Equal(3, aggregate.Total);
        var repeated = Assert.Single(aggregate.Rows,
            r => r.Role == "DutCan" && !r.Extended);
        Assert.Equal("2", repeated.Count);
        Assert.Equal(20, repeated.ObservedPeriodMs);
        var frames = window.Page("frames", "", 0, 2);
        Assert.Equal(4, frames.Total);
        Assert.Equal("4", frames.Rows[0].Sequence);
        Assert.Equal("3", frames.Rows[1].Sequence);
        Assert.Equal("2", window.Page("frames", "", 2, 2).Rows[0].Sequence);
        Assert.Equal("1234", frames.Rows[0].Data);
    }

    [Fact]
    public void ConnectionChangeAndOutOfOrderTimesDoNotInventPeriods()
    {
        var window = new CanObservationWindow();
        window.Observe(Observation(1, 50, 2));
        window.Observe(Observation(1, 40, 2));
        Assert.Null(Assert.Single(window.Page("aggregate", "", 0, 10).Rows).ObservedPeriodMs);
        window.Observe(Observation(1, 60, 3));
        Assert.False(window.Observe(Observation(1, 70, 2)));
        var row = Assert.Single(window.Page("aggregate", "", 0, 10).Rows);
        Assert.Equal("1", row.Count);
        Assert.Null(row.ObservedPeriodMs);
    }

    [Fact]
    public void FrameWindowIsBoundedWithoutChangingAggregateCount()
    {
        var window = new CanObservationWindow();
        for (var i = 0; i <= CanObservationWindow.Capacity; i++)
            window.Observe(Observation(1, i));
        Assert.Equal(CanObservationWindow.Capacity, window.Page("frames", "", 0, 10).Total);
        Assert.Equal(1, window.Evicted);
        Assert.Equal((CanObservationWindow.Capacity + 1).ToString(),
            Assert.Single(window.Page("aggregate", "", 0, 10).Rows).Count);
    }
}
