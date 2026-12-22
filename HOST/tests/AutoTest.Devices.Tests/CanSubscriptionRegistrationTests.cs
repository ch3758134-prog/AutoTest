using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using Xunit;

namespace AutoTest.Devices.Tests;

public sealed class CanSubscriptionRegistrationTests
{
    [Fact]
    public async Task ExplicitSubscriptionReceivesImmediatelyAndDisposesOnlyItsOwnReader()
    {
        using var hub = new CanFrameHub();
        var spec = new CanSubscriptionSpec(BusRole.DutCan, [0x123],
            CanBackpressurePolicy.DropWithLossFact, 8);
        await using var other = hub.OpenSubscription(spec);
        var receiver = hub.OpenSubscription(spec);
        Assert.Equal(2, hub.SubscriberCount);

        // Publish before starting the async enumerator. The exact subscription
        // already owns its queue, independent of the other reader's lifetime.
        var observation = new CanObservation(CanFrame.Create(BusRole.DutCan, false,
            0x123, new byte[] { 0x42 }), TimePoint.FromSimulation(DateTimeOffset.UtcNow, 0),
            EvidenceQuality.Derived, 7, 0, EvidenceRef.New());
        hub.Publish(observation);
        await using var reader = receiver.ReadAllAsync().GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(observation, reader.Current);
        await receiver.DisposeAsync();
        await receiver.DisposeAsync();
        Assert.Equal(1, hub.SubscriberCount);
    }
}
