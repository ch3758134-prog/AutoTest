namespace AutoTest.Devices.Can;

/// <summary>
/// Read-only observation surface for durable run evidence. Implementations
/// expose host-observed CAN frames and transport loss counters; they do not
/// authorize transmission or claim that a USB ACK proves bus delivery.
/// </summary>
public interface ICanObservationSource
{
    event Action<CanObservation>? FrameObserved;
    event Action<CanFrame>? FrameTransmitAcknowledged;
    long CanIngressDropped { get; }
    long CanSubscriptionDropped { get; }
}
