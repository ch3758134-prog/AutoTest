using System.IO;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Production loads a minimal subset of shared operator theme resources.
/// Every loaded pack URI and nested dictionary must resolve to a real file.
/// </summary>
public sealed class StandaloneApplicationResourceTests
{
    private static readonly string Root = Path.Combine(
        AppContext.BaseDirectory, "AppResourceContracts");

    [Fact]
    public void AuxiliaryCanToolSettingsRejectOversizedFileWithoutImportingDefaults()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-cantool-settings-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "settings.json");
            using (var stream = File.Create(path))
                stream.SetLength(1024 * 1024 + 1);
            var document = new AutoTest.FlashLab.Configuration.CanToolXmlProfileReader();
            Assert.Throws<InvalidDataException>(() =>
                document.LoadRelatedJson(path));
            Assert.Equal(1024 * 1024 + 1, new FileInfo(path).Length);
            Assert.Equal("", document.Get("BootloadPhyID"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RunStopNeverVetoesPublishingAnAlreadyIncompleteInspection()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeViewModel.Run.cs"));
        var publication = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionInspectionCapture.cs"));
        Assert.Contains(
            "var archiveToken = outcome is \"生产检测 PASS\" or \"生产检测 FAIL\"",
            publication);
        Assert.Contains("? ct : CancellationToken.None;", publication);
        Assert.Contains("archiveToken).ConfigureAwait(false)", publication);
        Assert.Contains("ProductionReceiptPublication.PublishAsync(", source);
        Assert.Contains("capture.PackageAndCommitTerminalAsync(", publication);
        Assert.Contains("productionOutcomeCandidate = null;", source);
        Assert.Contains("if (!IsOperatorRunning)", source);
        Assert.Contains("_requestedProductionStartSource = null;", source);
    }

    [Fact]
    public void UdsAndDidIsoTpCannotReuseLateUsbAckOrWaitAcrossReconnection()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "SourceContracts",
            "HardwareConnectionService.Uds.cs"));
        var link = source[source.IndexOf(
            "private sealed class StationDidIsoTpLink", StringComparison.Ordinal)..];
        Assert.Contains("owner.ConnectionChanged += OnConnectionChanged;", link);
        Assert.Contains("_owner.ConnectionChanged -= OnConnectionChanged;", link);
        Assert.Contains("private void OnConnectionChanged(long currentEpoch)", link);
        Assert.Contains("Fail(\"UDS/DID 交换期间 USB 主控已断开或更换", link);
        Assert.Contains("var usb = _owner._usb", link);
        var sent = link.IndexOf(
            "await usb.RequestAsync(MainControllerCodec.CanSend", StringComparison.Ordinal);
        var ack = link.IndexOf(
            "_trace.Enqueue(\"TX ECU CAN", sent, StringComparison.Ordinal);
        Assert.True(sent >= 0 && ack > sent);
        var postAck = link[sent..ack];
        Assert.Contains("_owner.CurrentStationEpoch != _stationEpoch", postAck);
        Assert.Contains("!ReferenceEquals(_owner._usb, usb)", postAck);
        Assert.Contains("HasLostFrames", postAck);
        Assert.Contains("throw new IOException(", postAck);
    }

    [Fact]
    public void ProductionCaptureDiskFailureRequestsImmediateExistingStationStop()
    {
        var capture = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "RecordLocationContracts",
            "ProductionInspectionCapture.cs"));
        var station = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeViewModel.Run.cs"));
        Assert.Contains("public Task WriterCompletion => _writer;", capture);
        Assert.Contains("await capture.WriterCompletion.ConfigureAwait(false);", station);
        Assert.Contains("if (!IsOperatorRunning || _operatorRunId != attemptId)", station);
        Assert.Contains("RequestEmergencyStop(\"生产记录写入失败：\" + error.Message,", station);
        Assert.Contains("systemFault: true", station);
        Assert.Contains("systemFault: !pressedLevel.HasValue", station);
        var controls = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.StationControls.cs"));
        Assert.Contains("bool systemFault = false", controls);
        Assert.Contains("工位异常中止 · 正在处理 FLASH/TEST", controls);
        Assert.Contains("工位异常已锁定", controls);
        Assert.Contains("工位 STOP：原 USB 会话中周期 CAN 0x52", controls);
        Assert.Contains("_ = ObserveProductionCanWriterAsync(", station);
        // A disk fault is not an allowed alternate PASS/FAIL evidence path.
        Assert.DoesNotContain("ProductionInspectionArchive.CommitTerminal(", 
            station.Substring(station.IndexOf(
                "private async Task ObserveProductionCanWriterAsync(",
                StringComparison.Ordinal), 1150));
    }

    [Fact]
    public void ProductionCanReceiveObserverOnlyEnqueuesImmutableRows()
    {
        var file = Path.Combine(AppContext.BaseDirectory,
            "RecordLocationContracts", "ProductionInspectionCapture.cs");
        var source = File.ReadAllText(file);
        var append = source.IndexOf("private void Append(object row", StringComparison.Ordinal);
        var observe = source.IndexOf("private void OnFrame(", append, StringComparison.Ordinal);
        var writer = source.IndexOf("private async Task WriteAsync()", observe,
            StringComparison.Ordinal);
        var close = source.IndexOf("public async Task CloseAsync()", writer,
            StringComparison.Ordinal);
        Assert.True(append >= 0 && observe > append && writer > observe &&
            close > writer, "Production capture source structure changed.");
        Assert.Contains("Channel<object> _queue", source);
        // Ingress counters are reserved only for actually enqueued events.
        Assert.Contains("_queue.Writer.TryWrite(row)", source[append..observe]);
        Assert.DoesNotContain("JsonSerializer.Serialize(", source[append..writer]);
        Assert.DoesNotContain("Convert.ToHexString(", source[append..writer]);
        // The existing single writer renders both physical RX and USB
        // TX-ACK rows without changing the archived JSONL schema.
        Assert.Contains("CapturedRx rx => JsonSerializer.Serialize(new", source[writer..close]);
        Assert.Contains("CapturedTxAck tx => JsonSerializer.Serialize(new", source[writer..close]);
        Assert.Contains("Convert.ToHexString(rx.Frame.Data.AsSpan())", source[writer..close]);
        Assert.Contains("Convert.ToHexString(tx.Frame.Data.AsSpan())", source[writer..close]);
        Assert.Contains("_queue.Reader.ReadAllAsync()", source[writer..close]);
        Assert.Contains(".ConfigureAwait(false)", source[writer..close]);
        Assert.Contains("stream.Flush(flushToDisk: true)", source[writer..close]);
        Assert.Contains("rows != accepted", source);
    }

    [Fact]
    public void TestEditorStopButtonCannotRevokeUnrelatedAutosaveOrInspectorActivity()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "WorkbenchContracts",
            "TestEditorViewModel.cs"));
        var start = source.IndexOf(
            "StopRunCommand = new DelegateCommand(", StringComparison.Ordinal);
        var end = source.IndexOf("RefreshMappings();", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var stop = source[start..end];
        Assert.Contains("_runLaunchPending ||", stop);
        Assert.Contains("_singleRunCancellation is not null && IsBusy", stop);
        Assert.Contains("if (_singleRunCancellation is not null)", stop);
        Assert.DoesNotContain("() => IsBusy || _runLaunchPending", stop);
        Assert.Contains("_realTest.RequestStop();", stop);
        // A STOP during asynchronous preparation should display a canceled
        // launch, not an ECU execution failure or fabricated TEST verdict.
        Assert.Contains("catch (OperationCanceledException) when (_runLaunchCancelled)",
            source);
        Assert.Contains("步骤运行准备已取消", source);
        Assert.Contains("运行准备已取消，未启动实体操作", source);
    }

    [Fact]
    public void FlashReceiveLoggingCannotRevealDelayedSecurityAccessSeedOrKey()
    {
        var host = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "RecordLocationContracts",
            "HardwareConnectionService.cs"));
        var start = host.IndexOf("flashBridge.Trace += trace =>",
            StringComparison.Ordinal);
        var end = host.IndexOf("permit = link.AuthorizeFlashJob(", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var receiver = host[start..end];
        // Late USB 0x41 frames can finish an async receive trace after the
        // 0x27 sensitive-stage flag is cleared. No raw response frame is
        // allowed into ordinary operator logs, even in that race.
        Assert.DoesNotContain("trace.RawUsbPayloadHex", receiver);
        Assert.Contains("if (!trace.Valid)", receiver);
        Assert.DoesNotContain("trace(\"", receiver);
    }

    [Fact]
    public void FlashCan1TransportCannotAcceptAckFromRevokedUsbSessionOrPermit()
    {
        var source = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "SourceContracts",
            "CanToolCan1Transport.cs"));
        var send = source.IndexOf(
            "await session.RequestAsync(MainControllerCodec.CanSend",
            StringComparison.Ordinal);
        var success = source.IndexOf(
            "OperationResult<CanTxReceipt>.Accepted", send,
            StringComparison.Ordinal);
        Assert.True(send >= 0 && success > send);
        var afterWrite = source[send..success];
        // A physical CAN1 frame may already have been transmitted when the
        // USB 0x40 response is lost. Never report Accepted across reconnect
        // or after a flash job has revoked its per-frame permission.
        Assert.Contains("session.Generation!=lease.SessionGeneration", afterWrite);
        Assert.Contains("!leases.Validate(BusRole.DutCan,lease)", afterWrite);
        Assert.Contains("activeProgrammingPermit()!=token", afterWrite);
        Assert.Contains("throw new IOException(", afterWrite);
        Assert.Contains("OperationResult<CanTxReceipt>.Uncertain", source);
        Assert.DoesNotContain("Task.Delay(", afterWrite);
    }

    [Fact]
    public void ProductionLoadsOnlyRelevantSharedThemeResources()
    {
        var desktopApp = Path.Combine(Root, "Desktop", "App.xaml");
        var productionApp = Path.Combine(Root, "Production", "App.xaml");
        Assert.True(File.Exists(desktopApp), "Desktop App.xaml contract input missing.");
        Assert.True(File.Exists(productionApp), "Production App.xaml contract input missing.");

        var desktopSources = Sources(desktopApp)
            .Select(x => NormalizeAppSource(x, false)).ToArray();
        var productionSources = Sources(productionApp)
            .Select(x => NormalizeAppSource(x, true)).ToArray();
        Assert.NotEmpty(desktopSources);
        Assert.NotEmpty(productionSources);
        Assert.All(productionSources, source =>
            Assert.Contains(source, desktopSources));
        Assert.DoesNotContain(productionSources,
            source => source.EndsWith("/TestEditorStyles.xaml",
                StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(productionSources,
            source => source.EndsWith("/CanSignalEditor.xaml",
                StringComparison.OrdinalIgnoreCase));

        var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in desktopSources.Union(productionSources,
                     StringComparer.OrdinalIgnoreCase))
        {
            var file = Path.Combine(Root, "Desktop",
                source.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(file),
                "Application resource does not exist in Desktop: " + source);
            ValidateNestedDictionaries(file, verified);
        }
    }

    [Fact]
    public void ProductionOperatorCannotReferenceMissingSharedStaticStyles()
    {
        var themeSources = Sources(Path.Combine(Root, "Production", "App.xaml"))
            .Select(source => NormalizeAppSource(source, production: true))
            .Select(source => Path.Combine(Root, "Desktop",
                source.Replace('/', Path.DirectorySeparatorChar)));
        var files = themeSources.Concat([
            Path.Combine(Root, "Production", "App.xaml"),
            Path.Combine(AppContext.BaseDirectory, "OperatorContracts",
                "AutomaticTestHomeView.xaml"),
            Path.Combine(AppContext.BaseDirectory, "WorkbenchContracts",
                "ProductionStationWindow.xaml")
        ]).ToArray();
        Assert.All(files, file => Assert.True(File.Exists(file),
            "Production resource source missing: " + file));

        var documents = files.Select(XDocument.Load).ToArray();
        var xaml = XName.Get("Key",
            "http://schemas.microsoft.com/winfx/2006/xaml");
        var declared = documents.SelectMany(d => d.Descendants())
            .Select(e => (string?)e.Attribute(xaml))
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .ToHashSet(StringComparer.Ordinal);
        var unresolved = documents.SelectMany(document =>
            System.Text.RegularExpressions.Regex.Matches(document.ToString(),
                @"\{StaticResource\s+([^},\s]+)")
                .Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .Where(key => !declared.Contains(key))
            .ToArray();
        Assert.True(unresolved.Length == 0,
            "Production static style keys are undefined: " +
            string.Join(", ", unresolved));
    }

    [Fact]
    public void ProductionUsesOneRealHidAndComScannerWithoutBypassingStart()
    {
        var operatorUi = File.ReadAllText(Path.Combine(
            Root, "OperatorUI", "AutoTest.OperatorUI.csproj"));
        var desktop = File.ReadAllText(Path.Combine(
            Root, "Desktop", "AutoTest.Desktop.csproj"));
        Assert.Contains("Shell/ProductionHidScanner.cs", operatorUi);
        Assert.Contains("<Compile Remove=\"Shell/ProductionHidScanner.cs\" />",
            desktop);
        Assert.Equal("AutoTest.OperatorUI",
            typeof(AutoTest.Desktop.Shell.ProductionHidScanner)
                .Assembly.GetName().Name);

        var window = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "ProductionStationWindow.xaml.cs"));
        var host = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "ProductionStationHost.cs"));
        Assert.Contains("new ProductionHidScanner(", window);
        Assert.Contains("_hidScanner.Attach(this)", window);
        Assert.Contains("_hidScanner?.Dispose()", window);
        Assert.Contains("public SerialScannerWorkbenchViewModel PhysicalScanner", host);
        Assert.Contains("public bool CanObservePhysicalScanner", host);

        var operatorScan = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeViewModel.Scanner.cs"));
        var catalog = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeViewModel.Catalog.cs"));
        Assert.Contains("ProductionScanSourcePolicy.IsSelectedPhysicalSource(",
            operatorScan);
        Assert.Equal(3, catalog.Split(
            "ProductionScanSourcePolicy.IsSelectedPhysicalSource(",
            StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("ProductionScanSourcePolicy.IsSelectedCom(",
            catalog);
        Assert.Contains("FrozenScanSource.ProductionFixedMarker", catalog);
        Assert.Contains("等待 START", catalog);
        Assert.Contains("private void OnRejectedBarcodeObserved(", operatorScan);
        Assert.Contains("InvalidateScan(\"扫码数据无效，请重新扫码当前 ECU。\")",
            operatorScan);
    }

    [Fact]
    public void ProductionDoesNotTransitivelyCompileTheEngineeringDesktop()
    {
        var production = XDocument.Load(Path.Combine(
            Root, "Production", "AutoTest.Production.csproj")).ToString();
        var desktop = XDocument.Load(Path.Combine(
            Root, "Desktop", "AutoTest.Desktop.csproj")).ToString();
        var operatorUi = XDocument.Load(Path.Combine(
            Root, "OperatorUI", "AutoTest.OperatorUI.csproj")).ToString();

        Assert.Contains("../AutoTest.OperatorUI/AutoTest.OperatorUI.csproj", production);
        Assert.DoesNotContain("../AutoTest.Desktop/AutoTest.Desktop.csproj", production);
        Assert.Contains("../AutoTest.OperatorUI/AutoTest.OperatorUI.csproj", desktop);
        Assert.DoesNotContain("../AutoTest.Desktop/AutoTest.Desktop.csproj", operatorUi);
        Assert.DoesNotContain("Syncfusion", operatorUi);
        Assert.Contains("AutomaticTestHomeViewModel*.cs", desktop);
        Assert.Contains("Shell/AutomaticTestHomeView.xaml", operatorUi);
        Assert.Contains("Shell/AutomaticTestHomeView.xaml", desktop);
        Assert.Contains("ProductionStationExecutionService", File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "RecordLocationContracts",
                "ProductionStationExecutionService.cs")));
    }

    private static string NormalizeAppSource(string source, bool production)
    {
        const string packPrefix = "/AutoTest.OperatorUI;component/";
        if (production)
        {
            Assert.True(source.StartsWith(packPrefix, StringComparison.Ordinal),
                "Production must load OperatorUI themes using assembly pack URIs: " + source);
            return source[packPrefix.Length..];
        }
        Assert.False(source.StartsWith("/", StringComparison.Ordinal),
            "Desktop theme paths are relative to Desktop/App.xaml: " + source);
        return source;
    }

    private static IReadOnlyList<string> Sources(string path) =>
        XDocument.Load(path)
            .Descendants()
            .Where(x => x.Name.LocalName == "ResourceDictionary" &&
                x.Attribute("Source") is not null)
            .Select(x => x.Attribute("Source")!.Value)
            .ToArray();

    private static void ValidateNestedDictionaries(string file,
        HashSet<string> verified)
    {
        file = Path.GetFullPath(file);
        if (!verified.Add(file)) return;
        foreach (var source in Sources(file))
        {
            Assert.False(source.Contains(";component/", StringComparison.Ordinal),
                "Nested theme resource changed its assembly unexpectedly: " + source);
            var nested = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!,
                source.Replace('/', Path.DirectorySeparatorChar)));
            Assert.True(File.Exists(nested),
                "Missing nested ResourceDictionary: " + file + " -> " + source);
            ValidateNestedDictionaries(nested, verified);
        }
    }
}
