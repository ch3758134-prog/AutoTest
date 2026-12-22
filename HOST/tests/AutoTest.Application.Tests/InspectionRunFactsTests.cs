using AutoTest.Application.Production;
using AutoTest.Contracts;
using AutoTest.Devices.Can;
using AutoTest.Testing.Authoring;
using AutoTest.Specialists.Flash;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Hardware;
using AutoTest.Records.Operator;
using AutoTest.Testing.Runtime;
using Xunit;

namespace AutoTest.Application.Tests;

public sealed class InspectionRunFactsTests
{
    [Fact]
    public async Task UnarmedPhysicalKeyObserverCannotBePromotedToLiveProductionStop()
    {
        await using var hardware = new HardwareConnectionService();
        using var keys = new ProductionPhysicalKeyGate(hardware,
            "MCU:KEY1", "MCU:KEY2", "MCU:KEY3", 1,
            (_, _) => { }, () => { }, () => { });
        // No fabricated key state and no mock USB connection: the GUI must
        // re-arm this observer before any station actuation.
        Assert.False(keys.IsReadyForRun);
        Assert.Throws<IOException>(() => keys.MarkRunAccepted());
        keys.Dispose();
        Assert.False(keys.IsReadyForRun);
    }

    [Theory]
    [InlineData("检测未完成", true)]
    [InlineData("生产检测 PASS", false)]
    public async Task IncompleteAttemptCanBeMarkedWithoutZipButPassNeedsDutFrames(
        string requestedOutcome, bool isIncomplete)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-no-false-production-release-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("HydEPB", root);
            var evidenceRoot = Path.Combine(root, "records");
            var started = DateTimeOffset.UtcNow;
            var id = Guid.NewGuid();
            await using var hardware = new HardwareConnectionService();
            await using var capture = new ProductionInspectionCapture(
                hardware, started, id, evidenceRoot);
            await capture.CloseAsync();
            var receipt = new RealOperatorRunReceipt(
                id, "PRODUCTION", started, started.AddSeconds(1),
                "ECU-NO-ARCHIVE", Guid.NewGuid(), "HID:test",
                project.ManifestPath, "unverified-preparation",
                "unverified-firmware", "unconnected", 0,
                "烧录未执行", [], requestedOutcome,
                "工位已中断，工程快照无法归档", [],
                0, 0, "HydEPB", "SOFTWARE_START");
            OperatorReceiptWriter.SaveJson(evidenceRoot, receipt);
            var html = OperatorReceiptWriter.SaveHtml(evidenceRoot, receipt);
            var parent = Path.Combine(
                ProductionInspectionArchive.FolderFor(started, evidenceRoot),
                id.ToString("N") + ".json");

            // This created ECU project has NO FLASH profile. ZIP sealing
            // cannot be complete. These are file-level admission tests,
            // not a simulated ECU, mock controller or a fake CAN result.
            Task<string?> Complete() => capture.PackageAndCommitTerminalAsync(
                requestedOutcome, parent, html,
                project.Definition, project.RootDirectory,
                project.ManifestPath, project.ManifestSha256,
                Array.Empty<(Guid RunId, string ReportFile)>(),
                Array.Empty<Guid>(), "unverified-preparation",
                "unverified-firmware",
                NativeFlashProfileStore.FullProfilePath(project.RootDirectory),
                "unverified-profile",
                InspectionOutputStorage.WaveEvidenceDirectory(evidenceRoot));
            var markerFile = Path.Combine(Path.GetDirectoryName(parent)!,
                id.ToString("N") + ".committed.json");
            var raw = Path.ChangeExtension(capture.ArchivePath, ".can.jsonl");

