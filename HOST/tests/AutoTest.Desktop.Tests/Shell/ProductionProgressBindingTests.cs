using System.Xml.Linq;
using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// WPF ProgressBar.Value defaults to TwoWay. A computed operator status
/// is readonly, so the markup MUST specify Mode=OneWay explicitly.
/// Otherwise creating the main window throws on the Dispatcher.
/// </summary>
public sealed class ProductionProgressBindingTests
{
    [Theory]
    [InlineData("ProductionCaseProgressValue")]
    public void ProductionProgressBarUsesOneWayBindingToReadOnlyValue(
        string property)
    {
        var xamlFile = Path.Combine(AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeView.xaml");
        var document = XDocument.Load(xamlFile);
        var progress = Assert.Single(document.Descendants(),
            x => x.Name.LocalName == "ProgressBar" &&
                (string?)x.Attribute("Value") is { } value &&
                value.Contains("Binding " + property, StringComparison.Ordinal));
        var expression = (string)progress.Attribute("Value")!;
        Assert.Contains("Mode=OneWay", expression.Replace(" ", ""));
        var viewModelProperty = typeof(AutomaticTestHomeViewModel).GetProperty(property);
        Assert.NotNull(viewModelProperty);
        Assert.False(viewModelProperty.CanWrite);
    }

    [Fact]
    public void FlashProgressRejectsDelayedEventsFromAnotherDut()
    {
        var runSource = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        var start = runSource.IndexOf("private void OnHardwareExecutionEvidence",
            StringComparison.Ordinal);
        var end = runSource.IndexOf("private string _operatorRecordState", start,
            StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var handler = runSource[start..end];
        Assert.Contains("var runId = _operatorRunId;", handler);
        Assert.Contains("runId != _operatorRunId", handler);
        Assert.Contains("progress.AcknowledgedBytes < _flashAckedBytes", handler);
        Assert.Contains("progress.VerifiedBytes < _flashVerifiedBytes", handler);
    }

    [Fact]
    public void PhysicalFlashResultUsesApplicationVerdictNotWpfProgressStrings()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        Assert.Contains("ProductionStationExecutionService.ExecuteVerifiedFlashAsync(", source);
        Assert.DoesNotContain("_hardware.ProgramTestFlashAsync(frozen.Job", source);
        Assert.DoesNotContain("flash.TransferAcknowledged != frozen.Job.PlannedBytes",
            source);
        Assert.Contains("_flashAckedBytes = flash.TransferAcknowledged;", source);
        Assert.Contains("_flashVerifiedBytes = flash.VerifiedBytes;", source);
    }

    [Fact]
    public void AllProductionProgressBarsUseExplicitReadOnlyBindings()
    {
        var xamlFile = Path.Combine(AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeView.xaml");
        var document = XDocument.Load(xamlFile);
        var bars = document.Descendants()
            .Where(x => x.Name.LocalName == "ProgressBar").ToArray();
        Assert.NotEmpty(bars);
        Assert.All(bars, progress =>
        {
            var value = (string?)progress.Attribute("Value") ?? "";
            Assert.Contains("Mode=OneWay", value.Replace(" ", ""));
        });
    }
}
