using System.IO;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class EngineeringCanMonitorContractsTests
{
    private static XDocument ReadMonitor()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "EngineeringCanMonitorView.xaml");
        return XDocument.Load(path);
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
            .Select(x => (string?)x.Attribute("Binding")).ToArray();
        Assert.Equal(new[]
        {
            "{Binding MonitorTime}", "{Binding Id}",
            "{Binding SpacedData}", "{Binding CountDisplay}"
        }, bindings);
        Assert.DoesNotContain(grid.Descendants().Where(x =>
            x.Name.LocalName == "DataGridTextColumn"),
            x => (string?)x.Attribute("Binding") == "{Binding CompactData}");
        Assert.Null(grid.Attribute("SizeChanged"));
        Assert.Equal("Auto", (string?)grid.Attribute(
            "ScrollViewer.HorizontalScrollBarVisibility"));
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
    }
}
