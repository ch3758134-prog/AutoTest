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
        Assert.Contains("InspectionOutputStorage.WaveEvidenceDirectory(receiptDataRoot)",
            operatorRun);
    }
    [Fact]
    public void ArchiveHashingIsOffTheWpfDispatcherAndFollowsPhysicalCleanup()
    {
        var operatorRun = Source("AutomaticTestHomeViewModel.Run.cs");
        var finish = operatorRun.IndexOf("StationActuationRecoveryStore.CompleteNormalRelease(",
            StringComparison.Ordinal);
        var backgroundZip = operatorRun.IndexOf(
            "await Task.Run(() => inspectionCapture.PackageAsync(", StringComparison.Ordinal);
        var backgroundCommit = operatorRun.IndexOf(
            "await Task.Run(() => ProductionInspectionArchive.CommitTerminal(",
            StringComparison.Ordinal);
        Assert.True(finish >= 0 && finish < backgroundZip &&
            backgroundZip < backgroundCommit);
    }

}
