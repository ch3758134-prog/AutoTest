using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using AutoTest.Contracts;
using AutoTest.Specialists.Flash;
using AutoTest.Projects.Project;
using AutoTest.Application.Production;
using AutoTest.Testing.Authoring;
using AutoTest.Devices.Can;
using AutoTest.Desktop.Hardware;

namespace AutoTest.Desktop.Projects;

public sealed record FrozenProductionCase(
    Guid EntryId, Guid TestAssetId, string DisplayName, int Revision, string Sha256);
/// <summary>
/// Complete COM barcode observation and the ONLY selected project identity.
/// Production barcode routing and engineering manual verification are distinct
/// sources; neither supplies a physical START or a formal inspection verdict.
/// The hardware adapter must bind the scan to its actual scanner and station.
/// </summary>
public enum FrozenScanSource
{
    EngineeringRaw,
    ProductionFixedMarker
}

public sealed record FrozenScanIdentity(
    Guid ObservationId, DateTimeOffset CapturedAtUtc,
    string ScannerPort, string RawBarcode, FrozenScanSource Source,
    string RecognitionMarker, string StationSlotId,
    string ScannerPnpInstanceId, string EngineeringFixtureSha256);

public sealed record FrozenProductionPreparation(
    string RecognitionMarker, string FullBarcode, Guid ProjectId, string ManifestPath,
    string ManifestSha256, Guid TestProjectAssetId, string TestProjectSha256,
    IReadOnlyList<FrozenProductionCase> OrderedCases,
    string NativeProfileSha256, string JobFingerprint, string FirmwareSha256,
    string SecuritySha256, int EcuCanKbps, string PreparationFingerprint,
    CanToolFlashJob Job)
{
    public FrozenScanIdentity? AcceptedScannerObservation { get; init; }
    public IReadOnlyList<ReferenceRef> WaveReferences { get; init; } =
        Array.Empty<ReferenceRef>();
};

public sealed record ProductionPreparationDecision(
    string Code, FrozenProductionPreparation? Preparation, string Explanation)
{
    public bool ConfigurationReady => Code == "PRODUCTION_CONFIG_PREPARED" &&
                                      Preparation is not null;
}

/// <summary>
/// Freezes the actual saved ECU resource closure for one scanner observation.
/// Hardware errors are handled by the real device and inspection execution.
/// </summary>
public static class ProductionPreparationService
{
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
        if (!hardware.IsConnected ||
            hardware.CurrentStationEpoch != expectedEpoch ||
            (await hardware.ReadClampLevelsAsync() &
             plan.AllowedOutputMask) != 0)
            throw new IOException(
                "夹具释放后 MCU GPIO 未回到 LOW；工位保持待核查。");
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
        feedback.ArmAfterPress();
        await hardware.SendStationIgnAsync(
            true, frozen.PreparationFingerprint, ct);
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

    public static async Task<ProductionPreparationDecision> PrepareAsync(
        OpenProjectContext project, string recognitionMarker, string fullBarcode,
        CancellationToken ct = default)
    {
        try
        {
            return new("PRODUCTION_CONFIG_PREPARED",
                await FreezeAsync(project, recognitionMarker, fullBarcode, ct)
                    .ConfigureAwait(false),
                "已加载当前 ECU 工程、固件及有序 TEST；实际设备状态由检测过程反馈。");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or ArgumentException or
                                      FormatException or InvalidDataException or
                                      NotSupportedException or ProjectDataException or
                                      UnauthorizedAccessException or JsonException)
        {
            return new("PRODUCTION_PREFLIGHT_REJECTED", null,
                "当前 ECU 工程内容无法用于检测：" + error.Message);
        }
    }

