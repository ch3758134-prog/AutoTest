using System.IO;
using System.Xml.Linq;
using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class ProductionInterruptionPresentationTests
{
    [Fact]
    public void OperatorDisplaysFailureCauseAndSafeDispositionAtTheStation()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "OperatorContracts",
            "AutomaticTestHomeView.xaml");
        var view = XDocument.Load(path).ToString();

        Assert.Contains("ProductionTaskFailure", view);
        Assert.Contains("ShowProductionTaskFailure", view);
        Assert.Contains("HasProductionStopDetails", view);
        Assert.Contains("ProductionStopProgress", view);
        Assert.Contains("ProductionStopDisposition", view);
        Assert.Contains("ProductionTaskDescription", view);
    }

    [Fact]
    public void UnverifiedFixtureReleaseIsReportedAsCleanupFailureNotArchive()
    {
        var run = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "OperatorContracts", "AutomaticTestHomeViewModel.Run.cs"));
        Assert.Contains("CaptureProductionStopPosition(InspectionStage.Cleanup)", run);
        Assert.Contains("StationReadyForTerminal(", run);
    }

    [Fact]
    public void InterruptionPresentationUsesRealRunModelProperties()
    {
        var type = typeof(AutomaticTestHomeViewModel);

        Assert.Equal(typeof(bool), type.GetProperty("HasProductionStopDetails")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopPosition")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopReason")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopProgress")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionStopDisposition")?.PropertyType);
        Assert.Equal(typeof(string), type.GetProperty("ProductionTaskFailure")?.PropertyType);
    }
}