            if (isIncomplete)
            {
                var warning = await Complete();
                Assert.Contains("完整 ZIP 未能归档", warning);
                Assert.True(File.Exists(markerFile));
                Assert.True(File.Exists(raw));
                Assert.False(File.Exists(capture.ArchivePath));
                using var markerDocument = System.Text.Json.JsonDocument.Parse(
                    File.ReadAllBytes(markerFile));
                Assert.Equal(1, markerDocument.RootElement
                    .GetProperty("SchemaVersion").GetInt32());
                var history = Assert.Single(ProductionInspectionArchive.ReadHistory(
                    archiveRoot: evidenceRoot));
                Assert.Equal("未完成", history.Result);
                Assert.Null(history.EvidenceArchivePath);
            }
            else
            {
                var error = await Assert.ThrowsAsync<IOException>(Complete);
                Assert.Contains("没有实际收到任何 ECU CAN 帧", error.Message);
                Assert.False(File.Exists(markerFile));
                Assert.True(File.Exists(raw));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task OneFailingUsbStatusListenerCannotBlockAnotherObserver()
    {
        await using var hardware = new HardwareConnectionService();
        var receivedEpochs = new List<long>();
        hardware.ConnectionChanged += _ =>
            throw new InvalidOperationException("An unrelated UI listener failed");
        hardware.ConnectionChanged += epoch => receivedEpochs.Add(epoch);

        // Exercise the actual event dispatcher without injecting fake CAN,
        // pretending a USB device connected or changing the MCU protocol.
        var publish = typeof(HardwareConnectionService).GetMethod(
            "PublishConnectionChanged",
            System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(publish);
        publish!.Invoke(hardware, [0L]);
        Assert.Collection(receivedEpochs,
            epoch => Assert.Equal(0L, epoch));
    }

    [Fact]
    public async Task UsbEpochChangeTerminatesPendingPhysicalStartAndStopsAcceptedRun()
    {
        await using var hardware = new HardwareConnectionService();
        var type = typeof(ProductionPhysicalKeyGate);
        var binding = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance;
        var connectionChanged = type.GetMethod("OnConnectionChanged", binding);
        var startField = type.GetField("_start", binding);
        var acceptedField = type.GetField("_runAccepted", binding);
        Assert.NotNull(connectionChanged);
        Assert.NotNull(startField);
        Assert.NotNull(acceptedField);

        var requestedStops = 0;
        using var waiting = new ProductionPhysicalKeyGate(hardware,
            "MCU:KEY1", "MCU:KEY2", "MCU:KEY3", 1,
            (_, _) => requestedStops++, () => { }, () => { });
        connectionChanged!.Invoke(waiting, [0L]);
        var pending = (TaskCompletionSource<bool>)startField!.GetValue(waiting)!;
        Assert.True(pending.Task.IsFaulted);
        Assert.IsType<IOException>(pending.Task.Exception!.GetBaseException());
        Assert.Equal(0, requestedStops); // Never report an accepted run.

        using var running = new ProductionPhysicalKeyGate(hardware,
            "MCU:KEY1", "MCU:KEY2", "MCU:KEY3", 1,
            (_, _) => requestedStops++, () => { }, () => { });
        // Contract-level state transition without a fake MCU or CAN frame.
        acceptedField!.SetValue(running, true);
        connectionChanged.Invoke(running, [0L]);
        connectionChanged.Invoke(running, [0L]);
        Assert.Equal(1, requestedStops);
        Assert.Throws<IOException>(() => running.MarkRunAccepted());
    }

    [Theory]
    [InlineData(0, 64)]
    [InlineData(65, 64)]
    public async Task InspectionPackagerRejectsEmptyOrOversizedEvidenceBeforeAllocation(
        int length, int limit)
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-archive-bound-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var stream = new FileStream(path, FileMode.CreateNew))
                stream.SetLength(length);
            var method = typeof(ProductionInspectionCapture).GetMethod(
                "ReadBoundedEvidenceAsync",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            var task = (Task<byte[]>)method!.Invoke(null,
                [path, limit, CancellationToken.None])!;
            await Assert.ThrowsAsync<InvalidDataException>(() => task);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task InspectionPackagerReadsExactlyBoundedRawEvidence()
    {
        var path = Path.Combine(Path.GetTempPath(),
            "autotest-archive-raw-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(
                "{\"Facts\":[{\"Type\":\"WaveStop\",\"Evidence\":\"\"}]}");
            await File.WriteAllBytesAsync(path, bytes);
            var method = typeof(ProductionInspectionCapture).GetMethod(
                "ReadBoundedEvidenceAsync",
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static);
            Assert.NotNull(method);
            var task = (Task<byte[]>)method!.Invoke(null,
                [path, bytes.Length, CancellationToken.None])!;
            Assert.Equal(bytes, await task);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task MalformedCanIndicationsAreScopedToOneInspectionAndFrozenAtClose()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-can-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            // Counter-only file-level contract. No simulated ECU, CAN frames
            // or physical PASS result are created by this test.
            var source = new CounterOnlyCanEvidenceSource { CanMalformedIndications = 7 };
            await using var capture = new ProductionInspectionCapture(
                source, DateTimeOffset.UtcNow, Guid.NewGuid(), root);
            Assert.Equal(0, capture.Dropped);
            Assert.Equal(0, capture.MalformedIndications);
            source.CanMalformedIndications = 9;
            Assert.Equal(2, capture.Dropped);
            Assert.Equal(2, capture.MalformedIndications);
            await capture.CloseAsync();
            source.CanMalformedIndications = 10;
            Assert.Equal(2, capture.Dropped);
            Assert.Equal(2, capture.MalformedIndications);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private sealed class CounterOnlyCanEvidenceSource : ICanObservationSource
    {
        public event Action<CanObservation>? FrameObserved
        {
            add { }
            remove { }
        }
        public event Action<CanFrame>? FrameTransmitAcknowledged
        {
            add { }
            remove { }
        }
        public long CanIngressDropped => 0;
        public long CanSubscriptionDropped => 0;
        public long CanMalformedIndications { get; set; }
    }

    [Fact]
    public async Task CaptureCannotOverwriteAnExistingInspectionRawFile()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-capture-reservation-" + Guid.NewGuid().ToString("N"));
        var id = Guid.NewGuid();
        var started = DateTimeOffset.UtcNow;
        var folder = AutoTest.Records.Operator.ProductionInspectionArchive.FolderFor(started, root);
        Directory.CreateDirectory(folder);
        var raw = Path.Combine(folder, id.ToString("N") + ".can.jsonl");
        await File.WriteAllTextAsync(raw, "previous evidence");
        try
        {
            await using var hardware = new HardwareConnectionService();
            Assert.Throws<IOException>(() => new ProductionInspectionCapture(
                hardware, started, id, root));
            Assert.Equal("previous evidence", await File.ReadAllTextAsync(raw));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task CompletedCanCaptureCannotArchiveBytesAddedAfterTheCloseBoundary()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-can-seal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var work = new ProjectWorkspaceService();
            var project = await work.CreateAsync("ECU", root);
            var outputRoot = Path.Combine(root, "records");
            var started = DateTimeOffset.UtcNow;
            var id = Guid.NewGuid();
            await using var hardware = new HardwareConnectionService();
            await using var capture = new ProductionInspectionCapture(
                hardware, started, id, outputRoot);
            await capture.CloseAsync();
            var raw = Path.ChangeExtension(capture.ArchivePath, ".can.jsonl");
            Assert.True(File.Exists(raw));

            var incompleteReceipt = new RealOperatorRunReceipt(
                id, "PRODUCTION", started, started.AddSeconds(1),
                "ECU-NO-ARCHIVE", Guid.NewGuid(), "HID:test",
                project.ManifestPath, "unverified-preparation",
                "unverified-firmware", "unconnected", 0,
                "烧录未执行", [], "检测未完成",
                "CAN 证据被封口后修改", [], 0, 0, "HydEPB", "SOFTWARE_START");
            OperatorReceiptWriter.SaveJson(outputRoot, incompleteReceipt);
            var parentHtml = OperatorReceiptWriter.SaveHtml(outputRoot, incompleteReceipt);
            var parentJson = Path.Combine(
                ProductionInspectionArchive.FolderFor(started, outputRoot),
                id.ToString("N") + ".json");

            // This is disk-corruption evidence, NOT a simulated CAN/ECU
            // measurement. The closed capture had accepted zero rows.
            await File.AppendAllTextAsync(raw,
                "{\"Kind\":\"CAN_RX_OBSERVED\"}" + Environment.NewLine);
            var warning = await capture.PackageAndCommitTerminalAsync(
                    "检测未完成", parentJson, parentHtml, project.Definition,
                    project.RootDirectory, project.ManifestPath,
                    project.ManifestSha256,
                    Array.Empty<(Guid RunId, string ReportFile)>(),
                    Array.Empty<Guid>(), "not-a-run-fingerprint", "",
                    NativeFlashProfileStore.FullProfilePath(project.RootDirectory),
                    "not-a-flash-profile",
                    AutoTest.Records.Operator.InspectionOutputStorage
                        .WaveEvidenceDirectory(outputRoot));
            Assert.Contains("SHA", warning);
            Assert.True(File.Exists(Path.Combine(
                ProductionInspectionArchive.FolderFor(started, outputRoot),
                id.ToString("N") + ".committed.json")));
            Assert.True(File.Exists(raw));
            Assert.False(File.Exists(capture.ArchivePath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task EcuCanBitrateSelectionCannotInterleaveWithStationLifecycleOperation()
    {
        await using var hardware = new HardwareConnectionService();
        var lockField = typeof(HardwareConnectionService).GetField(
            "_lifecycle", System.Reflection.BindingFlags.NonPublic |
                          System.Reflection.BindingFlags.Instance);
        Assert.NotNull(lockField);
        var gate = Assert.IsType<SemaphoreSlim>(lockField!.GetValue(hardware));
        var before = hardware.RequestedEcuCanBitrateKbps;
        await gate.WaitAsync();
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                hardware.SelectRequestedEcuCanBitrate(250));
            Assert.Equal(before, hardware.RequestedEcuCanBitrateKbps);
        }
        finally { gate.Release(); }

        // Selection is allowed once the same physical operation lock is idle.
        // No device, controller readback or fabricated CAN traffic is used.
        hardware.SelectRequestedEcuCanBitrate(250);
        Assert.Equal(250, hardware.RequestedEcuCanBitrateKbps);
        Assert.False(hardware.IsEcuCanBitrateApplied);
    }

    [Fact]
    public async Task OptionalMcuStatusReadNeverQueuesBehindPhysicalStationOperation()
    {
        await using var hardware = new HardwareConnectionService();
        var field = typeof(HardwareConnectionService).GetField("_lifecycle",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance);
        var physicalGate = Assert.IsType<SemaphoreSlim>(field!.GetValue(hardware));
        await physicalGate.WaitAsync();
        try
        {
            // A deterministic lock-contention test with no USB device and
            // no fake status reply. Optional display work must yield the
            // lease immediately, not sit behind an active physical command.
            using var cancel = new CancellationTokenSource(
                TimeSpan.FromSeconds(2));
            var status = await hardware.TryReadMcuBroadcastForMonitorAsync(
                cancel.Token);
            Assert.Null(status);
            Assert.Equal(0, physicalGate.CurrentCount);
        }
        finally { physicalGate.Release(); }
    }

    [Fact]
    public async Task DisconnectedHardwareCannotSatisfyAFrozenStationEpoch()
    {
        await using var hardware = new HardwareConnectionService();
        Assert.Throws<IOException>(() => hardware.RequireFrozenEcuCanSession(
            1, 500, CancellationToken.None));
    }

    [Theory]
    [InlineData(true, true, 100, 100, true)]
    [InlineData(false, true, 100, 100, false)]
    [InlineData(true, false, 100, 100, false)]
    [InlineData(true, true, 99, 100, false)]
    [InlineData(true, true, 100, 99, false)]
    [InlineData(true, true, 101, 100, false)]
    public void FullCycleFlashNeedsCompleteTransportAndVerifiedAppState(
        bool reset, bool appSession, long acknowledged, long verified,
        bool accepted)
    {
        var physicalResult = new FlashExecutionResult(
            acknowledged, verified, reset, appSession, "真实烧录证据");
        if (accepted)
            Assert.Same(physicalResult,
                ProductionStationExecutionService.RequireVerifiedFlashResult(
                    physicalResult, 100));
        else
            Assert.Throws<InvalidDataException>(() =>
                ProductionStationExecutionService.RequireVerifiedFlashResult(
                    physicalResult, 100));
    }

    [Theory]
    [InlineData("FLASH_PROGRESS ACK=0 CHECKSUM_OK=0 TOTAL=100", 0, 0, 100)]
    [InlineData("FLASH_PROGRESS ACK=50 CHECKSUM_OK=0 TOTAL=100", 50, 0, 100)]
    [InlineData("FLASH_PROGRESS ACK=100 CHECKSUM_OK=100 TOTAL=100", 100, 100, 100)]
    public void FlashProgressUsesRealAcknowledgedAndVerifiedBytes(
        string line, long acknowledged, long verified, long total)
    {
        Assert.True(InspectionRunFacts.TryParseFlashProgress(line, out var progress));
        Assert.Equal(new FlashProgressSample(acknowledged, verified, total), progress);
    }

    [Theory]
    [InlineData("FLASH_PROGRESS ACK=10 CHECKSUM_OK=11 TOTAL=100")]
    [InlineData("FLASH_PROGRESS ACK=-1 CHECKSUM_OK=0 TOTAL=100")]
    [InlineData("FLASH_PROGRESS ACK=110 CHECKSUM_OK=50 TOTAL=100")]
    [InlineData("FLASH_PROGRESS ACK=10 CHECKSUM_OK=10 TOTAL=0")]
    [InlineData("FLASH_PROGRESS ACK=10 TOTAL=100")]
    [InlineData("FLASH_PROGRESS ACK=nope CHECKSUM_OK=0 TOTAL=100")]
    [InlineData("normal log entry")]
    public void FlashProgressCannotFabricateInvalidTransportEvidence(string line)
    {
        Assert.False(InspectionRunFacts.TryParseFlashProgress(line, out _));
    }

    [Theory]
    [InlineData(true, false, true, InspectionFunctionalResult.Passed)]
    [InlineData(true, true, true, InspectionFunctionalResult.Failed)]
    [InlineData(true, true, false, InspectionFunctionalResult.Failed)]
    [InlineData(true, false, false, InspectionFunctionalResult.NotJudged)]
    [InlineData(false, false, true, InspectionFunctionalResult.NotJudged)]
    public void CandidateDoesNotPromoteMissingEvidence(
        bool complete, bool failed, bool passed, InspectionFunctionalResult expected) =>
        Assert.Equal(expected, InspectionRunFacts.Interpret(complete, failed, passed));

    [Theory]
    [InlineData("PrepareGate", TestPhase.Prepare, RealStepStatus.Completed, false)]
    [InlineData("PrepareGate", TestPhase.Prepare, RealStepStatus.Timeout, true)]
    [InlineData("PrepareGate", TestPhase.Prepare, RealStepStatus.ConditionFalse, false)]
    [InlineData("AssertSignal", TestPhase.Test, RealStepStatus.InvalidData, false)]
    [InlineData("AssertSignal", TestPhase.Test, RealStepStatus.DeviceError, true)]
    [InlineData("AssertSignal", TestPhase.Test, RealStepStatus.Cancelled, true)]
    [InlineData("Ign", TestPhase.Cleanup, RealStepStatus.DeviceError, true)]
    [InlineData("Ign", TestPhase.Cleanup, RealStepStatus.Completed, false)]
    public void SuccessfulPreparationDoesNotBlockLaterFunctionalFailures(
        string type, TestPhase phase, RealStepStatus status, bool shouldBlock)
    {
        var fact = new RealStepFact(default, type, status, "", "", "",
            DateTimeOffset.UtcNow) { Phase = phase };
        Assert.Equal(shouldBlock, InspectionRunFacts.IsBlockingBoundaryFailure(fact));
    }

    [Fact]
    public void FunctionalFailureAfterSuccessfulPrepareKeepsRemainingCasesRunnable()
    {
        var ready = new RealStepFact(default, "PrepareGate",
            RealStepStatus.Completed, "", "", "", DateTimeOffset.UtcNow)
        {
            Phase = TestPhase.Prepare
        };
        var failed = new RealStepFact(default, "AssertSignal",
            RealStepStatus.ConditionFalse, "2.0 A", "1.2 A",
            "CAN 电流不符合判定范围", DateTimeOffset.UtcNow)
        {
            Phase = TestPhase.Test
        };
        var assessment = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, new[] { ready, failed }, "TEST_ASSERTION_FAILED");
        Assert.Equal(InspectionCaseContinuation.ContinueAfterFunctionalFailure,
            assessment.Continuation);
        Assert.Null(assessment.BlockingBoundaryFailure);
        Assert.Equal("功能判定失败", assessment.DisplayState);
    }


    [Theory]
    [InlineData("Expect")]
    [InlineData("WaitUntil")]
    [InlineData("AssertSignal")]
    [InlineData("WaveCompare")]
    [InlineData("WaveCheck")]
    public void ConclusivePredicateMismatchContinuesToNextProductionCase(
        string assertionType)
    {
        var mismatch = new RealStepFact(default, assertionType,
            RealStepStatus.ConditionFalse, "Pass", "Fail",
            "已观察到 ECU 不符合条件", DateTimeOffset.UtcNow)
        { Phase = TestPhase.Test };
        var assessed = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, [mismatch], "TEST_ASSERTION_FAILED");
        Assert.Equal(InspectionCaseContinuation.ContinueAfterFunctionalFailure,
            assessed.Continuation);
        Assert.Equal("功能判定失败", assessed.DisplayState);
        Assert.Same(mismatch, InspectionRunFacts.FirstProblematicStep([mismatch]));
    }

    [Fact]
    public void FalseSwitchBranchIsNotAFunctionalAssertion()
    {
        var branch = new RealStepFact(default, "Switch",
            RealStepStatus.ConditionFalse, "", "", "没有匹配分支",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        Assert.False(InspectionRunFacts.IsAssertionMismatch(branch));
        var assessed = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, [branch], "TEST_ASSERTION_FAILED");
        Assert.Equal(InspectionCaseContinuation.Stop, assessed.Continuation);
        Assert.Null(InspectionRunFacts.FirstProblematicStep([branch]));
    }

    [Theory]
    [InlineData(RealStepStatus.NoData)]
    [InlineData(RealStepStatus.InvalidData)]
    [InlineData(RealStepStatus.Timeout)]
    public void UnreliableTestDataStopsEvenAfterARealFunctionalMismatch(
        RealStepStatus unverified)
    {
        var mismatch = new RealStepFact(default, "AssertSignal",
            RealStepStatus.ConditionFalse, "1", "0", "",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var missing = new RealStepFact(default, "WaveCheck",
            unverified, "Pass", "", "证据不足",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var assessment = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, [mismatch, missing], "TEST_ASSERTION_FAILED");
        Assert.Equal(InspectionCaseContinuation.Stop, assessment.Continuation);
        Assert.Equal("数据不足 · 未得结论", assessment.DisplayState);
    }

    [Fact]
    public void ClaimedPassCannotHideAFailedPhysicalAssertion()
    {
        var mismatch = new RealStepFact(default, "Expect",
            RealStepStatus.ConditionFalse, "PASS", "FAIL", "",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var assessed = InspectionRunFacts.AssessCase(
            RealTestVerdict.Passed, [mismatch], null);
        Assert.Equal(InspectionCaseContinuation.Stop, assessed.Continuation);
        Assert.Equal("执行异常", assessed.DisplayState);
    }

    [Theory]
    [InlineData(TestPhase.Prepare, RealStepStatus.Timeout)]
    [InlineData(TestPhase.Cleanup, RealStepStatus.DeviceError)]
    public void BoundaryFailuresStopTheSharedProductionSequence(
        TestPhase phase, RealStepStatus state)
    {
        var failed = new RealStepFact(default, "Ign", state,
            "", "", "", DateTimeOffset.UtcNow) { Phase = phase };
        var assessment = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, new[] { failed }, null);
        Assert.Equal(InspectionCaseContinuation.Stop, assessment.Continuation);
        Assert.Same(failed, assessment.BlockingBoundaryFailure);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("TEST_EXECUTION_ERROR")]
    [InlineData("TEST_ACTION_EVIDENCE_INCOMPLETE")]
    [InlineData("TEST_NO_CONCLUSIVE_ECU_VERDICT")]
    public void FailedVerdictWithNonAssertionReasonCannotContinue(string? reason)
    {
        var signal = new RealStepFact(default, "AssertSignal",
            RealStepStatus.InvalidData, "", "", "", DateTimeOffset.UtcNow)
        {
            Phase = TestPhase.Test
        };
        var assessment = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, new[] { signal }, reason);
        Assert.Equal(InspectionCaseContinuation.Stop, assessment.Continuation);
        Assert.Equal("执行异常", assessment.DisplayState);
    }

    [Theory]
    [InlineData(RealTestVerdict.Passed)]
    [InlineData(RealTestVerdict.CompletedNoAssertion)]
    [InlineData(RealTestVerdict.Failed)]
    public void ContradictorySuccessSummaryCannotMaskPhysicalDeviceFailure(
        RealTestVerdict recordedVerdict)
    {
        var fault = new RealStepFact(default, "CanWrite",
            RealStepStatus.DeviceError, "", "", "设备连接异常",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var assessed = InspectionRunFacts.AssessCase(
            recordedVerdict, new[] { fault }, "TEST_ASSERTION_FAILED");
        Assert.Equal(InspectionCaseContinuation.Stop, assessed.Continuation);
        Assert.Equal("设备异常", assessed.DisplayState);
        Assert.Same(fault, assessed.BlockingBoundaryFailure);
    }

    [Theory]
    [InlineData(RealTestVerdict.Passed, RealStepStatus.Timeout)]
    [InlineData(RealTestVerdict.Passed, RealStepStatus.InvalidData)]
    [InlineData(RealTestVerdict.CompletedNoAssertion, RealStepStatus.NoData)]
    public void ContradictorySuccessCannotContinueWithFailedTestStep(
        RealTestVerdict verdict, RealStepStatus stepStatus)
    {
        var failed = new RealStepFact(default, "AssertSignal",
            stepStatus, "", "", "", DateTimeOffset.UtcNow)
        {
            Phase = TestPhase.Test
        };
        var assessment = InspectionRunFacts.AssessCase(
            verdict, new[] { failed }, null);
        Assert.Equal(InspectionCaseContinuation.Stop, assessment.Continuation);
        Assert.Equal("执行异常", assessment.DisplayState);
    }

    [Fact]
    public void UnexplainedAssertionFailureWithoutAFailedStepCannotContinue()
    {
        var completed = new RealStepFact(default, "Read",
            RealStepStatus.Completed, "", "", "", DateTimeOffset.UtcNow)
        {
            Phase = TestPhase.Test
        };
        var assessment = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, new[] { completed }, "TEST_ASSERTION_FAILED");
        Assert.Equal(InspectionCaseContinuation.Stop, assessment.Continuation);
    }

    [Theory]
    [InlineData(RealStepStatus.DeviceError, "设备异常")]
    [InlineData(RealStepStatus.Cancelled, "已停止")]
    public void PhysicalFailureWithinFunctionalCaseStopsFurtherActions(
        RealStepStatus status, string visibleState)
    {
        var failed = new RealStepFact(default, "Write",
            status, "", "", "", DateTimeOffset.UtcNow)
        {
            Phase = TestPhase.Test
        };
        var assessment = InspectionRunFacts.AssessCase(
            RealTestVerdict.Failed, new[] { failed }, "TEST_ASSERTION_FAILED");
        Assert.Equal(InspectionCaseContinuation.Stop, assessment.Continuation);
        Assert.Equal(visibleState, assessment.DisplayState);
        Assert.Same(failed, assessment.BlockingBoundaryFailure);
    }

    [Theory]
    [InlineData(RealTestVerdict.Passed, null, InspectionCaseContinuation.Continue, "实测通过")]
    [InlineData(RealTestVerdict.CompletedNoAssertion, null, InspectionCaseContinuation.Continue, "动作完成 · 无功能判定")]
    [InlineData(RealTestVerdict.Inconclusive, "EVIDENCE_GATE_NOT_MET", InspectionCaseContinuation.Stop, "判定证据未核实")]
    [InlineData(RealTestVerdict.Inconclusive, "TEST_NO_CONCLUSIVE_ECU_VERDICT", InspectionCaseContinuation.Stop, "数据不足 · 未得结论")]
    [InlineData(RealTestVerdict.Aborted, null, InspectionCaseContinuation.Stop, "已停止")]
    public void NonfunctionalOutcomesRemainExplicit(
        RealTestVerdict verdict, string? reason, InspectionCaseContinuation expected,
        string expectedState)
    {
        var facts = verdict is RealTestVerdict.Passed or
            RealTestVerdict.CompletedNoAssertion
            ? new[] { new RealStepFact(default, "Write",
                RealStepStatus.Completed, "", "", "", DateTimeOffset.UtcNow)
                { Phase = TestPhase.Test } }
            : Array.Empty<RealStepFact>();
        var assessment = InspectionRunFacts.AssessCase(verdict, facts, reason);
        Assert.Equal(expected, assessment.Continuation);
        Assert.Equal(expectedState, assessment.DisplayState);
    }

    [Theory]
    [InlineData(RealTestVerdict.Passed)]
    [InlineData(RealTestVerdict.CompletedNoAssertion)]
    public void PositiveSummaryWithoutAnyStepEvidenceCannotAdvance(
        RealTestVerdict claimed)
    {
        var assessment = InspectionRunFacts.AssessCase(
            claimed, Array.Empty<RealStepFact>(), null);
        Assert.Equal(InspectionCaseContinuation.Stop, assessment.Continuation);
        Assert.Equal("步骤证据缺失", assessment.DisplayState);
    }

    [Fact]
    public void PhysicalTestExecutionServicesBelongToApplicationNotDesktop()
    {
        // Production and engineering use one execution and evidence owner.
        // These services must never depend on the engineering WPF assembly.
        var app = typeof(AutoTest.Desktop.Testing.RealTestWorkbenchService).Assembly;
        Assert.Equal("AutoTest.Application", app.GetName().Name);
        Assert.Same(app, typeof(AutoTest.Desktop.Testing.ConfiguredStationActionPort).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Testing.RealRunEvidenceRecorder).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Testing.ConfiguredWavePort).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Hardware.LiveDbcSignalService).Assembly);
        Assert.NotNull(app.GetType(
            "AutoTest.Desktop.Testing.RecordedRealRunEvidenceFinalizer", throwOnError: true));
        var references = app.GetReferencedAssemblies()
            .Select(x => x.Name ?? "").ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("AutoTest.Desktop", references);
        Assert.DoesNotContain("PresentationFramework", references);
    }

    [Fact]
    public void ExecutionTimelineFactsBelongToApplicationWithoutWpf()
    {
        var owner = typeof(ProductionExecutionRow).Assembly;
        Assert.Equal("AutoTest.Application", owner.GetName().Name);
        Assert.DoesNotContain("AutoTest.Desktop",
            owner.GetReferencedAssemblies().Select(x => x.Name));
        var row = new ProductionExecutionRow(2, null, "09:15:03",
            "电机电流读取", "数据无效", false);
        Assert.Equal(2, row.CaseIndex);
        Assert.Equal("数据无效", row.State);
        Assert.False(row.IsCase);
    }

    [Fact]
    public void StationConfigurationAndProductionResourceServicesAreApplicationOwned()
    {
        var app = typeof(AutoTest.Desktop.Projects.ProductionPreparationService).Assembly;
        Assert.Equal("AutoTest.Application", app.GetName().Name);
        Assert.Same(app, typeof(AutoTest.Desktop.Projects.ProductionProjectPackageService).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Projects.StationDeviceConfigurationStore).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Projects.StationEcuProjectRegistry).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Projects.StationFixtureExecutionPlan).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Projects.StationActuationRecoveryStore).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Projects.ProductionFixtureConfiguration).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Hardware.EcuCanFixtureFeedback).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Hardware.StationCanConnectionService).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Hardware.ProductionPhysicalKeyGate).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Hardware.StationProcessLease).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Hardware.EngineeringCanDecodeCatalog).Assembly);
        Assert.Same(app, typeof(AutoTest.Desktop.Shell.AutomaticTestPlanService).Assembly);
        Assert.Same(app, typeof(ProductionStationProjectActivationService).Assembly);
    }

    [Theory]
    [InlineData("EVIDENCE_GATE_NOT_MET", "功能判定没有通过真实采样证据核对")]
    [InlineData("TEST_ACTION_EVIDENCE_INCOMPLETE", "原始步骤证据不完整")]
    [InlineData("TEST_EXECUTION_ERROR", "内部错误")]
    [InlineData("TEST_OPERATOR_ABORTED", "停止请求")]
    [InlineData("TEST_NO_CONCLUSIVE_ECU_VERDICT", "没有产生可确认的 ECU")]
    [InlineData(null, "未形成确定的检测结果")]
    public void ExecutionFailureDescriptionIsOwnedByApplication(
        string? code, string expected)
    {
        Assert.Contains(expected, InspectionRunFacts.ExplainFailureReason(code));
    }

    [Theory]
    [InlineData(RealStepStatus.Timeout, "超时")]
    [InlineData(RealStepStatus.InvalidData, "数据无效")]
    [InlineData(RealStepStatus.DeviceError, "设备异常")]
    [InlineData(RealStepStatus.Cancelled, "已取消")]
    public void ExecutionStepStateLabelIsStable(
        RealStepStatus status, string expected) =>
        Assert.Equal(expected, InspectionRunFacts.StepStatusName(status));

    [Theory]
    [InlineData(false, false, false, false, true, true)]
    [InlineData(true, true, true, true, true, true)]
    [InlineData(true, false, true, true, true, false)]
    [InlineData(true, true, false, true, true, false)]
    [InlineData(true, true, true, true, false, false)]
    [InlineData(false, false, false, true, false, false)]
    public void ProductionTerminalRequiresRealStationReleaseAndIgnOff(
        bool actuated, bool released, bool revoked, bool ignAttempted,
        bool ignOff, bool ready)
    {
        Assert.Equal(ready, InspectionRunFacts.StationReadyForTerminal(
            actuated, released, revoked, ignAttempted, ignOff));
    }

    [Theory]
    [InlineData("生产检测 PASS", "生产检测 PASS")]
    [InlineData("生产检测 FAIL", "生产检测 FAIL")]
    public void CompletePhysicalStationCanCommitActualFunctionalResult(
        string candidate, string expected)
    {
        var physical = new StationOutputCloseoutResult(
            IgnOffConfirmed: true, FixtureReleased: true,
            FixtureScopeRevoked: true, RecoveryPending: false,
            ReleaseBlocked: false, Faults: []);
        var result = InspectionRunFacts.AssessProductionTerminal(
            candidate, interrupted: false, executionFault: false,
            periodicCanStopped: true, fixtureActuationAttempted: true,
            ignOnAttempted: true, station: physical);
        Assert.Equal(expected, result.Candidate);
        Assert.Null(result.BlockReason);
    }

    [Theory]
    [InlineData(true, false, true, true, true, true, false)]
    [InlineData(false, true, true, true, true, true, false)]
    [InlineData(false, false, false, true, true, true, false)]
    [InlineData(false, false, true, false, true, true, false)]
    [InlineData(false, false, true, true, false, true, false)]
    [InlineData(false, false, true, true, true, false, false)]
    public void FormalResultNeverEscapesStoppedOrUnresolvedPhysicalStation(
        bool cancelled, bool executionFault, bool periodicStopped,
        bool releaseConfirmed, bool revoked, bool ignitionOff,
        bool allowed)
    {
        var physical = new StationOutputCloseoutResult(
            IgnOffConfirmed: ignitionOff, FixtureReleased: releaseConfirmed,
            FixtureScopeRevoked: revoked, RecoveryPending: false,
            ReleaseBlocked: !releaseConfirmed, Faults: []);
        var result = InspectionRunFacts.AssessProductionTerminal(
            "生产检测 PASS", interrupted: cancelled,
            executionFault: executionFault,
            periodicCanStopped: periodicStopped,
            fixtureActuationAttempted: true, ignOnAttempted: true,
            station: physical);
        Assert.Equal(allowed, result.Candidate is not null);
        Assert.NotNull(result.BlockReason);
    }

    [Fact]
    public void UnresolvedDurableRecoveryAndExplicitPhysicalFaultBlockProduction()
    {
        var unresolved = new StationOutputCloseoutResult(
            IgnOffConfirmed: true, FixtureReleased: true,
            FixtureScopeRevoked: true, RecoveryPending: true,
            ReleaseBlocked: false, Faults: []);
        var failedReadback = unresolved with
        {
            RecoveryPending = false,
            Faults = [new StationOutputCloseoutFault(
                StationOutputCloseoutStage.RecoveryReadback, "0x19 读回错误")]
        };
        var releaseBlocked = unresolved with
        {
            RecoveryPending = false, ReleaseBlocked = true
        };
        foreach (var physical in new[] { unresolved, failedReadback, releaseBlocked })
        {
            var result = InspectionRunFacts.AssessProductionTerminal(
                "生产检测 FAIL", interrupted: false, executionFault: false,
                periodicCanStopped: true, fixtureActuationAttempted: true,
                ignOnAttempted: true, station: physical);
            Assert.Null(result.Candidate);
            Assert.NotNull(result.BlockReason);
        }
        Assert.Throws<InvalidDataException>(() =>
            InspectionRunFacts.AssessProductionTerminal(
                "PASS", interrupted: false, executionFault: false,
                periodicCanStopped: true, fixtureActuationAttempted: true,
                ignOnAttempted: true, station: unresolved));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void FormalProductionCannotSkipItsRealClampOrIgnitionCycle(
        bool clamped, bool ignitionAttempted)
    {
        var physical = new StationOutputCloseoutResult(
            IgnOffConfirmed: true, FixtureReleased: true,
            FixtureScopeRevoked: true, RecoveryPending: false,
            ReleaseBlocked: false, Faults: []);
        var terminal = InspectionRunFacts.AssessProductionTerminal(
            "生产检测 PASS", interrupted: false, executionFault: false,
            periodicCanStopped: true, fixtureActuationAttempted: clamped,
            ignOnAttempted: ignitionAttempted, station: physical);
        Assert.Null(terminal.Candidate);
        Assert.Contains("夹具压紧和 IGN", terminal.BlockReason);
    }

    [Fact]
    public void NoFunctionalVerdictNeverInventsAProductionCandidate()
    {
        var physical = new StationOutputCloseoutResult(
            IgnOffConfirmed: true, FixtureReleased: true,
            FixtureScopeRevoked: true, RecoveryPending: false,
            ReleaseBlocked: false, Faults: []);
        var result = InspectionRunFacts.AssessProductionTerminal(
            null, interrupted: false, executionFault: false,
            periodicCanStopped: true, fixtureActuationAttempted: true,
            ignOnAttempted: true, station: physical);
        Assert.Null(result.Candidate);
        Assert.Null(result.BlockReason);
    }

    [Fact]
    public void ArchivePresentationRespectsDurableOutcome()
    {
        Assert.Equal("PASS", InspectionRunFacts.ArchivedOperatorLabel("生产检测 PASS"));
        Assert.Equal("FAIL", InspectionRunFacts.ArchivedOperatorLabel("生产检测 FAIL"));
        Assert.Equal("检测未完成",
            InspectionRunFacts.ArchivedOperatorLabel("执行被取消，检测未完成"));
        Assert.Null(InspectionRunFacts.ProductionCandidate(
            InspectionFunctionalResult.NotJudged));
        Assert.Equal("工位收尾", InspectionStage.Cleanup.DisplayName());
    }

    [Fact]
    public void FormalCaseMeasurementsAreProjectedFromActualStepFacts()
    {
        var step = StepNode.Create("AssertSignal", "左电机电流");
        var program = TestDocument.Create("电流判定") with
        {
            Phases = TestDocument.Create("unused").Phases.SetItem(
                TestPhase.Test, System.Collections.Immutable.ImmutableArray.Create(step))
        };
        var completed = new RealStepFact(step.Id, "CanWrite",
            RealStepStatus.Completed, "", "", "",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var failure = new RealStepFact(step.Id, "AssertSignal",
            RealStepStatus.InvalidData, "0.8 - 1.2 A", "1.6 A",
            "电流超出范围", DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var rows = InspectionRunFacts.ProjectCaseFindings(
            program, new[] { completed, failure });
        var row = Assert.Single(rows);
        Assert.Equal("左电机电流", row.Item);
        Assert.Equal("数据无效", row.Status);
        Assert.Equal("0.8 - 1.2 A", row.Expected);
        Assert.Equal("1.6 A", row.Actual);
        Assert.Equal("电流超出范围", row.Detail);
        // Projection cannot invent a PASS from an empty or action-only run.
        Assert.Empty(InspectionRunFacts.ProjectCaseFindings(
            program, new[] { completed }));
    }

    [Fact]
    public void LongCaseSummaryRetainsFirstMismatchAndFirstStopAfterDisplayLimit()
    {
        var program = TestDocument.Create("长流程");
        var now = DateTimeOffset.UtcNow;
        var normal = Enumerable.Range(0, 75).Select(i => new RealStepFact(default,
            "Read", RealStepStatus.Completed, "", i.ToString(), "", now)
            { Phase = TestPhase.Test });
        var mismatch = new RealStepFact(default, "AssertSignal",
            RealStepStatus.ConditionFalse, "1", "0", "首次不符合", now)
            { Phase = TestPhase.Test };
        var stop = new RealStepFact(default, "Read", RealStepStatus.DeviceError,
            "", "", "USB 断开", now) { Phase = TestPhase.Test };
        var rows = InspectionRunFacts.ProjectCaseFindings(program,
            normal.Append(mismatch).Append(stop).ToArray());
        Assert.Equal(60, rows.Count);
        Assert.Contains(rows, x => x.Status == "功能不符合" && x.Detail == "首次不符合");
        Assert.Contains(rows, x => x.Status == "设备异常" && x.Detail == "USB 断开");
    }

    [Fact]
    public void EvidenceLossAfterFunctionalFailIsThePrimaryStopReason()
    {
        var mismatch = new RealStepFact(default, "AssertSignal",
            RealStepStatus.ConditionFalse, "1.0", "0.5", "电流偏低",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var missing = new RealStepFact(default, "WaveCheck",
            RealStepStatus.NoData, "Pass", "",
            "没有收到有效波形采样", DateTimeOffset.UtcNow)
        { Phase = TestPhase.Test };
        var lostConnection = new RealStepFact(default, "CanRead",
            RealStepStatus.DeviceError, "", "", "USB 断开",
            DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        Assert.Same(missing, InspectionRunFacts.FirstProblematicStep(
            [mismatch, missing]));
        Assert.Same(lostConnection, InspectionRunFacts.FirstProblematicStep(
            [mismatch, missing, lostConnection]));
        Assert.Same(mismatch, InspectionRunFacts.FirstProblematicStep(
            [mismatch]));
    }

    [Fact]
    public void ConditionFalseShowsFunctionalFailureOnlyForActualTestAssertions()
    {
        var failed = new RealStepFact(default, "AssertSignal",
            RealStepStatus.ConditionFalse, "1.0", "0.7",
            "电流低于标准", DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        var switched = new RealStepFact(default, "Switch",
            RealStepStatus.ConditionFalse, "", "",
            "分支未匹配", DateTimeOffset.UtcNow) { Phase = TestPhase.Test };
        Assert.Equal("功能不符合", InspectionRunFacts.StepStatusName(failed));
        Assert.Equal("条件不成立", InspectionRunFacts.StepStatusName(switched));
        Assert.Contains("功能不符合", InspectionRunFacts.DescribeBlockingStep(
            TestDocument.Create("测试"), failed));
    }


    [Fact]
    public void ConclusiveWaveFailureWithoutScalarValuesStillAppearsInReport()
    {
        var step = StepNode.Create("WaveCheck", "左电机波形");
        var project = TestDocument.Create("波形判定") with
        {
            Phases = TestDocument.Create("template").Phases.SetItem(
                TestPhase.Test,
                System.Collections.Immutable.ImmutableArray.Create(step))
        };
        var mismatch = new RealStepFact(step.Id, "WaveCheck",
            RealStepStatus.ConditionFalse, "", "",
            "整体波形未满足标准", DateTimeOffset.UtcNow)
        { Phase = TestPhase.Test };
        var findings = InspectionRunFacts.ProjectCaseFindings(
            project, [mismatch]);
        var row = Assert.Single(findings);
        Assert.Equal("左电机波形", row.Item);
        Assert.Equal("功能不符合", row.Status);
        Assert.Equal("整体波形未满足标准", row.Detail);
    }

    [Fact]
    public void OperatorProgressSnapshotsCannotMutateOrRetroactivelyRewriteCaseTruth()
    {
        var ledger = new ProductionTestCaseLedger(2);
        var before = ledger.Snapshot();
        ledger.Record(0, RealTestVerdict.Passed,
            new InspectionCaseAssessment(
                InspectionCaseContinuation.Continue, "实测通过", null));
        var afterFirst = ledger.Snapshot();
        ledger.Record(1, RealTestVerdict.Failed,
            new InspectionCaseAssessment(
                InspectionCaseContinuation.ContinueAfterFunctionalFailure,
                "功能判定失败", null));
        ledger.Complete();
        var finished = ledger.Snapshot();

        Assert.Equal(0, before.AttemptedCases);
        Assert.Equal(1, afterFirst.AttemptedCases);
        Assert.Equal(1, afterFirst.CompletedCases);
        Assert.False(afterFirst.AllExecuted);
        Assert.False(afterFirst.HasFunctionalFailure);
        Assert.True(finished.AllExecuted);
        Assert.True(finished.HasFunctionalFailure);
        Assert.Equal(InspectionFunctionalResult.Failed, finished.FunctionalResult);
        Assert.Equal(0, before.CompletedCases);
    }

    [Fact]
    public void ProductionLedgerCountsOnlyEvidenceAssessedTerminalCases()
    {
        var ledger = new ProductionTestCaseLedger(3);
        var passed = new InspectionCaseAssessment(
            InspectionCaseContinuation.Continue, "实测通过", null);
        var functionalFail = new InspectionCaseAssessment(
            InspectionCaseContinuation.ContinueAfterFunctionalFailure,
            "功能判定失败", null);
        var noAssertion = new InspectionCaseAssessment(
            InspectionCaseContinuation.Continue, "动作完成", null);
        Assert.Equal(InspectionFunctionalResult.NotJudged,
            ledger.FunctionalResult);
        ledger.Record(0, RealTestVerdict.Passed, passed);
        ledger.Record(1, RealTestVerdict.Failed, functionalFail);
        ledger.Record(2, RealTestVerdict.CompletedNoAssertion, noAssertion);
        Assert.Equal(3, ledger.AttemptedCases);
        Assert.Equal(3, ledger.CompletedCases);
        Assert.True(ledger.HasFunctionalFailure);
        Assert.True(ledger.HasVerifiedPass);
        Assert.Equal(InspectionFunctionalResult.NotJudged,
            ledger.FunctionalResult);
        ledger.Complete();
        Assert.True(ledger.AllExecuted);
        Assert.Equal(InspectionFunctionalResult.Failed,
            ledger.FunctionalResult);
        Assert.Throws<InvalidOperationException>(() =>
            ledger.Record(3, RealTestVerdict.Passed, passed));
    }

    [Fact]
    public void ProductionLedgerCannotReleaseAnIncompleteOrOutOfOrderRun()
    {
        var ledger = new ProductionTestCaseLedger(2);
        var failed = new InspectionCaseAssessment(
            InspectionCaseContinuation.Stop, "数据不足", null);
        Assert.Throws<InvalidOperationException>(() => ledger.Complete());
        Assert.Throws<InvalidOperationException>(() =>
            ledger.Record(1, RealTestVerdict.Inconclusive, failed));
        ledger.Record(0, RealTestVerdict.Inconclusive, failed);
        Assert.Equal(0, ledger.CompletedCases);
        Assert.Equal(1, ledger.AttemptedCases);
        Assert.True(ledger.Stopped);
        Assert.Throws<InvalidOperationException>(() => ledger.Complete());
        Assert.Throws<InvalidOperationException>(() =>
            ledger.Record(1, RealTestVerdict.Passed,
                new InspectionCaseAssessment(
                    InspectionCaseContinuation.Continue, "PASS", null)));
        Assert.Equal(InspectionFunctionalResult.NotJudged,
            ledger.FunctionalResult);
    }

    [Fact]
    public void OversizedDurableFixtureRecoveryJournalFailsClosedWithoutAllocation()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-clamp-journal-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "fixture-pending.json");
            using (var file = File.Create(path))
                file.SetLength(8193);
            var error = Assert.Throws<InvalidDataException>(() =>
                StationActuationRecoveryStore.ReadPending(root));
            Assert.Contains("状态日志损坏", error.Message);
            Assert.True(File.Exists(path));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    public void RequiredPeriodicStopMustBeConfirmedBeforeReleasingFixture(
        bool required, bool stopped, bool mayRelease)
    {
        var result = new StationPeriodicCloseout(required, stopped,
            required && !stopped ? "0x53 未确认" : null);
        Assert.Equal(mayRelease,
            InspectionRunFacts.PeriodicAllowsFixtureRelease(result));
    }

    [Fact]
    public async Task PeriodicStopFailureIsReturnedWithoutMaskingPhysicalCleanup()
    {
        await using var disconnectedController = new HardwareConnectionService();
        var stopped = await ProductionStationExecutionService
            .TryStopPeriodicForCloseoutAsync(
                disconnectedController, expectedEpoch: 1,
                expectedEcuCanKbps: 500,
                stationAttempted: true, periodicAlreadyStopped: false,
                formalProduction: true, operatorCancelled: false,
                cancellationRequested: false, executionFault: false,
                emergencyStop: false);
        Assert.True(stopped.Required);
        Assert.False(stopped.ConfirmedStopped);
        Assert.False(string.IsNullOrWhiteSpace(stopped.FailureReason));

        // A completed engineering run does not issue a hidden MCU stop.
        var engineering = await ProductionStationExecutionService
            .TryStopPeriodicForCloseoutAsync(
                disconnectedController, expectedEpoch: 1,
                expectedEcuCanKbps: 500,
                stationAttempted: true, periodicAlreadyStopped: true,
                formalProduction: false, operatorCancelled: false,
                cancellationRequested: false, executionFault: false,
                emergencyStop: false);
        Assert.False(engineering.Required);
        Assert.False(engineering.ConfirmedStopped);
        Assert.Null(engineering.FailureReason);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void OnlyProductionRejectsAnMcuStillTransmittingAfterTest(
        bool production, bool allowed)
    {
        if (allowed)
            ProductionStationExecutionService.RequireProductionPeriodicStopped(
                production, mcuRunning: true);
        else
            Assert.Throws<IOException>(() =>
                ProductionStationExecutionService.RequireProductionPeriodicStopped(
                    production, mcuRunning: true));
        // 0x53 STOPPED is permitted in both product modes.
        ProductionStationExecutionService.RequireProductionPeriodicStopped(
            production, mcuRunning: false);
    }

    [Theory]
    [InlineData(true, false, true, true, true, true, true, true)]
    [InlineData(false, false, true, true, true, true, true, false)]
    [InlineData(true, true, true, true, true, true, true, false)]
    [InlineData(true, false, true, false, true, true, true, false)]
    [InlineData(true, false, true, true, false, true, true, false)]
    [InlineData(true, false, true, true, true, true, false, false)]
    public void FormalTerminalRequiresPeriodicsAndStationOutputsResolved(
        bool mcuStopped, bool recoveryPending, bool fixtureAttempted,
        bool fixtureReleased, bool fixtureRevoked, bool ignAttempted,
        bool ignOff, bool allowed) =>
        Assert.Equal(allowed, InspectionRunFacts.ReadyForProductionTerminal(
            mcuStopped, recoveryPending, fixtureAttempted,
            fixtureReleased, fixtureRevoked, ignAttempted, ignOff));

    [Fact]
    public async Task NormalEngineeringCaseCloseoutNeverImplicitlyStopsMcuPeriodic()
    {
        await using var disconnectedController = new HardwareConnectionService();
        // No USB is present: choosing NOT to stop must not issue any transport
        // request. Only explicit user STOP or an interrupted run can send 0x52.
        var stopped = await ProductionStationExecutionService.TryStopPeriodicForCloseoutAsync(
            disconnectedController, expectedEpoch: 1, expectedEcuCanKbps: 500,
            stationAttempted: true, periodicAlreadyStopped: false,
            formalProduction: false, operatorCancelled: false,
            cancellationRequested: false, executionFault: false,
            emergencyStop: false);
        Assert.False(stopped.Required);
        Assert.False(stopped.ConfirmedStopped);
        Assert.Null(stopped.FailureReason);
    }

    [Theory]
    [InlineData(true, false, true, false, false, false, false, true)]
    [InlineData(true, false, false, false, false, false, false, false)]
    [InlineData(true, false, false, true, false, false, false, true)]
    [InlineData(true, true, false, false, false, false, true, true)]
    [InlineData(false, false, true, true, true, true, true, false)]
    public void PeriodicCanStopIsAnExplicitPhysicalCloseoutBoundary(
        bool attempted, bool sessionClosed, bool production, bool cancelled,
        bool cancellationToken, bool fault, bool redStop, bool shouldStop) =>
        Assert.Equal(shouldStop, InspectionRunFacts.MustStopPeriodicForCloseout(
            attempted, sessionClosed, production, cancelled, cancellationToken,
            fault, redStop));

    [Theory]
    [InlineData(true, true, true, false, false, true)]
    [InlineData(true, true, false, false, false, false)]
    [InlineData(true, true, true, true, false, false)]
    [InlineData(true, true, true, false, true, false)]
    [InlineData(false, true, true, false, false, false)]
    [InlineData(true, false, true, false, false, false)]
    public void IgnOffCannotRaceActiveTestFlashOrLostUsb(
        bool granted, bool ignAttempted, bool sameSession,
        bool testBusy, bool flashBusy, bool allowed) =>
        Assert.Equal(allowed, InspectionRunFacts.CanRequestIgnOff(
            granted, ignAttempted, sameSession, testBusy, flashBusy));

    [Theory]
    [InlineData(true, true, true, true, false, false, true)]
    [InlineData(true, true, false, true, false, false, false)]
    [InlineData(true, true, true, false, false, false, false)]
    [InlineData(true, true, true, true, true, false, false)]
    [InlineData(true, true, true, true, false, true, false)]
    [InlineData(true, false, true, true, false, false, false)]
    public void ClampReleaseNeedsIgnOffAndExclusiveCurrentUsbSession(
        bool grant, bool pressComplete, bool ignOff, bool currentUsb,
        bool testBusy, bool flashBusy, bool allowed) =>
        Assert.Equal(allowed, InspectionRunFacts.CanRequestFixtureRelease(
            grant, pressComplete, ignOff, currentUsb, testBusy, flashBusy,
            normalSequenceCompleted: true));

    [Fact]
    public void InterruptedSequenceCannotUseNormalFixtureRelease()
    {
        Assert.False(InspectionRunFacts.CanRequestFixtureRelease(
            fixtureGranted: true, pressComplete: true, ignOffConfirmed: true,
            currentUsbSession: true, testOwnsBus: false, flashOwnsBus: false,
            normalSequenceCompleted: false));
    }

}
