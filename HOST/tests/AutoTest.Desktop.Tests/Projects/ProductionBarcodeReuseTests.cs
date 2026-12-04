using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>
/// Pure resource-identity test; no scanner or ECU hardware is substituted.
/// A faster repeat scan must never reuse another DUT identity or its START token.
/// </summary>
public sealed class ProductionBarcodeReuseTests
{
    [Fact]
    public void ConsecutiveEcusReuseOnlyModelResourcesNotBarcodeOrRunIdentity()
    {
        var projectId = Guid.NewGuid();
        var testId = Guid.NewGuid();
        var resources = new FrozenProductionPreparation(
            "HYDEPB", "HYDEPB-LvTong-20261130-00001",
            projectId, "HydEPB.autotest", "MANIFEST_SHA", testId, "TEST_SHA",
            [new FrozenProductionCase(Guid.NewGuid(), Guid.NewGuid(),
                "驻车功能", 1, "CASE_SHA")],
            "FLASH_SHA", "JOB_SHA", "FIRMWARE_SHA", "SECURITY_SHA",
            500, "OLD_FINGERPRINT", null!)
        {
            AcceptedScannerObservation = new FrozenScanIdentity(
                Guid.NewGuid(), DateTimeOffset.UtcNow, "COM3",
                "HYDEPB-LvTong-20261130-00001",
                FrozenScanSource.ProductionFixedMarker, "HYDEPB",
                "SLOT-01", "", "FIXTURE_SHA")
        };

        var a = ProductionPreparationService.ForBarcode(resources, "HYDEPB",
            "HYDEPB-LvTong-20261130-00001");
        var b = ProductionPreparationService.ForBarcode(resources, "HYDEPB",
            "HYDEPB-LvTong-20261130-00002");
        var repeat = ProductionPreparationService.ForBarcode(resources, "HYDEPB",
            "HYDEPB-LvTong-20261130-00001");

        Assert.Equal(a.PreparationFingerprint, repeat.PreparationFingerprint);
        Assert.NotEqual(a.PreparationFingerprint, b.PreparationFingerprint);
        Assert.NotEqual(a.FullBarcode, b.FullBarcode);
        Assert.Equal(projectId, b.ProjectId);
        Assert.Equal(testId, b.TestProjectAssetId);
        Assert.Same(resources.OrderedCases, b.OrderedCases);
        Assert.Null(a.AcceptedScannerObservation);
        Assert.Null(b.AcceptedScannerObservation);
        Assert.Equal(resources.FirmwareSha256, b.FirmwareSha256);
    }

    [Theory]
    [InlineData("")]
    [InlineData("HYDEPB-001\n")]
    public void InvalidRawInputCannotProduceReusableStartPreparation(string raw)
    {
        var resources = new FrozenProductionPreparation(
            "HYDEPB", "HYDEPB-001", Guid.NewGuid(), "HydEPB.autotest",
            "MANIFEST", Guid.NewGuid(), "TEST", [], "PROFILE", "JOB",
            "FW", "SEC", 500, "FINGERPRINT", null!);
        Assert.Throws<InvalidDataException>(() =>
            ProductionPreparationService.ForBarcode(resources, "HYDEPB", raw));
    }
}
