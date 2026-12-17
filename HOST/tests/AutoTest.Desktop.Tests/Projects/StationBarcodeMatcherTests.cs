using AutoTest.Desktop.Projects;
using AutoTest.Application.Production;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class StationBarcodeMatcherTests
{
    [Theory]
    [InlineData("HYDEPB-LvTong-20261130-00001")]
    [InlineData("HYDEPB|LvTong|20261130|00001")]
    [InlineData("HYDEPB/LvTong/00001")]
    [InlineData("HYDEPBLvTong00001")]
    public void ProjectIdentityMatchesWithoutFixedBarcodeStructure(string raw)
    {
        Assert.True(EcuProjectBarcodeMatch.Matches(raw, "HYDEPB", "LvTong"));
    }

    [Theory]
    [InlineData("HYDEPB-LvTongX-20261130-00001")]
    [InlineData("HYDEPB-Other-20261130-00001")]
    [InlineData("OTHER-LvTong-20261130-00001")]
    [InlineData("HYDEPB-LvTong")]
    [InlineData("HYDEPB-LvTong-00001\r")]
    [InlineData(" HYDEPB-LvTong-00001")]
    public void MissingOrInexactProjectIdentityDoesNotMatch(string raw)
    {
        Assert.False(EcuProjectBarcodeMatch.Matches(raw, "HYDEPB", "LvTong"));
    }

    [Fact]
    public async Task SelectingAnEcuWritesOneConsistentRegistryDocument()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-station-registry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU_A", root);
            await workspace.SaveProjectInfoAsync("ECU_A", "MODEL_A", "CUSTOMER_A");
            var registered = await StationEcuProjectRegistry.OpenProjectAsync(
                workspace.Current!.ManifestPath);
            var file = Path.Combine(root, "station-ecu-projects.json");
            var registry = new StationEcuProjectRegistry(file);
            await registry.SelectAsync(registered);

            using var data = System.Text.Json.JsonDocument.Parse(
                await File.ReadAllTextAsync(file));
            var selected = data.RootElement.GetProperty("Selected");
            var items = data.RootElement.GetProperty("Projects");
            Assert.Equal(registered.ProjectId,
                selected.GetProperty("ProjectId").GetGuid());
            Assert.Equal(registered.ProjectId,
                Assert.Single(items.EnumerateArray()).GetProperty("ProjectId").GetGuid());
            Assert.Equal(registered.ProjectId,
                (await registry.GetSelectedAsync())!.ProjectId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task RegisteredProjectMatchingIsIndependentOfUnreadableOtherProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-scan-route-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var first = new ProjectWorkspaceService();
            await first.CreateAsync("ECU_A", root);
            await first.SaveProjectInfoAsync("ECU_A", "HYDEPB", "LvTong");
            var second = new ProjectWorkspaceService();
            await second.CreateAsync("ECU_B", root);
            await second.SaveProjectInfoAsync("ECU_B", "OTHER", "Customer");

            var list = new StationEcuProjectRegistry(Path.Combine(root, "station-projects.json"));
            await list.AddAsync(await StationEcuProjectRegistry.OpenProjectAsync(
                first.Current!.ManifestPath));
            await list.AddAsync(await StationEcuProjectRegistry.OpenProjectAsync(
                second.Current!.ManifestPath));

            // A damaged, unrelated engineering project cannot block valid
            // barcode routing to a different, still-readable ECU project.
            File.Delete(second.Current!.ManifestPath);
            var matched = await list.ResolveAsync("HYDEPB-LvTong-20261130-00001");
            Assert.True(matched.Accepted, matched.Message);
            Assert.Equal(first.Current!.Definition.Id.Value, matched.Project?.ProjectId);
            Assert.Equal("HYDEPB-LvTong-20261130-00001", matched.FullBarcode);

            var missing = await list.ResolveAsync("OTHER-LvTong-00001");
            Assert.False(missing.Accepted);
            Assert.Equal("OTHER-LvTong-00001", missing.FullBarcode);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
    [Fact]
    public async Task ProductionRegistryUsesSavedProjectFieldOrderNotPrefixGuessing()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-configured-scan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var active = workspace.Current!;
            var rule = AutoTest.Projects.Project.ProjectBarcodeExpectation.FromTemplate(
                "{DutSerial}|{ModelCode}|{CustomerCode}|{ProductionDate}",
                "HYDEPB", "LvTong");
            await workspace.SaveBarcodeExpectationAsync(
                active.Definition.Id.Value, active.ManifestPath, null, rule);
            var registry = new StationEcuProjectRegistry(
                Path.Combine(root, "station.json"));
            await registry.AddAsync(await StationEcuProjectRegistry.OpenProjectAsync(
                workspace.Current!.ManifestPath));
            var match = await registry.ResolveAsync("00001|HYDEPB|LvTong|20261130");
            Assert.True(match.Accepted, match.Message);
            Assert.Equal(workspace.Current.Definition.Id.Value, match.Project?.ProjectId);
            Assert.False((await registry.ResolveAsync(
                "00001|HYDEPB|Other|20261130")).Accepted);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task BothModelEditorsKeepDelimitedScannerRuleInSyncWithProjectIdentity()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-scanner-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var original = workspace.Current!;
            var rule = AutoTest.Projects.Project.ProjectBarcodeExpectation.FromTemplate(
                "{DutSerial}|{ModelCode}|{CustomerCode}",
                "HYDEPB", "LvTong");
            await workspace.SaveBarcodeExpectationAsync(
                original.Definition.Id.Value, original.ManifestPath, null, rule);

            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPC", "NewClient");
            var revised = workspace.Current!;
            Assert.True(revised.Definition.BarcodeExpectation!.Evaluate(
                "001|HYDEPC|NewClient", "HYDEPC", "NewClient").Accepted);
            Assert.False(revised.Definition.BarcodeExpectation!.Evaluate(
                "001|HYDEPB|LvTong", "HYDEPC", "NewClient").Accepted);

            await workspace.SetEcuModelCodeAsync("HYDEPD");
            var directEdit = workspace.Current!;
            Assert.True(directEdit.Definition.BarcodeExpectation!.Evaluate(
                "002|HYDEPD|NewClient", "HYDEPD", "NewClient").Accepted);
            Assert.False(directEdit.Definition.BarcodeExpectation!.Evaluate(
                "002|HYDEPC|NewClient", "HYDEPD", "NewClient").Accepted);

            var reopened = await new ProjectWorkspaceService().OpenAsync(
                directEdit.ManifestPath);
            Assert.Equal("HYDEPD", reopened.Definition.EcuModelCode);
            Assert.True(reopened.Definition.BarcodeExpectation!.Evaluate(
                "002|HYDEPD|NewClient", "HYDEPD", "NewClient").Accepted);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task LegacyBrokenScanRuleReportsRepairableErrorWithoutOverwritingProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-legacy-scan-draft-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var editor = new ProjectWorkspaceService();
            await editor.CreateAsync("Hyd", root);
            await editor.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var valid = editor.Current!;
            // An old authoring draft can be opened even if its optional
            // barcode rule is incomplete; that draft is never physical
            // production authority until it has been repaired.
            var broken = (valid.Definition with
            {
                BarcodeExpectation = new AutoTest.Projects.Project.ProjectBarcodeExpectation(
                    "-", [null!])
            }).WithRevision().Validate();
            await AutoTest.Projects.Project.ProjectRepository.SaveDefinitionAsync(
                broken, valid.ManifestPath,
                expectedManifestSha256: valid.ManifestSha256);
            var reopen = new ProjectWorkspaceService();
            await reopen.OpenAsync(valid.ManifestPath);
            var original = File.ReadAllBytes(valid.ManifestPath);

            var error = await Assert.ThrowsAsync<
                AutoTest.Projects.Project.ProjectDataException>(() =>
                reopen.SetEcuModelCodeAsync("HYDEPC"));
            Assert.Equal("PROJECT_SCAN_EXPECTATION", error.Code);
            Assert.Contains("扫码字段规则不完整", error.Message);
            Assert.Equal(original, File.ReadAllBytes(valid.ManifestPath));
            Assert.Equal("HYDEPB", reopen.Current!.Definition.EcuModelCode);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task FixedPositionRuleRejectsModelWidthChangeWithoutChangingSavedProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-scanner-fixed-width-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var original = workspace.Current!;
            var rule = AutoTest.Projects.Project.ProjectBarcodeExpectation.FromTemplate(
                "fixed:{ModelCode:1:6}{CustomerCode:7:6}{DutSerial:13:5}",
                "HYDEPB", "LvTong");
            await workspace.SaveBarcodeExpectationAsync(
                original.Definition.Id.Value, original.ManifestPath, null, rule);
            var pinned = workspace.Current!;
            var bytes = File.ReadAllBytes(pinned.ManifestPath);

            await Assert.ThrowsAsync<AutoTest.Projects.Project.ProjectDataException>(
                () => workspace.SaveProjectInfoAsync("Hyd", "HYDEPBA", "LvTong"));
            await Assert.ThrowsAsync<AutoTest.Projects.Project.ProjectDataException>(
                () => workspace.SetEcuModelCodeAsync("HYDEPBA"));
            Assert.Equal(bytes, File.ReadAllBytes(pinned.ManifestPath));
            Assert.True(workspace.Current!.Definition.BarcodeExpectation!.Evaluate(
                "HYDEPBLvTong00001", "HYDEPB", "LvTong").Accepted);
            Assert.Equal(pinned.ManifestSha256, workspace.Current!.ManifestSha256);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task RegisteredFixedPositionBarcodeRoutesToOneEcu()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-fixed-position-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var opened = workspace.Current!;
            var rule = AutoTest.Projects.Project.ProjectBarcodeExpectation.FromTemplate(
                "fixed:{ModelCode:1:6}{CustomerCode:7:6}{DutSerial:13:5}",
                "HYDEPB", "LvTong");
            await workspace.SaveBarcodeExpectationAsync(
                opened.Definition.Id.Value, opened.ManifestPath, null, rule);
            var registry = new StationEcuProjectRegistry(
                Path.Combine(root, "station.json"));
            await registry.AddAsync(await StationEcuProjectRegistry.OpenProjectAsync(
                workspace.Current!.ManifestPath));
            var matched = await registry.ResolveAsync("HYDEPBLvTong00001");
            Assert.True(matched.Accepted, matched.Message);
            Assert.False((await registry.ResolveAsync("HYDEPBLvTong00001EXTRA")).Accepted);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}
