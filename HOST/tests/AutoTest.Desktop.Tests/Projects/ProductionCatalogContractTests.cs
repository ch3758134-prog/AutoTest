using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AutoTest.Application.Production;
using AutoTest.Desktop.Projects;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>Only filesystem and barcode rules; no synthetic DUTs.</summary>
public sealed class ProductionCatalogContractTests
{
    [Fact]
    public async Task EmptyStationCannotChooseAProgrammingProject()
    {
        var root = TempDirectory();
        try
        {
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var result = await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001");
            Assert.False(result.Accepted);
            Assert.Null(result.Project);
            Assert.Equal("PROJECT_UNBOUND", result.Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("HYDEPB-LvTong-20261130-00001", "HYDEPB", "LvTong")]
    [InlineData("HYDEPB|LvTong|20240229|99999", "HYDEPB", "LvTong")]
    [InlineData("HYDEPB/LvTong/00001", "HYDEPB", "LvTong")]
    [InlineData("HYDEPBLvTong00001", "HYDEPB", "LvTong")]
    [InlineData("ABS-Customer_2-20261203-00000", "ABS", "Customer_2")]
    public void ProductionModelIdentityIsFormatIndependentAndKeepsRawBarcode(
        string raw, string model, string customer)
    {
        Assert.True(EcuProjectBarcodeMatch.ValidRaw(raw));
        Assert.True(EcuProjectBarcodeMatch.Matches(raw, model, customer));
        EcuProjectBarcodeMatch.RequireMatch(raw, model + "-" + customer,
            model, customer);
        // A new scanner observation with extra whitespace must not be
        // silently trimmed into a different authorized ECU identity.
        Assert.False(EcuProjectBarcodeMatch.Matches(raw + " ", model, customer));
    }

    [Theory]
    [InlineData("HYDEPB-LvTongX-20261130-00001")]
    [InlineData("OTHER-LvTong-20261130-00001")]
    [InlineData("HYDEPB-Other-20261130-00001")]
    [InlineData("HYDEPB-LvTong")]
    [InlineData("HYDEPB-LvTong-00001 ")]
    [InlineData("HYDEPB--20261130-00001")]
    public void WrongOrIncompleteProjectIdentityMustNotStartTest(string raw)
    {
        Assert.False(EcuProjectBarcodeMatch.Matches(raw, "HYDEPB", "LvTong"));
        Assert.Throws<InvalidDataException>(() =>
            EcuProjectBarcodeMatch.RequireMatch(raw, "HYDEPB-LvTong",
                "HYDEPB", "LvTong"));
    }

    [Fact]
    public async Task ArchiveRejectsDirectoryTraversalBeforeExtraction()
    {
        var root = TempDirectory();
        try
        {
            var archive = Path.Combine(root, "invalid.atpkg");
            var bytes = new byte[] { 1, 2, 3 };
            var file = new ProductionPackageFile("../outside.bin",
                Convert.ToHexString(SHA256.HashData(bytes)), bytes.Length);
            var header = new ProductionPackageManifest(1, Guid.NewGuid(), 1,
                "Invalid", new string('A', 64), new string('B', 64),
                [new ProductionPackageFile("Invalid.autotest",
                    new string('A', 64), 1), file]);
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                using (var output = zip.CreateEntry(
                    ProductionProjectPackageService.MetadataEntry).Open())
                    JsonSerializer.Serialize(output, header);
                using (var output = zip.CreateEntry("../outside.bin").Open())
                    output.Write(bytes);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.ValidateArchiveAsync(archive));
            Assert.False(File.Exists(Path.Combine(root, "outside.bin")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string TempDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-marker-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}