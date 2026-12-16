using System.IO;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Devices.Can;
using AutoTest.Specialists.Flash;

namespace AutoTest.Application.Production;

/// <summary>
/// Authoritative cleanup of one MCU periodic sender. "Not required" is not
/// an observed STOP; a transport failure never becomes a confirmed STOP.
/// </summary>
public sealed record StationPeriodicCloseout(
    bool Required, bool ConfirmedStopped, string? FailureReason);

/// <summary>
/// The one physical production/full-cycle engineering station service.
/// Validates live USB/CAN epoch and performs real GPIO/IGN/FLASH actions,
/// retains durable fixture recovery facts, and closes periodic CAN only
/// at the explicit full-run boundary. UI callbacks are non-actuating
/// display/record hooks. All read-only ECU resource freezing stays in
/// ProductionPreparationService.
/// </summary>
public static class ProductionStationExecutionService
{
    /// <summary>
    /// Grant one frozen fixture/IGN authority without actuating GPIO.
    /// Immediately report a successful grant to the caller, so even a later
    /// USB epoch failure still triggers controlled revocation in finally.
    /// </summary>
    public static async Task AuthorizeFixtureScopeAsync(
        HardwareConnectionService hardware, StationFixtureExecutionPlan plan,
        FrozenProductionPreparation frozen, long expectedEpoch,
        Action onAuthorized, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(onAuthorized);
        hardware.RequireFrozenEcuCanSession(
            expectedEpoch, frozen.EcuCanKbps, ct);
        await hardware.AuthorizeStationFixtureRunAsync(
            frozen.PreparationFingerprint, plan.AllowedOutputMask,
            allowIgn: true, ct: ct);
        // This callback ONLY records authority; it does not issue a command.
        onAuthorized();
        hardware.RequireFrozenEcuCanSession(
            expectedEpoch, frozen.EcuCanKbps, ct);
    }

