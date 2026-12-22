using System;
using System.IO;
using Xunit;
using AutoTest.Desktop.Shell;
using AutoTest.Records.Storage;

namespace AutoTest.Desktop.Tests.Shell;

public sealed class ProductionRecordLocationContractTests
{
    private static string Source(string filename) => File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "RecordLocationContracts", filename));

    [Fact]
    public void RealCaseRecorderDoesNotUseTheSourceProjectForResults()
    {
        var source = Source("RealTestWorkbenchService.cs");
        Assert.Contains("projectSession?.RecordRoot", source);
        Assert.Contains("InspectionOutputStorage.EngineeringRoot", source);
        Assert.DoesNotContain("new RecordDatabase(Path.Combine(project.RootDirectory", source);
        Assert.DoesNotContain("new ArtifactRepository(Path.Combine(project.RootDirectory", source);
        Assert.Contains("Path.Combine(recordRoot, \"test-records\", \"reports\")", source);
    }

    [Fact]
    public void ParentSessionAndChildrenShareOnePinnedLocation()
    {
        var session = Source("RealTestWorkbenchService.Project.cs");
        Assert.Contains("RecordRoot = recordRoot", session);
        Assert.Contains("Path.Combine(RecordRoot,", session);
        Assert.Contains("RecordRoot, ProjectRunId", session);
        Assert.Contains("InspectionOutputStorage.EnsureWritable(", session);
        var operatorRun = Source("AutomaticTestHomeViewModel.Run.cs");
        Assert.Contains("outputDirectory: receiptDataRoot", operatorRun);
    }

    [Fact]
    public void ProjectRunEvidencePersistsTheApplicationAssessedContinuation()
    {
        var session = Source("RealTestWorkbenchService.Project.cs");
        Assert.Contains("assessment.DisplayState, assessment.Continuation.ToString()", session);
        Assert.Contains("AssessedCases = _assessmentLedger.AttemptedCases", session);
        Assert.Contains("VerifiedCompletedCases = _assessmentLedger.CompletedCases", session);
        Assert.Contains("FunctionalResult = _assessmentLedger.FunctionalResult.ToString()", session);
        Assert.DoesNotContain("public ProductionTestCaseLedger AssessmentLedger", session);
        Assert.Contains("public ProductionCaseProgress CaseProgress", session);
    }

    [Fact]
    public void ApplicationAloneOwnsTheOrderedHardwareCaseLoop()
    {
        var application = Source("RealTestWorkbenchService.Project.cs");
        var start = application.IndexOf(
            "public async Task<ProductionCaseProgress> ExecuteOrderedCasesAsync(",
            StringComparison.Ordinal);
        var stop = application.IndexOf("public ProductionCaseProgress CompleteCaseAssessments()",
            start, StringComparison.Ordinal);
        Assert.True(start >= 0 && stop > start);
        var implementation = application[start..stop];
        Assert.Contains("for (var i = 0; i < orderedCases.Count; i++)", implementation);
        Assert.Contains("await ExecuteCaseAsync(document, ct);", implementation);
        Assert.Contains("assessment.Continuation == InspectionCaseContinuation.Stop",
            implementation);
        Assert.Contains("var progress = CompleteCaseAssessments();", implementation);
        Assert.Contains("await Actions.StopPeriodicAsync(ct);", implementation);
        Assert.Contains("MarkCompleted();", implementation);
        var view = Source("AutomaticTestHomeViewModel.Run.cs");
        Assert.DoesNotContain("projectScope.MarkCompleted()", view);
        Assert.Contains("projectScope.ExecuteOrderedCasesAsync(", view);
        Assert.DoesNotContain("projectScope.ExecuteCaseAsync(", view);
        Assert.DoesNotContain("for (var i = 0; i < programs.Cases.Count; i++)", view);
        Assert.DoesNotContain("projectScope.PrepareNextCase(", view);
    }

    [Fact]
    public void RecordHistoryLoadsCurrentAndLegacySources()
    {
        var window = Source("RecordHistoryWindow.xaml.cs");
        Assert.Contains("InspectionOutputStorage.ReadKnownRoots()", window);
        Assert.Contains("InspectionOutputStorage.ProductionDirectory(root)", window);
        Assert.Contains("InspectionOutputStorage.EngineeringDirectory(root)", window);
        Assert.Contains("projectRoot, \"test-records\"", window);
    }

    [Fact]
    public async Task HistoryDiscoveryOpensAllValidSourcesWithoutChangingInvalidFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "AutoTest-history-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var paths = Enumerable.Range(0, 18)
                .Select(i => Path.Combine(root, "record-" + i + ".sqlite")).ToArray();
            foreach (var path in paths)
                await new RecordDatabase(path).MigrateAsync();
            var invalid = Path.Combine(root, "invalid.sqlite");
            await File.WriteAllTextAsync(invalid, "not a record database");
            var original = await File.ReadAllBytesAsync(invalid);
            var result = RecordHistoryWindow.OpenKnownSources(
                paths.Concat(new[] { paths[0], invalid }), CancellationToken.None);
            Assert.Equal(18, result.Sources.Count);
            Assert.Contains(invalid, Assert.Single(result.Failures));
            Assert.Equal(original, await File.ReadAllBytesAsync(invalid));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(() =>
                RecordHistoryWindow.OpenKnownSources(paths, cancelled.Token));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
