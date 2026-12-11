using AutoTest.Application.Production;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class ApplicationBoundaryTests
{
    [Fact]
    public void ProductionEvidenceAndHardwareServicesLiveInWpfFreeApplicationAssembly()
    {
        var assembly = typeof(ProductionInspectionCapture).Assembly;
        Assert.Same(assembly, typeof(HardwareConnectionService).Assembly);
        Assert.Equal("AutoTest.Application", typeof(HardwareConnectionService).Assembly.GetName().Name);
        Assert.Equal("AutoTest.Application", assembly.GetName().Name);

        var references = assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "")
            .ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain("AutoTest.Desktop", references);
        Assert.DoesNotContain("PresentationFramework", references);
        Assert.DoesNotContain("PresentationCore", references);
        Assert.DoesNotContain("WindowsBase", references);
    }
    private sealed class ObservedStationCan : ICanObservationSource
    {
        public event Action<CanObservation>? FrameObserved;
        public event Action<CanFrame>? FrameTransmitAcknowledged;
        public long CanIngressDropped { get; set; }
        public long CanSubscriptionDropped { get; set; }

        public void Receive(long lostFrames)
        {
            var frame = CanFrame.Create(BusRole.DutCan, false, 0x123, [0x01]);
            FrameObserved?.Invoke(new CanObservation(frame,
                TimePoint.FromHostArrival(DateTimeOffset.UtcNow, 1),
                EvidenceQuality.HostObserved, 1, lostFrames, EvidenceRef.New()));
        }

        public void Acknowledge()
        {
            FrameTransmitAcknowledged?.Invoke(
                CanFrame.Create(BusRole.DutCan, false, 0x123, [0x01]));
        }
    }

    [Fact]
    public async Task ProductionCaptureAccountsForPerFrameBridgeLoss()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-can-gap-" + Guid.NewGuid().ToString("N"));
        var source = new ObservedStationCan();
        try
        {
            await using var capture = new ProductionInspectionCapture(
                source, DateTimeOffset.UtcNow, Guid.NewGuid(), root);
            source.Receive(3);
            source.Receive(0);
            source.Acknowledge();
            Assert.Equal(2, capture.Received);
            Assert.Equal(3, capture.Dropped);
            // The bridge's cumulative counter includes the same three
            // dropped indications carried by the next observed frame.
            source.CanIngressDropped += 3;
            Assert.Equal(3, capture.Dropped);
            source.CanSubscriptionDropped += 1;
            Assert.Equal(4, capture.Dropped);
            await capture.CloseAsync();
            Assert.Equal(4, capture.Dropped);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

}
