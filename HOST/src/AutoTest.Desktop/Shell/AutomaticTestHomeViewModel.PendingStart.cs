using System.IO;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Hardware;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// A barcode only identifies a DUT and loads its saved ECU project. A fresh
/// software START or a real MCU external KEY pulse initiates physical work.
/// This observer does not clamp, set IGN, burn flash or create an Inspection.
/// </summary>
public sealed partial class AutomaticTestHomeViewModel
{
    private ProductionPhysicalKeyGate? _pendingPhysicalStart;
    private CancellationTokenSource? _pendingPhysicalCancellation;
    private string? _requestedProductionStartSource;

    /// <summary>
    /// First actual START wins. A simultaneous physical/UI press cannot
    /// overwrite the recorded provenance or start a second inspection.
    /// All physical and software callbacks enter this on the WPF dispatcher.
    /// </summary>
    private bool TryStartProduction(string source)
    {
        if (!_isProductionWorkspace() || IsOperatorRunning ||
            _emergencyStopLatched || !CanStartOperatorVerification ||
            System.Threading.Volatile.Read(ref _startRequestInFlight) != 0 ||
            _requestedProductionStartSource is not null)
            return false;
        _requestedProductionStartSource = source;
        StartOperatorVerificationCommand.Execute();
        return true;
    }

    private void CancelPendingPhysicalStart()
    {
        var cancellation = _pendingPhysicalCancellation;
        _pendingPhysicalCancellation = null;
        var gate = _pendingPhysicalStart;
        _pendingPhysicalStart = null;
        cancellation?.Cancel();
        gate?.Dispose();
        cancellation?.Dispose();
    }

    private async Task AwaitPhysicalStartAfterScanAsync()
    {
        CancelPendingPhysicalStart();
        if (!_isProductionWorkspace() || !CanStartOperatorVerification ||
            _prepared?.AcceptedScannerObservation is not { } accepted)
            return;
        ProductionPhysicalKeyGate? gate = null;
        CancellationTokenSource? cancellation = null;
        try
        {
            var station = await StationDeviceConfigurationStore.LoadAsync();
            if (_emergencyStopLatched) return;
            // Station configuration validates distinct saved START/PAUSE/STOP mappings.
            if (_prepared?.AcceptedScannerObservation?.ObservationId != accepted.ObservationId ||
                IsOperatorRunning) return;

            cancellation = new CancellationTokenSource();
            gate = new ProductionPhysicalKeyGate(_hardware,
                station.Fixture.StartInput, station.Fixture.PauseInput,
                station.Fixture.StopInput, _hardware.CurrentStationEpoch,
                (message, pressedLevel) => OnUi(() => RequestEmergencyStop(
                    message, pressedLevel,
                    systemFault: !pressedLevel.HasValue)),
                () => OnUi(RequestOperatorPause),
                () => OnUi(RequestOperatorResume));
            _pendingPhysicalStart = gate;
            _pendingPhysicalCancellation = cancellation;
            await gate.ArmAsync(cancellation.Token);
            if (!ReferenceEquals(_pendingPhysicalStart, gate)) return;
            await gate.WaitForStartAsync(cancellation.Token);
            OnUi(() =>
            {
                if (!ReferenceEquals(_pendingPhysicalStart, gate) ||
                    _prepared?.AcceptedScannerObservation?.ObservationId != accepted.ObservationId ||
                    !CanStartOperatorVerification)
                    return;
                TryStartProduction("PHYSICAL_START");
            });
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException and not
            AccessViolationException)
        {
            // This task is started independently of the UI command. Preserve
            // unexpected USB/hot-unplug faults rather than allowing its Task
            // exception to be lost while the operator waits for a key press.
            AutoTest.Desktop.Diagnostics.UiExceptionReporter.Record(
                "Pending physical production START", error);
            OnUi(() =>
            {
                if (!ReferenceEquals(_pendingPhysicalStart, gate) ||
                    _prepared?.AcceptedScannerObservation?.ObservationId !=
                        accepted.ObservationId)
                    return;
                // A failed external key reader never blocks the independent
                // visible software START. It is NOT reported as a pressed key.
                CancelPendingPhysicalStart();
                StartRequestStatus = "实体 START 不可用：" + error.Message +
                    "。可使用界面开始检测。";
            });
        }
        finally
        {
            // The run takes ownership of the armed gate once START is
            // accepted. Never dispose an observer already owned by the run.
            if (ReferenceEquals(_pendingPhysicalStart, gate) &&
                cancellation is { IsCancellationRequested: true })
                CancelPendingPhysicalStart();
        }
    }

    private ProductionPhysicalKeyGate? TakePhysicalGateForRun()
    {
        var gate = _pendingPhysicalStart;
        _pendingPhysicalStart = null;
        var cancellation = _pendingPhysicalCancellation;
        _pendingPhysicalCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
        // A software START can race the two MCU GPIO snapshots. Never claim
        // that an unarmed observer is an operational STOP input. The run
        // already has a single explicit ArmAsync path before its first
        // physical command, so it can safely establish a fresh observer.
        if (gate is not null && !gate.IsReadyForRun)
        {
            gate.Dispose();
            return null;
        }
        try
        {
            gate?.MarkRunAccepted();
            return gate;
        }
        catch
        {
            // The pending gate is no longer owned by the scanner. Ensure its
            // USB event subscription cannot survive a failed START transfer.
            gate?.Dispose();
            throw;
        }
    }
}
