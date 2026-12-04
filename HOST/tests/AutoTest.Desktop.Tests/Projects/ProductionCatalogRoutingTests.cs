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
    public async Task InvalidTextDisguisedAsProjectIsRejectedBeforeBarcodeBinding()
    {
        var root = TempDirectory();
        try
        {
            var invalid = Path.Combine(root, "HydEPB.autotest");
            await File.WriteAllTextAsync(invalid, "Invalid project file");
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                StationEcuProjectRegistry.OpenProjectAsync(invalid));
            Assert.Contains("HydEPB.autotest", error.Message);
            Assert.Contains("无法读取 ECU 工程", error.Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task NonProjectConfigurationFileCannotBeAssignedAsEcuProject()
    {
        var root = TempDirectory();
        try
        {
            var config = Path.Combine(root, "config.json");
            await File.WriteAllTextAsync(config, "{\"SchemaVersion\": 1}");
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                StationEcuProjectRegistry.OpenProjectAsync(config));
            Assert.Contains("*.autotest", error.Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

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
            Assert.Equal("EPB", first.Marker);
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
    public async Task RealEcuBarcodeSelectsOneProjectAndKeepsTheCompleteSerial()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var epb = await editor.CreateAsync("HydEPB", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var project = await StationEcuProjectRegistry.OpenProjectAsync(epb.ManifestPath);
            await registry.BindAsync("HYDEPB", project);

            var raw = "HYDEPB-LvTong-20261130-00001";
            var first = await registry.ResolveAsync(raw);
            Assert.True(first.Accepted, first.Message);
            Assert.Equal(raw, first.FullBarcode);
            Assert.Equal("HYDEPB", first.Marker);
            Assert.Equal(project.ProjectId, first.Project!.ProjectId);

            // Same model, second ECU: no additional association or setup.
            var second = await registry.ResolveAsync("HYDEPB-LvTong-20261130-00002");
            Assert.True(second.Accepted, second.Message);
            Assert.Single(await registry.ListAsync());
            Assert.Equal(project.ProjectId, second.Project!.ProjectId);
            var unknown = await registry.ResolveAsync("HYABS-LvTong-20261130-00001");
            Assert.Equal("MARKER_UNBOUND", unknown.Code);
            Assert.Single(await registry.ListAsync());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ShortOverlappingMarkerCannotBeAssignedToAnotherProject()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var epb = await editor.CreateAsync("HydEPB", root);
            var other = await editor.CreateAsync("Other", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            await registry.BindAsync("HYDEPB",
                await StationEcuProjectRegistry.OpenProjectAsync(epb.ManifestPath));
            var otherProject = await StationEcuProjectRegistry.OpenProjectAsync(
                other.ManifestPath);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                registry.BindAsync("EPB", otherProject));
            Assert.Single(await registry.ListAsync());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task EditingModelMarkerIsAtomicAndUpdatesTheSameProjectRoute()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var epb = await editor.CreateAsync("HydEPB", root);
            var other = await editor.CreateAsync("HydABS", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            await registry.BindAsync("HYDEPB",
                await StationEcuProjectRegistry.OpenProjectAsync(epb.ManifestPath));
            await registry.BindAsync("HYDABS",
                await StationEcuProjectRegistry.OpenProjectAsync(other.ManifestPath));
            var oldProject = (await registry.ResolveAsync("HYDEPB-LvTong-001")).Project;

            // An overlapping change is rejected WITHOUT losing the old link.
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                registry.RenameMarkerAsync("HYDEPB", "ABS"));
            Assert.Equal(oldProject!.ProjectId,
                (await registry.ResolveAsync("HYDEPB-LvTong-001")).Project!.ProjectId);
            Assert.Equal(2, (await registry.ListAsync()).Count);

            await registry.RenameMarkerAsync("HYDEPB", "EPBHYD");
            Assert.Equal("MARKER_UNBOUND",
                (await registry.ResolveAsync("HYDEPB-LvTong-001")).Code);
            var changed = await registry.ResolveAsync("EPBHYD-LvTong-001");
            Assert.True(changed.Accepted, changed.Message);
            Assert.Equal(oldProject.ProjectId, changed.Project!.ProjectId);
            Assert.Equal(2, (await registry.ListAsync()).Count);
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
    public async Task InlineProjectRenameUpdatesRealManifestAndPreservesBarcodeAndAssets()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("HydEPB_绿通", root);
            var before = await ProjectRepository.OpenDefinitionAsync(created.ManifestPath);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var source = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await registry.BindAsync("LVTONG", source);
            await registry.SelectAsync(source);

            var renamed = await registry.RenameProjectAsync(source, "绿通制动 ECU");
            var after = await ProjectRepository.OpenDefinitionAsync(renamed.ManifestPath);

            Assert.Equal(source.ProjectId, renamed.ProjectId);
            Assert.Equal("绿通制动 ECU", renamed.ProjectName);
            Assert.Equal("绿通制动 ECU", after.Name);
            Assert.True(after.Assets.SequenceEqual(before.Assets));
            Assert.True(after.Dependencies.SequenceEqual(before.Dependencies));
            Assert.False(File.Exists(created.ManifestPath));
            Assert.True(File.Exists(renamed.ManifestPath));
            Assert.Equal("绿通制动 ECU", (await registry.GetSelectedAsync())!.ProjectName);

            var link = Assert.Single(await registry.ListAsync());
            Assert.Equal("LVTONG", link.Marker);
            Assert.Equal(renamed.ManifestPath, link.Project.ManifestPath);
            var matched = await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001");
            Assert.True(matched.Accepted, matched.Message);
            Assert.Equal(source.ProjectId, matched.Project!.ProjectId);
            Assert.Equal("绿通制动 ECU", matched.Project.ProjectName);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task FailedStationWriteRollsBackRealProjectRename()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("HydEPB", root);
            var original = await StationEcuProjectRegistry.OpenProjectAsync(project.ManifestPath);
            var stationFile = Path.Combine(root, "station.json");
            var registry = new StationEcuProjectRegistry(stationFile);
            await registry.BindAsync("HYDEPB", original);

            // Simulate station storage becoming unreadable after the barcode
            // association is initially saved, just as a rename commits.
            File.Move(stationFile, stationFile + ".safe");
            Directory.CreateDirectory(stationFile);
            try
            {
                await Assert.ThrowsAnyAsync<Exception>(() =>
                    registry.RenameProjectAsync(original, "HydEPB_Renamed"));
                Assert.True(File.Exists(project.ManifestPath));
                Assert.False(Directory.Exists(Path.Combine(root, "HydEPB_Renamed")));
            }
            finally
            {
                Directory.Delete(stationFile);
                File.Move(stationFile + ".safe", stationFile);
            }

            var current = await registry.ResolveAsync("HYDEPB-20261130-00001");
            Assert.True(current.Accepted, current.Message);
            Assert.Equal(original.ProjectId, current.Project!.ProjectId);
            Assert.Equal(original.ManifestPath, current.Project.ManifestPath);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ConflictingProjectNameCannotDestroyOriginalBarcodeLink()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("HydEPB", root);
            await workspace.CreateAsync("Existing", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var source = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await registry.BindAsync("HYDEPB", source);

            await Assert.ThrowsAsync<IOException>(() =>
                registry.RenameProjectAsync(source, "Existing"));
            Assert.True(File.Exists(created.ManifestPath));
            var matched = await registry.ResolveAsync("HYDEPB-20261130-00001");
            Assert.True(matched.Accepted, matched.Message);
            Assert.Equal(source.ProjectId, matched.Project!.ProjectId);
            Assert.Equal("HydEPB", matched.Project.ProjectName);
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
    [InlineData("")]
    [InlineData("EPB-12\n")]
    [InlineData(" EPB-1234")]
    [InlineData("EPB-1234 ")]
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
    public async Task ConfiguredMarkerMatchesWithOrWithoutDelimiter()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var ecu = await editor.CreateAsync("EPB-Engineering", root);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(ecu.ManifestPath);
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            await station.BindAsync("EPB", project);
            foreach (var raw in new[] { "EPB000128", "2026EPB000128",
                "EPB/000128", "epb000129", "EPB-000128" })
            {
                var resolved = await station.ResolveAsync(raw);
                Assert.True(resolved.Accepted, resolved.Message);
                Assert.Equal(raw, resolved.FullBarcode);
                Assert.Equal("EPB", resolved.Marker); // matched binding, not separator hint
                Assert.Equal(project.ProjectId, resolved.Project!.ProjectId);
            }
            Assert.Equal("BARCODE_INVALID", (await station.ResolveAsync("EPB")).Code);
            Assert.Equal("BARCODE_INVALID", (await station.ResolveAsync("EPB-")).Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task AmbiguousRecognitionMarkersCannotSelectAnEcuProject()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var a = await editor.CreateAsync("ECU-EPB", root);
            var b = await editor.CreateAsync("ECU-KEY", root);
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            await station.BindAsync("EPB",
                await StationEcuProjectRegistry.OpenProjectAsync(a.ManifestPath));
            await station.BindAsync("KEY",
                await StationEcuProjectRegistry.OpenProjectAsync(b.ManifestPath));
            var matched = await station.ResolveAsync("2026EPBKEY000128");
            Assert.False(matched.Accepted);
            Assert.Equal("MARKER_AMBIGUOUS", matched.Code);
            Assert.Null(matched.Project);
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
