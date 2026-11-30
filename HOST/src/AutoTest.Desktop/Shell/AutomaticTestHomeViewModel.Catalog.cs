using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AutoTest.Desktop.Projects;
using AutoTest.Application.Production;
using System.Windows;

namespace AutoTest.Desktop.Shell;

public sealed partial class AutomaticTestHomeViewModel
{
    private readonly SemaphoreSlim _catalogScanGate = new(1, 1);

    /// <summary>
    /// Physical COM observation -> unique installed version -> production plan
    /// selection. No physical START/fixture/FLASH or inspection report is
    /// issued here. One station handles only one candidate at a time.
    /// </summary>
    private async Task InspectCatalogBarcodeAsync(string raw)
    {
        var revision = Interlocked.Increment(ref _scanRevision);
        var observedAt = DateTimeOffset.UtcNow;
        var port = _scanner.ConnectedPort;
        var stationEpoch = _hardware.CurrentStationEpoch;
        await _catalogScanGate.WaitAsync();
        try
        {
            bool CurrentScan() =>
                _isProductionWorkspace() && !_productionImportInProgress &&
                revision == _scanRevision &&
                _scanner.IsConnected &&
                string.Equals(port, _scanner.ConnectedPort,
                    StringComparison.OrdinalIgnoreCase) &&
                string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal);
            if (!CurrentScan() || IsOperatorRunning) return;
            _prepared = null;
            _acceptedStationEpoch = 0;
            // Preserve the previous terminal verdict while resolving a new
            // scan. A rejected/unknown scan must not erase the last result.
            var routed = await _productionCatalog.ResolveAsync(raw);
            if (!CurrentScan()) return;

            // An explicit import on THIS production screen is the operator's
            // choice of a complete ECU project. The first real barcode supplies
            // its actual marker. Confirm this one relationship in place; never
            // guess it from filenames, FLASH model codes or installed versions.
            if (_directProductionSelection is { } imported)
            {
                if (routed.Accepted && routed.Package is { } matched)
                {
                    // Scanner identity is authoritative for an EXISTING
                    // marker route. Merely importing ECU-A must never offer
                    // to reprogram an ECU-B barcode as A. Switch the station
                    // to the matched complete project without rewriting the
                    // routing rule; re-assignment belongs to explicit station
                    // maintenance, not the normal inspection gesture.
                    _directProductionSelection = null;
                    ProductionImportStatus = "扫码型号匹配工程：" +
                        matched.ProjectName + "。已按真实编号选择整套 TEST/FLASH。";
                }
                else
                {
                    if (!FixedMarkerBarcode.TryParse(raw, out var identity, out var reason) ||
                        identity is null)
                    {
                        Reject("已导入“" + imported.ProjectName +
                            "”，但本次条码不能识别型号：" + reason);
                        return;
                    }

                    // The import itself is not a license to redirect other
                    // model identities. A different existing route is visible
                    // to the operator before any firmware/fixture operation.
                    await _productionCatalog.VerifySelectionAsync(imported);
                    if (!CurrentScan()) return;
                    if (routed.Code != "MARKER_UNBOUND")
                    {
                        Reject("本次条码无法关联工程：" + routed.Message);
                        return;
                    }
                    var description = "首次使用扫码标记 " + identity.Marker + "。";
                    if (MessageBox.Show(
                        global::System.Windows.Application.Current?.MainWindow,
                        "已导入工程：“" + imported.ProjectName + "”。\n" +
                        "扫描编号：" + identity.FullBarcode + "\n" +
                        description + "\n\n" +
                        "是否将该标记匹配到本次导入的工程，并继续检测当前 ECU？" +
                        "\n同型号后续扫码不再询问。",
                        "确认首次扫码工程匹配", MessageBoxButton.YesNo,
                        MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Reject("未确认扫码标记与当前工程的对应关系；未执行硬件动作。");
                        return;
                    }
                    if (!CurrentScan()) return;
                    await _productionCatalog.BindMarkerAsync(
                        identity.Marker, imported.PackageSha256);
                    _directProductionSelection = null;
                    ProductionImportStatus = "当前工程：" + imported.ProjectName +
                        " · 标记：" + identity.Marker + "。后续直接扫码。";
                    routed = await _productionCatalog.ResolveAsync(raw);
                    if (!CurrentScan()) return;
                    Notify();
                }
            }
            if (!routed.Accepted || routed.Package is null)
            {
                Reject(routed.Message);
                return;
            }
            // A previous interrupted operation can leave the pneumatic
            // position unknown even after USB reconnect or a PC restart.
            // Never enter a fresh automatic clamp cycle in that state.
            if (StationActuationRecoveryStore.ReadPending() is { } pending)
            {
                Reject("工位夹具状态待核查：上一台 " + pending.Dut +
                    "。请在工位设备设置中确认实际释放并恢复。当前扫码已收到，但不能自动装夹。");
                return;
            }
            // Every scan rechecks the exact contents, including immutable
            // firmware/security files and TEST/DBC/WAVE resource closure.
            await _productionCatalog.VerifySelectionAsync(routed.Package);
            if (!CurrentScan()) return;
            if (!await _activateCatalogPackage(routed.Package))
            {
                Reject("工位忙碌或工程未就绪，请完成当前操作后重新扫码。");
                return;
            }
            // Selecting a new plan invalidates prior scan state through the
            // ordinary plan event. The new physical observation still must
            // match, and no newer observation may have arrived.
            if (!_isProductionWorkspace() || !_scanner.IsConnected ||
                !string.Equals(port, _scanner.ConnectedPort,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal))
                return;
            var acceptedRevision = Interlocked.Increment(ref _scanRevision);
            var plan = _plans.Current;
            if (plan is null || !plan.ResourceReady ||
                plan.Project.Definition.Id.Value != routed.Package.ProjectId ||
                !string.Equals(plan.Project.ManifestPath, routed.Package.ManifestPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                Reject("检测工程未能完整加载，请检查导入的工程包。");
                return;
            }

            // Show matched project and complete DUT barcode; physical actions
            // begin only when a start event invokes the shared real runner.
            _dutSerial = routed.FullBarcode;
            _scanStatus = "已识别 ECU " + routed.FullBarcode +
                " · 检测工程：" + routed.Package.ProjectName +
                "（修订 " + routed.Package.ProjectRevision + "）。";
            _scanAlertRequired = false;
            Notify();

            // Station configuration belongs to the equipment, not the ECU
            // project; its fixed fixture commands are used by the real runner.
            var station = await StationDeviceConfigurationStore.LoadAsync();
            station.Fixture.Validate();
            _ = StationFixtureExecutionPlan.From(station.Fixture);
            var device = await Task.Run(() =>
            {
                var saved = StationScannerDeviceBinding.Load();
                return saved is null ? null : StationScannerDeviceBinding.Match(saved);
            });
            // A real connected COM scanner is sufficient: a prior manually
            // saved PnP binding is optional and does not grant execution rights.
            if (device is not null && !string.Equals(device.PortName, port,
                    StringComparison.OrdinalIgnoreCase))
                device = null;
            var prepared = await ProductionPreparationService.PrepareAsync(
                plan.Project, routed.Marker, routed.FullBarcode);
            if (!prepared.ConfigurationReady || prepared.Preparation is null)
            {
                _scanStatus = "已选择检测工程，但资源检查未通过：" +
                    prepared.Explanation;
                _scanAlertRequired = true;
                Notify();
                return;
            }
            if (acceptedRevision != _scanRevision ||
                _hardware.CurrentStationEpoch != stationEpoch ||
                !string.Equals(raw, _lastObservedBarcode, StringComparison.Ordinal) ||
                !_scanner.IsConnected ||
                !string.Equals(port, _scanner.ConnectedPort,
                    StringComparison.OrdinalIgnoreCase))
            {
                Reject("扫码期间设备状态发生变化，请重新扫码。");
                return;
            }
            var latestRoute = await _productionCatalog.ResolveAsync(raw);
            if (!latestRoute.Accepted || latestRoute.Package is null ||
                latestRoute.Package.PackageSha256 != routed.Package.PackageSha256 ||
                latestRoute.RuleRevision != routed.RuleRevision)
            {
                Reject("扫码识别规则已变化，请重新扫码。");
                return;
            }
            var serialized = JsonSerializer.Serialize(new
            {
                Schema = "FIXED_MARKER_V1",
                Marker = routed.Marker,
                Separator = "-",
                PackageSha256 = routed.Package.PackageSha256,
                Revision = routed.RuleRevision
            });
            var ruleHash = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(serialized)));
            _acceptedStationEpoch = stationEpoch;
            _lastIdentity = routed.FullBarcode;
            _prepared = prepared.Preparation with
            {
                AcceptedScannerObservation = new FrozenScanIdentity(
                    Guid.NewGuid(), observedAt, port, raw,
                    FrozenScanSource.ProductionFixedMarker, serialized, ruleHash,
                    routed.Marker, routed.RuleRevision,
                    routed.Package.PackageSha256, station.Fixture.StationSlotId,
                    device?.PnpInstanceId ?? "", FingerprintEngineeringFixture(station.Fixture))
            };
            _scanStatus = "ECU 编号：" + routed.FullBarcode + " · 工程：" +
                routed.Package.ProjectName + "。资源已匹配，等待 START。";
            _scanAlertRequired = false;
            if (!CanStartOperatorVerification)
            {
                Reject("扫码核对完成，但工位连接或真实资源未就绪；未执行夹具动作。");
                return;
            }
            _productionVerdict = "等待检测结果";
            Notify();
            // Scanning only selects a DUT and the project's real resources.
            // Do NOT create a run, clamp or set IGN before physical/UI START.
            // When wired, listen for a fresh physical START pulse in parallel
            // with the visible software START button.
            _ = AwaitPhysicalStartAfterScanAsync();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Never treat a failed install/routing operation as a test result.
            Reject("工程匹配或加载失败：" + error.Message);
        }
        finally { _catalogScanGate.Release(); }

        void Reject(string reason)
        {
            CancelPendingPhysicalStart();
            _prepared = null;
            _acceptedStationEpoch = 0;
            // A failed new scan is not allowed to display the previous ECU's
            // TEST structure or matched project. Keep the archived previous
            // verdict/report separately but clear the active operator plan.
            _dutSerial = "当前扫码未匹配";
            _scanStatus = reason;
            _scanAlertRequired = true;
            Cases.Clear();
            SelectOperatorNode(null);
            RefreshCaseProgress();
            Notify();
        }
    }
}
