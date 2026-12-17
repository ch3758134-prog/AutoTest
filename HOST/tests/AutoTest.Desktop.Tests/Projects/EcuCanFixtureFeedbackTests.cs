using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Hardware;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class EcuCanFixtureFeedbackTests
{
    [Fact]
    public void UsbDisconnectIsAnImmediateReadinessFailureNotAnEcuTimeout()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "EcuCanFixtureFeedback.cs"));
        Assert.Contains("hardware.ConnectionChanged += OnConnectionChanged;", source);
        Assert.Contains("_hardware.ConnectionChanged -= OnConnectionChanged;", source);
        Assert.Contains("_received.TrySetException(new IOException(", source);
        Assert.Contains("if (epoch == _epoch) return;", source);
        // The 10-second no-response timeout remains independent of a real
        // USB loss; failure must not be presented as an ECU CAN judgement.
        Assert.Contains("deadline.CancelAfter(timeout)", source);
    }

    [Fact]
    public void OnlyFreshObservedEcuCanFrameCanConfirmFunctionalFixtureReadiness()
    {
        var afterPress = DateTimeOffset.UtcNow;
        var ecu = CanFrame.Create(BusRole.DutCan, false, 0x120,
            new byte[] { 0x01, 0x02 });
        var observation = new CanObservation(ecu,
            TimePoint.FromHostArrival(afterPress.AddMilliseconds(1), 12000),
            EvidenceQuality.HostObserved, 1, 0, EvidenceRef.New());

        Assert.True(EcuCanFixtureFeedback.IsEligibleEcuFrame(observation, afterPress));
        // A CAN event received at or before the authenticated USB IGN
        // dispatch boundary is not evidence of ignition-triggered readiness.
        Assert.False(EcuCanFixtureFeedback.IsEligibleEcuFrame(
            observation, observation.Time.Utc));
        Assert.False(EcuCanFixtureFeedback.IsEligibleEcuFrame(observation,
            afterPress.AddSeconds(1)));
        Assert.False(EcuCanFixtureFeedback.IsEligibleEcuFrame(observation with
        {
            Frame = ecu with { Role = BusRole.KeypadCan }
        }, afterPress));
        Assert.False(EcuCanFixtureFeedback.IsEligibleEcuFrame(observation with
        {
            EvidenceQuality = EvidenceQuality.Unknown
        }, afterPress));
        Assert.False(EcuCanFixtureFeedback.IsEligibleEcuFrame(observation with
        {
            Evidence = new EvidenceRef(Guid.Empty)
        }, afterPress));
    }
}
