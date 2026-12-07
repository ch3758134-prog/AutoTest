using System.Xml.Linq;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Entry/layout contract: specialists own their file actions, and observing
/// a live signal is not confused with saving a wave or running stimulus.
/// Source-level WPF checks; a Windows build and real station test still apply.
/// </summary>
public sealed class SpecialistWorkbenchNavigationTests
{
    private static XDocument Read(string file) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory,
            "WorkbenchContracts", file));

    [Fact]
    public void MainMenuOpensDbcEditorWithoutPreselectingFileAction()
    {
        var menu = Assert.Single(Read("MainWindow.xaml").Descendants()
            .Where(x => x.Name.LocalName == "MenuItem" &&
                        (string?)x.Attribute("Header") == "DBC 编辑器"));
        Assert.Contains("OpenDbcToolCommand", (string?)menu.Attribute("Command"));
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
    public void WaveWorkbenchSeparatesObservationCaptureAndStimulus()
    {
        var buttons = Read("WaveWorkbenchWindow.xaml").Descendants()
            .Where(x => x.Name.LocalName == "Button").ToArray();
        static string Command(XElement button) =>
            (string?)button.Attribute("Command") ?? "";

        var observe = Assert.Single(buttons,
            x => (string?)x.Attribute("Content") == "开始观察");
        var manualCapture = Assert.Single(buttons,
            x => (string?)x.Attribute("Content") == "开始记录");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var programCapture = Assert.Single(buttons,
            x => (string?)x.Attribute(xaml + "Name") == "WaveHeaderStartButton");
        Assert.Contains("StartObserveCommand", Command(observe));
        Assert.Contains("StartCaptureCommand", Command(manualCapture));
        Assert.Contains("RunAcquisitionCommand", Command(programCapture));
        Assert.NotEqual(Command(manualCapture), Command(programCapture));
        Assert.Contains("仅记录信号：不执行动作",
            Read("WaveWorkbenchWindow.xaml").ToString());
        var wave = Read("WaveWorkbenchWindow.xaml");
        Assert.Contains("CapturePreparationText", wave.ToString());
        Assert.Contains("LatestCaptureSummary", wave.ToString());
        Assert.Contains("HasLatestCapture", wave.ToString());
        var secondary = Assert.Single(wave.Descendants().Where(x =>
            x.Name.LocalName == "Expander" &&
            ((string?)x.Attribute("Header"))?.Contains("其他方式") == true));
        Assert.NotEmpty(secondary.Descendants().Where(x =>
            x.Name.LocalName == "Button" &&
            (string?)x.Attribute("Content") == "开始观察"));
    }
    [Fact]
    public void WaveWorkspaceShowsTaskNavigationAndWorkingComparisonReference()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var buttons = wave.Descendants().Where(x => x.Name.LocalName == "Button")
            .ToArray();
        foreach (var (label, action) in new[]
        {
            ("采集波形", "ShowCaptureHome_Click"),
            ("历史记录", "ShowHistory_Click"),
            ("标准波形", "ShowStandards_Click"),
            ("比较分析", "ShowComparison_Click"),
            ("查看本次记录", "ShowLatestCapture_Click"),
            ("保存为标准", "GoSaveStandard_Click")
        })
        {
            var button = Assert.Single(buttons,
                x => (string?)x.Attribute("Content") == label);
            Assert.Equal(action, (string?)button.Attribute("Click"));
        }
        var text = wave.ToString();
        Assert.Contains("采集方案", text);
        Assert.Contains("采集信号", text);
        Assert.Contains("采集动作", text);
        Assert.Contains("ActionSummary", text);
        Assert.Contains("ActionEditor", text);
        Assert.Contains("WaveLandingSurface", text);
        Assert.Contains("WaveAwaitingDataHint", text);
        Assert.Contains("WaveResultPanel", text);
        Assert.Contains("SelectedReference", text);
        Assert.Contains("CompareSettings", text);
        Assert.Contains("SameCaptureTab", text);
    }


    [Fact]
    public void WaveCapturePrimaryActionLivesInChartLandingNotInConfigurationSidebar()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var landing = Assert.Single(wave.Descendants().Where(e =>
            e.Name.LocalName == "Border" &&
            (string?)e.Attribute(x + "Name") == "WaveLandingSurface"));
        var primary = Assert.Single(landing.Descendants().Where(e =>
            e.Name.LocalName == "Button" &&
            ((string?)e.Attribute("Command"))?.Contains(
                "RunAcquisitionCommand", StringComparison.Ordinal) == true));
        Assert.Contains("CapturePrimaryLabel", (string?)primary.Attribute("Content"));
        Assert.Contains("CapturePreparationText", landing.ToString());

        var configuration = Assert.Single(wave.Descendants().Where(e =>
            e.Name.LocalName == "Border" &&
            (string?)e.Attribute(x + "Name") == "CapturePreparationPanel"));
        Assert.Empty(configuration.Descendants().Where(e =>
            e.Name.LocalName == "Button" &&
            ((string?)e.Attribute("Command"))?.Contains(
                "RunAcquisitionCommand", StringComparison.Ordinal) == true));
    }

    [Fact]
    public void WaveEditorDefaultsToSummariesAndRevealsControlsOnDemand()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var editor = Assert.Single(wave.Descendants().Where(e =>
            e.Name.LocalName == "Expander" &&
            (string?)e.Attribute(x + "Name") == "ActionEditor"));
        Assert.Equal("False", (string?)editor.Attribute("IsExpanded"));
        Assert.Contains("AcquisitionActions", editor.ToString());
        Assert.Contains("ActionSummary", wave.ToString());
        var waiting = Assert.Single(wave.Descendants().Where(e =>
            (string?)e.Attribute(x + "Name") == "WaveAwaitingDataHint"));
        Assert.Contains("等待 ECU 真实信号", waiting.ToString());
    }
    [Fact]
    public void WaveCaptureEndIsAnExplicitOperatorChoice()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var code = wave.ToString();
        Assert.Contains("ResponseTailChoices", code);
        Assert.Contains("SelectedResponseTail", code);
        Assert.Contains("ResponseEndDescription", code);
        Assert.Contains("AcquisitionStopLabel", code);
        Assert.Contains("StopAcquisitionCommand", code);
    }

    [Fact]
    public void WaveRunningStateKeepsTheRelevantStopActionInTheChartHeader()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var buttons = wave.Descendants().Where(e =>
            e.Name.LocalName == "Button").ToArray();
        foreach (var (name, command) in new[]
        {
            ("WaveHeaderStopButton", "StopAcquisitionCommand"),
            ("WaveHeaderEndRecording", "StopCaptureCommand"),
            ("WaveHeaderStopObservation", "StopObserveCommand")
        })
        {
            var button = Assert.Single(buttons, b =>
                (string?)b.Attribute(xaml + "Name") == name);
            Assert.Contains(command, (string?)button.Attribute("Command"));
        }
    }
    [Fact]
    public void WaveResultUsesActualPersistedCropAndDraggableDottedCursors()
    {
        var wave = Read("WaveWorkbenchWindow.xaml");
        var raw = wave.ToString();
        Assert.Contains("CropRange", raw);
        Assert.Contains("CropStatus", raw);
        Assert.Contains("MouseMove=\"WavePlot_MouseMove\"", raw);
        Assert.Contains("MouseLeftButtonUp=\"WavePlot_MouseLeftButtonUp\"", raw);
        Assert.Contains("LostMouseCapture=\"WavePlot_LostMouseCapture\"", raw);
        Assert.Contains("RestoreAutoCrop_Click", raw);
        Assert.Contains("ConfirmCrop_Click", raw);
        var save = Assert.Single(wave.Descendants().Where(e =>
            e.Name.LocalName == "Button" &&
            (string?)e.Attribute("Content") == "保存为工程标准"));
        Assert.Contains("SaveStandardCommand", (string?)save.Attribute("Command"));
    }


}
