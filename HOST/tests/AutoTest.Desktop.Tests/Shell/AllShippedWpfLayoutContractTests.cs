using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class AllShippedWpfLayoutContractTests
{
    [Fact]
    public void AllShippedXamlParsesAndTablesHaveReadableHeaderHeight()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "UiAuditContracts");
        var files = Directory.EnumerateFiles(dir, "*.xaml",
            SearchOption.AllDirectories).ToArray();
        Assert.True(files.Length >= 45, "Missing full WPF layout contract inputs.");
        foreach (var path in files)
        {
            var doc = XDocument.Load(path);
            Assert.NotNull(doc.Root);
            foreach (var grid in doc.Descendants().Where(x =>
                x.Name.LocalName == "DataGrid"))
            {
                var raw = (string?)grid.Attribute("ColumnHeaderHeight");
                if (raw is null) continue;
                Assert.True(double.TryParse(raw, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var height) &&
                    height >= 34, path + ": header may clip Chinese labels (" +
                    raw + ").");
            }
        }
    }

    [Fact]
    public void TestWorkAreaHasOneSemanticTitleAndActualCaseCount()
    {
        var path = Path.Combine(AppContext.BaseDirectory,
            "UiAuditContracts", "Desktop", "Testing",
            "TestProjectWorkbenchView.xaml");
        var doc = XDocument.Load(path);
        Assert.Contains(doc.Descendants(), x => x.Name.LocalName == "TextBlock" &&
            (string?)x.Attribute("Text") == "TEST 顺序");
        Assert.Contains(doc.Descendants(), x => x.Name.LocalName == "TextBlock" &&
            ((string?)x.Attribute("Text"))?.Contains("TotalCount",
                StringComparison.Ordinal) == true);
    }
}
