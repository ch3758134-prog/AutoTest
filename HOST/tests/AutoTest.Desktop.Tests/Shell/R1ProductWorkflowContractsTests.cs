using System.IO;
using System.Reflection;
using System.Xml.Linq;
using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Stable, source-backed contracts for the R1 operator and engineering journeys.
/// They protect command wiring and page responsibilities, not visual appearance
/// or physical ECU validation.
/// </summary>
public sealed class R1ProductWorkflowContractsTests
{
    private static readonly XNamespace Xaml =
        "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument Open(string name)
    {
        var primary = Path.Combine(AppContext.BaseDirectory, "WorkbenchContracts", name);
        var path = File.Exists(primary) ? primary : Path.Combine(
            AppContext.BaseDirectory, "OperatorContracts", name);
        Assert.True(File.Exists(path), "Missing product contract source: " + name);
        return XDocument.Load(path);
    }

    private static XElement Named(XDocument document, string name) =>
        Assert.Single(document.Descendants(), element =>
            (string?)element.Attribute(Xaml + "Name") == name);

    [Fact]
    public void ManualWaveCaptureIsThePrimaryFlowAndNeverRequiresARecipe()
    {
        var document = Open("WaveWorkbenchWindow.xaml");
        var primary = document.Descendants().Where(element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Command") == "{Binding StartCaptureCommand}")
            .ToArray();

        Assert.Equal(2, primary.Length); // central empty-state and active chart header
        Assert.Equal("{Binding StartCaptureCommand}",
            (string?)Named(document, "WaveHeaderStartButton").Attribute("Command"));
        Assert.Contains(document.Descendants(), element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Click") == "ChooseCaptureSignal_Click");
        Assert.Contains(document.Descendants(), element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Command") == "{Binding StopCaptureCommand}");
        Assert.Contains(document.Descendants(), element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Command") == "{Binding SaveStandardCommand}");

        Assert.NotNull(typeof(WaveWorkbenchWindow).GetMethod(
            "ChooseCaptureSignal_Click", BindingFlags.Instance | BindingFlags.NonPublic));
        Assert.NotNull(typeof(WaveWorkbenchViewModel)
            .GetProperty(nameof(WaveWorkbenchViewModel.DirectCapturePreparationText)));
    }

    [Fact]
    public void StimulusRecipesAreOptionalAndCannotReplaceDirectCapture()
    {
        var document = Open("WaveWorkbenchWindow.xaml");
        var section = Named(document, "AutoActionsExpander");
        Assert.Equal("False", (string?)section.Attribute("IsExpanded"));
        Assert.NotNull(section.Descendants().SingleOrDefault(element =>
            (string?)element.Attribute(Xaml + "Name") == "CaseList"));
        Assert.Single(section.Descendants(), element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Command") == "{Binding RunAcquisitionCommand}");
        Assert.Contains(section.Descendants(), element =>
            (string?)element.Attribute("Text") == "{Binding CapturePreparationText}");
        Assert.Single(document.Descendants(), element =>
            element.Name.LocalName == "Button" &&
            (string?)element.Attribute("Command") == "{Binding RunAcquisitionCommand}");
        Assert.NotNull(Named(document, "WaveResultPanel"));
        Assert.NotNull(Named(document, "StandardWaveTab"));
    }

    [Fact]
    public void ProductionExeHasOneOperatorScreenAndNoEngineeringEditor()
    {
        var production = Open("ProductionStationWindow.xaml");
        var text = production.ToString();
        Assert.Contains("AutomaticTestHomeView", text);
        Assert.Contains("{Binding Operator}", text);
        Assert.DoesNotContain("TestEditorView", text);
        Assert.DoesNotContain("WaveWorkbenchWindow", text);
        Assert.DoesNotContain("MainWindowViewModel", text);
        Assert.Equal(2, production.Descendants()
            .Count(e => e.Name.LocalName == "RowDefinition"));
        var operatorView = Open("AutomaticTestHomeView.xaml");
        var commands = operatorView.Descendants()
            .Select(x => (string?)x.Attribute("Command"))
            .Where(x => x is not null).ToHashSet();
        Assert.Contains("{Binding RequestSoftwareStartCommand}", commands);
        Assert.Contains("{Binding PauseOperatorCommand}", commands);
        Assert.Contains("{Binding StopOperatorVerificationCommand}", commands);
        Assert.Contains("{Binding OpenCurrentReportCommand}", commands);
        Assert.Contains("HasDistinctLastObservedBarcode", operatorView.ToString());
        Assert.Contains("{Binding ShowProductionCaseProgress", operatorView.ToString());
        Assert.DoesNotContain("详细步骤与 CAN 通信请到检测记录中查看", operatorView.ToString());
    }

    [Fact]
    public void SingleCanTransmissionNeedsNoTypedAuthorizationForm()
    {
        var monitor = Open("CanMonitorView.xaml").ToString();
        Assert.Contains("TransmitCanCommand", monitor);
        Assert.Contains("CanData", monitor);
        Assert.Contains("CanExtended", monitor);
        Assert.NotNull(typeof(MainWindowViewModel).GetProperty("CanExtended"));
        Assert.NotNull(typeof(MainWindowViewModel)
            .GetProperty("CanData"));
        Assert.DoesNotContain("ExpectedCanConfirmation", monitor);
        Assert.DoesNotContain("{Binding CanConfirmation", monitor);
    }

    [Fact]
    public void ManualBenchKeepsCanKeyAndMonitorOnOneScreen()
    {
        var document = Open("ManualBenchWindow.xaml");
        Assert.NotNull(Named(document, "BenchSendPanel"));
        Assert.NotNull(Named(document, "BenchKeyPanel"));
        Assert.NotNull(Named(document, "BenchMonitorPanel"));
        var text = document.ToString();
        Assert.Contains("Clamp1Press_Click", text);
        Assert.Contains("Clamp2Press_Click", text);
        Assert.Contains("Clamp1Release_Click", text);
        Assert.Contains("Clamp2Release_Click", text);
        Assert.Contains("StopCanRowsCommand", text);
        Assert.Contains("ReleaseAllKeysCommand", text);
        Assert.Contains("FullFrame", text);
    }

    [Fact]
    public void UdsRequestsAndResponseDataRemainTogether()
    {
        var doc = Open("UdsWorkbenchWindow.xaml");
        Assert.NotNull(Named(doc, "RunSelectedBtn"));
        Assert.NotNull(Named(doc, "RunAllBtn"));
        Assert.NotNull(Named(doc, "StopBtn"));
        Assert.NotNull(Named(doc, "RequestHexView"));
        Assert.NotNull(Named(doc, "ResponseHexView"));
        Assert.NotNull(Named(doc, "ResponseAsciiView"));
        Assert.NotNull(Named(doc, "TraceList"));
        Assert.Equal("通信参数", (string?)Named(doc, "SettingsExpander")
            .Attribute("Header"));
    }

    [Fact]
    public void UdsAsciiShowsReadablePartNumbersAndMarksBinaryServiceBytes()
    {
        var method = typeof(UdsWorkbenchWindow).GetMethod("AsciiDump",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);
        var result = method.Invoke(null,
            new object[] { new byte[] { 0x62, 0xF1, 0x90, 0x48, 0x59, 0x44, 0x45, 0x50, 0x42 } });
        Assert.Equal("b..HYDEPB", result);
    }

    [Fact]
    public void FlashWorkbenchAndDbcEditorStaySeparateFromProductionScreen()
    {
        var flash = Open("FlashLabWindow.xaml");
        Assert.Contains("ECU 烧录", flash.ToString());
        var editor = Open("DbcWorkbenchView.xaml");
        Assert.Contains("MessageSearch", editor.ToString());
        Assert.DoesNotContain("软件升级演示", flash.ToString());
    }

    [Theory]
    [InlineData("MainWindow.xaml")]
    [InlineData("ProductionStationWindow.xaml")]
    [InlineData("AutomaticTestHomeView.xaml")]
    [InlineData("TestEditorView.xaml")]
    public void PrimaryScreensDoNotDisplayDeveloperMigrationInstructions(string file)
    {
        var text = Open(file).ToString();
        Assert.DoesNotContain("旧格式/新格式", text);
        Assert.DoesNotContain("未实测", text);
        Assert.DoesNotContain("模拟 PASS", text);
    }
}
