using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Product navigation contracts for the current R1 engineer tools.
/// The normal waveform task is select DBC signal, capture, inspect A/B,
/// save a standard; optional TEST stimulus recipes stay collapsed.
/// Source-level WPF checks are not a substitute for Windows GUI/ECU tests.
/// </summary>
public sealed class SpecialistWorkbenchNavigationTests
{
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Read(string file) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", file));

    private static XElement Named(XDocument source, string name) =>
        Assert.Single(source.Descendants().Where(x =>
            (string?)x.Attribute(Xaml + "Name") == name));

    private static string? Command(XElement element) =>
        (string?)element.Attribute("Command");

    [Fact]
    public void MainMenuOpensDbcEditorWithoutPreselectingFileAction()
    {
        var menu = Assert.Single(Read("MainWindow.xaml").Descendants()
            .Where(x => x.Name.LocalName == "MenuItem" &&
                (string?)x.Attribute("Header") == "DBC 编辑器"));
        Assert.Contains("OpenDbcToolCommand", Command(menu));
        Assert.Empty(menu.Elements().Where(x => x.Name.LocalName == "MenuItem"));
    }

    [Fact]
    public void DbcEditorContainsCreateAndOpenActions()
    {
        var buttons = Read("DbcWorkbenchView.xaml").Descendants()
            .Where(x => x.Name.LocalName == "Button").ToArray();
        var create = Assert.Single(buttons,
            x => (string?)x.Attribute("Content") == "新建 DBC");
        var open = Assert.Single(buttons,
            x => (string?)x.Attribute("Content") == "打开 DBC");
        Assert.Equal("NewDocument_Click", (string?)create.Attribute("Click"));
        Assert.Equal("OpenDocument_Click", (string?)open.Attribute("Click"));
    }

    [Fact]
    public void WaveStartsWithDirectSignalCaptureNotHiddenStimulusRecipe()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var buttons = wave.Descendants().Where(x => x.Name.LocalName == "Button").ToArray();
        Assert.Equal(2, buttons.Count(x =>
            Command(x) == "{Binding StartCaptureCommand}"));
        Assert.Equal("{Binding StartCaptureCommand}",
            Command(Named(wave, "WaveHeaderStartButton")));
        Assert.Contains(buttons, button =>
            (string?)button.Attribute("Click") == "ChooseCaptureSignal_Click");

        var optional = Named(wave, "AutoActionsExpander");
        Assert.Equal("False", (string?)optional.Attribute("IsExpanded"));
        Assert.Single(optional.Descendants().Where(button =>
            button.Name.LocalName == "Button" &&
            Command(button) == "{Binding RunAcquisitionCommand}"));
        Assert.Single(buttons, button =>
            Command(button) == "{Binding RunAcquisitionCommand}");
        Assert.NotEqual("{Binding StartCaptureCommand}",
            "{Binding RunAcquisitionCommand}");
    }

    [Fact]
    public void WaveWorkspaceHasFourTaskPagesAndActualReferenceViews()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var buttons = wave.Descendants().Where(x => x.Name.LocalName == "Button").ToArray();
        foreach (var (label, action) in new[]
        {
            ("采集波形", "ShowCaptureHome_Click"),
            ("历史记录", "ShowHistory_Click"),
            ("标准波形", "ShowStandards_Click"),
            ("比较分析", "ShowComparison_Click")
        })
        {
            var button = Assert.Single(buttons,
                x => (string?)x.Attribute("Content") == label);
            Assert.Equal(action, (string?)button.Attribute("Click"));
        }
        Assert.NotNull(Named(wave, "WavePlot"));
        Assert.NotNull(Named(wave, "WaveResultPanel"));
        Assert.NotNull(Named(wave, "CompareSettings"));
        Assert.NotNull(Named(wave, "SameCaptureTab"));
        Assert.NotNull(Named(wave, "StandardWaveTab"));
        Assert.Contains("SelectedReference", wave.ToString());
    }

    [Fact]
    public void DirectCaptureActionIsInChartNotOptionalRecipeEditor()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var landing = Named(wave, "WaveLandingSurface");
        Assert.Single(landing.Descendants().Where(x =>
            x.Name.LocalName == "Button" &&
            Command(x) == "{Binding StartCaptureCommand}"));
        Assert.Contains("CapturePrimaryLabel", landing.ToString());
        var preparation = Named(wave, "CapturePreparationPanel");
        Assert.Contains("CaptureSignalName", preparation.ToString());
        Assert.Contains("DirectCapturePreparationText", preparation.ToString());
        Assert.DoesNotContain("RunAcquisitionCommand", landing.ToString());
    }

    [Fact]
    public void OptionalAutomaticCaptureListsSavedCasesWithoutTakingOverDirectTask()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var optional = Named(wave, "AutoActionsExpander");
        var cases = Named(wave, "CaseList");
        Assert.Contains(cases, optional.Descendants());
        Assert.Equal("{Binding AcquisitionRecipes}",
            (string?)cases.Attribute("ItemsSource"));
        Assert.Contains("CapturePreparationText", optional.ToString());
        Assert.Contains("按选中用例自动采集", optional.ToString());
        Assert.Contains("NewCase_Click", optional.ToString());
        Assert.Contains("EditCase_Click", optional.ToString());
        Assert.Contains("DeleteCase_Click", optional.ToString());
    }

    [Fact]
    public void WaveRunningStateShowsDistinctStopActions()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        foreach (var (name, command) in new[]
        {
            ("WaveHeaderStopButton", "StopAcquisitionCommand"),
            ("WaveHeaderEndRecording", "StopCaptureCommand"),
            ("WaveHeaderStopObservation", "StopObserveCommand")
        })
        {
            var button = Named(wave, name);
            Assert.Contains(command, Command(button));
        }
        Assert.NotNull(Named(wave, "WaveAwaitingDataHint"));
    }

    [Fact]
    public void WaveResultPreservesActualEvidenceAndEditableCropBoundaries()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var raw = wave.ToString();
        Assert.Contains("CropRange", raw);
        Assert.Contains("CropStatus", raw);
        Assert.Contains("WavePlot_MouseMove", raw);
        Assert.Contains("WavePlot_MouseLeftButtonUp", raw);
        Assert.Contains("WavePlot_LostMouseCapture", raw);
        Assert.Contains("RestoreAutoCrop_Click", raw);
        var save = Assert.Single(wave.Descendants().Where(x =>
            x.Name.LocalName == "Button" &&
            (string?)x.Attribute("Content") == "保存标准波形"));
        Assert.Contains("SaveStandardCommand", Command(save));
    }
}
