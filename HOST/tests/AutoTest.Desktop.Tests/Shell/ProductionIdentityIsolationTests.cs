using System.IO;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Structural contract: scanner observations, active DUT identity and archived
/// verdicts must not be conflated. These checks supplement real station tests.
/// </summary>
public sealed class ProductionIdentityIsolationTests
{
    private static string Source(string filename) => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "OperatorContracts", filename));

    [Fact]
    public void UnboundScanDuringRunDoesNotChangeCurrentInspectionVerdict()
    {
        var code = Source("AutomaticTestHomeViewModel.Scanner.cs");
        var action = code.Split("private void OnUnboundBarcodeObserved(string raw)")[1]
            .Split("private void OnCompleteBarcodeReceived")[0];
        Assert.Contains("if (IsOperatorRunning)", action);
        Assert.Contains("AddOperatorEvent(", action);
        Assert.Contains("return;", action);
        Assert.Contains("InvalidateScan(", action);
        Assert.True(action.IndexOf("return;", StringComparison.Ordinal) <
            action.IndexOf("InvalidateScan(", StringComparison.Ordinal));
    }

    [Fact]
    public void NewBarcodeResetsPreviousDutResultsAndReportBeforeMatching()
    {
        var scanner = Source("AutomaticTestHomeViewModel.Scanner.cs");
        Assert.Contains("ResetProductionPresentationForNewDut();", scanner);
        var run = Source("AutomaticTestHomeViewModel.Run.cs");
        var reset = run.Split("private void ResetProductionPresentationForNewDut()")[1]
            .Split("private void CaptureProductionStopPosition()")[0];
        Assert.Contains("OperatorHtmlReportPath = \"\";", reset);
        Assert.Contains("ProductionStepTimeline.Clear();", reset);
        Assert.Contains("ResetStepProjection", reset);
        Assert.Contains("OperatorFailure = \"\";", reset);
    }

    [Fact]
    public void TerminalOutcomeCannotBeOverwrittenByPostCommitCleanup()
    {
        var code = Source("AutomaticTestHomeViewModel.Run.cs");
        Assert.Contains("var terminalCommitted = false;", code);
        Assert.Contains("terminalCommitted = true;", code);
        Assert.Contains("formalProduction && terminalCommitted", code);
        Assert.Contains("SetProductionPostCommitWarning(", code);
        Assert.Contains("ProductionRunStage.Archive", code);
        Assert.Contains("ProductionFunctionalFailure", code);
    }

    [Fact]
    public void FinalResultKeepsTheBarCodeOfItsOwnExecution()
    {
        var source = Source("AutomaticTestHomeViewModel.cs");
        Assert.Contains("IsPinnedProductionIdentityVisible", source);
        Assert.Contains("IsPinnedProductionIdentityVisible ? _activeRunBarcode", source);
        Assert.Contains("_productionVerdict != \"等待检测结果\"", source);
    }
}
