using System.IO;
using System.Xml.Linq;
using AutoTest.Desktop.Shell;
using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class ProductionInterruptionPresentationTests
{
    [Fact]
    public void PhysicalScannerGenerationIsPinnedAcrossBothWorkspacesAndFinalStart()
    {
        Assert.NotNull(typeof(SerialScannerWorkbenchViewModel).GetMethod(
            nameof(SerialScannerWorkbenchViewModel.CurrentSourceGeneration)));
        Assert.NotNull(typeof(SerialScannerWorkbenchViewModel).GetProperty(
            nameof(SerialScannerWorkbenchViewModel.PhysicalSourceGeneration)));
        var physicalSource = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "SerialScannerWorkbenchViewModel.cs"));
        Assert.Contains("Interlocked.Increment(ref _hidConnectionGeneration);",
            physicalSource);
        Assert.Contains("var generation = Interlocked.Increment(ref _connectionGeneration);",
            physicalSource);
        Assert.Contains("RaisePropertyChanged(nameof(PhysicalSourceGeneration));",
            physicalSource);
        var physical = new FrozenScanIdentity(Guid.NewGuid(),
            DateTimeOffset.UtcNow, "COM5", "HYDEPB-LvTong-001",
            FrozenScanSource.ProductionFixedMarker, "HYDEPB-LvTong",
            "slot-1", "", "fixture-hash")
        {
            ScannerSourceGeneration = 7
        };
        Assert.Equal(7, physical.ScannerSourceGeneration);

        var root = Path.Combine(AppContext.BaseDirectory, "OperatorContracts");
        var scanner = File.ReadAllText(Path.Combine(root,
            "AutomaticTestHomeViewModel.Scanner.cs"));
        var production = File.ReadAllText(Path.Combine(root,
            "AutomaticTestHomeViewModel.Catalog.cs"));
        var execution = File.ReadAllText(Path.Combine(root,
            "AutomaticTestHomeViewModel.Run.cs"));
        Assert.Contains(
            "nameof(SerialScannerWorkbenchViewModel.PhysicalSourceGeneration)",
            scanner);
        Assert.Contains("ScannerSourceGeneration = sourceGeneration", scanner);
        Assert.Contains("previous.ScannerSourceGeneration !=", scanner);
        Assert.Contains("currentScan.ScannerSourceGeneration ==", scanner);
        Assert.Contains("ScannerSourceGeneration = sourceGeneration", production);
        Assert.Contains("_scanner.CurrentSourceGeneration(port) != sourceGeneration",
            production);
        Assert.Contains("scan.ScannerSourceGeneration !=", execution);
        Assert.Contains("_scanner.CurrentSourceGeneration(scan.ScannerPort)",
            execution);
        Assert.Contains("scan.ScannerSourceGeneration ==", execution);
    }

    [Fact]
    public void FlashSecurityGateFiltersOperatorCanButNotRealFlashTransport()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "HardwareConnectionService.cs"));
        Assert.Contains("_bridge = new HardwareCanReceiveBridge(pending, _hub,",
            source);
        Assert.Contains("suppressObservation: () => IsFlashSecuritySensitive",
            source);
        Assert.Contains("flashBridge = new HardwareCanReceiveBridge(usb, flashHub);",
            source);
        Assert.Contains("if (IsFlashSecuritySensitive) continue;", source);
    }

    [Fact]
    public void EveryPhysicalTerminalMustShowGreenOnlyForCompletePassElseRed()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var offset = run.IndexOf(
            "var completedNormally = _productionVerdict == \"PASS\"",
            StringComparison.Ordinal);
        Assert.True(offset > 0);
        var closeout = run[offset..Math.Min(offset + 1100, run.Length)];
        Assert.Contains("fixtureReleaseComplete && ignOffConfirmed", closeout);
        Assert.Contains("ShowProductionLamp(completedNormally ? (byte)4 : (byte)1,",
            closeout);
        Assert.Contains("工位状态待核查", closeout);
        Assert.DoesNotContain("(byte)0", closeout);
    }

    [Fact]
    public void RepluggedHidMustInvalidateThePreviousDutEvenWhenPnpPathMatches()
    {
        var reader = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "ProductionHidScanner.cs"));
        var discovery = reader.IndexOf("private void DiscoverDevices()",
            StringComparison.Ordinal);
        var input = reader.IndexOf("private void ReceiveInput(", discovery,
            StringComparison.Ordinal);
        Assert.True(discovery >= 0 && input > discovery);
        var discover = reader[discovery..input];
        Assert.Contains("_devices.TryGetValue(_activeHandle,", discover);
        Assert.Contains("_activeHandle = IntPtr.Zero;", discover);
        Assert.Contains("_scanner.SetHidAvailability(null,", discover);
        var accept = reader.IndexOf("private void AcceptFrame(IntPtr handle,",
            StringComparison.Ordinal);
        var dispose = reader.IndexOf("public void Dispose()", accept,
            StringComparison.Ordinal);
        Assert.True(accept >= 0 && dispose > accept);
        var dispatch = reader[accept..dispose];
        var newHandle = dispatch.IndexOf(
            "_activeHandle != IntPtr.Zero && _activeHandle != handle",
            StringComparison.Ordinal);
        var revoke = dispatch.IndexOf("_scanner.SetHidAvailability(null,",
            newHandle, StringComparison.Ordinal);
        var publish = dispatch.IndexOf("_scanner.AcceptHidBarcode(",
            revoke, StringComparison.Ordinal);
        Assert.True(newHandle >= 0 && revoke > newHandle && publish > revoke,
            "A replaced USB HID Raw Input handle must revoke the prior scanned START authorization.");
    }

    [Fact]
    public void ProjectActivationCannotRestoreScanAfterIndependentInvalidation()
    {
        var catalog = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Catalog.cs"));
        var activation = catalog.IndexOf("if (!await _activateProject(matched.Project))",
            StringComparison.Ordinal);
        var revision = catalog.IndexOf(
            "if (revision != Interlocked.Read(ref _scanRevision))",
            activation, StringComparison.Ordinal);
        var newRevision = catalog.IndexOf(
            "var acceptedRevision = Interlocked.Increment(ref _scanRevision)",
            activation, StringComparison.Ordinal);
        Assert.True(activation >= 0 && revision > activation &&
            newRevision > revision,
            "A stale scan must not overwrite another barcode, disconnected scanner or updated station configuration.");
    }

    [Fact]
    public void ProductionBarcodeHeroShowsFullIdentifierInsteadOfTruncatingIt()
    {
        var xaml = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeView.xaml"));
        var visual = xaml.Descendants().FirstOrDefault(element =>
            element.Name.LocalName == "TextBlock" &&
            (string?)element.Attribute("Text") ==
                "{Binding ProductionVisualSerial}");
        Assert.NotNull(visual);
        Assert.Equal("Wrap", (string?)visual.Attribute("TextWrapping"));
        Assert.Equal("None", (string?)visual.Attribute("TextTrimming"));
    }

    [Fact]
    public void CaseCompletionProjectsApplicationVerifiedPeriodicsWithoutNewUsbRead()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var service = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "RealTestWorkbenchService.Project.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var callback = run.IndexOf("progress = await projectScope.ExecuteOrderedCasesAsync(",
            StringComparison.Ordinal);
        var complete = run.IndexOf("if (assessment.Continuation == InspectionCaseContinuation.Stop)",
            callback, StringComparison.Ordinal);
        var finish = run.IndexOf("ct);\n            _productionCaseProgress = progress;", complete,
            StringComparison.Ordinal);
        Assert.True(callback >= 0 && complete > callback && finish > complete);
        var projection = run[complete..finish];
        Assert.Contains("projectScope.PeriodicTasks", projection);
        Assert.Contains("projectScope.LastCaseStoppedPeriodic", projection);
        Assert.DoesNotContain("_hardware.ReadMcuBroadcastAsync(ct)", projection);
        Assert.DoesNotContain("projectScope.Actions.CheckHealthAsync(ct)", projection);

        var validated = service.IndexOf("var result = await _owner.ExecuteAsync(",
            StringComparison.Ordinal);
        var health = service.IndexOf("await Actions.CheckHealthAsync(ct);",
            validated, StringComparison.Ordinal);
        var ledger = service.IndexOf("_assessmentLedger.Record(", health,
            StringComparison.Ordinal);
        Assert.True(validated >= 0 && health > validated && ledger > health,
            "The Application TEST executor, not WPF, must validate MCU periodic health before case results.");
    }

    [Fact]
    public void RepeatedBarcodeFromDifferentScannerMustNotInheritOldStart()
    {
        var scanner = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Scanner.cs"));
        var received = scanner.IndexOf(
            "private void OnCompleteBarcodeReceived(", StringComparison.Ordinal);
        var source = scanner.IndexOf(
            "previous.ScannerPort, observation.SourcePort", received,
            StringComparison.Ordinal);
        var generation = scanner.IndexOf(
            "previous.ScannerSourceGeneration !=", source, StringComparison.Ordinal);
        var invalidate = scanner.IndexOf(
            "收到新编号或扫码设备重新连接", generation,
            StringComparison.Ordinal);
        var reuse = scanner.IndexOf(
            "currentScan.ScannerPort, observation.SourcePort", invalidate,
            StringComparison.Ordinal);
        var sameGeneration = scanner.IndexOf(
            "currentScan.ScannerSourceGeneration ==", reuse, StringComparison.Ordinal);
        Assert.True(received >= 0 && source > received &&
            generation > source && invalidate > generation &&
            reuse > invalidate && sameGeneration > reuse,
            "Changing a verified scanner must rebind its barcode even when the ECU text is identical.");

    }

    [Fact]
    public void RepeatedPendingScanKeepsOnlyTheCurrentPhysicalLookup()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "OperatorContracts");
        var scanner = File.ReadAllText(Path.Combine(root,
            "AutomaticTestHomeViewModel.Scanner.cs"));
        var catalog = File.ReadAllText(Path.Combine(root,
            "AutomaticTestHomeViewModel.Catalog.cs"));
        var reuse = scanner.IndexOf("IsCurrentCatalogLookup(observation)",
            StringComparison.Ordinal);
        var start = scanner.IndexOf("_ = InspectCatalogBarcodeAsync(observation);",
            StringComparison.Ordinal);
        Assert.True(reuse >= 0 && start > reuse);
        Assert.Contains("_catalogLookupRevision == Interlocked.Read(ref _scanRevision)", catalog);
        Assert.Contains("pending.SourcePort, observation.SourcePort", catalog);
        Assert.Contains("_catalogLookupGeneration == _scanner.CurrentSourceGeneration(", catalog);
        Assert.Contains("ReferenceEquals(_catalogLookup, observation)", catalog);
    }

    [Fact]
    public void ProductionHidAndComUseTheSameVerifiedSourceAtStartAndScan()
    {
        var home = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var scanner = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Scanner.cs"));
        var catalog = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Catalog.cs"));
        var gate = home.IndexOf("public bool CanStartOperatorVerification =>",
            StringComparison.Ordinal);
        // Start is shared by the software button and pending physical KEY1.
        // Its provenance policy must not silently reject the USB HID reader
        // already accepted by both scan and project activation.
        Assert.True(gate >= 0);
        var end = home.IndexOf("private void InitializeOperatorExecution(",
            gate, StringComparison.Ordinal);
        Assert.True(end > gate);
        var condition = home[gate..end];
        Assert.Contains("ProductionScanSourcePolicy.IsSelectedPhysicalSource(", condition);
        Assert.Contains("_scanner.ConnectedHidPath, _scanner.IsHidConnected", condition);
        Assert.DoesNotContain("ProductionScanSourcePolicy.IsSelectedCom(", condition);
        Assert.Contains("ProductionScanSourcePolicy.IsSelectedPhysicalSource(", scanner);
        Assert.Contains("ProductionScanSourcePolicy.IsSelectedPhysicalSource(", catalog);
    }

    [Fact]
    public void OperatorDisplaysFailureCauseAndSafeDispositionAtTheStation()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeView.xaml");
        var view = XDocument.Load(path).ToString();

        Assert.Contains("ProductionTaskFailure", view);
        Assert.Contains("ShowProductionTaskFailure", view);
        Assert.Contains("HasProductionStopDetails", view);
        Assert.Contains("ProductionStopProgress", view);
        Assert.Contains("ProductionStopDisposition", view);
        Assert.Contains("ProductionTaskDescription", view);
    }

    [Fact]
    public void UnverifiedFixtureReleaseIsReportedAsCleanupFailureNotArchive()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        Assert.Contains("CaptureProductionStopPosition(InspectionStage.Cleanup)", run);
        Assert.Contains("AssessProductionTerminal(", run);
        var unknown = run.IndexOf("if (physicalCloseout.RecoveryPending)",
            StringComparison.Ordinal);
        var released = run.IndexOf("else if (fixtureReleaseComplete)",
            unknown, StringComparison.Ordinal);
        Assert.True(unknown >= 0 && released > unknown,
            "An unresolved fixture journal must override the success banner.");
    }

    [Fact]
    public void ProductionIndicatorQueueCannotWriteToReplacementUsbStation()
    {
        var ui = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.StationControls.cs"));
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.StationIndicators.cs"));
        var schedule = ui.IndexOf(
            "var epoch = _hardware.CurrentStationEpoch;", ui.IndexOf("private void ShowProductionLamp("),
            StringComparison.Ordinal);
        var queued = ui.IndexOf(
            "ApplyStationLampAsync(mask, reason, revision, epoch)",
            schedule, StringComparison.Ordinal);
        var request = ui.IndexOf(
            "expectedStationEpoch: expectedEpoch", queued, StringComparison.Ordinal);
        Assert.True(schedule >= 0 && queued > schedule && request > queued);
        var guard = hardware.IndexOf(
            "expectedStationEpoch > 0 && epoch != expectedStationEpoch",
            StringComparison.Ordinal);
        var probe = hardware.IndexOf("MainControllerCodec.GetLeds",
            guard, StringComparison.Ordinal);
        var write = hardware.IndexOf("MainControllerCodec.SetLeds",
            probe, StringComparison.Ordinal);
        Assert.True(guard >= 0 && probe > guard && write > probe,
            "A late LED indication must be rejected before any 0x1C write on a new controller.");
        Assert.Contains("expectedEpoch != _hardware.CurrentStationEpoch", ui);
    }

    [Fact]
    public void TestGrantNeverAssignsAReconnectedControllerAsItsOriginalEpoch()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.cs"));
        var actions = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ConfiguredStationActionPort.cs"));
        var method = hardware.IndexOf("public async Task AuthorizeTestRunAsync(",
            StringComparison.Ordinal);
        var grant = hardware.IndexOf("_link.AuthorizePhysicalTestRun(",
            method, StringComparison.Ordinal);
        Assert.True(method >= 0 && grant > method);
        var body = hardware[method..grant];
        var pinned = body.IndexOf("var requestedEpoch =", StringComparison.Ordinal);
        var wait = body.IndexOf("await _lifecycle.WaitAsync(ct)",
            pinned, StringComparison.Ordinal);
        var check = body.IndexOf("CurrentStationEpoch != requestedEpoch",
            wait, StringComparison.Ordinal);
        Assert.True(pinned >= 0 && wait > pinned && check > wait);

        var single = actions.IndexOf("public async Task AuthorizeAsync(",
            StringComparison.Ordinal);
        var project = actions.IndexOf("public async Task AuthorizeProjectAsync(",
            single, StringComparison.Ordinal);
        Assert.True(single >= 0 && project > single);
        foreach (var part in new[] { actions[single..project], actions[project..] })
        {
            Assert.Contains("var authorizedEpoch = _hardware.CurrentStationEpoch;", part);
            Assert.Contains("expectedStationEpoch: authorizedEpoch", part);
            Assert.Contains("_authorizedStationEpoch = authorizedEpoch;", part);
        }
    }

    [Fact]
    public void AllTrueTestOutputsRetainAuthorizedUsbEpoch()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.cs"));
        var actions = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ConfiguredStationActionPort.cs"));
        foreach (var name in new[] { "SendTestCanAsync(", "SendTestIgnAsync(" })
        {
            var method = hardware.IndexOf("public async Task " + name,
                StringComparison.Ordinal);
            var end = hardware.IndexOf("    }", method, StringComparison.Ordinal);
            Assert.True(method >= 0 && end > method);
            var body = hardware[method..end];
            Assert.Contains("expectedStationEpoch", body);
            Assert.Contains("CurrentStationEpoch != requestedEpoch", body);
            Assert.Contains("ReferenceEquals(_usb, session)", body);
        }
        var calls = System.Text.RegularExpressions.Regex.Matches(
            actions, @"_hardware\.SendTest(?:Can|Ign)Async\([\s\S]*?\);");
        Assert.Equal(8, calls.Count);
        Assert.All(calls.Cast<System.Text.RegularExpressions.Match>(),
            call => Assert.Contains(
                "expectedStationEpoch: _authorizedStationEpoch", call.Value));
    }

    [Fact]
    public void ManualActuationUsesUsbEpochAtRequestTime()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.cs"));
        foreach (var signature in new[]
        {
            "SendManualLedAsync(", "SendManualClampAsync(",
            "SendManualIgnAsync("
        })
        {
            var begin = hardware.IndexOf("public async Task " + signature,
                StringComparison.Ordinal);
            var end = hardware.IndexOf("    }", begin, StringComparison.Ordinal);
            Assert.True(begin >= 0 && end > begin);
            var body = hardware[begin..end];
            Assert.Contains("var requestedEpoch = CurrentStationEpoch;", body);
            Assert.Contains("CurrentStationEpoch != requestedEpoch", body);
            Assert.Contains("ReferenceEquals(_usb, session)", body);
        }
    }

    [Fact]
    public void InspectionReceiptRetainsOriginalUsbDeviceIdentityAfterReconnect()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var start = run.IndexOf(
            "var runDeviceIdentity = _hardware.ConnectedDeviceIdentity",
            StringComparison.Ordinal);
        var receipt = run.IndexOf(
            "RealOperatorRunReceipt CurrentReceipt() =>",
            StringComparison.Ordinal);
        var recorded = run.IndexOf(
            "frozen.FirmwareSha256, runDeviceIdentity,",
            receipt, StringComparison.Ordinal);
        Assert.True(start >= 0 && receipt > start && recorded > receipt,
            "USB reconnect must not rewrite the parent receipt's original controller.");
    }

    [Fact]
    public void DestructiveFlashUsesOriginalControllerAndStreamedFirmwareHash()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.cs"));
        var station = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var begin = hardware.IndexOf(
            "public async Task<FlashExecutionResult> ProgramTestFlashAsync(",
            StringComparison.Ordinal);
        var end = hardware.IndexOf("public async Task DisconnectAsync(",
            begin, StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin);
        var body = hardware[begin..end];
        var pinned = body.IndexOf("var requestedEpoch =", StringComparison.Ordinal);
        var acquisition = body.IndexOf("await _lifecycle.WaitAsync(ct)", StringComparison.Ordinal);
        var status = body.IndexOf("StationBroadcastProtocol.Status", acquisition,
            StringComparison.Ordinal);
        var firmware = body.IndexOf("SHA256.HashDataAsync(firmware, ct)",
            status, StringComparison.Ordinal);
        var flash = body.IndexOf("await workflow.ExecuteAsync(", firmware,
            StringComparison.Ordinal);
        var postRead = body.IndexOf("CurrentStationEpoch != requestedEpoch",
            flash, StringComparison.Ordinal);
        Assert.True(pinned >= 0 && acquisition > pinned && status > acquisition &&
            firmware > status && flash > firmware && postRead > flash,
            "FLASH must pin the original controller before physical erase and verify the same session afterward.");
        Assert.DoesNotContain("File.ReadAllBytes(job.FirmwarePath)", body);
        Assert.Contains("flashLink?.RevokeFlashJob(permit)", body);
        Assert.Contains("expectedStationEpoch: expectedStationEpoch", station);
    }

    [Fact]
    public void FixtureAndIgnWritesCannotBeRetargetedAcrossUsbReconnect()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.cs"));
        var application = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));

        string PhysicalMethod(string signature, string next)
        {
            var begin = hardware.IndexOf(signature, StringComparison.Ordinal);
            var end = hardware.IndexOf(next, begin, StringComparison.Ordinal);
            Assert.True(begin >= 0 && end > begin);
            return hardware[begin..end];
        }

        var grant = PhysicalMethod("public async Task AuthorizeStationFixtureRunAsync(",
            "public async Task RevokeStationFixtureRunAsync(");
        var revoke = PhysicalMethod("public async Task RevokeStationFixtureRunAsync(",
            "public async Task<byte> SendStationFixtureAsync(");
        var clamp = PhysicalMethod("public async Task<byte> SendStationFixtureAsync(",
            "public async Task<bool> SendStationIgnAsync(");
        var ign = PhysicalMethod("public async Task<bool> SendStationIgnAsync(",
            "public async Task SendManualIgnAsync(");

        Assert.Contains("CurrentStationEpoch != requestedEpoch", grant);
        Assert.Contains("CurrentStationEpoch != requestedEpoch", revoke);
        foreach (var method in new[] { clamp, ign })
        {
            var write = method.IndexOf("await session.RequestAsync(MainControllerCodec.Set",
                StringComparison.Ordinal);
            var read = method.IndexOf("await session.RequestAsync(MainControllerCodec.Get",
                write, StringComparison.Ordinal);
            var guard = method.IndexOf("ReferenceEquals(_usb, session)",
                write, StringComparison.Ordinal);
            var postRead = method.IndexOf("ReferenceEquals(_usb, session)",
                read, StringComparison.Ordinal);
            Assert.True(write >= 0 && read > write &&
                guard > write && guard < read && postRead > read,
                "A replaced USB device must not accept a queued clamp or IGN command or a stale GPIO readback.");
        }
        Assert.Contains("expectedStationEpoch: expectedEpoch", application);
        Assert.Contains("RevokeFixtureScopeAsync(hardware, frozen, expectedEpoch)", application);
    }

    [Fact]
    public void NewDutPreflightChecksOriginalUsbAndPreviousFixtureBeforeAnyActuation()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var station = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var boundary = run.IndexOf("await WaitAtPauseBoundaryAsync(\"夹具动作前\"",
            StringComparison.Ordinal);
        var idle = run.IndexOf(
            "ProductionStationExecutionService.VerifyStationIdleBeforeStartAsync(",
            boundary, StringComparison.Ordinal);
        var physical = run.IndexOf(
            "stationOperationsMayHaveStarted = true;",
            boundary, StringComparison.Ordinal);
        var authorize = run.IndexOf(
            "ProductionStationExecutionService.StartStationOutputsAsync(",
            physical, StringComparison.Ordinal);
        Assert.True(boundary >= 0 && idle > boundary && physical > idle &&
            authorize > physical, "Idle checks must fail before any fixture/IGN grant.");

        var enter = station.IndexOf("public static async Task VerifyStationIdleBeforeStartAsync(",
            StringComparison.Ordinal);
        var exit = station.IndexOf("public static async Task AuthorizeFixtureScopeAsync(",
            enter, StringComparison.Ordinal);
        Assert.True(enter >= 0 && exit > enter);
        var body = station[enter..exit];
        var pending = body.IndexOf("StationActuationRecoveryStore.ReadPending(",
            StringComparison.Ordinal);
        var periodic = body.IndexOf("ReadVerifiedPeriodicCloseoutAsync(",
            pending, StringComparison.Ordinal);
        var clamp = body.IndexOf("await hardware.ReadClampLevelsAsync(",
            periodic, StringComparison.Ordinal);
        var ign = body.IndexOf("await hardware.ReadIgnLevelAsync(",
            clamp, StringComparison.Ordinal);
        var recheck = body.LastIndexOf("StationActuationRecoveryStore.ReadPending(",
            StringComparison.Ordinal);
        Assert.True(pending >= 0 && periodic > pending && clamp > periodic &&
            ign > clamp && recheck > ign,
            "Station must read actual STOP/GPIO/IGN and recheck recovery marker before new DUT.");
        Assert.Contains("hardware.RequireFrozenEcuCanSession(", body);
        Assert.Contains("if (formalProduction || fixturePlan.Press.Count > 0)", body);
    }

    [Fact]
    public void ApplicationOwnsDurableClampIntentAndEarlyBootCanReadiness()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var application = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));

        var preflight = run.IndexOf("ProductionPreparationService.VerifyStationStartAsync(",
            StringComparison.Ordinal);
        var startup = run.IndexOf("ProductionStationExecutionService.StartStationOutputsAsync(",
            StringComparison.Ordinal);
        var grant = application.IndexOf("await AuthorizeFixtureScopeAsync(",
            StringComparison.Ordinal);
        var press = application.IndexOf("await PressFixtureWithRecoveryAsync(",
            grant, StringComparison.Ordinal);
        var ignition = application.IndexOf("return await EstablishEcuResponseAfterIgnAsync(",
            press, StringComparison.Ordinal);
        Assert.True(preflight >= 0 && startup > preflight &&
            grant >= 0 && press > grant && ignition > press);
        Assert.DoesNotContain("_hardware.SendStationFixtureAsync(", run);
        Assert.DoesNotContain("fixtureCanFeedback.WaitAsync(", run);

        var recovery = application.IndexOf("StationActuationRecoveryStore.Begin(",
            StringComparison.Ordinal);
        var gpioWrite = application.IndexOf("await hardware.SendStationFixtureAsync(",
            StringComparison.Ordinal);
        Assert.True(recovery >= 0 && gpioWrite > recovery,
            "Durable fixture UNKNOWN must precede first energized GPIO output.");

        var ignWrite = application.IndexOf("await hardware.SendStationIgnAsync(",
            StringComparison.Ordinal);
        var arm = application.IndexOf(
            "immediatelyBeforeDispatch: feedback.ArmAfterPress", ignWrite,
            StringComparison.Ordinal);
        var observed = application.IndexOf("await feedback.WaitAsync(",
            StringComparison.Ordinal);
        Assert.True(ignWrite >= 0 && arm > ignWrite && observed > arm,
            "The ECU startup CAN listener must arm under the actual IGN USB dispatch.");

        var transport = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.cs"));
        var transportGrant = transport.IndexOf(
            "_link.AuthorizeStationIgnChange(runFingerprint, on);",
            StringComparison.Ordinal);
        var dispatch = transport.IndexOf("immediatelyBeforeDispatch?.Invoke();",
            transportGrant, StringComparison.Ordinal);
        var usbWrite = transport.IndexOf(
            "await session.RequestAsync(MainControllerCodec.SetIgn,",
            dispatch, StringComparison.Ordinal);
        Assert.True(transportGrant >= 0 && dispatch > transportGrant &&
            usbWrite > dispatch,
            "Only a validated IGN write can arm first-frame feedback; earlier CAN is not ignition evidence.");
    }

    [Fact]
    public void FailedPeriodicStopCannotSkipIgnOffOrFixtureReleaseAttempt()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var first = run.IndexOf(
            "TryStopPeriodicForCloseoutAsync(", StringComparison.Ordinal);
        var failed = run.IndexOf("periodicCloseout.FailureReason",
            first, StringComparison.Ordinal);
        var physical = run.IndexOf("CloseStationPhysicalOutputsAsync(",
            failed, StringComparison.Ordinal);
        var application = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var ignition = application.IndexOf("await RequestIgnOffForCleanupAsync(",
            StringComparison.Ordinal);
        var releaseGate = application.IndexOf("PeriodicAllowsFixtureRelease(",
            ignition, StringComparison.Ordinal);
        var release = application.IndexOf("await ReleaseFixtureWithEvidenceAsync(",
            releaseGate, StringComparison.Ordinal);
        Assert.True(first >= 0 && failed > first && physical > failed &&
            ignition >= 0 && releaseGate > ignition && release > releaseGate,
            "IGN OFF must still be attempted; unconfirmed 0x52/0x53 must block fixture release.");
        Assert.Contains("ReadVerifiedPeriodicCloseoutAsync(", run);
        Assert.Contains("AssessProductionTerminal(", run);
    }

    [Fact]
    public void RedStopPinsOriginalUsbAndRequiresRealMcuStoppedBeforeReset()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.StationControls.cs"));
        var onStop = source.IndexOf("private void RequestEmergencyStop(",
            StringComparison.Ordinal);
        var pin = source.IndexOf(
            "var stopEpoch = _hardware.CurrentStationEpoch;", onStop,
            StringComparison.Ordinal);
        var dispatch = source.IndexOf(
            "StopMcuBroadcastOnEmergencyAsync(stopEpoch)", pin,
            StringComparison.Ordinal);
        Assert.True(onStop >= 0 && pin > onStop && dispatch > pin);
        var stopMethod = source.IndexOf(
            "private async Task StopMcuBroadcastOnEmergencyAsync(long requestedEpoch)",
            StringComparison.Ordinal);
        Assert.True(stopMethod > dispatch);
        Assert.Contains("expectedStationEpoch: requestedEpoch",
            source[stopMethod..]);

        var reset = source.IndexOf("private async Task ResetEmergencyStopAsync(",
            StringComparison.Ordinal);
        var epoch = source.IndexOf("var resetEpoch = _hardware.CurrentStationEpoch;",
            reset, StringComparison.Ordinal);
        var pending = source.IndexOf(
            "StationActuationRecoveryStore.ReadPending()", epoch,
            StringComparison.Ordinal);
        var realMcu = source.IndexOf("await _hardware.ReadMcuBroadcastAsync()",
            pending, StringComparison.Ordinal);
        var requireStop = source.IndexOf("if (periodic.Running)",
            realMcu, StringComparison.Ordinal);
        var fixture = source.IndexOf("await _hardware.ReadClampLevelsAsync()",
            requireStop, StringComparison.Ordinal);
        var ign = source.IndexOf("await _hardware.ReadIgnLevelAsync()",
            fixture, StringComparison.Ordinal);
        var unlock = source.IndexOf("_emergencyStopLatched = false;",
            ign, StringComparison.Ordinal);
        Assert.True(reset >= 0 && epoch > reset && pending > epoch &&
            realMcu > pending && requireStop > realMcu &&
            fixture > requireStop && ign > fixture && unlock > ign,
            "Red STOP cannot be reset until this exact USB session reports MCU STOPPED, fixture released and IGN OFF.");
        Assert.Contains("RequireResetSession();", source[reset..unlock]);
        Assert.Contains(
            "if (_isProductionWorkspace() || _hardware.HasV02GpioContract)",
            source[reset..unlock]);
    }

    [Fact]
    public void StationStopAllCannotWriteToAReplacementController()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.McuBroadcast.cs"));
        var method = hardware.IndexOf(
            "public async Task<McuBroadcastSnapshot> StopMcuBroadcastAllAsync(",
            StringComparison.Ordinal);
        var end = hardware.IndexOf("StopMcuBroadcastOneAsync(",
            method, StringComparison.Ordinal);
        Assert.True(method >= 0 && end > method);
        var stop = hardware[method..end];
        var captured = stop.IndexOf("var requestedEpoch =", StringComparison.Ordinal);
        var lifecycle = stop.IndexOf("await _lifecycle.WaitAsync(ct)",
            StringComparison.Ordinal);
        Assert.True(captured >= 0 && lifecycle > captured,
            "Both manual and TEST stop must pin the USB before awaiting the lock.");
        var epoch = stop.IndexOf("CurrentStationEpoch != requestedEpoch",
            lifecycle, StringComparison.Ordinal);
        var dispatch = stop.IndexOf(
            "await _usb.RequestAsync(StationBroadcastProtocol.Stop,",
            StringComparison.Ordinal);
        var ack = stop.IndexOf(
            "var result = await ReadMcuBroadcastLockedAsync(ct)",
            dispatch, StringComparison.Ordinal);
        var postEpoch = stop.IndexOf("CurrentStationEpoch != requestedEpoch",
            ack, StringComparison.Ordinal);
        Assert.True(lifecycle >= 0 && epoch > lifecycle &&
            dispatch > epoch && ack > dispatch && postEpoch > ack,
            "STOP 0x52 and STATUS 0x53 must remain bound to the original USB epoch.");

        var station = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var stationStop = station.IndexOf(
            "public static async Task<StationPeriodicCloseout> TryStopPeriodicForCloseoutAsync(",
            StringComparison.Ordinal);
        var next = station.IndexOf("RequireProductionPeriodicStopped(",
            stationStop, StringComparison.Ordinal);
        Assert.True(stationStop >= 0 && next > stationStop);
        var body = station[stationStop..next];
        Assert.Contains("expectedStationEpoch: expectedEpoch", body);
        Assert.Equal(2, body.Split("hardware.RequireFrozenEcuCanSession(",
            StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void PeriodicSetupIsPinnedBeforeConfigurationAndAfterMcuReadback()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.McuBroadcast.cs"));
        var actions = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ConfiguredStationActionPort.cs"));
        var start = hardware.IndexOf(
            "private async Task<McuBroadcastSnapshot> UpsertMcuBroadcastCoreAsync(",
            StringComparison.Ordinal);
        var finish = hardware.IndexOf(
            "StopMcuBroadcastAllAsync(", start, StringComparison.Ordinal);
        Assert.True(start >= 0 && finish > start);
        var body = hardware[start..finish];
        var epoch = body.IndexOf("var requestedEpoch =", StringComparison.Ordinal);
        var lockWait = body.IndexOf("await _lifecycle.WaitAsync(ct)", StringComparison.Ordinal);
        var initialGuard = body.IndexOf("RequireOriginalSession();",
            lockWait, StringComparison.Ordinal);
        var status = body.IndexOf("var before = await ReadMcuBroadcastLockedAsync(ct)",
            initialGuard, StringComparison.Ordinal);
        var beforeSet = body.IndexOf("StationBroadcastProtocol.SetTable",
            status, StringComparison.Ordinal);
        var beforeStart = body.IndexOf("StationBroadcastProtocol.Start",
            beforeSet, StringComparison.Ordinal);
        var finalStatus = body.IndexOf("var actual = await ReadMcuBroadcastLockedAsync(ct)",
            beforeStart, StringComparison.Ordinal);
        var lastGuard = body.IndexOf("RequireOriginalSession();",
            finalStatus, StringComparison.Ordinal);
        Assert.True(epoch >= 0 && lockWait > epoch && initialGuard > lockWait &&
            status > initialGuard && beforeSet > status &&
            beforeStart > beforeSet && finalStatus > beforeStart &&
            lastGuard > finalStatus);
        Assert.Contains("expectedStationEpoch: _authorizedStationEpoch", actions);
        Assert.Contains("UpsertMcuBroadcastAsync(frame, period,", actions);
    }

    [Fact]
    public void AuthoredTestPeriodicStopsCannotRetargetAReconnectedController()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.McuBroadcast.cs"));
        var actions = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ConfiguredStationActionPort.cs"));
        Assert.Contains("expectedStationEpoch: _authorizedStationEpoch", actions);
        var method = hardware.IndexOf("private async Task<McuBroadcastSnapshot> StopMcuBroadcastOneCoreAsync(",
            StringComparison.Ordinal);
        var next = hardware.IndexOf("ScheduleTimedMcuBroadcastStop(", method,
            StringComparison.Ordinal);
        Assert.True(method >= 0 && next > method);
        var body = hardware[method..next];
        Assert.Contains("void RequireOriginalSession()", body);
        Assert.Contains("expectedStationEpoch", body);
        Assert.Contains("RequireOriginalSession();", body);
        Assert.Contains("StationBroadcastProtocol.SetTable", body);
        Assert.Contains("StationBroadcastProtocol.Start", body);
        Assert.Contains("StationBroadcastProtocol.Stop", body);
        var afterStatus = body.LastIndexOf("RequireOriginalSession();",
            StringComparison.Ordinal);
        var status = body.IndexOf("var actual = await ReadMcuBroadcastLockedAsync(ct)",
            StringComparison.Ordinal);
        Assert.True(afterStatus > status,
            "Per-ID stop must reject a newly reconnected controller even after 0x53.");
    }

    [Fact]
    public void DelayedCanStopDoesNotRetargetReplacementUsbController()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "HardwareConnectionService.McuBroadcast.cs"));
        var start = source.IndexOf(
            "private async Task<bool> StopMcuBroadcastOneTimedAsync(",
            StringComparison.Ordinal);
        Assert.True(start >= 0);
        var stop = source[start..];
        var read = stop.IndexOf(
            "var before = await ReadMcuBroadcastLockedAsync(ct)",
            StringComparison.Ordinal);
        var guard = stop.IndexOf("RequireOriginalSession();",
            read, StringComparison.Ordinal);
        var firstWrite = stop.IndexOf(
            "_link.AuthorizeOneBroadcastStop();",
            guard, StringComparison.Ordinal);
        var secondWrite = stop.IndexOf(
            "_link.AuthorizeOneBroadcastReduction(payload);",
            guard, StringComparison.Ordinal);
        var restart = stop.IndexOf(
            "_link.AuthorizeOneBroadcastResume();",
            secondWrite, StringComparison.Ordinal);
        var resultRead = stop.IndexOf(
            "var actual = await ReadMcuBroadcastLockedAsync(ct)",
            restart, StringComparison.Ordinal);
        var afterResult = stop.IndexOf("RequireOriginalSession();",
            resultRead, StringComparison.Ordinal);
        Assert.True(read >= 0 && guard > read && firstWrite > guard &&
            secondWrite > guard && restart > secondWrite &&
            resultRead > restart && afterResult > resultRead,
            "A late timed STOP must not complete or modify a newly reconnected MCU.");
    }

    [Fact]
    public void EngineeringTestScopeClosureCannotMasqueradeAsMcuPeriodicStop()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var status = run.IndexOf("ReadVerifiedPeriodicCloseoutAsync(",
            StringComparison.Ordinal);
        var stopped = run.IndexOf("periodicSessionClosed = !boardAfter.Running;",
            status, StringComparison.Ordinal);
        var cleanup = run.IndexOf("TryStopPeriodicForCloseoutAsync(",
            stopped, StringComparison.Ordinal);
        Assert.True(status >= 0 && stopped > status && cleanup > stopped,
            "Engineering TEST completion cannot hide a still-running MCU sender from interruption cleanup.");
    }

    [Fact]
    public void FrozenMcuStatusMustBeVerifiedBeforeAndAfterAwaitingUsb()
    {
        var application = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var method = application.IndexOf("ReadVerifiedPeriodicCloseoutAsync(",
            StringComparison.Ordinal);
        var end = application.IndexOf("CloseStationPhysicalOutputsAsync(",
            method, StringComparison.Ordinal);
        Assert.True(method >= 0 && end > method);
        var contract = application[method..end];
        var before = contract.IndexOf("hardware.RequireFrozenEcuCanSession(",
            StringComparison.Ordinal);
        var read = contract.IndexOf("await hardware.ReadMcuBroadcastAsync(ct);",
            StringComparison.Ordinal);
        var after = contract.IndexOf("hardware.RequireFrozenEcuCanSession(",
            read, StringComparison.Ordinal);
        var requireStopped = contract.IndexOf("RequireProductionPeriodicStopped(",
            after, StringComparison.Ordinal);
        Assert.True(before >= 0 && read > before && after > read &&
            requireStopped > after,
            "An MCU STOPPED result from a replaced USB controller cannot qualify this DUT.");
    }

    [Fact]
    public void PhysicalStationServiceDoesNotDependOnWpfOrProductionExe()
    {
        var station = typeof(AutoTest.Application.Production.ProductionStationExecutionService);
        Assert.Equal("AutoTest.Application", station.Assembly.GetName().Name);
        var file = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        Assert.Contains("namespace AutoTest.Application.Production;", file);
        Assert.DoesNotContain("using System.Windows", file);
        Assert.DoesNotContain("AutoTest.Production", file);
        Assert.DoesNotContain("AutoTest.Desktop.Shell", file);
        Assert.Contains("StationActuationRecoveryStore.Begin(", file);
        Assert.Contains("hardware.SendStationFixtureAsync(", file);
        Assert.Contains("hardware.SendStationIgnAsync(", file);
        Assert.Contains("hardware.ProgramTestFlashAsync(", file);
    }

    [Fact]
    public void ClampRecoveryRecordCannotBeClearedOnStalePostReadUsbEpoch()
    {
        var physical = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var method = physical.IndexOf("public static async Task ConfirmNormalFixtureReleaseAsync(",
            StringComparison.Ordinal);
        var read = physical.IndexOf("var confirmedBits = await hardware.ReadClampLevelsAsync();",
            method, StringComparison.Ordinal);
        var epoch = physical.IndexOf("hardware.CurrentStationEpoch != expectedEpoch",
            read, StringComparison.Ordinal);
        var clear = physical.IndexOf("StationActuationRecoveryStore.CompleteNormalRelease(",
            read, StringComparison.Ordinal);
        Assert.True(method >= 0 && read > method && epoch > read && clear > epoch,
            "A fresh controller session check must happen AFTER the actual GPIO read and BEFORE clearing recovery.");
    }

    [Fact]
    public void FailedUiReceiptSnapshotDoesNotPreventAuthorizedPhysicalCloseout()
    {
        var station = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var method = station.IndexOf("CloseStationPhysicalOutputsAsync(",
            StringComparison.Ordinal);
        var after = station.IndexOf("RequestIgnOffForCleanupAsync(",
            method, StringComparison.Ordinal);
        var release = station.IndexOf("ReleaseFixtureWithEvidenceAsync(",
            after, StringComparison.Ordinal);
        var revoke = station.IndexOf("RevokeFixtureScopeAsync(",
            release, StringComparison.Ordinal);
        Assert.True(method >= 0 && after > method &&
            release > after && revoke > release);
        var closeout = station[method..revoke];
        Assert.Contains("void ObserveCloseout(Action callback,", closeout);
        Assert.Contains("faults.Add(new(stage, description", closeout);
        Assert.Contains("() => ObserveCloseout(beforeIgnOff,", closeout);
        Assert.Contains("() => ObserveCloseout(onIgnOffAcknowledged,", closeout);
        Assert.Contains("ObserveCloseout(beforeFixtureRelease,", closeout);
        Assert.Contains("() => beforeClampRelease(action)", closeout);
        Assert.Contains("() => onClampReleaseAcknowledged(action, bits)", closeout);
    }

    [Fact]
    public void AllProductionPhysicalCloseoutWritesBelongToApplication()
    {
        var operatorRun = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var application = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        foreach (var action in new[]
                 {
                     "StartStationOutputsAsync(",
                     "TryStopPeriodicForCloseoutAsync(",
                     "CloseStationPhysicalOutputsAsync("
                 })
            Assert.Contains("ProductionStationExecutionService." + action, operatorRun);
        foreach (var action in new[]
                 {
                     "RevokeFixtureScopeAsync(", "RequestIgnOffForCleanupAsync(",
                     "ReleaseFixtureWithEvidenceAsync(",
                     "ConfirmNormalFixtureReleaseAsync("
                 })
        {
            Assert.Contains(action, application);
            Assert.DoesNotContain("ProductionStationExecutionService." + action, operatorRun);
        }
        Assert.Contains("public static async Task", application);
        Assert.DoesNotContain("await _hardware.StopMcuBroadcastAllAsync(", operatorRun);
        Assert.DoesNotContain("await _hardware.SendStationIgnAsync(", operatorRun);
        Assert.DoesNotContain("await _hardware.SendStationFixtureAsync(", operatorRun);
        Assert.DoesNotContain("StationActuationRecoveryStore.CompleteNormalRelease(", operatorRun);
        Assert.DoesNotContain("await _hardware.AuthorizeStationFixtureRunAsync(", operatorRun);
        Assert.DoesNotContain("await _hardware.RevokeStationFixtureRunAsync(", operatorRun);
        var granted = application.IndexOf("await hardware.AuthorizeStationFixtureRunAsync(",
            StringComparison.Ordinal);
        var recorded = application.IndexOf("onAuthorized();",
            granted, StringComparison.Ordinal);
        var postCheck = application.IndexOf("hardware.RequireFrozenEcuCanSession(",
            recorded, StringComparison.Ordinal);
        Assert.True(granted >= 0 && recorded > granted && postCheck > recorded,
            "An acknowledged authority must be recorded before checking the USB epoch again.");
    }

    [Fact]
    public void TerminalPassReportFollowsFinalPhysicalFixtureReleaseCheck()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var closeout = run.IndexOf(
            "ProductionStationExecutionService.CloseStationPhysicalOutputsAsync(",
            StringComparison.Ordinal);
        var publish = run.IndexOf("ProductionReceiptPublication.PublishAsync(",
            StringComparison.Ordinal);
        var publication = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionInspectionCapture.cs"));
        var report = publication.IndexOf("OperatorReceiptWriter.SaveHtml(root, finalReceipt)",
            StringComparison.Ordinal);
        var terminal = publication.IndexOf("capture.PackageAndCommitTerminalAsync(",
            StringComparison.Ordinal);
        Assert.True(closeout >= 0 && publish > closeout && report >= 0 && terminal > report,
            "A candidate PASS/FAIL must wait for the entire physical closeout.");
        var application = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionStationExecutionService.cs"));
        var revoke = application.IndexOf("await RevokeFixtureScopeAsync(",
            StringComparison.Ordinal);
        var recover = application.IndexOf("await ConfirmNormalFixtureReleaseAsync(",
            revoke, StringComparison.Ordinal);
        var returned = application.IndexOf("return new StationOutputCloseoutResult(",
            recover, StringComparison.Ordinal);
        Assert.True(revoke >= 0 && recover > revoke && returned > recover,
            "Application must certify GPIO recovery after revocation before return.");
        var releaseFailure = run.IndexOf(
            "夹具最终释放核对失败", StringComparison.Ordinal);
        Assert.InRange(releaseFailure, 0, publish - 1);
    }

    [Theory]
    [InlineData(257, 256)]
    [InlineData(64 * 1024 * 1024 + 1, 64 * 1024 * 1024)]
    public async Task RealWaveEvidenceFinalizerRejectsOversizedDiskSource(
        int fileSize, int maximum)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-real-wave-evidence-bound-" +
            Guid.NewGuid().ToString("N") + ".bin");
        try
        {
            using (var file = File.Create(path))
                file.SetLength(fileSize);
            var method = typeof(AutoTest.Desktop.Testing.RecordedRealRunEvidenceFinalizer)
                .GetMethod("ReadEvidenceBytesAsync",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            var task = (Task<byte[]>)method!.Invoke(
                null, [path, maximum, CancellationToken.None])!;
            await Assert.ThrowsAsync<InvalidDataException>(() => task);
            Assert.Equal(fileSize, new FileInfo(path).Length);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void InspectionArchiveChecksBoundedFrozenInputsBeforeStreamingAndWhileGrowing()
    {
        var archive = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionInspectionCapture.cs"));
        var method = archive.IndexOf("async Task AddAsync(string source, string entryName,",
            StringComparison.Ordinal);
        var check = archive.IndexOf("input.Length > initialMaximum",
            method, StringComparison.Ordinal);
        var creation = archive.IndexOf("zip.CreateEntry(", method,
            StringComparison.Ordinal);
        var read = archive.IndexOf("await input.ReadAsync(buffer, ct)",
            creation, StringComparison.Ordinal);
        var growth = archive.IndexOf("size + read > limit",
            read, StringComparison.Ordinal);
        Assert.True(method >= 0 && check > method && creation > check &&
            read > creation && growth > read,
            "A changed project source must not stream unbounded ZIP bytes before its SHA mismatch.");
        Assert.Contains("ProjectPathPolicy.MaximumResourceBytes(\"manifest\")", archive);
        Assert.Contains("ProjectPathPolicy.MaximumResourceBytes(asset.Kind)", archive);
        Assert.Contains("ProjectPathPolicy.MaximumResourceBytes(\"firmware\")", archive);
        Assert.Contains("maximumBytes: MaxStructuredReceiptBytes", archive);
    }

    [Fact]
    public void StopDuringZipPackagingCannotBecomeACommittedPass()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var archivePath = Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionInspectionCapture.cs");
        var archive = File.ReadAllText(archivePath);
        var zip = archive.IndexOf("_ = await PackageAsync(", StringComparison.Ordinal);
        var stop = archive.IndexOf("ct.ThrowIfCancellationRequested();",
            zip, StringComparison.Ordinal);
        var marker = archive.IndexOf("ProductionInspectionArchive.CommitTerminal(",
            stop, StringComparison.Ordinal);
        Assert.True(zip >= 0 && stop > zip && marker > stop,
            "STOP during ZIP packaging must be checked before the Application commits a terminal record.");
        Assert.Contains("ProductionReceiptPublication.PublishAsync(", run);
        Assert.Contains("capture.PackageAndCommitTerminalAsync(", archive);
        Assert.Contains("var stoppedBeforeCommit = error is OperationCanceledException", run);
        Assert.Contains("outcome = \"执行被取消，检测未完成\";", run);
        Assert.Contains("_productionVerdict = stoppedBeforeCommit", run);
    }

    [Fact]
    public void AmbiguousPostMarkerErrorPreservesEvidenceAndNeverPromotesPass()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var marker = run.IndexOf(".committed.json", StringComparison.Ordinal);
        var blocked = run.IndexOf("_productionVerdict = \"记录失败\";",
            marker, StringComparison.Ordinal);
        var nextSnapshot = run.IndexOf("Snapshot();",
            marker, StringComparison.Ordinal);
        Assert.True(marker >= 0 && blocked > marker && nextSnapshot > blocked);
        Assert.Contains("归档状态需要核查，本台不能放行", run);
        Assert.Contains("保留原始证据，禁止覆盖或放行", run);
    }

    [Fact]
    public void ProductionRawScanRoutingWaitsForStartupRestoreAndStopsAtShutdown()
    {
        var host = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "ProductionStationHost.cs"));
        Assert.Contains("canRouteBarcode:", host);
        Assert.Contains("_startupRestoreTask is { IsCompletedSuccessfully: true }",
            host);
        Assert.Contains("_started && !_closing", host);
        Assert.Contains("await activating.Task", host);
    }

    [Fact]
    public void InterruptionPresentationUsesRealRunModelProperties()
    {
        var type = typeof(AutomaticTestHomeViewModel);

        Assert.Equal(typeof(bool), type.GetProperty("HasProductionStopDetails")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopPosition")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopReason")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopProgress")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopDisposition")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionTaskFailure")?.PropertyType);
    }
    [Fact]
    public void InconclusiveCaseNeverInflatesCompletedProductionProgress()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var start = run.IndexOf("public int ProductionCompletedCaseCount =>", StringComparison.Ordinal);
        var end = run.IndexOf("public string ProductionCaseProgressLabel", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var completed = run[start..end];
        Assert.Contains("_productionCaseProgress?.CompletedCases", completed);
        Assert.DoesNotContain("Cases.Count(", completed);
        Assert.DoesNotContain("数据不足 · 未得结论", completed);
        Assert.Contains("InspectionCaseContinuation.ContinueAfterFunctionalFailure", run);
        Assert.Contains("assessment.Continuation == InspectionCaseContinuation.Stop", run);
        Assert.Contains("projectScope.CaseProgress", run);
        Assert.Contains("projectScope.ExecuteOrderedCasesAsync(", run);
        Assert.DoesNotContain("projectScope.ExecuteCaseAsync(", run);
        Assert.DoesNotContain("ledger.Record(", run);
    }

    [Fact]
    public void FormalBarcodeRuleIsCheckedBeforeClampIgnAndFlash()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var match = run.IndexOf("ProductionPreparationService.VerifyStationStartAsync(",
            StringComparison.Ordinal);
        var actuation = run.IndexOf("ProductionStationExecutionService.StartStationOutputsAsync(",
            StringComparison.Ordinal);
        var test = run.IndexOf("OpenProjectSessionAsync(", StringComparison.Ordinal);
        Assert.True(match >= 0 && actuation > match && test > actuation,
            "Same installed barcode structure must be checked before physical actuation.");
    }

    [Fact]
    public void OperatorReportAndParentJsonShareOnePhysicalCompletionInstant()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        Assert.Contains("DateTimeOffset? finalizedAt = null;", run);
        Assert.Contains("finalizedAt ?? DateTimeOffset.UtcNow", run);
        var freeze = run.IndexOf("finalizedAt = DateTimeOffset.UtcNow;",
            StringComparison.Ordinal);
        var publish = run.IndexOf("ProductionReceiptPublication.PublishAsync(",
            StringComparison.Ordinal);
        var publication = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionInspectionCapture.cs"));
        var html = publication.IndexOf("OperatorReceiptWriter.SaveHtml(root, finalReceipt)",
            StringComparison.Ordinal);
        var save = publication.IndexOf("capture.PackageAndCommitTerminalAsync(",
            StringComparison.Ordinal);
        Assert.True(freeze >= 0 && publish > freeze && html >= 0 && save > html,
            "HTML and JSON must not independently choose the physical end time.");
    }

    [Fact]
    public void FrozenExecutionPreflightBelongsToApplicationNotWpf()
    {
        var application = typeof(ProductionPreparationService).Assembly;
        Assert.Equal("AutoTest.Application", application.GetName().Name);
        var method = typeof(ProductionPreparationService)
            .GetMethod(nameof(ProductionPreparationService.VerifyFrozenStartAsync));
        Assert.NotNull(method);
        Assert.Equal(typeof(Task<AutomaticTestResourceSnapshot>),
            method!.ReturnType);
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        Assert.DoesNotContain("programs.Cases.Where((x, i)", run);
        Assert.Contains("ProductionPreparationService.VerifyStationStartAsync(", run);
    }

}
