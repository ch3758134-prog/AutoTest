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
            var result = await registry.ResolveAsync("HYDEP-00012345");
            Assert.False(result.Accepted);
            Assert.Null(result.Project);
            Assert.Equal("MARKER_UNBOUND", result.Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void LabelMarkerMayNotIncludeSeparatorOrWhitespace()
    {
        Assert.Equal("HYDEP", FixedMarkerBarcode.NormalizeMarker("hydep"));
        Assert.Throws<InvalidDataException>(() =>
            FixedMarkerBarcode.NormalizeMarker("EPB-A"));
        Assert.Throws<InvalidDataException>(() =>
            FixedMarkerBarcode.NormalizeMarker(" HYDEP"));
    }

    [Theory]
    [InlineData("EPB000128", "EPB", true)]
    [InlineData("2026EPB000128", "EPB", true)]
    [InlineData("EPB-000128", "EPB", true)]
    [InlineData("EPB/000128", "EPB", true)]
    [InlineData("EPB", "EPB", false)]
    [InlineData("EPB-", "EPB", false)]
    [InlineData("OTHER000128", "EPB", false)]
    public void OneMarkerRuleIsUsedForRoutingAndFormalTest(
        string barcode, string marker, bool expected)
    {
        Assert.Equal(expected,
            FixedMarkerBarcode.MatchesConfiguredMarker(barcode, marker));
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