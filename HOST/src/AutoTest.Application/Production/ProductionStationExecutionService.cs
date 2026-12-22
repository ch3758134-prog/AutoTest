using System.IO;
using AutoTest.Contracts;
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

public enum StationOutputCloseoutStage
{
    IgnOff, FixtureRelease, AuthorityRevoke, RecoveryReadback
}

public sealed record StationOutputCloseoutFault(
    StationOutputCloseoutStage Stage, string Message);

/// <summary>
/// Final physical output facts produced by Application, not WPF property
/// labels. Unknown recovery is never represented as a successful release.
/// </summary>
public sealed record StationOutputCloseoutResult(
    bool IgnOffConfirmed, bool FixtureReleased, bool FixtureScopeRevoked,
    bool RecoveryPending, bool ReleaseBlocked,
    IReadOnlyList<StationOutputCloseoutFault> Faults);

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
    /// Read-only last gate before a new physical DUT: no legacy clamp
    /// recovery journal, no active station operation, original USB/CAN session,
    /// idle fixture GPIO and IGN OFF. Formal production must additionally
    /// observe an MCU 0x53 STOPPED state; it cannot inherit the last DUT's
    /// autonomous sender. Engineering does not silently stop periodic CAN.
    /// </summary>
    public static async Task VerifyStationIdleBeforeStartAsync(
        HardwareConnectionService hardware, FrozenProductionPreparation frozen,
        StationFixtureExecutionPlan fixturePlan, long expectedEpoch,
        bool formalProduction, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(fixturePlan);
        hardware.RequireFrozenEcuCanSession(
            expectedEpoch, frozen.EcuCanKbps, ct);
        if (StationActuationRecoveryStore.ReadPending() is { } pending)
            throw new InvalidOperationException(
                "上一台 ECU 的夹具状态仍需现场核查：" + pending.Dut +
                "。禁止自动压紧下一台。");
        if (hardware.IsTestRunApproved || hardware.IsFlashSecuritySensitive ||
            hardware.IsManualCanBatchApproved || hardware.IsManualKeyActionApproved)
            throw new InvalidOperationException(
                "手动任务、TEST 或烧录仍占用工位，禁止启动下一台。");
        _ = await ReadVerifiedPeriodicCloseoutAsync(
            hardware, frozen, expectedEpoch, formalProduction, ct);
        // Older engineering stations may legitimately have no automatic
        // fixture (IGN-only); they do not require the newer 0x19 GPIO
        // capability. The formal EPB production station always checks the
        // real clamp state. Never silently skip this gate in production.
        if (formalProduction || fixturePlan.Press.Count > 0)
        {
            var clampBits = await hardware.ReadClampLevelsAsync(ct);
            hardware.RequireFrozenEcuCanSession(
                expectedEpoch, frozen.EcuCanKbps, ct);
            if ((clampBits & fixturePlan.AllowedOutputMask) != 0)
                throw new IOException(
                    "当前 MCU 夹具 GPIO 仍有压紧输出；不能开始下一台。");
        }
        var ignOn = await hardware.ReadIgnLevelAsync(ct);
        hardware.RequireFrozenEcuCanSession(
            expectedEpoch, frozen.EcuCanKbps, ct);
        if (ignOn)
            throw new IOException(
                "当前 MCU IGN GPIO 仍为 ON；不能开始下一台。");
        // A second process may have entered physical actuation while our
        // awaited read-only I/O was in flight. Never promote a stale clear.
        if (StationActuationRecoveryStore.ReadPending() is not null)
            throw new IOException(
                "工位夹具恢复状态在预检期间已变化，禁止启动下一台。");
    }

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
            allowIgn: true, ct: ct,
            expectedStationEpoch: expectedEpoch);
        // This callback ONLY records authority; it does not issue a command.
        onAuthorized();
        hardware.RequireFrozenEcuCanSession(
            expectedEpoch, frozen.EcuCanKbps, ct);
    }

    /// <summary>Revocation never performs GPIO/IGN actions.</summary>
    public static Task RevokeFixtureScopeAsync(
        HardwareConnectionService hardware, FrozenProductionPreparation frozen,
        long expectedEpoch)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(frozen);
        return hardware.RevokeStationFixtureRunAsync(
            frozen.PreparationFingerprint, expectedEpoch);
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
                movement.Token, logicalPress: true,
                expectedStationEpoch: expectedEpoch);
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
    /// Periodic STOP is one cleanup step, not the whole cleanup transaction.
    /// A 0x52/0x53 fault must be reported without bypassing an otherwise
    /// authorized IGN OFF and controlled fixture release attempt.
    /// </summary>
    public static async Task<StationPeriodicCloseout> TryStopPeriodicForCloseoutAsync(
        HardwareConnectionService hardware, long expectedEpoch,
        int expectedEcuCanKbps, bool stationAttempted,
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
            // Exactly one Application STOP entry point: acquire an independent
            // bounded cleanup deadline even after the run token is cancelled,
            // then pin 0x52/0x53 to the same ECU controller session.
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            hardware.RequireFrozenEcuCanSession(
                expectedEpoch, expectedEcuCanKbps, stop.Token);
            await hardware.StopMcuBroadcastAllAsync(
                ct: stop.Token, expectedStationEpoch: expectedEpoch);
            hardware.RequireFrozenEcuCanSession(
                expectedEpoch, expectedEcuCanKbps, stop.Token);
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
    /// One controlled Application-owned shutdown transaction for the current
    /// fixture and IGN authority. Each physical step is individually bounded:
    /// an IGN failure forbids release, while release failure must not skip
    /// revoking authority or checking the durable UNKNOWN recovery marker.
    /// Callback functions report and persist physical intent only.
    /// </summary>
    public static async Task<StationOutputCloseoutResult>
        CloseStationPhysicalOutputsAsync(
            HardwareConnectionService hardware, StationFixtureExecutionPlan plan,
            FrozenProductionPreparation frozen, long expectedEpoch, Guid attemptId,
            StationPeriodicCloseout periodicCloseout,
            bool physicalAttempted, bool fixtureScopeGranted,
            bool fixturePressComplete, bool fixtureActuationAttempted,
            bool ignOnAttempted, bool ignOffPreviouslyConfirmed,
            bool recoveryPreviouslyArmed, bool normalSequenceCompleted,
            Action beforeIgnOff, Action onIgnOffAcknowledged,
            Action beforeFixtureRelease,
            Action<StationClampAction> beforeClampRelease,
            Action<StationClampAction, byte> onClampReleaseAcknowledged)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(frozen);
        ArgumentNullException.ThrowIfNull(periodicCloseout);
        ArgumentNullException.ThrowIfNull(beforeIgnOff);
        ArgumentNullException.ThrowIfNull(onIgnOffAcknowledged);
        ArgumentNullException.ThrowIfNull(beforeFixtureRelease);
        ArgumentNullException.ThrowIfNull(beforeClampRelease);
        ArgumentNullException.ThrowIfNull(onClampReleaseAcknowledged);
        var faults = new List<StationOutputCloseoutFault>();
        var ignOff = ignOffPreviouslyConfirmed;
        var released = false;
        var revoked = false;
        var releaseBlocked = false;
        var recoveryPending = recoveryPreviouslyArmed;

        // A report/UI snapshot is an observer, never a physical actuator.
        // Its IO/dispatcher failure must not prevent an otherwise authorized
        // IGN OFF or fixture release. Preserve the failure as a typed fault:
        // such a run cannot be certified PASS/FAIL, even if GPIO recovered.
        void ObserveCloseout(Action callback, StationOutputCloseoutStage stage,
            string description)
        {
            try { callback(); }
            catch (Exception error) when (error is not OutOfMemoryException and
                not AccessViolationException)
            {
                faults.Add(new(stage, description + "：" + error.Message));
            }
        }

        if (physicalAttempted)
        {
            if (fixtureScopeGranted && ignOnAttempted)
            {
                try
                {
                    await RequestIgnOffForCleanupAsync(
                        hardware, frozen, expectedEpoch, fixtureScopeGranted,
                        ignOnAttempted,
                        () => ObserveCloseout(beforeIgnOff,
                            StationOutputCloseoutStage.IgnOff, "IGN OFF 操作记录失败"),
                        () => ObserveCloseout(onIgnOffAcknowledged,
                            StationOutputCloseoutStage.IgnOff, "IGN OFF 回执记录失败"));
                    ignOff = true;
                }
                catch (Exception error) when (error is not OutOfMemoryException and
                    not AccessViolationException)
                {
                    ignOff = false;
                    faults.Add(new(StationOutputCloseoutStage.IgnOff, error.Message));
                }
            }
            // IGN OFF is still attempted after a 0x52/0x53 failure, but an
            // unknown autonomous sender must not accompany a fixture release.
            if (InspectionRunFacts.PeriodicAllowsFixtureRelease(periodicCloseout) &&
                InspectionRunFacts.CanRequestFixtureRelease(
                    fixtureScopeGranted, fixturePressComplete, ignOff,
                    hardware.IsConnected &&
                    hardware.CurrentStationEpoch == expectedEpoch,
                    hardware.IsTestRunApproved, hardware.IsFlashSecuritySensitive,
                    normalSequenceCompleted))
            {
                try
                {
                    ObserveCloseout(beforeFixtureRelease,
                        StationOutputCloseoutStage.FixtureRelease,
                        "夹具释放操作记录失败");
                    await ReleaseFixtureWithEvidenceAsync(
                        hardware, plan, frozen, expectedEpoch, fixtureScopeGranted,
                        fixturePressComplete, ignOff, normalSequenceCompleted,
                        action => ObserveCloseout(
                            () => beforeClampRelease(action),
                            StationOutputCloseoutStage.FixtureRelease,
                            "夹具释放命令记录失败"),
                        (action, bits) => ObserveCloseout(
                            () => onClampReleaseAcknowledged(action, bits),
                            StationOutputCloseoutStage.FixtureRelease,
                            "夹具释放回执记录失败"));
                    released = true;
                }
                catch (Exception error) when (error is not OutOfMemoryException and
                    not AccessViolationException)
                {
                    faults.Add(new(StationOutputCloseoutStage.FixtureRelease,
                        error.Message));
                }
            }
            else if (fixtureActuationAttempted)
            {
                releaseBlocked = true;
            }
        }
        // Revocation is mandatory whenever a grant was obtained, regardless
        // of STOP, USB failures or missing mechanical release evidence.
        if (fixtureScopeGranted)
        {
            try
            {
                await RevokeFixtureScopeAsync(hardware, frozen, expectedEpoch);
                revoked = true;
            }
            catch (Exception error) when (error is not OutOfMemoryException and
                not AccessViolationException)
            {
                faults.Add(new(StationOutputCloseoutStage.AuthorityRevoke,
                    error.Message));
            }
        }

        // Recover from a journal that was committed just before a failed UI
        // callback. The durable UNKNOWN marker, not a ViewModel bool, decides
        // whether release is certified or requires human inspection.
        try
        {
            var pending = StationActuationRecoveryStore.ReadPending();
            if (pending is not null)
            {
                recoveryPending = true;
                if (pending.AttemptId != attemptId)
                    faults.Add(new(StationOutputCloseoutStage.RecoveryReadback,
                        "工位待核查记录不属于本次 ECU，禁止自动清除。"));
            }
            if (recoveryPending && released && revoked &&
                !faults.Any(x => x.Stage == StationOutputCloseoutStage.RecoveryReadback))
            {
                await ConfirmNormalFixtureReleaseAsync(hardware, plan,
                    attemptId, expectedEpoch);
                recoveryPending = false;
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException and
            not AccessViolationException)
        {
            recoveryPending = true;
            faults.Add(new(StationOutputCloseoutStage.RecoveryReadback,
                error.Message));
        }
        return new StationOutputCloseoutResult(
            ignOff, released, revoked, recoveryPending,
            releaseBlocked, faults);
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
            false, frozen.PreparationFingerprint,
            expectedStationEpoch: expectedEpoch);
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
        bool normalSequenceCompleted,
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
                hardware.IsTestRunApproved, hardware.IsFlashSecuritySensitive,
                normalSequenceCompleted))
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
                logicalPress: false,
                expectedStationEpoch: expectedEpoch);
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
            immediatelyBeforeDispatch: feedback.ArmAfterPress,
            expectedStationEpoch: expectedEpoch);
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
            frozen.Job, frozen.Job.Consent, ct,
            expectedStationEpoch: expectedStationEpoch).ConfigureAwait(false);
        hardware.RequireFrozenEcuCanSession(
            expectedStationEpoch, frozen.EcuCanKbps, ct);
        return RequireVerifiedFlashResult(result, frozen.Job.PlannedBytes);
    }

    /// <summary>
    /// Own the ordered physical startup for both production and full-cycle
    /// engineering runs. Observers only record intent and project progress.
    /// The caller retains the grant/actuation facts for its mandatory closeout.
    /// </summary>
    public static async Task<CanObservation> StartStationOutputsAsync(
        HardwareConnectionService hardware, StationFixtureExecutionPlan plan,
        FrozenProductionPreparation frozen, long expectedEpoch, Guid attemptId,
        string dutBarcode, string stationSlotId,
        Action onAuthorized, Action onPressStarted,
        Action<StationClampAction, bool> beforeFixtureWrite,
        Action<StationClampAction, byte> onFixtureAcknowledged,
        Action<int> onSettleDelay, Action onPressed,
        Action beforeIgnWrite, Action onIgnAcknowledged, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        await AuthorizeFixtureScopeAsync(hardware, plan, frozen, expectedEpoch,
            onAuthorized, ct);
        if (plan.Press.Count > 0)
        {
            onPressStarted();
            await PressFixtureWithRecoveryAsync(hardware, plan, frozen, expectedEpoch,
                attemptId, dutBarcode, stationSlotId, beforeFixtureWrite,
                onFixtureAcknowledged, onSettleDelay, ct);
            onPressed();
        }
        // IGN authority and ECU communication are required even on an
        // IGN-only engineering station with no automatic clamp.
        return await EstablishEcuResponseAfterIgnAsync(hardware, frozen,
            expectedEpoch, beforeIgnWrite, onIgnAcknowledged, ct);
    }

}
