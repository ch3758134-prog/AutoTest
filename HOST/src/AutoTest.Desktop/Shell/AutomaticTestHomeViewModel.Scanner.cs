using System.ComponentModel;
using System.IO;
using AutoTest.Desktop.Projects;
using AutoTest.Application.Production;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// Operator identity is projected from the real station scanner and its
/// explicitly deployed ECU project. Scanning is only observation and offline
/// configuration preflight: no new Inspection, START, flash or fixture action.
/// </summary>
public sealed partial class AutomaticTestHomeViewModel
{
    private long _scanRevision;
    private long _acceptedStationEpoch;
    private string _dutSerial = "等待扫码";
    private string _scanStatus = "请使用工位扫码枪扫描 ECU 编号";
    private bool _scanAlertRequired;
    private string _lastObservedBarcode = "";
    private string _lastObservedAt = "";

    // Raw observation is intentionally independent of identity matching,
    // published rules, an open ECU project, and permission to run hardware.
    public string LastObservedBarcode => string.IsNullOrEmpty(_lastObservedBarcode)
        ? "尚未收到扫码内容" : _lastObservedBarcode;
    public string LastObservedAt => _lastObservedAt;
    // The hero already shows the current scan. Show this secondary line
    // only when another barcode arrives during an ongoing ECU inspection.
    public bool HasDistinctLastObservedBarcode =>
        !string.IsNullOrWhiteSpace(_lastObservedBarcode) &&
        !string.Equals(_lastObservedBarcode, ProductionVisualSerial,
            StringComparison.Ordinal);
    private string? _lastIdentity;
    private FrozenProductionPreparation? _prepared;
    /// <summary>Operator display only. Never expose internal routing
    /// hashes/field indexes as the meaning of a barcode.</summary>
    public string ScanTraceSummary =>
        _prepared?.AcceptedScannerObservation is not { } observed ? "" :
        observed.Source == FrozenScanSource.ProductionFixedMarker
            ? "ECU 编号：" + observed.RawBarcode +
              " · 型号/客户：" + observed.RecognitionMarker
            : "工程实测编号：" + observed.RawBarcode;

