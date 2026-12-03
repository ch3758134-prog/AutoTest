using AutoTest.Devices.Usb;
using AutoTest.FlashLab.Programming;

namespace AutoTest.FlashLab.Hardware;

/// <summary>
/// A FlashLab view may be backed by the host's single station USB session
/// or, in a standalone FlashLab process, its original physical session.
/// This interface owns no USB and grants no physical permissions.
/// </summary>
public interface IFlashLabDeviceSession : IAsyncDisposable
{
    bool IsHostOwned { get; }
    bool IsConnected { get; }
    bool HasActiveResources { get; }
    string? EvidencePath { get; }
    event Action<string>? Message;
    event Action<FlashLabDeviceSession.Can1FrameEvent>? Can1Frame;
    Task ConnectAsync(WinUsbCandidate candidate, CancellationToken ct);
    Task DisconnectAsync();
    Task<FlashExecutionResult> ProgramCanToolAsync(
        CanToolFlashJob job, string typedConsent,
        Action<long, long> progress, CancellationToken ct);
}
