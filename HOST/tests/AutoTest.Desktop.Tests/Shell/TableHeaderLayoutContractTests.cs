using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Guard real WPF layout constraints for narrow CAN and other compact grids.
/// Static checks cannot replace a DPI-aware Windows launch, but they prevent
/// recurrence of 10,7 padding in a 30-DIP Chinese column header.
/// </summary>
public sealed class TableHeaderLayoutContractTests
{
    private static string? BindingPath(System.Xml.Linq.XElement element) =>
        ((string?)element.Attribute("Binding"))?.Replace("{Binding ", "").TrimEnd('}');

    private static XDocument Workbench(string file) => XDocument.Load(
        Path.Combine(AppContext.BaseDirectory, "WorkbenchContracts", file));

    private static string Setter(XElement style, string property) =>
        style.Elements().FirstOrDefault(x => x.Name.LocalName == "Setter" &&
            (string?)x.Attribute("Property") == property)?
            .Attribute("Value")?.Value ?? "";

    [Fact]
    public void GlobalTableHeadersUseCenteredChineseTypographyAndCompactPadding()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "AppResourceContracts", "Desktop", "Themes", "Controls", "Tables.xaml");
        var document = XDocument.Load(path);
        var style = Assert.Single(document.Descendants(), x =>
            x.Name.LocalName == "Style" &&
            ((string?)x.Attribute("TargetType"))?.Contains("DataGridColumnHeader",
                StringComparison.Ordinal) == true);
        Assert.Equal("Center", Setter(style, "VerticalContentAlignment"));
        Assert.Contains("UiFont", Setter(style, "FontFamily"));
        Assert.Equal("8,3", Setter(style, "Padding"));
    }

    [Fact]
    public void CompactCanTableDoesNotClipTimeIdDataOrCountHeaders()
    {
        var document = Workbench("EngineeringCanMonitorView.xaml");
        var grid = Assert.Single(document.Descendants(), x =>
            x.Name.LocalName == "DataGrid" &&
            x.Attributes().Any(a => a.Name.LocalName == "Name" &&
                a.Value == "CanTable"));
        Assert.True(double.Parse((string?)grid.Attribute("ColumnHeaderHeight") ?? "0",
            System.Globalization.CultureInfo.InvariantCulture) >= 34);
        Assert.True(double.Parse((string?)grid.Attribute("RowHeight") ?? "0",
            System.Globalization.CultureInfo.InvariantCulture) >= 26);
        Assert.Null(grid.Attribute("ColumnSizer"));
        var columns = grid.Descendants()
            .Where(x => x.Name.LocalName == "DataGridTextColumn").ToArray();
        Assert.Equal(new[] { "时间", "ID", "DATA", "次数" },
            columns.Select(x => (string?)x.Attribute("Header")));
        Assert.Equal(new[] { "MonitorTime", "Id", "SpacedData", "CountDisplay" },
            columns.Select(x => BindingPath(x)));
        Assert.True(double.Parse((string?)columns[2].Attribute("Width") ?? "0",
            System.Globalization.CultureInfo.InvariantCulture) >= 220);
    }

    [Fact]
    public void FlashHeaderStyleCentersTextEvenWithOwnResourceOverride()
    {
        var doc = Workbench("FlashLabWindow.xaml");
        var style = Assert.Single(doc.Descendants(), x =>
            x.Name.LocalName == "Style" &&
            (string?)x.Attribute("TargetType") == "DataGridColumnHeader");
        Assert.Equal("Center", Setter(style, "VerticalContentAlignment"));
    }
}