    /// <summary>
    /// Read-only authorization preflight before the first clamp, IGN or FLASH
    /// output. Both production and engineering full-cycle runs verify one
    /// saved ECU project and the exact ordered TEST invocation snapshot.
    /// WPF must never invent a second scanner matcher or compare revisions.
    /// </summary>
    public static async Task<AutomaticTestResourceSnapshot> VerifyFrozenStartAsync(
        OpenProjectContext opened, FrozenProductionPreparation frozen,
        string recognitionMarker, string barcode, bool formalProduction,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(opened);
        ArgumentNullException.ThrowIfNull(frozen);
        if (formalProduction)
            EcuProjectBarcodeMatch.RequireMatch(barcode, recognitionMarker,
                opened.Definition);
        var decision = await PrepareAsync(opened, recognitionMarker, barcode, ct)
            .ConfigureAwait(false);
        if (!decision.ConfigurationReady ||
            !string.Equals(decision.Preparation?.PreparationFingerprint,
                frozen.PreparationFingerprint, StringComparison.Ordinal))
            throw new InvalidDataException(
                "真实运行前工程或烧录资源已变化：" + decision.Explanation);

        var programs = await AutomaticTestResourceContract.ResolveAsync(opened, ct)
            .ConfigureAwait(false);
        programs.RequireExecutable();
        if (programs.Cases.Count != frozen.OrderedCases.Count ||
            programs.Cases.Where((item, i) =>
                item.Entry.ItemId != frozen.OrderedCases[i].EntryId ||
                item.Asset.Id.Value != frozen.OrderedCases[i].TestAssetId ||
                item.Asset.Revision != frozen.OrderedCases[i].Revision ||
                !string.Equals(item.ContentSha256,
                    frozen.OrderedCases[i].Sha256,
                    StringComparison.OrdinalIgnoreCase)).Any())
            throw new InvalidDataException(
                "本次正式工程 TEST 顺序或资源内容已改变，请重新扫码。");
        return programs;
    }

    /// <summary>
    /// Same already-frozen ECU resources, a different physical ECU barcode.
    /// No firmware/TEST file is reread here. Before any fixture/IGN/FLASH
    /// action, StartOperatorVerificationAsync calls PrepareAsync again and
    /// compares this exact fingerprint against the current physical files.
    /// </summary>
    public static FrozenProductionPreparation ForBarcode(
        FrozenProductionPreparation verified, string marker, string barcode)
    {
        ArgumentNullException.ThrowIfNull(verified);
        if (string.IsNullOrWhiteSpace(barcode) || barcode.Length > 256 ||
            barcode.Any(char.IsControl))
            throw new InvalidDataException("本次 ECU 编号无效。");
        var fingerprint = ComputeFingerprint(marker, barcode, verified.ProjectId,
            verified.ManifestSha256, verified.TestProjectAssetId,
            verified.TestProjectSha256, verified.NativeProfileSha256,
            verified.JobFingerprint, verified.OrderedCases,
            verified.WaveReferences);
        return verified with
        {
            RecognitionMarker = marker,
            FullBarcode = barcode,
            PreparationFingerprint = fingerprint,
            AcceptedScannerObservation = null
        };
    }

    private static string ComputeFingerprint(
        string marker, string barcode, Guid projectId, string manifestSha,
        Guid testProjectId, string testProjectSha, string profileSha,
        string jobFingerprint, IReadOnlyList<FrozenProductionCase> cases,
        IReadOnlyList<ReferenceRef> waveReferences)
    {
        var pinned = string.Join("\n",
            "AUTOTEST-PRODUCTION-PREPARE-V3",
            marker, barcode, projectId.ToString("D"), manifestSha,
            testProjectId.ToString("D"), testProjectSha,
            profileSha, jobFingerprint,
            string.Join("\n", cases.Select(c =>
                c.EntryId.ToString("D") + ":" + c.TestAssetId.ToString("D") +
                ":" + c.Revision + ":" + c.Sha256)),
            string.Join("\n", waveReferences
                .OrderBy(x => x.Asset.Id.Value)
                .Select(x => x.Asset.Id.Value.ToString("D") + ":" +
                    x.Asset.Revision.Value + ":" +
                    x.Asset.Fingerprint.Sha256)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(pinned)));
    }

