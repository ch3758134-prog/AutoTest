using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using System.Reflection;
using AutoTest.Records.Operator;
using AutoTest.Desktop.Shell;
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
        Assert.Single(document.Descendants(), x =>
            (string?)x.Attribute(XName.Get("Name",
                "http://schemas.microsoft.com/winfx/2006/xaml")) == name);

    [Fact]
    public void InspectionCaseEvidenceOpensFromPinnedStorageBeforeLegacyProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-inspection-evidence-locator-" + Guid.NewGuid().ToString("N"));
        var inspectionRoot = Path.Combine(root, "inspections");
        var authoredProject = Path.Combine(root, "ecu-project");
        var dateFolder = Path.Combine(inspectionRoot, "20261216");
        Directory.CreateDirectory(dateFolder);
        Directory.CreateDirectory(Path.Combine(inspectionRoot, "test-records"));
        Directory.CreateDirectory(Path.Combine(authoredProject, "test-records"));
        var inspectionDb = Path.Combine(inspectionRoot, "test-records",
            "r1-records.sqlite");
        var legacyDb = Path.Combine(authoredProject, "test-records",
            "r1-records.sqlite");
        try
        {
            // Locator tests only path ownership, not SQLite contents.
            File.WriteAllBytes(inspectionDb, [1]);
            File.WriteAllBytes(legacyDb, [1]);
            var run = Guid.NewGuid();
            var row = new ProductionInspectionArchive.InspectionHistoryEntry(
                run, "ECU-LOCATION", DateTimeOffset.UtcNow, null, "未结案",
                "HydEPB", Path.Combine(authoredProject, "HydEPB.autotest"),
                "", "", [], [], Path.Combine(dateFolder, run.ToString("N") + ".json"),
                null, "");
            var method = typeof(ProductionInspectionHistoryWindow).GetMethod(
                "LocateCaseEvidenceRoot",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(method);
            Assert.Equal(inspectionRoot, (string?)method!.Invoke(null, [row]));
            File.Delete(inspectionDb);
            Assert.Equal(authoredProject, (string?)method.Invoke(null, [row]));
            File.Delete(legacyDb);
            Assert.Null(method.Invoke(null, [row]));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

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
        var columnSizer = (string?)tree.Attribute("ColumnSizer");
        Assert.True(Enum.TryParse<Syncfusion.UI.Xaml.TreeGrid.TreeColumnSizer>(
            columnSizer, out var parsedSizer),
            $"'{columnSizer}' is not a supported Syncfusion TreeColumnSizer value.");
        Assert.Equal(Syncfusion.UI.Xaml.TreeGrid.TreeColumnSizer.AutoFillColumn,
            parsedSizer);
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
        var overflow = Assert.Single(editor.Descendants(), x =>
            x.Name.LocalName == "Button" &&
            (string?)x.Attribute("Click") == "StepActions_Click");
        Assert.Equal("3", (string?)overflow.Attribute("Grid.Column"));
        Assert.Contains(overflow.Descendants(), x =>
            x.Name.LocalName == "MenuItem" &&
            (string?)x.Attribute("Header") == "TEST 顺序");
        Assert.Contains(overflow.Descendants(), x =>
            x.Name.LocalName == "MenuItem" &&
            (string?)x.Attribute("Command") == "{Binding InsertPublicFlowCommand}");
    }

    [Fact]
    public void LiveCanMonitorHasOneResizableHostAndTestPropertiesStayInPopup()
    {
        var shell = View("MainWindow.xaml");
        var can = Named(shell, "EngineeringCanMonitor");
        Assert.Equal("EngineeringCanMonitorView", can.Name.LocalName);
        Assert.Equal("2", (string?)can.Attribute("Grid.Column"));
        Assert.DoesNotContain(shell.Descendants(),
            element => element.Name.LocalName == "DockingManager");
        Assert.DoesNotContain(shell.Descendants(),
            element => (string?)element.Attribute(XName.Get("Name",
                "http://schemas.microsoft.com/winfx/2006/xaml")) == "InspectorDock");

        var editor = View("TestEditorView.xaml");
        var overlay = Named(editor, "StepPropertyOverlay");
        Assert.Equal("Grid", overlay.Name.LocalName);
        var propertyCard = Named(editor, "StepPropertyCard");
        Assert.Contains(overlay.Descendants(), element => element == propertyCard);
        Assert.Contains(overlay.Descendants(),
            element => (string?)element.Attribute(XName.Get("Name",
                "http://schemas.microsoft.com/winfx/2006/xaml")) == "StepPropertyHost");
    }

    [Fact]
    public void RemovedSideInspectorsKeepTheirRealActionsInOwningPages()
    {
        var testProject = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "UiAuditContracts", "Desktop", "Testing", "TestProjectWorkbenchView.xaml"));
        Assert.Contains(testProject.Descendants(),
            element => (string?)element.Attribute("Command") ==
                "{Binding PreflightSelectedCommand}");

        var projectHome = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "UiAuditContracts", "Desktop", "Shell", "ProjectOverviewView.xaml"));
        Assert.Contains(projectHome.Descendants(),
            element => (string?)element.Attribute("Command") ==
                "{Binding SaveEngineeringProjectInfoCommand}");
        foreach (var field in new[] { "EngineeringNameDraft", "EngineeringModelDraft",
                    "EngineeringCustomerDraft" })
            Assert.Contains(projectHome.Descendants(), element =>
                ((string?)element.Attribute("Text"))?.Contains(field,
                    StringComparison.Ordinal) == true);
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
    public void EngineerRunToAndSingleStepDoNotLoseClicksDuringAutosave()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        var runTo = source.IndexOf("private async Task RunToSelectedStepInteractiveAsync()",
            StringComparison.Ordinal);
        var runOne = source.IndexOf("private async Task RunSelectedStepInteractiveAsync()",
            runTo, StringComparison.Ordinal);
        var real = source.IndexOf("private async Task RunRealAsync(", runOne,
            StringComparison.Ordinal);
        Assert.True(runTo >= 0 && runOne > runTo && real > runOne);
        var to = source[runTo..runOne];
        var one = source[runOne..real];
        Assert.DoesNotContain("|| IsBusy ||", to);
        Assert.Contains("await RunCurrentCaseInteractiveAsync();", to);
        Assert.Contains("var saving = _saveCompletion?.Task;", one);
        Assert.Contains("await saving;", one);
        Assert.Contains("SelectedItem?.Step?.Id != selected", one);
        Assert.Contains("await SaveForCloseAsync()", one);
        Assert.Contains("RunRealAsync(singleStep: true)", one);
        Assert.Contains("_runLaunchPending = true;", one);
        Assert.Contains("_runLaunchPending = false;", one);
        Assert.Contains("if (_runLaunchCancelled) return;", one);
        Assert.Contains("RefreshCommands();", one);
        Assert.Contains("(!IsBusy || _saveCompletion is not null)", source);
    }

    [Fact]
    public void ClickingExistingTestRowDoesNotRescanTheEntireCaseTree()
    {
        var editor = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "TestEditorViewModel.cs"));
        var start = editor.IndexOf("public void SelectItem(StepTreeItem? requested)",
            StringComparison.Ordinal);
        var end = editor.IndexOf("private void SelectProjection(", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var selection = editor[start..end];
        Assert.Contains("_stepRowsByItem.ContainsKey(requested)", selection);
        Assert.Contains("desired.Value.FindIn(StepRoots)", selection);
        Assert.Contains("_interaction.TryNavigate", selection);
        // The expensive traversal remains only as a fallback for a stale
        // tree object; pending dialog navigation rules are unchanged.
        var toggle = editor.IndexOf("public void ToggleExpansion(", StringComparison.Ordinal);
        var toggleEnd = editor.IndexOf("public ObservableCollection<TestTargetMapping>",
            toggle, StringComparison.Ordinal);
        Assert.True(toggle >= 0 && toggleEnd > toggle);
        Assert.DoesNotContain("wanted.Value.FindIn(StepRoots)",
            editor[toggle..toggleEnd]);
    }

    [Fact]
    public void DbcIdPickerUsesCurrentMonitorWorkAreaOnMultiDpiWorkstations()
    {
        var picker = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "RecordLocationContracts",
            "DbcReferencePicker.xaml.cs"));
        Assert.Contains("DesktopWindowSizing.VisibleWorkArea(SelectionButton)", picker);
        Assert.Contains("Math.Max(180, work.Width - 36)", picker);
        Assert.Contains("Math.Max(200, work.Height - 72)", picker);
        Assert.DoesNotContain("Math.Max(350,", picker);
        Assert.DoesNotContain("var work = SystemParameters.WorkArea;", picker);
        Assert.NotNull(typeof(AutoTest.Desktop.Shell.DesktopWindowSizing)
            .GetMethod("VisibleWorkArea",
                new[] { typeof(System.Windows.FrameworkElement) }));
        var popup = View("DbcReferencePicker.xaml");
        Assert.Equal("Popup", Named(popup, "ChoicePopup").Name.LocalName);
        Assert.NotNull(Named(popup, "ChoicePanel"));
    }

    [Fact]
    public void PropertyInspectorWheelCannotChangeClosedPhysicalActionDropdown()
    {
        var inspector = View("TestStepInspector.xaml");
        Assert.Equal("Inspector_PreviewMouseWheel",
            (string?)inspector.Root!.Attribute("PreviewMouseWheel"));
        Assert.NotNull(Named(inspector, "InspectorScroll"));
        var code = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "RecordLocationContracts",
            "TestStepInspector.xaml.cs"));
        Assert.Contains("private void Inspector_PreviewMouseWheel(", code);
        Assert.Contains("if (picker.IsDropDownOpen) return;", code);
        Assert.Contains("e.Handled = true;", code);
        Assert.Contains("InspectorScroll.ScrollToVerticalOffset(", code);
        // KEY_SIM operation modes are deliberate tiles, never a wheel-bound
        // incremental selection with an implicit GPIO action.
        Assert.Equal("RadioButton", Named(inspector, "KeyHoldMode").Name.LocalName);
        Assert.Equal("RadioButton", Named(inspector, "KeyReleaseMode").Name.LocalName);
    }

    [Fact]
    public void LegacyCanEditorCannotSilentlyReplaceBadStoredPayloadWithZeroBytes()
    {
        var editor = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "RecordLocationContracts",
            "TestStepInspector.xaml.cs"));
        var start = editor.IndexOf("if (bytesText.Length == 0 && stored.Length > 0)",
            StringComparison.Ordinal);
        var end = editor.IndexOf("UpdateCanFramePreview();", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var restoration = editor[start..end];
        Assert.Contains("bytesText = stored.StartsWith(\"HEX:\"", restoration);
        Assert.Contains("原 DATA 格式无效，已保留原文", restoration);
        Assert.Contains("if (bytesText.Length == 0 && stored.Length == 0)",
            restoration);
        Assert.DoesNotContain("旧 DATA 未能解析，已按当前报文长度填充 00", restoration);
        // The only value persisted to a real ECU CAN step is re-parsed and
        // rejected unless it is actual bounded HEX, never a preview guess.
        Assert.Contains("var bytes = ParseHex(RawCanDataInput.Text, 8);", editor);
        Assert.Contains("\"HEX:\" + Convert.ToHexString(bytes)", editor);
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


    [Fact]
    public void ActualEngineeringExecutionTimelineUsesProfessionalReadOnlyGrid()
    {
        var shell = View("MainWindow.xaml");
        var grid = Named(shell, "RunFactsGrid");
        Assert.Equal("SfDataGrid", grid.Name.LocalName);
        Assert.Equal("{Binding ActiveEditorTab.Editor.RunFactRows}",
            (string?)grid.Attribute("ItemsSource"));
        Assert.Equal("False", (string?)grid.Attribute("AllowEditing"));
        Assert.Equal("AutoLastColumnFill", (string?)grid.Attribute("ColumnSizer"));
        Assert.Equal(new[] { "Type", "Status", "Actual", "Detail" },
            grid.Descendants().Where(element =>
                    element.Name.LocalName == "GridTextColumn")
                .Select(element => (string?)element.Attribute("MappingName")));
        Assert.DoesNotContain(shell.Descendants(),
            element => element.Name.LocalName == "DataGrid" &&
                (string?)element.Attribute("ItemsSource") ==
                "{Binding ActiveEditorTab.Editor.RunFactRows}");
    }

    [Fact]
    public void EngineeringProjectExposesEditableScannerFieldStructure()
    {
        var overview = XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "UiAuditContracts", "Desktop", "Shell", "ProjectOverviewView.xaml"));
        Assert.Contains(overview.Descendants(), element =>
            (string?)element.Attribute("Text") ==
                "{Binding EngineeringBarcodeStructureDraft,Mode=TwoWay,UpdateSourceTrigger=PropertyChanged}");
        Assert.Contains(overview.Descendants(), element =>
            (string?)element.Attribute("Command") ==
                "{Binding SaveEngineeringBarcodeCommand}");
        Assert.Equal(typeof(string),
            typeof(AutoTest.Desktop.Shell.MainWindowViewModel)
                .GetProperty("EngineeringBarcodeStructureDraft")?.PropertyType);
        Assert.NotNull(typeof(AutoTest.Desktop.Shell.MainWindowViewModel)
            .GetProperty("SaveEngineeringBarcodeCommand"));
    }

}
