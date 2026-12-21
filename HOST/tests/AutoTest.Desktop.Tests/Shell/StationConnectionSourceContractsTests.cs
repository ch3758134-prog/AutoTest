using System.IO;
using AutoTest.Desktop.Hardware;
using Xunit;

namespace AutoTest.Desktop.Tests.Shell;

/// <summary>
/// Application host entry points may schedule retries and own leases, but
/// MUST NOT fork another physical USB connection or manifest load policy.
/// Source-backed contract complements functional tests (it is not a USB test).
/// </summary>
public sealed class StationConnectionSourceContractsTests
{
    private static string Read(string file) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "SourceContracts", file));

    [Fact]
    public void ProductionAndEngineeringUseTheSameStationCanConnectionPolicy()
    {
        var engineering = Read("EngineeringAutoUsb.cs");
        var production = Read("ProductionStationHost.cs");
        var activation = Read("ProductionStationProjectActivationService.cs");

        Assert.Contains("StationCanConnectionService.EnsureConnectedAsync", engineering);
        Assert.Contains("StationCanConnectionService.EnsureConnectedAsync", production);
        Assert.Contains("StationCanConnectionService.ApplyProjectRateIfConnectedAsync",
            activation);
        Assert.DoesNotContain("NativeFlashProfileStore.LoadAsync", engineering);
        Assert.DoesNotContain("NativeFlashProfileStore.LoadAsync", production);
        Assert.DoesNotContain("_hardware.ConnectAsync()", engineering);
        Assert.DoesNotContain("_hardware.ConnectAsync()", production);
        Assert.NotNull(typeof(StationCanConnectionService)
            .GetMethod(nameof(StationCanConnectionService.EnsureConnectedAsync)));
    }

    [Fact]
    public void BothApplicationsReadAConsistentEcuManifestImage()
    {
        var engineering = Read("AutomaticTestPlanService.cs");
        var production = Read("StationEcuProjectRegistry.cs");
        Assert.Contains("ProjectRepository.OpenWithFingerprintAsync(full, ct)",
            engineering);
        Assert.Contains("ProjectRepository.OpenWithFingerprintAsync(full, ct)",
            production);
        Assert.DoesNotContain("File.ReadAllBytesAsync(full)", production);
    }
}
