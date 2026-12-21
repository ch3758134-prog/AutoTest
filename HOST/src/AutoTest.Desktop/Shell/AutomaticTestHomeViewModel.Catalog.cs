using System.IO;
using System.Windows;
using AutoTest.Desktop.Projects;
using AutoTest.Application.Production;

namespace AutoTest.Desktop.Shell;

public sealed partial class AutomaticTestHomeViewModel
{
    private readonly SemaphoreSlim _catalogScanGate = new(1, 1);
    private PhysicalBarcodeObservation? _catalogLookup;
    private long _catalogLookupGeneration;
    private long _catalogLookupRevision;

    private bool IsCurrentCatalogLookup(PhysicalBarcodeObservation observation) =>
        _catalogLookup is { } pending &&
        _catalogLookupRevision == Interlocked.Read(ref _scanRevision) &&
        string.Equals(pending.RawBarcode, observation.RawBarcode, StringComparison.Ordinal) &&
        string.Equals(pending.SourcePort, observation.SourcePort, StringComparison.OrdinalIgnoreCase) &&
        _catalogLookupGeneration == _scanner.CurrentSourceGeneration(observation.SourcePort);

    // Loading a different project because of THIS scan is not an external
    // editor change and must not invalidate the scan that requested it.
    private Guid? _projectSelectedByScan;
    // One verified resource snapshot per currently active model. The barcode
    // itself is always fresh; START will re-read real files before any output.
    private FrozenProductionPreparation? _cachedModelPreparation;

