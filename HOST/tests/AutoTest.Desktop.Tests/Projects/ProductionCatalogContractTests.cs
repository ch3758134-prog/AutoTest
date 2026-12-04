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
    [InlineData("HYDEPB-LvTong-20261130-00001")]
    [InlineData("HYDEPB-LvTong-20240229-99999")]
    [InlineData("ABS-Customer_2-20261203-00000")]
    public void FixedFourFieldBarcodeKeepsIdentityAndLeadingZeroes(string raw)
    {
        Assert.True(EcuProductionBarcode.TryParse(raw, out var parsed, out var reason), reason);
        Assert.NotNull(parsed);
        Assert.Equal(raw, parsed!.FullBarcode);
        Assert.Equal(raw.Split('-')[0], parsed.ModelCode);
        Assert.Equal(raw.Split('-')[1], parsed.CustomerCode);
        Assert.Equal(raw.Split('-')[2], parsed.ProductionDate);
        Assert.Equal(raw.Split('-')[3], parsed.Sequence);
    }

    [Theory]
    [InlineData("HYDEPB-LvTong-20261130-0001")]
    [InlineData("HYDEPB-LvTong-20261130-000001")]
    [InlineData("HYDEPB-LvTong-20260230-00001")]
    [InlineData("HYDEPB-LvTong-20261130-0000A")]
    [InlineData("HYDEPB-LvTong-20261130")]
    [InlineData("HYDEPB-LvTong-20261130-00001-extra")]
    [InlineData("hydepb-LvTong-20261130-00001")]
    [InlineData("HYDEPB-LvTong-20261130-00001 ")]
    [InlineData("HYDEPB--20261130-00001")]
    public void IncorrectBarcodeNeverPassesFixedParser(string raw)
    {
        Assert.False(EcuProductionBarcode.TryParse(raw, out var parsed, out _));
        Assert.Null(parsed);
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