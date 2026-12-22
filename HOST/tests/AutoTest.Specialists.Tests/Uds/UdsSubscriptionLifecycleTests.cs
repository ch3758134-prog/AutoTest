using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using AutoTest.Specialists.Uds;
using Xunit;

namespace AutoTest.Specialists.Tests.Uds;

public sealed class UdsSubscriptionLifecycleTests
{
    [Fact]
    public async Task EachLinkRegistersAndReleasesItsOwnReceiverWithoutSending()
    {
        using var hub = new CanFrameHub();
        var endpoint = new UdsEndpointProfile(BusRole.DutCan, 0x7E0, 0x7E8,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), "Normal");
        var lease = new LeaseToken(Guid.NewGuid(), "offline-test", 1,
            DateTimeOffset.UtcNow.AddMinutes(1));
        await using var first = new CanHubIsoTpLink(hub, endpoint, lease);
        Assert.Equal(1, hub.SubscriberCount);
        await using var second = new CanHubIsoTpLink(hub, endpoint, lease);
        Assert.Equal(2, hub.SubscriberCount);
        await first.DisposeAsync();
        Assert.Equal(1, hub.SubscriberCount);
        await second.DisposeAsync();
        Assert.Equal(0, hub.SubscriberCount);
    }

    [Fact]
    public async Task SessionChangeRetiresReceiverWithoutWaitingForOwnerDisposal()
    {
        using var hub = new CanFrameHub();
        var endpoint = new UdsEndpointProfile(BusRole.DutCan, 0x7E0, 0x7E8,
            TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), "Normal");
        var lease = new LeaseToken(Guid.NewGuid(), "offline-test", 1,
            DateTimeOffset.UtcNow.AddMinutes(1));
        await using var link = new CanHubIsoTpLink(hub, endpoint, lease);
        hub.Publish(new CanObservation(CanFrame.Create(BusRole.DutCan, false,
            0x7E8, new byte[] { 0x01, 0x50 }),
            TimePoint.FromSimulation(DateTimeOffset.UtcNow, 0), EvidenceQuality.Derived,
            2, 0, EvidenceRef.New()));
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
            await link.ReceiveAsync(CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.True(error is IOException or System.Threading.Channels.ChannelClosedException,
            error.ToString());
        // The pump completes its output before retiring its registration.
        for (int i = 0; i < 100 && hub.SubscriberCount != 0; i++) await Task.Delay(10);
        Assert.Equal(0, hub.SubscriberCount);
    }
}