    /// <summary>
    /// Scanner input is ONLY a DUT observation and a project lookup. All
    /// engineering resources belong to the matched saved project. Physical
    /// fixture, IGN, FLASH, TEST and inspection records begin with START.
    /// </summary>
    private async Task InspectCatalogBarcodeAsync(
        PhysicalBarcodeObservation observation)
    {
        var raw = observation.RawBarcode;
        var revision = Interlocked.Increment(ref _scanRevision);
        var activeRevision = revision;
        var observedAt = observation.CapturedAtUtc;
        var port = observation.SourcePort;
        var sourceGeneration = _scanner.CurrentSourceGeneration(port);
        var epoch = _hardware.CurrentStationEpoch;
        _catalogLookup = observation;
        _catalogLookupGeneration = sourceGeneration;
        _catalogLookupRevision = revision;
        await _catalogScanGate.WaitAsync();
        try
        {
            bool CurrentScan() =>
                _isProductionWorkspace() && !_productionImportInProgress &&
                revision == _scanRevision && !IsOperatorRunning &&
                _scanner.CurrentSourceGeneration(port) == sourceGeneration &&
                ProductionScanSourcePolicy.IsSelectedPhysicalSource(
                    observation, _scanner.ConnectedPort, _scanner.IsConnected,
                    _scanner.ConnectedHidPath, _scanner.IsHidConnected) &&
                string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal);
            if (!CurrentScan())
            {
                if (revision == _scanRevision && !IsOperatorRunning)
                    Reject("已收到编号，但扫码输入状态发生变化。");
                return;
            }
            if (_emergencyStopLatched)
            {
                Reject("红色紧急中止尚未复位，请确认夹具和 IGN 状态并复位后重新扫码。");
                return;
            }
            CancelPendingPhysicalStart();
            _prepared = null;
            _acceptedStationEpoch = 0;

            var matched = await _stationProjects.ResolveAsync(raw);
            if (!CurrentScan())
            {
                if (revision == _scanRevision && !IsOperatorRunning)
                    Reject("已收到编号，但工程匹配期间输入状态发生变化。");
                return;
            }
            // Unknown barcodes never open setup dialogs in production.
            // Project association is completed when adding a project.
            if (!matched.Accepted || matched.Project is null)
            {
                Reject(matched.Message);
                return;
            }
            // The parsed model/customer pair selects the configured project, not whichever
            // engineering file was opened last.
            if (StationActuationRecoveryStore.ReadPending() is { } pending)
            {
                Reject("上一台 " + pending.Dut + " 的夹具尚未确认释放；" +
                    "本次扫码已记录，但在工位核查前不能启动。");
                return;
            }

            _projectSelectedByScan = matched.Project.ProjectId;
            try
            {
                if (!await _activateProject(matched.Project))
                {
                    Reject("当前工位正在执行任务，不能切换检测工程。");
                    return;
                }
            }
            finally { _projectSelectedByScan = null; }
            // Only the plan switch caused by THIS barcode may preserve
            // its pending identity. An independent settings/project/USB
            // invalidation during activation increments _scanRevision and
            // must not be overridden merely because the raw barcode matches.
            if (revision != Interlocked.Read(ref _scanRevision))
                return;
            // Loading the project raises the shared plan-changed event;
            // the newest physical observation remains the identity authority.
            if (!_isProductionWorkspace() ||
                !ProductionScanSourcePolicy.IsSelectedPhysicalSource(
                    observation, _scanner.ConnectedPort, _scanner.IsConnected,
                    _scanner.ConnectedHidPath, _scanner.IsHidConnected) ||
                !string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal))
            {
                if (revision == _scanRevision && !IsOperatorRunning)
                    Reject("已收到编号，但工程切换期间扫码输入状态发生变化。");
                return;
            }
            var acceptedRevision = Interlocked.Increment(ref _scanRevision);
            activeRevision = acceptedRevision;
            if (ReferenceEquals(_catalogLookup, observation))
                _catalogLookupRevision = acceptedRevision;
            var plan = _plans.Current;
            if (plan is not { ResourceReady: true } ||
                plan.Project.Definition.Id.Value != matched.Project.ProjectId)
            {
                Reject("对应 ECU 工程中的 TEST 或资源无法读取：" + _plans.Issue);
                return;
            }
            var station = await StationDeviceConfigurationStore.LoadAsync();
            station.Fixture.Validate();
            _ = StationFixtureExecutionPlan.From(station.Fixture);
            // Do not reread the same firmware and complete TEST program for
            // each physical barcode of the same model. A fresh per-ECU pinned
            // identity is derived from the verified resource snapshot; the
            // real START path still rechecks ALL files before physical output.
            var cached = _cachedModelPreparation;
            ProductionPreparationDecision prepared;
            if (cached is not null &&
                cached.ProjectId == plan.Project.Definition.Id.Value &&
                string.Equals(cached.ManifestPath, plan.Project.ManifestPath,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(cached.ManifestSha256, plan.Project.ManifestSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                prepared = new("PRODUCTION_CONFIG_PREPARED",
                    ProductionPreparationService.ForBarcode(
                        cached, matched.MatchKey, matched.FullBarcode),
                    "沿用已加载的同型号工程资源，START 前再核对实际文件。");
            }
            else
            {
                prepared = await ProductionPreparationService.PrepareAsync(
                    plan.Project, matched.MatchKey, matched.FullBarcode,
                    formalProduction: true);
                if (prepared.ConfigurationReady)
                    _cachedModelPreparation = prepared.Preparation;
            }
            if (!prepared.ConfigurationReady || prepared.Preparation is null)
            {
                Reject("ECU 工程无法执行：" + prepared.Explanation);
                return;
            }
            if (acceptedRevision != _scanRevision ||
                _hardware.CurrentStationEpoch != epoch ||
                _scanner.CurrentSourceGeneration(port) != sourceGeneration ||
                !string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal) ||
                !ProductionScanSourcePolicy.IsSelectedPhysicalSource(
                    observation, _scanner.ConnectedPort, _scanner.IsConnected,
                    _scanner.ConnectedHidPath, _scanner.IsHidConnected))
            {
                Reject("扫码或主控连接在资源读取时发生变化，请重新扫码。");
                return;
            }
            // Project selection is already complete; do not parse and look
            // up the same barcode a second time. Actual saved TEST/FLASH files
            // are checked again at START, before any physical operation.
            _acceptedStationEpoch = epoch;
            _lastIdentity = matched.FullBarcode;
            _dutSerial = matched.FullBarcode;
            _prepared = prepared.Preparation with
            {
                AcceptedScannerObservation = new FrozenScanIdentity(
                    Guid.NewGuid(), observedAt, port, raw,
                    FrozenScanSource.ProductionFixedMarker,
                    matched.MatchKey, station.Fixture.StationSlotId,
                    port.StartsWith("HID:", StringComparison.OrdinalIgnoreCase)
                        ? port[4..] : "",
                    StationDeviceConfigurationStore.FingerprintFixture(station.Fixture))
                {
                    ScannerSourceGeneration = sourceGeneration
                }
            };
            _productionVerdict = "等待检测结果";
            _scanAlertRequired = false;
            _scanStatus = "ECU：" + raw + " · 工程：" +
                matched.Project.ProjectName + " · 资源已匹配，等待 START。";
            ProductionImportStatus = "当前 ECU 工程：" +
                matched.Project.ProjectName + "。扫码只识别，不控制夹具和 IGN。";
            Notify();
            ShowProductionLamp(4, "已扫码匹配，等待 START");
            // Listen for real MCU KEY START after accepting the complete scan.
            // This is NOT the hardware run and creates no Inspection.
            _ = AwaitPhysicalStartAfterScanAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Reject("工程匹配或资源读取失败：" + error.Message);
        }
        finally
        {
            if (ReferenceEquals(_catalogLookup, observation))
                _catalogLookup = null;
            _catalogScanGate.Release();
        }

        void Reject(string reason)
        {
            // Late completion of an earlier scan must not overwrite the newer
            // barcode, its result or a run that already started.
            if (activeRevision != Interlocked.Read(ref _scanRevision) ||
                IsOperatorRunning) return;
            CancelPendingPhysicalStart();
            _requestedProductionStartSource = null;
            _prepared = null;
            _acceptedStationEpoch = 0;
            _dutSerial = "当前扫码未匹配";
            _scanStatus = reason;
            _scanAlertRequired = true;
            // A rejected barcode invalidates START, never the saved TEST plan.
            // Keep the visible test hierarchy (and the last completed results)
            // until the next real run or a different project is loaded.
            Notify();
        }
    }
}
