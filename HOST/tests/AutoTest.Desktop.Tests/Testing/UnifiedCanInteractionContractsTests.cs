using System.Xml.Linq;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Testing;

/// <summary>
/// Protect one interaction contract across CAN transmitting, signal reading,
/// waveform selection and independent engineering monitoring. All checks use
/// the real WPF XAML, not a rendered mock control tree.
/// </summary>
public sealed class UnifiedCanInteractionContractsTests
{
    private static XDocument Read(string file) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", file));

    [Fact]
    public void SameCanIdFormattingIsUsedInGroupedSignalSelection()
    {
        Assert.Equal("0x123  车辆状态",
            DbcPresentation.FrameTitle(0x123, "车辆状态"));
        Assert.Equal("扩展帧 · DLC 8 · VehicleStatus",
            DbcPresentation.FrameDetail(true, 8,
                "VehicleStatus", "车辆状态"));
        Assert.Equal("Mot_L_current · A",
            DbcPresentation.SignalDetail("Mot_L_current", "左电机电流", "A"));
        Assert.Equal("A",
            DbcPresentation.SignalDetail("Mot_L_current", "Mot_L_current", "A"));
    }

    [Fact]
    public void CanSendingAndManualBenchSelectMessageBeforeSignalAssist()
    {
        var test = Read("TestStepInspector.xaml").ToString();
        var bench = Read("ManualBenchCanPropertiesView.xaml").ToString();
        Assert.True(test.IndexOf("x:Name=\"CanDbcPicker\"", StringComparison.Ordinal) <
            test.IndexOf("x:Name=\"RawCanDataInput\"", StringComparison.Ordinal));
        Assert.True(bench.IndexOf("x:Name=\"BenchDbcPicker\"", StringComparison.Ordinal) <
            bench.IndexOf("x:Name=\"SignalList\"", StringComparison.Ordinal));
        Assert.Contains("CAN 报文 · 先确定 ID", test);
        Assert.Contains("CAN 报文 · 先确定 ID", bench);
        Assert.Single(Read("DbcReferencePicker.xaml").Descendants(),
            x => x.Name.LocalName == "ListBox" &&
                (string?)x.Attribute(
                    XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) ==
                "MessagesList");
    }

    [Fact]
    public void MonitorRetainsRawBytesAndInspectsOnlySelectedIdSignals()
    {
        var monitor = Read("EngineeringCanMonitorView.xaml");
        var text = monitor.ToString();
        Assert.Contains("SpacedData", text);
        Assert.Contains("CountDisplay", text);
        Assert.NotNull(typeof(MainWindowViewModel.CanIdMonitorRow)
            .GetProperty("PeriodDisplay"));
        Assert.Contains("CanTable_SelectionChanged", text);
        Assert.Contains("MonitorSelectedSignals", text);
        Assert.Contains("MonitorSelectedFrameTitle", text);
        Assert.Contains("RawName", text);
        Assert.Contains("Quality", text);
        Assert.Contains("信号", text);

        // The full specialist tool uses the exact same selected frame and
        // signal values, not another flattened independently decoded list.
        var specialist = Read("CanMonitorView.xaml").ToString();
        Assert.Contains("SelectedCanMonitorFrame", specialist);
        Assert.Contains("MonitorSelectedSignals", specialist);
        Assert.Contains("MonitorSelectedFrameTitle", specialist);
        Assert.Contains("SpacedData", specialist);
        Assert.DoesNotContain("ItemsSource=\"{Binding DecodedCanRecords}\"", specialist);
    }

    [Fact]
    public void DbcPickerHasIndependentSearchAreaAndKeySimActionIsClickOnly()
    {
        var picker = Read("DbcReferencePicker.xaml").ToString();
        var inspector = Read("TestStepInspector.xaml").ToString();
        Assert.Contains("x:Name=\"ChoicePopup\"", picker);
        Assert.Contains("StaysOpen=\"False\"", picker);
        Assert.Contains("ChoiceList_PreviewKeyDown", picker);
        Assert.DoesNotContain("MaxHeight=\"355\"", picker);
        Assert.Contains("x:Name=\"KeyHoldMode\"", inspector);
        Assert.Contains("x:Name=\"KeyReleaseMode\"", inspector);
        Assert.Contains("x:Name=\"KeyWaitMode\"", inspector);
        Assert.Contains("RawKeyGrid_SizeChanged", inspector);
        Assert.DoesNotContain("x:Name=\"KeyActionInput\"", inspector);
    }

    [Fact]
    public void StepEditorUsesCenteredCategoryPickerAndFloatingInspector()
    {
        var editor = Read("TestEditorView.xaml");
        var xml = editor.ToString();
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var popup = Assert.Single(editor.Descendants(), e =>
            e.Name.LocalName == "Popup" &&
            (string?)e.Attribute(xaml + "Name") == "ActionPalette");
        Assert.Equal("False", (string?)popup.Attribute("StaysOpen"));
        Assert.Contains("PaletteCategory_SelectionChanged", popup.ToString());
        Assert.Contains("PaletteSearch_Changed", popup.ToString());
        Assert.Contains("PaletteSearch_KeyDown", popup.ToString());
        Assert.Contains("PaletteAction_Click", popup.ToString());
        Assert.Contains("PaletteSectionTitle", popup.ToString());
        Assert.Contains("PaletteHint", popup.ToString());
        Assert.Contains("添加测试步骤", popup.ToString());
        Assert.Contains("PaletteCategories", popup.ToString());
        Assert.Contains("PaletteItems", popup.ToString());
        Assert.DoesNotContain("ItemsControl.GroupStyle", popup.ToString());
        Assert.DoesNotContain("PaletteMoreButton", xml);
        Assert.Contains("StepPropertyOverlay", xml);
        Assert.Contains("HorizontalAlignment=\"Center\"", xml);
        Assert.Contains("VerticalAlignment=\"Center\"", xml);
        Assert.Contains("步骤属性", xml);
        Assert.DoesNotContain("CompactStepsList", xml);
        Assert.DoesNotContain("StepPropertyColumn", xml);
        Assert.DoesNotContain("当前步骤属性", xml);
    }
    [Fact]
    public void CanFollowScrollsOnlyOnFreshObservationOrExplicitFilterChange()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", "EngineeringCanMonitorView.xaml.cs"));
        var xaml = Read("EngineeringCanMonitorView.xaml").ToString();
        Assert.Contains("Checked=\"AutoFollow_Changed\"", xaml);
        Assert.Contains("Unchecked=\"AutoFollow_Changed\"", xaml);
        Assert.Contains("latest.LastOrder != _lastFollowedOrder", source);
        Assert.Contains("_lastFollowedOrder = latest.LastOrder;", source);
        Assert.Contains("_lastFollowedOrder = -1;", source);
        Assert.Contains("if (!string.Equals(FeedStatus.Text, status", source);
        Assert.Contains("SelectedDirection == \"MCU\" && _frozenRows is null", source);
    }

}
