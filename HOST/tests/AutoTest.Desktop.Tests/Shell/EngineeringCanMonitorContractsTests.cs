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
            x => x.Name.LocalName == "SfDataGrid" &&
                 (string?)x.Attributes().FirstOrDefault(a =>
                     a.Name.LocalName == "Name")?.Value == "CanTable");
        var columns = grid.Descendants()
            .Where(x => x.Name.LocalName == "GridTextColumn")
            .Select(x => (string?)x.Attribute("HeaderText"))
            .ToArray();
        Assert.Equal(new[] { "时间", "ID", "Data", "次数" }, columns);
        var bindings = grid.Descendants()
            .Where(x => x.Name.LocalName == "GridTextColumn")
            .Select(x => (string?)x.Attribute("MappingName")).ToArray();
        Assert.Equal(new[]
        {
            "MonitorTime", "Id",
            "SpacedData", "CountDisplay"
        }, bindings);
        Assert.DoesNotContain(grid.Descendants().Where(x =>
            x.Name.LocalName == "GridTextColumn"),
            x => (string?)x.Attribute("MappingName") == "CompactData");
        Assert.Null(grid.Attribute("SizeChanged"));
        Assert.Equal("None", (string?)grid.Attribute("ColumnSizer"));
        Assert.Equal("Row", (string?)grid.Attribute("SelectionUnit"));
    }

    [Fact]
    public void SyncfusionCanHeadersUseChineseUiFontNotMonospacedByteFont()
    {
        var document = ReadMonitor();
        var headers = Assert.Single(document.Descendants(),
            x => x.Name.LocalName == "Style" &&
                (string?)x.Attributes().FirstOrDefault(a =>
                    a.Name.LocalName == "Key")?.Value == "CanMonitorHeaderCell");
        Assert.Equal("{x:Type syncfusion:GridHeaderCellControl}",
            (string?)headers.Attribute("TargetType"));
        Assert.Contains(headers.Elements(), x =>
            (string?)x.Attribute("Property") == "FontFamily" &&
            (string?)x.Attribute("Value") == "{StaticResource UiFont}");

        var grids = document.Descendants()
            .Where(x => x.Name.LocalName == "SfDataGrid").ToArray();
        Assert.Equal(2, grids.Length);
        Assert.All(grids, grid =>
        {
            Assert.Equal("36", (string?)grid.Attribute("HeaderRowHeight"));
            Assert.Equal("{StaticResource CanMonitorHeaderCell}",
                (string?)grid.Attribute("HeaderStyle"));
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
