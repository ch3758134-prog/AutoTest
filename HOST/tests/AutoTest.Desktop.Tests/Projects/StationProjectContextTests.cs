using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Shell;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>
/// Pure file/model contract: the production TEST plan owns its source context,
/// independent of the engineer's active document. No physical DUT/USB is
/// simulated or claimed as verified by this test.
/// </summary>
public sealed class StationProjectContextTests
{
    [Fact]
    public async Task PinnedProductionManifestCannotSilentlySwitchRevisionOnRestore()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-manifest-pinned-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var pinned = await workspace.CreateAsync("Pinned_Ecu", root);
            // Even a valid JSON file with changed bytes is no longer the
            // same scanned/selected project revision.
            await File.AppendAllTextAsync(pinned.ManifestPath, Environment.NewLine);
            var plan = new AutomaticTestPlanService();
            await plan.RestoreAsync(pinned);
            Assert.Null(plan.Current);
            Assert.Contains("工程在选择后发生变化", plan.Issue);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task StationNameIdentityAndFingerprintShareOneManifestRead()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-station-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("Verified_Ecu", root);
            var (model, context) = await StationEcuProjectRegistry
                .OpenProjectContextAsync(created.ManifestPath);
            Assert.Equal(context.Definition.Id.Value, model.ProjectId);
            Assert.Equal(context.Definition.Name, model.ProjectName);
            Assert.Equal(context.ManifestPath, model.ManifestPath);
            Assert.Equal(created.ManifestSha256, context.ManifestSha256);
            var details = await new StationEcuProjectRegistry().GetDetailsAsync(model);
            Assert.Equal(model.ProjectName, details.Definition.Name);
            Assert.Equal(model.ProjectId, details.Definition.Id.Value);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ProductionTestPlanRetainsEcuAWhenEngineerOpensEcuB()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-independent-context-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var editing = new ProjectWorkspaceService();
            var production = await editing.CreateAsync("Production_Ecu_A", root);
            var plan = new AutomaticTestPlanService();
            await plan.RestoreAsync(production);
            Assert.Equal(production.ManifestPath, plan.Current?.Project.ManifestPath);
            Assert.Single(plan.Current!.Cases);

            // Editing B is a separate business task. Selecting B can never
            // replace the station's already-selected A TEST program.
            var other = await editing.CreateAsync("Engineering_Ecu_B", root);
            Assert.Equal(other.ManifestPath, editing.Current?.ManifestPath);
            Assert.Equal(production.ManifestPath, plan.Current?.Project.ManifestPath);
            Assert.NotEqual(editing.Current?.Definition.Id,
                plan.Current?.Project.Definition.Id);
            Assert.Single(plan.Current!.Cases);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
