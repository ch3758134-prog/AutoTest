using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>
/// Real saved project documents, filesystem routing and persistent station
/// associations. No fake ECU hardware, no package-SHA identity.
/// </summary>
public sealed class ProductionCatalogRoutingTests
{
    [Fact]
    public async Task ScannerMarkerResolvesTheSavedEcuProjectNotAFileVersion()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var ecu = await editor.CreateAsync("EPB-Engineering", root);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(ecu.ManifestPath);
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            await station.SelectAsync(project);
            await station.BindAsync("EPB", project);
            var first = await station.ResolveAsync("EPB-20261130-000128");
            Assert.True(first.Accepted);
            Assert.Equal("EPB-20261130-000128", first.FullBarcode);
            Assert.Equal(project.ProjectId, first.Project!.ProjectId);

            // A normal save changes the manifest bytes, not the ECU identity.
            File.AppendAllText(ecu.ManifestPath, "\n ");
            var updated = await station.ResolveAsync("EPB-20261130-000129");
            Assert.True(updated.Accepted);
            Assert.Equal(project.ProjectId, updated.Project!.ProjectId);
            Assert.Single(await station.ListAsync());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task SwitchingSelectedEngineeringProjectDoesNotStealExistingMarker()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var a = await editor.CreateAsync("Ecu-A", root);
            var b = await editor.CreateAsync("Ecu-B", root);
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var pa = await StationEcuProjectRegistry.OpenProjectAsync(a.ManifestPath);
            var pb = await StationEcuProjectRegistry.OpenProjectAsync(b.ManifestPath);
            await station.SelectAsync(pa);
            await station.BindAsync("EPB", pa);
            await station.SelectAsync(pb);
            Assert.Equal(pb.ProjectId, (await station.GetSelectedAsync())!.ProjectId);
            Assert.Equal(pa.ProjectId,
                (await station.ResolveAsync("EPB-00001")).Project!.ProjectId);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => station.BindAsync("EPB", pb));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task RenamedOrMovedSameProjectKeepsOriginalMarker()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var created = await editor.CreateAsync("EPB-Controller", root);
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var old = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await station.BindAsync("EPB", old);

            var newFolder = Path.Combine(root, "ECU-moved");
            Directory.Move(created.RootDirectory, newFolder);
            var newManifest = Path.Combine(newFolder, ProjectStorageLayout.ProjectFileName(created.Definition.Name));
            var moved = new StationEcuProject(old.ProjectId, old.ProjectName, newManifest);
            Assert.Equal("PROJECT_UNAVAILABLE",
                (await station.ResolveAsync("EPB-00001")).Code);
            await station.SelectAsync(moved);
            var restored = await station.ResolveAsync("EPB-00001");
            Assert.True(restored.Accepted);
            Assert.Equal(newManifest, restored.Project!.ManifestPath);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("EPB")]
    [InlineData("EPB-")]
    [InlineData("-1234")]
    [InlineData("EPB-12\n")]
    [InlineData(" EPB-1234")]
    public async Task InvalidBarcodeNeverChoosesAProject(string raw)
    {
        var root = TempDirectory();
        try
        {
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var result = await station.ResolveAsync(raw);
            Assert.Equal("BARCODE_INVALID", result.Code);
            Assert.False(result.Accepted);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task SelectingProjectAloneNeverCreatesBarcodeMapping()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var created = await editor.CreateAsync("EPB", root);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            await station.SelectAsync(project);
            Assert.Equal("MARKER_UNBOUND",
                (await station.ResolveAsync("EPB-001")).Code);
            await station.BindAsync("EPB", project);
            await station.UnbindAsync("EPB");
            Assert.Equal("MARKER_UNBOUND",
                (await station.ResolveAsync("EPB-001")).Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string TempDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-station-projects-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
}
