using System;
using System.IO;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Source contract protecting the split between immutable engineering WAVE
/// sources and inspection-owned per-case runtime facts/archives.
/// </summary>
public sealed class ProductionEvidencePathContractTests
{
    private static string Source(string name) => File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "RecordLocationContracts", name));

    [Fact]
    public void ZipPackagerReadsRuntimeEvidenceFromPinnedOutputRoot()
    {
        var code = Source("ProductionInspectionCapture.cs");
        Assert.Contains("Path.Combine(_recordRoot, \"test-records\"", code);
        Assert.DoesNotContain("Path.Combine(sourceRoot, \"test-records\"", code);
        Assert.Contains("InspectionOutputStorage.WaveEvidenceDirectory(_recordRoot)", code);
        Assert.Contains("ProjectWavePaths.References(sourceRoot)", code);
        Assert.Contains("pinnedReferences", code);
        Assert.DoesNotContain("Directory.EnumerateFiles(\n                                     references", code);
        Assert.Contains("referenceStore.LoadReference(reference)", code);
        Assert.Contains("ProjectPathPolicy.Normalize(", code);
        Assert.Contains("ProjectPathPolicy.Normalize(_recordRoot,", code);
        Assert.Contains("requiredAssetIds.ToHashSet()", code);
        Assert.Contains("cases.Count > 0 && requiredIds.Count == 0", code);
        Assert.Contains("projectDefinition.Assets.Where(asset =>", code);
        Assert.Contains("flashProfileSha256", code);
        Assert.Contains("\"snapshot/firmware/\"", code);
        Assert.Contains("profile.Profile.FirmwareSha256", code);
        Assert.DoesNotContain("waveFolder.StartsWith(rootPrefix", code);
        Assert.Contains("\"WaveCheck\"", code);
        Assert.DoesNotContain("\"wave-records\"", code);
    }

    [Fact]
    public void VerifiedWaveReaderDoesNotConfuseOutputWithAuthoredProject()
    {
        var capture = Source("RecordedRealRunEvidenceFinalizer.cs");
        Assert.Contains("InspectionOutputStorage.WaveEvidenceDirectory(_root)", capture);
        Assert.DoesNotContain("ProjectWavePaths.Evidence(_projectRoot)", capture);
        Assert.Contains("_raw.SaveAsync(_root, result, ct)", capture);
        var runner = Source("RealTestWorkbenchService.cs");
        Assert.Contains("artifacts, recordRoot);", runner);
        Assert.Contains("projectSession?.Project, recordRoot", runner);
        var operatorRun = Source("AutomaticTestHomeViewModel.Run.cs");
        Assert.Contains("ProductionReceiptPublication.PublishAsync(", operatorRun);
        var publication = Source("ProductionInspectionCapture.cs");
        Assert.Contains("InspectionOutputStorage.WaveEvidenceDirectory(root)", publication);
    }
    [Fact]
    public void ArchiveHashingIsOffTheWpfDispatcherAndFollowsPhysicalCleanup()
    {
        var operatorRun = Source("AutomaticTestHomeViewModel.Run.cs");
        var finish = operatorRun.IndexOf("ProductionStationExecutionService.CloseStationPhysicalOutputsAsync(",
            StringComparison.Ordinal);
        var backgroundCommit = operatorRun.IndexOf(
            "var publication = await Task.Run(() =>", StringComparison.Ordinal);
        var applicationOperation = operatorRun.IndexOf(
            "ProductionReceiptPublication.PublishAsync(",
            StringComparison.Ordinal);
        var archive = Source("ProductionInspectionCapture.cs");
        var pack = archive.IndexOf("_ = await PackageAsync(",
            StringComparison.Ordinal);
        var cancel = archive.IndexOf("ct.ThrowIfCancellationRequested();",
            pack, StringComparison.Ordinal);
        var marker = archive.IndexOf("ProductionInspectionArchive.CommitTerminal(",
            StringComparison.Ordinal);
        var deleteRaw = archive.IndexOf("File.Delete(_rawPath);",
            marker, StringComparison.Ordinal);
        Assert.True(finish >= 0 && finish < backgroundCommit &&
            backgroundCommit < applicationOperation);
        Assert.True(pack >= 0 && cancel > pack && marker > cancel &&
            deleteRaw > marker);
        Assert.DoesNotContain("ProductionInspectionArchive.CommitTerminal(",
            operatorRun);
    }

}
