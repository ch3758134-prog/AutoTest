using System.IO;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class EngineeringCanMonitorContractsTests
{
    private static string? BindingPath(System.Xml.Linq.XElement element) =>
        ((string?)element.Attribute("Binding"))?.Replace("{Binding ", "").TrimEnd('}');

    private static XDocument ReadMonitor()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "EngineeringCanMonitorView.xaml");
        return XDocument.Load(path);
    }

    [Fact]
    public void ANewUsbGenerationCannotDisplayOrRecordAnOldCanSubscription()
    {
        var sourceRoot = Path.Combine(AppContext.BaseDirectory,
            "SourceContracts");
        var hardware = File.ReadAllText(Path.Combine(sourceRoot,
            "HardwareConnectionService.cs"));
        var monitor = File.ReadAllText(Path.Combine(sourceRoot,
            "MainWindowViewModel.CanMonitor.cs"));
        var ownership = File.ReadAllText(Path.Combine(sourceRoot,
            "EngineeringAutoUsb.cs"));

        // The full CAN consumer (including production inspection recording)
        // must be fenced at the shared physical publish boundary, not merely
        // hidden with a UI filter after a USB reconnect.
        Assert.Contains("CurrentStationEpoch != observationEpoch", hardware);
        Assert.Contains("!ReferenceEquals(_hub, hub)", hardware);
        Assert.Contains("ct.IsCancellationRequested", hardware);
        Assert.Contains("ObserveBusAsync(_hub, BusRole.DutCan, observationEpoch",
            hardware);
        Assert.Contains("ObserveBusAsync(_hub, BusRole.KeypadCan, observationEpoch",
            hardware);

        // Display counters and previously decoded values belong to the
        // retired USB generation. Keep this reset separate from ordinary
        // TEST case transitions, which must not interrupt periodic CAN.
        Assert.Contains("ResetCanMonitorForUsbEpoch(epoch)", ownership);
        Assert.Contains("if (epoch != _hardware.CurrentStationEpoch) return;",
            ownership);
        Assert.Contains("_monitorSignalLatest.Clear();", monitor);
        Assert.Contains("_pendingCanIdUi.Clear();", monitor);
        Assert.Contains("if (currentEpoch != _displayUsbEpoch)", monitor);
        Assert.Contains("ResetCanMonitorForUsbEpoch(currentEpoch);", monitor);
        var start = monitor.IndexOf("private void ResetCanMonitorForUsbEpoch",
            StringComparison.Ordinal);
        var end = monitor.IndexOf("public void ClearCanIdMonitorDisplay",
            start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var reset = monitor[start..end];
        Assert.DoesNotContain("ReadMcuBroadcastAsync", reset);
        Assert.DoesNotContain("StopPeriodic", reset);
        Assert.DoesNotContain("DisconnectAsync", reset);
    }

    [Fact]
    public void LiveDbcRowsAndSelectedIdUseSameChineseSignalState()
    {
        var monitor = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "MainWindowViewModel.CanMonitor.cs"));
        Assert.Contains("Quality = SignalStatusLabel(reading.Status);", monitor);
        Assert.Contains("SignalStatusLabel(reading.Status));", monitor);
        Assert.Contains("TestSignalStatus.LostFrames => \"有缺口\"", monitor);
        Assert.Contains("TestSignalStatus.DecodeError => \"解码失败\"", monitor);
        Assert.DoesNotContain("reading.Status.ToString()", monitor);
    }

    [Fact]
    public void CanTxAckMonitorTimestampIsCapturedBeforeDispatcherBatch()
    {
        var monitor = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "MainWindowViewModel.CanMonitor.cs"));
        Assert.Contains("CanFrame? TxAck, DateTimeOffset? TxAckAtUtc", monitor);
        Assert.Contains(
            "new CanDisplayEvent(null, frame, DateTimeOffset.UtcNow)", monitor);
        var row = monitor.IndexOf(
            "if (entry.TxAck is { } sent)", StringComparison.Ordinal);
        Assert.True(row >= 0);
        Assert.Contains("entry.TxAckAtUtc",
            monitor[row..Math.Min(monitor.Length, row + 650)]);
        Assert.DoesNotContain("DateTimeOffset.Now.ToString",
            monitor[row..Math.Min(monitor.Length, row + 650)]);
    }

    [Fact]
    public void PhysicalCanEvidenceLossCannotBeCausedByOptionalMonitorBackpressure()
    {
        var hardware = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "HardwareConnectionService.cs"));
        var uds = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "HardwareConnectionService.Uds.cs"));
        Assert.Contains(
            "CanSubscriptionDropped => _hub?.EvidenceDropped ?? 0", hardware);
        var observer = hardware.IndexOf("private async Task ObserveBusAsync(",
            StringComparison.Ordinal);
        Assert.True(observer >= 0);
        Assert.Contains("EvidenceCritical = true",
            hardware[observer..Math.Min(hardware.Length, observer + 1100)]);
        Assert.Contains("_originalHubDrops = owner.CanSubscriptionDropped;", uds);
        Assert.Contains("_owner.CanSubscriptionDropped != _originalHubDrops", uds);
        // Other hub subscribers still report their own LostFrames;
        // the production certificate and DID read use the physical station
        // subscription, never a WPF grid's queue overflow as ECU loss.
        Assert.DoesNotContain("CanSubscriptionDropped => _hub?.TotalDropped",
            hardware);
    }

    [Fact]
    public void SharedMcuStatusReadbackCannotPoisonHardwareCacheAfterUsbFault()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "HardwareConnectionService.McuBroadcast.cs"));
        var start = source.IndexOf(
            "private async Task<McuBroadcastSnapshot> ReadMcuBroadcastLockedAsync(",
            StringComparison.Ordinal);
        var end = source.IndexOf("public async Task<McuBroadcastSnapshot> ReadMcuBroadcastAsync(",
            start, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = source[start..end];
        Assert.Contains("var requestedEpoch = CurrentStationEpoch;", body);
        Assert.Contains("var requestedUsb = _usb;", body);
        Assert.Contains("await requestedUsb.RequestAsync(StationBroadcastProtocol.Status", body);
        Assert.Contains("requestedEpoch != CurrentStationEpoch", body);
        Assert.Contains("!ReferenceEquals(_usb, requestedUsb)", body);
        var post = body.IndexOf("requestedEpoch != CurrentStationEpoch",
            StringComparison.Ordinal);
        var cache = body.IndexOf("ObserveMcuBroadcastTable(",
            StringComparison.Ordinal);
        Assert.True(post >= 0 && cache > post,
            "Former USB 0x53 replies must be rejected before MCU cache mutation.");
        Assert.DoesNotContain("StationBroadcastProtocol.Stop", body);
    }

    [Fact]
    public void McuPeriodicReadbackCannotRefreshTheWrongUsbGeneration()
    {
        var monitor = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "MainWindowViewModel.CanMonitor.cs"));
        var start = monitor.IndexOf(
            "public async Task RefreshMcuBroadcastMonitorAsync()",
            StringComparison.Ordinal);
        var end = monitor.IndexOf(
            "private void InitializeCanMonitorUi()", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var query = monitor[start..end];

        // 0x53 readback is informational only, not a permission to stop
        // or reconfigure the MCU. A stale completion after replug must
        // never populate the new station's periodic CAN table.
        Assert.Contains("var requestedEpoch = _hardware.CurrentStationEpoch;", query);
        Assert.Contains("var board = await _hardware.TryReadMcuBroadcastForMonitorAsync();", query);
        Assert.Contains("if (board is null)", query);
        var transport = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "HardwareConnectionService.McuBroadcast.cs"));
        var optional = transport.IndexOf(
            "public async Task<McuBroadcastSnapshot?> TryReadMcuBroadcastForMonitorAsync(",
            StringComparison.Ordinal);
        Assert.True(optional >= 0);
        var optionalBody = transport[optional..Math.Min(transport.Length, optional + 850)];
        Assert.Contains("_lifecycle.WaitAsync(0, ct)", optionalBody);
        Assert.Contains("return null;", optionalBody);
        Assert.Contains("ReadMcuBroadcastLockedAsync(ct)", optionalBody);
        Assert.DoesNotContain("StationBroadcastProtocol.Stop", optionalBody);
        Assert.Contains("_hardware.CurrentStationEpoch != requestedEpoch", query);
        var guardAt = monitor.IndexOf(
            "private bool StationBusyForOptionalMcuReadback",
            StringComparison.Ordinal);
        Assert.True(guardAt >= 0 && guardAt < start);
        var guard = monitor[guardAt..start];
        Assert.Contains("_hardware.IsFlashSecuritySensitive", guard);
        Assert.Contains("_hardware.IsTestRunApproved", guard);
        Assert.Contains("_hardware.IsManualCanBatchApproved", guard);
        Assert.Contains("_hardware.HasManualCanRowLeases", guard);
        Assert.Contains("_hardware.IsManualKeyActionApproved", guard);
        Assert.Equal(2, query.Split(
            "if (StationBusyForOptionalMcuReadback)",
            StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("StopMcuBroadcast", query);
        Assert.DoesNotContain("SetMcuBroadcast", query);
    }

    [Fact]
    public void NarrowDockNeverHidesTimeIdDataOrCount()
    {
        var document = ReadMonitor();
        var grid = Assert.Single(document.Descendants(),
            x => x.Name.LocalName == "DataGrid" &&
                 (string?)x.Attributes().FirstOrDefault(a =>
                     a.Name.LocalName == "Name")?.Value == "CanTable");
        var columns = grid.Descendants()
            .Where(x => x.Name.LocalName == "DataGridTextColumn")
            .Select(x => (string?)x.Attribute("Header"))
            .ToArray();
        Assert.Equal(new[] { "时间", "ID", "DATA", "次数" }, columns);
        var bindings = grid.Descendants()
            .Where(x => x.Name.LocalName == "DataGridTextColumn")
            .Select(x => BindingPath(x)).ToArray();
        Assert.Equal(new[]
        {
            "MonitorTime", "Id",
            "SpacedData", "CountDisplay"
        }, bindings);
        Assert.DoesNotContain(grid.Descendants().Where(x =>
            x.Name.LocalName == "DataGridTextColumn"),
            x => BindingPath(x) == "CompactData");
        Assert.Null(grid.Attribute("SizeChanged"));
        Assert.Null(grid.Attribute("ColumnSizer"));
        Assert.Equal("FullRow", (string?)grid.Attribute("SelectionUnit"));
    }

    [Fact]
    public void CanHeadersUseChineseUiFontNotMonospacedByteFont()
    {
        var document = ReadMonitor();
        var headers = Assert.Single(document.Descendants(),
            x => x.Name.LocalName == "Style" &&
                (string?)x.Attributes().FirstOrDefault(a =>
                    a.Name.LocalName == "Key")?.Value == "CanMonitorHeaderCell");
        Assert.Equal("{x:Type DataGridColumnHeader}",
            (string?)headers.Attribute("TargetType"));
        Assert.Contains(headers.Elements(), x =>
            (string?)x.Attribute("Property") == "FontFamily" &&
            (string?)x.Attribute("Value") == "{StaticResource UiFont}");

        var grids = document.Descendants()
            .Where(x => x.Name.LocalName == "DataGrid").ToArray();
        Assert.Equal(2, grids.Length);
        Assert.All(grids, grid =>
        {
            Assert.Equal("36", (string?)grid.Attribute("ColumnHeaderHeight"));
            Assert.Equal("{StaticResource CanMonitorHeaderCell}",
                (string?)grid.Attribute("ColumnHeaderStyle"));
        });
        Assert.Equal("Consolas", (string?)grids[0].Attribute("FontFamily"));
    }

    [Fact]
    public void EngineeringShellHasOneIndependentCanMonitorInsteadOfDuplicateEventGrid()
    {
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "MainWindow.xaml"));
        Assert.Single(document.Descendants(),
            x => x.Name.LocalName == "EngineeringCanMonitorView");
        Assert.DoesNotContain(document.Descendants(),
            x => x.Name.LocalName == "TabItem" &&
                (string?)x.Attribute("Header") == "CAN 事件");
        // TEST execution facts are still visible separately.
        Assert.Contains(document.Descendants(),
            x => x.Name.LocalName == "TabItem" &&
                (string?)x.Attribute("Header") == "运行时间线");
    }

    [Fact]
    public void MonitorToolbarSupportsFilteringPauseClearAndCopy()
    {
        var document = ReadMonitor();
        var text = document.ToString();
        Assert.Contains("Filter_Changed", text);
        Assert.Contains("IdSearch_TextChanged", text);
        Assert.Contains("Pause_Changed", text);
        Assert.Contains("Clear_Click", text);
        Assert.Contains("CopyRow_Click", text);
        Assert.Contains("CopyData_Click", text);
        Assert.Contains("AutoFollow", text);
        Assert.Contains("MonitorSelectedSignals", text);
        var search = Assert.Single(document.Descendants(),
            x => x.Name.LocalName == "TextBox" &&
                (string?)x.Attributes().FirstOrDefault(a =>
                    a.Name.LocalName == "Name")?.Value == "IdSearch");
        Assert.Equal("查 ID", (string?)search.Attribute("PlaceholderText"));
        Assert.DoesNotContain(document.Descendants(),
            x => x.Name.LocalName == "TextBlock" &&
                (string?)x.Attribute("Text") == "查 ID");
    }
}
