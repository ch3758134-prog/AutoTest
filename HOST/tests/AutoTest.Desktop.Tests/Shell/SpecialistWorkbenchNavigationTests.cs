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
        var programCapture = Assert.Single(buttons,
            x => (string?)x.Attribute("Content") == "运行方案并采集");
        Assert.Contains("StartObserveCommand", Command(observe));
        Assert.Contains("StartCaptureCommand", Command(manualCapture));
        Assert.Contains("RunAcquisitionCommand", Command(programCapture));
        Assert.NotEqual(Command(manualCapture), Command(programCapture));
        Assert.Contains("只记录信号（不执行动作）",
            Read("WaveWorkbenchWindow.xaml").ToString());
    }
}