    private static async Task<FrozenProductionPreparation> FreezeAsync(
        OpenProjectContext opened, string recognitionMarker, string fullBarcode,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fullBarcode))
            throw new InvalidDataException("缺少本次 ECU 完整扫码编号。");
        if (fullBarcode.Length > 256 || fullBarcode.Any(char.IsControl))
            throw new InvalidDataException("外部唯一编号长度或控制字符无效。");
        var actual = await ProjectRepository.OpenDefinitionAsync(
            opened.ManifestPath, ct).ConfigureAwait(false);
        if (actual.Id != opened.Definition.Id)
            throw new InvalidDataException("工程 ProjectId 与预检上下文不一致。");
        var manifestBytes = await File.ReadAllBytesAsync(
            opened.ManifestPath, ct).ConfigureAwait(false);
        var manifestSha = Convert.ToHexString(SHA256.HashData(manifestBytes));
        if (actual.Revision != opened.Definition.Revision ||
            !manifestSha.Equals(opened.ManifestSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("工程已发生变更，必须重新打开工程及扫码。");

        // The production manifest is the frozen authority. Never reconcile
        // modified files into a new in-memory SHA/Revision: that would hide
        // external TEST/DBC/wave asset substitution without a saved project
        // revision. ReadPinnedAsync must reject every changed required asset.
        opened = opened with { Definition = actual };
        // Only required production resources may authorize execution;
        // old inactive draft assets cannot widen its real dependency set.
        // The operator list and the physical preparation MUST resolve the
        // identical project entry IDs, TEST programs, DBC and waveform pins.
        // A failure never becomes a silent skipped case or a physical PASS.
        var resolved = await AutomaticTestResourceContract.ResolveAsync(opened, ct)
            .ConfigureAwait(false);
        resolved.RequireExecutable();
        var testAsset = resolved.TestProjectAsset;
        static FrozenProductionCase FreezeInvocation(AutomaticTestCaseBinding item) =>
            new(item.Entry.ItemId, item.Asset.Id.Value, item.Entry.DisplayName,
                item.Asset.Revision, item.ContentSha256);
        var frozenCases = resolved.Cases.Select(FreezeInvocation).ToList();
        // No fixture or IGN station scripts are accepted from a product
        // project. Fixed clamp control is strictly station-owned, while
        // product-specific IGN belongs in TEST.
        if (actual.Assets.Any(x =>
                x.Kind == ProjectWorkspaceService.InspectionKind))
            throw new InvalidDataException(
                "该工程包含旧工位动作资源，请删除并将产品专属动作改为 TEST 步骤。");

        var draft = await NativeFlashProfileStore.LoadAsync(opened.RootDirectory, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidDataException("当前工程没有保存原生 FLASH 配置。");
        var profile = draft.Profile;
        var profileSha = draft.ProfileSha256;
        var frozenJob = await Task.Run(() =>
            NativeFlashJobBuilder.Freeze(profile, opened.RootDirectory),
            ct).ConfigureAwait(false);
        var fingerprint = ComputeFingerprint(recognitionMarker, fullBarcode,
            actual.Id.Value, manifestSha, testAsset.Id.Value, testAsset.Sha256,
            profileSha, frozenJob.Fingerprint, frozenCases,
            resolved.RequiredWaveReferences);
        if (!string.Equals(Convert.ToHexString(
                SHA256.HashData(await File.ReadAllBytesAsync(opened.ManifestPath, ct)
                    .ConfigureAwait(false))),
                manifestSha, StringComparison.OrdinalIgnoreCase))
            throw new IOException("生产配置冻结期间工程清单发生更改。");
        return new(recognitionMarker, fullBarcode, actual.Id.Value,
            opened.ManifestPath, manifestSha, testAsset.Id.Value, testAsset.Sha256,
            frozenCases.ToArray(), profileSha, frozenJob.Fingerprint,
            frozenJob.FirmwareSha256, frozenJob.SecuritySha256,
            profile.EcuCanKbps, fingerprint, frozenJob)
        {
            WaveReferences = resolved.RequiredWaveReferences
        };
    }
}