    /// <summary>Revocation never performs GPIO/IGN actions.</summary>
    public static Task RevokeFixtureScopeAsync(
        HardwareConnectionService hardware, FrozenProductionPreparation frozen)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(frozen);
        return hardware.RevokeStationFixtureRunAsync(frozen.PreparationFingerprint);
    }

    /// <summary>
    /// Performs the station's actual ordered clamp presses under the ONE
    /// hardware grant established by the caller. The durable UNKNOWN recovery
    /// fact is written immediately before the FIRST GPIO command, never at
    /// read-only preflight or grant time. Presentation callbacks do not choose
    /// any output; they only display and journal the physical intent and ACK.
    /// </summary>
    public static async Task PressFixtureWithRecoveryAsync(
        HardwareConnectionService hardware, StationFixtureExecutionPlan plan,
        FrozenProductionPreparation frozen, long expectedEpoch,
        Guid attemptId, string dutBarcode, string stationSlotId,
        Action<StationClampAction, bool> beforePhysicalWrite,
        Action<StationClampAction, byte> afterAcknowledgement,
        Action<int> onSettleDelay, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(beforePhysicalWrite);
        ArgumentNullException.ThrowIfNull(afterAcknowledgement);
        ArgumentNullException.ThrowIfNull(onSettleDelay);
        if (plan.Press.Count == 0)
            throw new InvalidOperationException("本次工位未配置自动夹具压紧。");
        var recoveryArmed = false;
        foreach (var action in plan.Press)
        {
            hardware.RequireFrozenEcuCanSession(
                expectedEpoch, frozen.EcuCanKbps, ct);
            var level = plan.OutputLevelHigh(action);
            if (!recoveryArmed)
            {
                // This must precede ANY physical GPIO operation. An
                // interrupted process or USB failure requires manual
                // verification before admitting the next DUT.
                StationActuationRecoveryStore.Begin(attemptId, dutBarcode,
                    stationSlotId,
                    "夹具首次压紧命令即将发送；受控释放前视为待核查。");
                recoveryArmed = true;
            }
            beforePhysicalWrite(action, level);
            using var movement =
                CancellationTokenSource.CreateLinkedTokenSource(ct);
            movement.CancelAfter(plan.MovementTimeoutMs);
            var bits = await hardware.SendStationFixtureAsync(
                action.Clamp, level, frozen.PreparationFingerprint,
                movement.Token, logicalPress: true);
            hardware.RequireFrozenEcuCanSession(
                expectedEpoch, frozen.EcuCanKbps, ct);
            afterAcknowledgement(action, bits);
            if (plan.SettleDelayMs > 0)
            {
                onSettleDelay(plan.SettleDelayMs);
                await Task.Delay(plan.SettleDelayMs, ct);
            }
        }
    }

    /// <summary>
    /// Explicit MCU periodic CAN closeout is an Application safety boundary,
    /// not an automatic stop at every TEST case. Successful engineering
    /// executions retain the approved sender until explicitly stopped.
    /// </summary>
    public static async Task<bool> StopPeriodicForCloseoutAsync(
        HardwareConnectionService hardware, bool stationAttempted,
        bool periodicAlreadyStopped, bool formalProduction,
        bool operatorCancelled, bool cancellationRequested,
        bool executionFault, bool emergencyStop)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        if (!InspectionRunFacts.MustStopPeriodicForCloseout(
                stationAttempted, periodicAlreadyStopped, formalProduction,
                operatorCancelled, cancellationRequested,
                executionFault, emergencyStop))
            return false;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await hardware.StopMcuBroadcastAllAsync(ct: stop.Token);
        return true;
    }

    /// <summary>
    /// Periodic STOP is one cleanup step, not the whole cleanup transaction.
    /// A 0x52/0x53 fault must be reported without bypassing an otherwise
    /// authorized IGN OFF and controlled fixture release attempt.
    /// </summary>
    public static async Task<StationPeriodicCloseout> TryStopPeriodicForCloseoutAsync(
        HardwareConnectionService hardware, bool stationAttempted,
        bool periodicAlreadyStopped, bool formalProduction,
        bool operatorCancelled, bool cancellationRequested,
        bool executionFault, bool emergencyStop)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        var required = InspectionRunFacts.MustStopPeriodicForCloseout(
            stationAttempted, periodicAlreadyStopped, formalProduction,
            operatorCancelled, cancellationRequested, executionFault,
            emergencyStop);
        if (!required)
            return new StationPeriodicCloseout(false, false, null);
        try
        {
            await StopPeriodicForCloseoutAsync(hardware, stationAttempted,
                periodicAlreadyStopped, formalProduction, operatorCancelled,
                cancellationRequested, executionFault, emergencyStop);
            return new StationPeriodicCloseout(true, true, null);
        }
        catch (Exception error) when (error is not OutOfMemoryException and
            not AccessViolationException)
        {
            return new StationPeriodicCloseout(true, false, error.Message);
        }
    }

    /// <summary>
    /// 0x53 is the authority for whether production left autonomous MCU CAN
    /// transmitters running. Engineering deliberately allows them to persist.
    /// </summary>
    public static void RequireProductionPeriodicStopped(
        bool formalProduction, bool mcuRunning)
    {
        if (formalProduction && mcuRunning)
            throw new IOException(
                "正式检测的 TEST 已结束，但 MCU 0x53 仍报告周期 CAN 正在发送；" +
                "禁止形成正常生产结果，必须进行完整工位收尾。");
    }

    /// <summary>
    /// Read the real MCU 0x53 for the SAME frozen USB/CAN session on both
    /// sides of the awaited I/O. A reconnect during the status query must
    /// never make another controller's STOPPED flag qualify this DUT.
    /// </summary>
    public static async Task<HardwareConnectionService.McuBroadcastSnapshot>
        ReadVerifiedPeriodicCloseoutAsync(
            HardwareConnectionService hardware,
            FrozenProductionPreparation frozen, long expectedEpoch,
            bool formalProduction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(frozen);
        hardware.RequireFrozenEcuCanSession(expectedEpoch, frozen.EcuCanKbps, ct);
        var snapshot = await hardware.ReadMcuBroadcastAsync(ct);
        hardware.RequireFrozenEcuCanSession(expectedEpoch, frozen.EcuCanKbps, ct);
        RequireProductionPeriodicStopped(formalProduction, snapshot.Running);
        return snapshot;
    }

    /// <summary>
    /// IGN OFF must be sent under this exact physical station scope, after
    /// TEST/FLASH is no longer busy. STOP cancellation does not interrupt
    /// controlled cleanup; only a real USB or GPIO error does.
    /// </summary>
    public static async Task RequestIgnOffForCleanupAsync(
        HardwareConnectionService hardware, FrozenProductionPreparation frozen,
        long expectedEpoch, bool fixtureScopeGranted, bool ignOnAttempted,
        Action beforePhysicalWrite, Action afterAcknowledgement)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(beforePhysicalWrite);
        ArgumentNullException.ThrowIfNull(afterAcknowledgement);
        if (!InspectionRunFacts.CanRequestIgnOff(
                fixtureScopeGranted, ignOnAttempted,
                hardware.IsConnected && hardware.CurrentStationEpoch == expectedEpoch,
                hardware.IsTestRunApproved, hardware.IsFlashSecuritySensitive))
            throw new InvalidOperationException(
                "FLASH/TEST 尚占用工位或 USB 已断开，IGN OFF 未确认。");
        beforePhysicalWrite();
        await hardware.SendStationIgnAsync(
            false, frozen.PreparationFingerprint);
        if (!hardware.IsConnected || hardware.CurrentStationEpoch != expectedEpoch)
            throw new IOException("IGN OFF 回读期间主控 USB 会话已改变，状态未知。");
        afterAcknowledgement();
    }

    /// <summary>
    /// Controlled clamp release is permitted only after physical TEST/FLASH
    /// authority is gone and IGN OFF has been acknowledged. This operation
    /// is deliberately NOT cancelled by an operator STOP: its individual
    /// GPIO commands use bounded transport timeouts during safe cleanup.
    /// </summary>
    public static async Task ReleaseFixtureWithEvidenceAsync(
        HardwareConnectionService hardware, StationFixtureExecutionPlan plan,
        FrozenProductionPreparation frozen, long expectedEpoch,
        bool fixtureScopeGranted, bool pressComplete, bool ignOffConfirmed,
        Action<StationClampAction> beforePhysicalWrite,
        Action<StationClampAction, byte> afterAcknowledgement)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(beforePhysicalWrite);
        ArgumentNullException.ThrowIfNull(afterAcknowledgement);
        if (!InspectionRunFacts.CanRequestFixtureRelease(
                fixtureScopeGranted, pressComplete, ignOffConfirmed,
                hardware.IsConnected &&
                hardware.CurrentStationEpoch == expectedEpoch,
                hardware.IsTestRunApproved, hardware.IsFlashSecuritySensitive))
            throw new IOException(
                "未满足释放夹具的当前 USB 会话、IGN OFF 或独占工位条件。");
        foreach (var action in plan.Release)
        {
            // An IGN/USB epoch failure during a previous clamp release must
            // never authorize further writes on a replacement controller.
            if (!hardware.IsConnected ||
                hardware.CurrentStationEpoch != expectedEpoch)
                throw new IOException("夹具释放期间主控 USB 会话改变，工位待核查。");
            beforePhysicalWrite(action);
            using var movement = new CancellationTokenSource(
                TimeSpan.FromMilliseconds(plan.MovementTimeoutMs));
            var bits = await hardware.SendStationFixtureAsync(
                action.Clamp, plan.OutputLevelHigh(action),
                frozen.PreparationFingerprint, movement.Token,
                logicalPress: false);
            if (!hardware.IsConnected ||
                hardware.CurrentStationEpoch != expectedEpoch)
                throw new IOException("夹具释放回读期间 USB 会话改变，工位待核查。");
            afterAcknowledgement(action, bits);
            if (plan.SettleDelayMs > 0)
                await Task.Delay(plan.SettleDelayMs);
        }
    }

    /// <summary>
    /// Only the real MCU GPIO low-level readback can clear a successfully
    /// released fixture's durable UNKNOWN record. It cannot certify actual
    /// pneumatic or mechanical position; an abnormal path requires a separate
    /// explicit operator verification in the recovery screen.
    /// </summary>
    public static async Task ConfirmNormalFixtureReleaseAsync(
        HardwareConnectionService hardware, StationFixtureExecutionPlan plan,
        Guid attemptId, long expectedEpoch)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(plan);
        if (!hardware.IsConnected || hardware.CurrentStationEpoch != expectedEpoch)
            throw new IOException("夹具释放复核前 USB 会话已失效；工位保持待核查。");
        var confirmedBits = await hardware.ReadClampLevelsAsync();
        // A reconnect can complete during the awaited GPIO read. Do not
        // erase the durable UNKNOWN record on the basis of an ACK from a
        // different physical controller session.
        if (!hardware.IsConnected ||
            hardware.CurrentStationEpoch != expectedEpoch ||
            (confirmedBits & plan.AllowedOutputMask) != 0)
            throw new IOException(
                "夹具释放后 MCU GPIO 未回到 LOW，或主控会话改变；工位保持待核查。");
        StationActuationRecoveryStore.CompleteNormalRelease(attemptId);
    }

    /// <summary>
    /// IGN ON and the first new ECU CAN frame form one application-owned
    /// physical readiness boundary. Subscribe before the IGN write; the ECU
    /// may transmit a one-shot boot frame before the USB GPIO ACK returns.
    /// The observed CAN frame proves communication only, not mechanical
    /// fixture closure or a safety interlock.
    /// </summary>
    public static async Task<CanObservation> EstablishEcuResponseAfterIgnAsync(
        HardwareConnectionService hardware, FrozenProductionPreparation frozen,
        long expectedEpoch, Action beforeIgnWrite, Action onIgnAcknowledged,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(beforeIgnWrite);
        ArgumentNullException.ThrowIfNull(onIgnAcknowledged);
        hardware.RequireFrozenEcuCanSession(
            expectedEpoch, frozen.EcuCanKbps, ct);
        using var feedback = new EcuCanFixtureFeedback(hardware);
        // The UI records an IGN-attempt intent before energizing anything.
        // Failure of that receipt prevents the command from being sent.
        beforeIgnWrite();
        // The actual USB/MCU IGN command owns the listening boundary. The
        // callback runs under its validated station lock immediately before
        // its USB write, not earlier during an unrelated CAN RX interval.
        await hardware.SendStationIgnAsync(
            true, frozen.PreparationFingerprint, ct,
            immediatelyBeforeDispatch: feedback.ArmAfterPress);
        onIgnAcknowledged();
        var received = await feedback.WaitAsync(TimeSpan.FromSeconds(10), ct);
        hardware.RequireFrozenEcuCanSession(
            expectedEpoch, frozen.EcuCanKbps, ct);
        return received;
    }

    /// <summary>
    /// This frozen production/engineering full-cycle job is complete only
    /// after all controller acknowledgments, verification bytes and the APP
    /// diagnostic session agree. The WPF progress bar never decides success.
    /// </summary>
    public static FlashExecutionResult RequireVerifiedFlashResult(
        FlashExecutionResult result, long plannedBytes)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (plannedBytes <= 0 || !result.ResetAcknowledged ||
            !result.AppSessionObserved ||
            result.TransferAcknowledged != plannedBytes ||
            result.VerifiedBytes != plannedBytes)
            throw new InvalidDataException(
                "烧录未完成 APP 复位与传输验证：" + result.Outcome);
        return result;
    }

    public static async Task<FlashExecutionResult> ExecuteVerifiedFlashAsync(
        HardwareConnectionService hardware, FrozenProductionPreparation frozen,
        long expectedStationEpoch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(frozen);
        hardware.RequireFrozenEcuCanSession(
            expectedStationEpoch, frozen.EcuCanKbps, ct);
        var result = await hardware.ProgramTestFlashAsync(
            frozen.Job, frozen.Job.Consent, ct).ConfigureAwait(false);
        hardware.RequireFrozenEcuCanSession(
            expectedStationEpoch, frozen.EcuCanKbps, ct);
        return RequireVerifiedFlashResult(result, frozen.Job.PlannedBytes);
    }

}
