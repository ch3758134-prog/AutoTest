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
}
