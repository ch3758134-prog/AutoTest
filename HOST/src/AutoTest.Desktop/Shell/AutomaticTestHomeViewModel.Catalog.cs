using System.IO;
using System.Windows;
using AutoTest.Application.Production;
using AutoTest.Desktop.Projects;

namespace AutoTest.Desktop.Shell;

public sealed partial class AutomaticTestHomeViewModel
{
    private readonly SemaphoreSlim _catalogScanGate = new(1, 1);

    /// <summary>
    /// Scanner input is ONLY a DUT observation and a project lookup. All
    /// engineering resources belong to the matched saved project. Physical
    /// fixture, IGN, FLASH, TEST and inspection records begin with START.
    /// </summary>
    private async Task InspectCatalogBarcodeAsync(string raw)
    {
        var revision = Interlocked.Increment(ref _scanRevision);
        var observedAt = DateTimeOffset.UtcNow;
        var port = _scanner.ConnectedPort;
        var epoch = _hardware.CurrentStationEpoch;
        await _catalogScanGate.WaitAsync();
        try
        {
            bool CurrentScan() =>
                _isProductionWorkspace() && !_productionImportInProgress &&
                revision == _scanRevision && !IsOperatorRunning &&
                _scanner.IsConnected &&
                string.Equals(port, _scanner.ConnectedPort,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal);
            if (!CurrentScan()) return;
            if (_emergencyStopLatched)
            {
                Reject("红色紧急中止尚未复位，请确认夹具和 IGN 状态并复位后重新扫码。");
                return;
            }
            CancelPendingPhysicalStart();
            _prepared = null;
            _acceptedStationEpoch = 0;

            var matched = await _stationProjects.ResolveAsync(raw);
            if (!CurrentScan()) return;
            if (!matched.Accepted && matched.Code == "MARKER_UNBOUND" &&
                _directProductionSelection is { } selected)
            {
                // A leading segment is only an editable suggestion, never
                // the authoritative model. One explicit operator confirmation
                // sets the actual marker for this saved ECU project.
                var entry = new ResourceNameDialog(
                    "首次关联 " + selected.ProjectName + " · 输入识别标记",
                    matched.Marker)
                {
                    Owner = global::System.Windows.Application.Current?.MainWindow
                };
                if (entry.ShowDialog() != true)
                {
                    Reject("已收到扫码原文；未建立型号关联，未启动检测。");
                    return;
                }
                var marker = FixedMarkerBarcode.NormalizeMarker(entry.ResourceName);
                if (!CurrentScan()) return;
                if (!FixedMarkerBarcode.MatchesConfiguredMarker(raw, marker))
                {
                    Reject("识别标记必须出现在本次完整编号中，且编号应能区分单台 ECU。");
                    return;
                }
                await _stationProjects.BindAsync(marker, selected);
                // This one-time candidate has been used. It must not
                // accidentally become the answer to later unknown labels.
                _directProductionSelection = null;
                matched = await _stationProjects.ResolveAsync(raw);
                if (!CurrentScan()) return;
            }
            if (!matched.Accepted || matched.Project is null)
            {
                Reject(matched.Message);
                return;
            }
            // A known scanned marker chooses its own established ECU project,
            // irrespective of what the operator imported earlier. Never keep
            // the earlier model as a silent next-unknown-barcode candidate.
            _directProductionSelection = null;
            if (StationActuationRecoveryStore.ReadPending() is { } pending)
            {
                Reject("上一台 " + pending.Dut + " 的夹具尚未确认释放；" +
                    "本次扫码已记录，但在工位核查前不能启动。");
                return;
            }

            if (!await _activateProject(matched.Project))
            {
                Reject("当前工位正在执行任务，不能切换检测工程。");
                return;
            }
            // Loading the project raises the shared plan-changed event;
            // the newest physical observation remains the identity authority.
            if (!_isProductionWorkspace() || !_scanner.IsConnected ||
                !string.Equals(port, _scanner.ConnectedPort,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal))
                return;
            var acceptedRevision = Interlocked.Increment(ref _scanRevision);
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
            var scannerIdentity = await Task.Run(() =>
            {
                var saved = StationScannerDeviceBinding.Load();
                return saved is null ? null : StationScannerDeviceBinding.Match(saved);
            });
            if (scannerIdentity is not null && !string.Equals(
                    scannerIdentity.PortName, port,
                    StringComparison.OrdinalIgnoreCase))
                scannerIdentity = null;
            // One saved project supplies FLASH, DBC, complete TEST, wave and
            // public flows. No per-resource barcode bindings exist.
            var prepared = await ProductionPreparationService.PrepareAsync(
                plan.Project, matched.Marker, matched.FullBarcode);
            if (!prepared.ConfigurationReady || prepared.Preparation is null)
            {
                Reject("ECU 工程无法执行：" + prepared.Explanation);
                return;
            }
            if (acceptedRevision != _scanRevision ||
                _hardware.CurrentStationEpoch != epoch ||
                !string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal) ||
                !_scanner.IsConnected ||
                !string.Equals(port, _scanner.ConnectedPort,
                    StringComparison.OrdinalIgnoreCase))
            {
                Reject("扫码或主控连接在资源读取时发生变化，请重新扫码。");
                return;
            }
            var latest = await _stationProjects.ResolveAsync(raw);
            if (!latest.Accepted || latest.Project?.ProjectId !=
                    matched.Project.ProjectId ||
                !string.Equals(latest.Project.ManifestPath,
                    matched.Project.ManifestPath, StringComparison.OrdinalIgnoreCase))
            {
                Reject("本次 ECU 型号对应关系已经变化，请重新扫码。");
                return;
            }
            _acceptedStationEpoch = epoch;
            _lastIdentity = matched.FullBarcode;
            _dutSerial = matched.FullBarcode;
            _prepared = prepared.Preparation with
            {
                AcceptedScannerObservation = new FrozenScanIdentity(
                    Guid.NewGuid(), observedAt, port, raw,
                    FrozenScanSource.ProductionFixedMarker,
                    matched.Marker, station.Fixture.StationSlotId,
                    scannerIdentity?.PnpInstanceId ?? "",
                    FingerprintEngineeringFixture(station.Fixture))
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
        finally { _catalogScanGate.Release(); }

        void Reject(string reason)
        {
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
