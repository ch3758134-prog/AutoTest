using System.Reflection;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
using Xunit;

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Tests.Hardware;

public sealed class LiveDbcSignalContextTests
{
    [Fact]
    public void MonitorRejectsDelayedSamplesFromAnotherDbcRevisionOrSignal()
    {
        var id = AssetId.New();
        var sha = new string('a', 64);
        var mapping = new TestTargetMapping("same-name", TestTargetKind.Signal,
            id, 2, sha, BusRole.DutCan, 0x123, false, "Speed", "rpm");
        var asset = new AssetRef(id, AssetRevision.Create(2),
            RevisionFingerprint.FromSha256(sha));
        var signal = new SignalRef(asset, BusRole.DutCan, 0x123, "Speed", "rpm");
        var observation = new SignalObservation(signal, 12, "rpm",
            TimePoint.FromHostArrival(DateTimeOffset.UtcNow, 1),
            EvidenceQuality.HostObserved, EvidenceRef.New(), false);
        var result = new TestSignalResult(TestSignalStatus.Valid, observation, "");

        Assert.True(EngineeringCanDecodeCatalog.MatchesObservation(mapping, result));
        Assert.False(EngineeringCanDecodeCatalog.MatchesObservation(mapping,
            result with { Observation = observation with { Signal = signal with
                { DbcAsset = asset with { Revision = AssetRevision.Create(1) } } } }));
        Assert.False(EngineeringCanDecodeCatalog.MatchesObservation(mapping,
            result with { Observation = observation with { Signal = signal with
                { DbcAsset = asset with { Fingerprint = RevisionFingerprint.FromSha256(new string('b', 64)) } } } }));
        Assert.False(EngineeringCanDecodeCatalog.MatchesObservation(mapping,
            result with { Observation = observation with { Signal = signal with { SignalName = "Other" } } }));
        Assert.False(EngineeringCanDecodeCatalog.MatchesObservation(mapping,
            result with { Observation = null }));
    }

    [Fact]
    public async Task IndependentObserversNeverShareMutableSignalBindings()
    {
        // The real hardware service is intentionally NOT connected. A read-only
        // observer must be constructible without claiming any USB transport.
        await using var hardware = new HardwareConnectionService();
        var workspace = new ProjectWorkspaceService();
        using var test = new LiveDbcSignalService(hardware, workspace);
        using var can = test.Fork();
        using var wave = test.Fork();

        Assert.NotSame(test, can);
        Assert.NotSame(test, wave);
        Assert.NotSame(can, wave);

        var field = typeof(LiveDbcSignalService).GetField(
            "_bindings", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        Assert.NotSame(field!.GetValue(test), field.GetValue(can));
        Assert.NotSame(field.GetValue(can), field.GetValue(wave));
        Assert.NotSame(field.GetValue(test), field.GetValue(wave));

        can.Dispose();
        // Closing CAN monitoring must not dispose the TEST decoder or
        // prevent opening another independent observer.
        using var another = test.Fork();
        Assert.NotSame(field.GetValue(test), field.GetValue(another));
    }

    [Fact]
    public async Task DisposedDecoderRejectsNewObserverContexts()
    {
        await using var hardware = new HardwareConnectionService();
        using var test = new LiveDbcSignalService(hardware, new ProjectWorkspaceService());
        test.Dispose();
        Assert.Throws<ObjectDisposedException>(() => test.Fork());
    }
}