    private void OnScannerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SerialScannerWorkbenchViewModel.IsConnected) or
            nameof(SerialScannerWorkbenchViewModel.IsInputAvailable) or
            nameof(SerialScannerWorkbenchViewModel.ConnectedPort) or
            nameof(SerialScannerWorkbenchViewModel.IsHidConnected) or
            nameof(SerialScannerWorkbenchViewModel.ConnectedHidPath) or
            nameof(SerialScannerWorkbenchViewModel.PhysicalSourceGeneration))
            OnUi(() =>
            {
                if (IsOperatorRunning)
                {
                    UpdateConnection();
                    return;
                }
                if (_prepared?.AcceptedScannerObservation is { } accepted &&
                    (!_scanner.MatchesSource(accepted.ScannerPort) ||
                     accepted.ScannerSourceGeneration !=
                        _scanner.CurrentSourceGeneration(accepted.ScannerPort)))
                    InvalidateScan("扫码设备会话已断开或更换，请重新扫码当前 ECU。");
                else UpdateConnection();
            });
        else if (e.PropertyName is nameof(SerialScannerWorkbenchViewModel.Status) or
            nameof(SerialScannerWorkbenchViewModel.HidDeviceStatus))
            OnUi(Notify);
    }

    private void OnIncompleteBarcodeObserved(string raw) => OnUi(() =>
    {
        // Unterminated bytes are only an input preview; the accepted DUT
        // is not replaced until a complete barcode has been received.
        // Partial bytes are a preview, not a failed identity or a START
        // invalidation. Preserve any accepted pending inspection.
        if (IsOperatorRunning) return;
        _scanStatus = "正在接收编号：" + raw;
        _lastObservedBarcode = raw;
        _lastObservedAt = DateTimeOffset.Now.ToString("HH:mm:ss") + " · 接收中";
        Notify();
    });

    public bool IsEngineeringVerificationArmed => _engineeringVerificationArmed;

    private void OnRejectedBarcodeObserved(string reason) => OnUi(() =>
    {
        if (IsOperatorRunning)
        {
            AddOperatorEvent("运行期间收到无效扫码（未替换本次 ECU）：" + reason);
            Notify();
            return;
        }
        // Keep existing completed inspection evidence, but invalidate any
        // pending preparation and asynchronous lookup of a prior ECU.
        _lastObservedBarcode = "";
        _lastObservedAt = "";
        InvalidateScan("扫码数据无效，请重新扫码当前 ECU。");
    });

    private void OnUnboundBarcodeObserved(string raw) => OnUi(() =>
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        _lastObservedBarcode = raw;
        _lastObservedAt = DateTimeOffset.Now.ToString("HH:mm:ss");
        if (IsOperatorRunning)
        {
            // The scanner is not part of the pinned inspection after START.
            // A stray observation must never invalidate this DUT's verdict.
            AddOperatorEvent("运行期间收到来源未确认的扫码数据（未用于本次检测）：" + raw);
            Notify();
            return;
        }
        InvalidateScan("当前扫码输入来源无法确认。");
        _scanStatus = "已收到：" + raw +
            " · 输入设备来源无法确认，当前不能开始检测。";
        _scanAlertRequired = true;
        if (!_emergencyStopLatched)
            ShowProductionLamp(0, "扫码来源未确认");
        Notify();
    });

    private void OnCompleteBarcodeReceived(PhysicalBarcodeObservation observation) =>
        OnUi(() =>
    {
        var raw = observation.RawBarcode;
        if (string.IsNullOrEmpty(raw)) return;
        // First show exactly what arrived, then consider matching.
        // Even an active run cannot hide a new scan.
        _lastObservedBarcode = raw;
        _lastObservedAt = DateTimeOffset.Now.ToString("HH:mm:ss");
        if (IsOperatorRunning)
        {
            _scanStatus = "收到：" + raw + " · 检测正在执行，未替换当前 ECU。";
            AddOperatorEvent("运行期间额外扫码（未替换本次 ECU）：" + raw);
            Notify();
            return;
        }
        if (_isProductionWorkspace() &&
            !ProductionScanSourcePolicy.IsSelectedPhysicalSource(
                observation, _scanner.ConnectedPort, _scanner.IsConnected,
                _scanner.ConnectedHidPath, _scanner.IsHidConnected))
        {
            // A completed barcode alone is not production authorization.
            // Require an opened COM device or the verified exact USB HID
            // Raw Input device path; never accept injected keyboard text.
            InvalidateScan("该编号并非来自当前已确认的工位扫码枪；未接受本台编号。");
            _scanStatus = "已收到：" + raw +
                " · 输入来源未确认，请使用已连接的 USB 或 COM 扫码枪重新扫描。";
            Notify();
            return;
        }
        // A scanner can repeat a frame while the same project is still
        // loading. Keep that lookup and its START observer bound to the
        // original physical source session.
        if (_isProductionWorkspace() && !_productionImportInProgress &&
            !_emergencyStopLatched && IsCurrentCatalogLookup(observation))
        {
            _scanStatus = "已收到相同编号，正在核对检测工程。";
            Notify();
            return;
        }
        // A new complete scan invalidates only the previous pending DUT.
        // This closes the brief interval before asynchronous project lookup:
        // a physical START must never use a prior ECU's preparation.
        if (_prepared?.AcceptedScannerObservation is { } previous &&
            (!string.Equals(previous.RawBarcode, raw, StringComparison.Ordinal) ||
             !string.Equals(previous.ScannerPort, observation.SourcePort,
                 StringComparison.OrdinalIgnoreCase) ||
             previous.ScannerSourceGeneration !=
                 _scanner.CurrentSourceGeneration(observation.SourcePort)))
            InvalidateScan("收到新编号或扫码设备重新连接，原 ECU 的待启动准备已失效。");
        // A new complete scan is a NEW pending DUT, even while its project
        // lookup is in progress. Keep prior TEST rows for inspection, but do
        // not show the previous DUT's PASS as the new DUT's verdict.
        if (_isProductionWorkspace() &&
            _prepared?.AcceptedScannerObservation is { } currentScan &&
            string.Equals(currentScan.RawBarcode, raw, StringComparison.Ordinal) &&
            string.Equals(currentScan.ScannerPort, observation.SourcePort,
                StringComparison.OrdinalIgnoreCase) &&
            currentScan.ScannerSourceGeneration ==
                _scanner.CurrentSourceGeneration(observation.SourcePort))
        {
            // Only the same barcode from the SAME verified device can reuse
            // its pending START observer. A USB HID/COM source change is a
            // distinct physical observation and must rebind DUT permission.
            _scanStatus = "ECU " + raw + " 已匹配，等待 START。";
            Notify();
            return;
        }
        // Red STOP latches physical station authority. Scanning another DUT
        // never clears the red indicator or the stopped inspection display.
        if (_isProductionWorkspace() && _emergencyStopLatched)
        {
            _scanStatus = "中止尚未复位。确认工位状态后才能扫描下一台。";
            Notify();
            return;
        }
        // New complete observation starts a NEW display scope immediately.
        // Previous DUT's green case rows, step timeline and report must not
        // appear alongside the next barcode, even before pressing START.
        if (_isProductionWorkspace())
            ResetProductionPresentationForNewDut();
        if (!_isProductionWorkspace() && !_engineeringVerificationArmed)
        {
            _scanAlertRequired = false;
            _scanStatus = "已收到扫码；请进入工程测试后开始运行。";
            Notify();
            return;
        }
        if (_isProductionWorkspace())
        {
            if (_productionImportInProgress)
            {
                _scanAlertRequired = false;
                _scanStatus = "已收到扫码原文。工程正在导入，完成后请重新扫描本台 ECU。";
                Notify();
                return;
            }
            // Production resolves the ECU to a verified installed package.
            // It must not depend on an engineer having opened that project.
            _scanAlertRequired = false;
            _scanStatus = "正在根据扫码内容查找检测工程。";
            Notify();
            _ = InspectCatalogBarcodeAsync(observation);
            return;
        }
        if (_plans.Current is null)
        {
            _scanAlertRequired = true;
            _scanStatus = "已收到扫码，但没有可用的检测工程。请先打开工程。";
            Notify();
            return;
        }
        _scanAlertRequired = false;
        _scanStatus = "已收到扫码，正在核对 ECU 编号与检测工程。";
        Notify();
        _ = InspectRealBarcodeAsync(observation);
    });

    private static void OnUi(Action action)
    {
        var dispatcher = global::System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            dispatcher.BeginInvoke(action);
    }

    public void OnPublishedConfigurationChanged() => OnUi(() =>
        InvalidateScan("扫码匹配规则或工位设备设置发生变化，请重新扫描当前 ECU。"));

    private void InvalidateScan(string reason, bool requiresAttention = true)
    {
        Interlocked.Increment(ref _scanRevision);
        CancelPendingPhysicalStart();
        _requestedProductionStartSource = null;
        _prepared = null;
        _acceptedStationEpoch = 0;
        _dutSerial = "等待扫码";
        _lastIdentity = null;
        _scanStatus = reason;
        _scanAlertRequired = requiresAttention;
        Notify();
    }

    private async Task InspectRealBarcodeAsync(
        PhysicalBarcodeObservation observation)
    {
        var raw = observation.RawBarcode;
        var revision = Interlocked.Increment(ref _scanRevision);
        var scannedAt = observation.CapturedAtUtc;
        var scannerPort = observation.SourcePort;
        var sourceGeneration = _scanner.CurrentSourceGeneration(scannerPort);
        var initialCanTarget = _hardware.RequestedEcuCanBitrateKbps;
        var initialStationEpoch = _hardware.CurrentStationEpoch;
        var plan = _plans.Current;
        if (_isProductionWorkspace() || plan is null ||
            !_scanner.MatchesSource(scannerPort) || string.IsNullOrWhiteSpace(raw))
            return;
        _prepared = null;
        _acceptedStationEpoch = 0;
        _dutSerial = "正在核对";
        _scanAlertRequired = false;
        _scanStatus = "正在核对 ECU 编号与检测工程。";
        Notify();
        try
        {
            // Engineering verification uses the opened ECU project and
            // a REAL COM observation. Publishing barcode rules is not a
            // prerequisite. No physical action occurs without preflight
            // and the existing explicit hardware confirmation.
            if (!_engineeringVerificationArmed)
            {
                Reject("已收到扫码，请先打开检测工程。");
                return;
            }
            var stationDraft =
                await StationDeviceConfigurationStore.LoadAsync();
            stationDraft.Fixture.Validate();
            _ = StationFixtureExecutionPlan.From(stationDraft.Fixture);
            var fixtureSha = StationDeviceConfigurationStore.FingerprintFixture(stationDraft.Fixture);
            var engineeringDecision = await ProductionPreparationService.PrepareAsync(
                plan.Project, "", raw);
            if (!engineeringDecision.ConfigurationReady)
            {
                Reject("本次工程实测配置未就绪：" + engineeringDecision.Explanation);
                return;
            }
            if (revision != _scanRevision || !_engineeringVerificationArmed ||
                _isProductionWorkspace() ||
                !_scanner.MatchesSource(scannerPort) ||
                _scanner.CurrentSourceGeneration(scannerPort) != sourceGeneration ||
                !ReferenceEquals(_plans.Current, plan))
                return;
            if (_hardware.CurrentStationEpoch != initialStationEpoch ||
                _hardware.RequestedEcuCanBitrateKbps != initialCanTarget)
            {
                Reject("扫码期间主控 USB/CAN 配置变化；请重新扫码。");
                return;
            }
            var engineeringRepeated = string.Equals(_lastIdentity, raw,
                StringComparison.Ordinal);
            _lastIdentity = raw;
            _dutSerial = raw;
            _acceptedStationEpoch = initialStationEpoch;
            _prepared = engineeringDecision.Preparation! with
            {
                AcceptedScannerObservation = new FrozenScanIdentity(
                    Guid.NewGuid(), scannedAt, scannerPort, raw,
                    FrozenScanSource.EngineeringRaw, "",
                    stationDraft.Fixture.StationSlotId, "", fixtureSha)
                {
                    ScannerSourceGeneration = sourceGeneration
                }
            };
            _scanAlertRequired = false;
            _scanStatus = engineeringRepeated
                ? "再次收到相同编号；不会计为新增 ECU。"
                : "已收到 ECU 编号，可继续检查并开始工程测试。";
            _status = StationReadiness;
            Notify();
            if (_quickEngineeringStartOnScan && CanStartOperatorVerification)
            {
                _quickEngineeringStartOnScan = false;
                StartRequestStatus =
                    "扫码与工程资源通过；等待工程师确认夹具与烧录。";
                StartOperatorVerificationCommand.Execute();
            }
            else if (_quickEngineeringStartOnScan)
            {
                StartRequestStatus = _scanStatus = !_hardware.IsConnected
                    ? "编号已接收；请连接主控 USB 后重新扫码。"
                    : !_hardware.IsEcuCanBitrateApplied
                        ? "编号已接收；请确认 ECU CAN 码率后重新扫码。"
                        : "编号已接收，但工程或硬件未准备好，请检查当前状态。";
                Notify();
            }
            return;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or ArgumentException or NotSupportedException or
            FormatException or AutoTest.Projects.Project.ProjectDataException or
            System.Text.Json.JsonException)
        {
            Reject("无法完成本次扫码资源核对：" + error.Message);
        }

        void Reject(string reason)
        {
            if (revision != _scanRevision) return;
            _prepared = null;
            _acceptedStationEpoch = 0;
                _dutSerial = "等待扫码";
            _scanStatus = reason;
            _scanAlertRequired = true;
            Notify();
        }
    }
}
