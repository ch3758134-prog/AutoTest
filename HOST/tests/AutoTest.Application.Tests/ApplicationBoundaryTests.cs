using AutoTest.Application.Production;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Can;
using AutoTest.Records.Operator;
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
        public long CanMalformedIndications { get; set; }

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

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public async Task NormalProductionRequiresActualDutReceive(
        bool requireDutEvidence, int received)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-capture-dut-" + Guid.NewGuid().ToString("N"));
        var source = new ObservedStationCan();
        try
        {
            await using var capture = new ProductionInspectionCapture(
                source, DateTimeOffset.UtcNow, Guid.NewGuid(), root);
            source.Acknowledge();
            if (received > 0) source.Receive(0);
            if (requireDutEvidence && received == 0)
                await Assert.ThrowsAsync<IOException>(() =>
                    capture.CloseForProductionAsync(requireDutEvidence));
            else
                await capture.CloseForProductionAsync(requireDutEvidence);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ConcurrentCloseDoesNotCountCanFramesMissingFromJsonl()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-capture-close-" + Guid.NewGuid().ToString("N"));
        var source = new ObservedStationCan();
        var started = DateTimeOffset.UtcNow;
        var id = Guid.NewGuid();
        try
        {
            await using var capture = new ProductionInspectionCapture(
                source, started, id, root);
            var producer = Task.Run(() =>
            {
                for (var i = 0; i < 2400; i++)
                {
                    source.Receive(0);
                    source.Acknowledge();
                }
            });
            await capture.CloseAsync();
            await producer;
            var jsonl = Path.Combine(ProductionInspectionArchive.FolderFor(
                started, root), id.ToString("N") + ".can.jsonl");
            var lines = File.ReadLines(jsonl).ToArray();
            var observed = lines.Count(line =>
                line.Contains("\"CAN_RX_OBSERVED\"", StringComparison.Ordinal));
            var acked = lines.Count(line =>
                line.Contains("\"CAN_TX_USB_ACK_NOT_BUS_PROOF\"", StringComparison.Ordinal));
            Assert.Equal(observed, capture.Received);
            Assert.Equal(0, capture.Dropped);
            Assert.Equal(lines.Length, observed + acked);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

}
