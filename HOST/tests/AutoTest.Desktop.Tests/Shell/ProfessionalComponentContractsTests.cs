using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Real XAML/package acceptance boundaries for the personal-use professional
/// workbench. Static checks complement, never replace, a Windows Release build.
/// </summary>
public sealed class ProfessionalComponentContractsTests
{
    private static XDocument View(string file) => XDocument.Load(
        Path.Combine(AppContext.BaseDirectory, "WorkbenchContracts", file));

    private static XElement Named(XDocument document, string name) =>
        Assert.Single(document.Descendants().Where(x =>
            (string?)x.Attribute(XName.Get("Name",
                "http://schemas.microsoft.com/winfx/2006/xaml")) == name));

    [Fact]
    public void RealTestHierarchyUsesProfessionalTreeGridAndNativeMultiSelection()
    {
        var editor = View("TestEditorView.xaml");
        var tree = Named(editor, "ProfessionalStepsTree");
        Assert.Equal("SfTreeGrid", tree.Name.LocalName);
        Assert.Equal("{Binding StepRoots}", (string?)tree.Attribute("ItemsSource"));
        Assert.Equal("Children", (string?)tree.Attribute("ChildPropertyName"));
        Assert.Equal("Extended", (string?)tree.Attribute("SelectionMode"));
        Assert.Equal("Row", (string?)tree.Attribute("SelectionUnit"));
        Assert.Equal("ProfessionalStepsTree_SelectionChanged",
            (string?)tree.Attribute("SelectionChanged"));
        Assert.Contains(tree.Descendants(),
            col => col.Name.LocalName == "TreeGridTextColumn" &&
                (string?)col.Attribute("MappingName") == "DisplayLabel");
    }

    [Fact]
    public void NarrowTestEditorKeepsSearchAndPrimaryActionInCompactToolbar()
    {
        var editor = View("TestEditorView.xaml");
        var search = Named(editor, "StepSearch");
        Assert.Equal("TextBox", search.Name.LocalName);
        Assert.Equal("0", (string?)search.Attribute("Grid.Column"));
        var add = Named(editor, "AddStepButton");
        Assert.Equal("2", (string?)add.Attribute("Grid.Column"));
        var overflow = Assert.Single(editor.Descendants().Where(x =>
            x.Name.LocalName == "Button" &&
            (string?)x.Attribute("Click") == "StepActions_Click"));
        Assert.Equal("3", (string?)overflow.Attribute("Grid.Column"));
        Assert.Contains(overflow.Descendants(), x =>
            x.Name.LocalName == "MenuItem" &&
            (string?)x.Attribute("Header") == "TEST 顺序");
        Assert.Contains(overflow.Descendants(), x =>
            x.Name.LocalName == "MenuItem" &&
            (string?)x.Attribute("Command") == "{Binding InsertPublicFlowCommand}");
    }

    [Fact]
    public void EngineeringCanAndInspectorAreIndependentProfessionalDocks()
    {
        var shell = View("MainWindow.xaml");
        var dock = Named(shell, "EngineeringToolDocks");
        Assert.Equal("DockingManager", dock.Name.LocalName);
        Assert.Equal("True", (string?)dock.Attribute("PersistState"));
        var can = Named(shell, "EngineeringCanMonitor");
        Assert.Equal("EngineeringCanMonitorView", can.Name.LocalName);
        Assert.Contains(dock.Descendants(), child => child == can);
        var inspector = Named(shell, "InspectorDock");
        Assert.Contains(dock.Descendants(), child => child == inspector);
        // Syncfusion defaults dock children to a tiny width unless explicitly
        // sized. A successful XAML parse alone did not catch unusable panels.
        var dockWidth = XName.Get("DesiredWidthInDockedMode", dock.Name.NamespaceName);
        Assert.True(double.TryParse((string?)can.Attribute(dockWidth), out var canWidth) &&
            canWidth >= 300, "CAN monitor must have a usable default width.");
        Assert.True(double.TryParse((string?)inspector.Attribute(dockWidth), out var inspectorWidth) &&
            inspectorWidth >= 300, "Step inspector must have a usable default width.");
        Assert.Contains(shell.Descendants(), x =>
            x.Name.LocalName == "Grid" &&
            (string?)x.Attribute("Name") != "CanTable");
    }

    [Fact]
    public void CanAndResourceListsUseRealSyncfusionDataGridNotSkinOnly()
    {
        var can = View("EngineeringCanMonitorView.xaml");
        var table = Named(can, "CanTable");
        Assert.Equal("SfDataGrid", table.Name.LocalName);
        Assert.Equal("False", (string?)table.Attribute("AllowEditing"));
        Assert.Equal(new[] { "MonitorTime", "Id", "SpacedData", "CountDisplay" },
            table.Descendants().Where(x => x.Name.LocalName == "GridTextColumn")
                .Select(x => (string?)x.Attribute("MappingName")));
    }

    [Fact]
    public void BothApplicationsHaveSeparateFluentResources()
    {
        foreach (var app in new[] { "Desktop", "Production" })
        {
            var file = Path.Combine(AppContext.BaseDirectory,
                "AppResourceContracts", app, "App.xaml");
            var resource = XDocument.Load(file);
            Assert.Contains(resource.Descendants(),
                x => x.Name.LocalName == "ThemesDictionary");
            Assert.Contains(resource.Descendants(),
                x => x.Name.LocalName == "ControlsDictionary");
        }
    }
    [Fact]
    public void DbcAndUdsMaintainNativeEditableGridContractUnderFluentSkin()
    {
        var dbc = View("DbcWorkbenchView.xaml");
        foreach (var name in new[] { "MessageGrid", "SignalGrid", "EnumGrid" })
        {
            var grid = Named(dbc, name);
            Assert.Equal("DataGrid", grid.Name.LocalName);
            Assert.Equal("http://schemas.lepo.co/wpfui/2022/xaml",
                grid.Name.NamespaceName);
            Assert.Contains(grid.Descendants(), x =>
                x.Name.LocalName == "DataGridTextColumn" ||
                x.Name.LocalName == "DataGridTemplateColumn");
        }
        var uds = View("UdsWorkbenchWindow.xaml");
        var requests = Named(uds, "ServiceGrid");
        Assert.Equal("DataGrid", requests.Name.LocalName);
        Assert.Equal("http://schemas.lepo.co/wpfui/2022/xaml",
            requests.Name.NamespaceName);
        Assert.Equal("Selected_Changed",
            (string?)requests.Attribute("SelectionChanged"));
    }

    [Fact]
    public void DecodedCanSignalsStayBoundAndViewDoesNotOverlayStaleEmptyHint()
    {
        var monitor = View("EngineeringCanMonitorView.xaml");
        var signals = Named(monitor, "DecodedSignalsTable");
        Assert.Equal("{Binding MonitorSelectedSignals}",
            (string?)signals.Attribute("ItemsSource"));
        Assert.DoesNotContain(monitor.Descendants(),
            x => x.Name.LocalName == "DataTrigger" &&
                ((string?)x.Attribute("Binding"))?.Contains("HasItems",
                    StringComparison.Ordinal) == true);
    }

}
