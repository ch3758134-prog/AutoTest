using System.IO;
using AutoTest.Projects.Project;
using Xunit;

namespace AutoTest.Projects.Tests;

public sealed class ProjectEcuModelIdentityTests
{
    [Fact]
    public async Task LegacyProjectWithoutModelCanBeOpenedThenRoundTripsModelAndRevision()
    {
        var root = Path.Combine(Path.GetTempPath(), "autotest-model-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var manifest = Path.Combine(root, "project.autotest-project.json");
            var legacy = ProjectDefinition.Create("任意显示名");
            await ProjectRepository.SaveDefinitionAsync(legacy, manifest);
            var opened = await ProjectRepository.OpenDefinitionAsync(manifest);
            Assert.Null(opened.EcuModelCode);
            var updated = (opened with { EcuModelCode = "EPBA" }).WithRevision().Validate();
            await ProjectRepository.SaveDefinitionAsync(updated, manifest);
            var reread = await ProjectRepository.OpenDefinitionAsync(manifest);
            Assert.Equal(legacy.Id, reread.Id);
            Assert.Equal(legacy.Revision + 1, reread.Revision);
            Assert.Equal("任意显示名", reread.Name);
            Assert.Equal("EPBA", reread.EcuModelCode);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task EngineeringNameAndCustomerRoundTripWithoutRenamingManifest()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-customer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var manifest = Path.Combine(root, "original.autotest");
            var original = ProjectDefinition.Create("HydEPB_绿通");
            await ProjectRepository.SaveDefinitionAsync(original, manifest);
            var changed = (original with
            {
                Name = "绿通 EPB",
                EcuModelCode = "HYDEPB",
                CustomerCode = "LvTong"
            }).WithRevision().Validate();
            await ProjectRepository.SaveDefinitionAsync(changed, manifest);
            var opened = await ProjectRepository.OpenDefinitionAsync(manifest);
            Assert.Equal(original.Id, opened.Id);
            Assert.Equal("绿通 EPB", opened.Name);
            Assert.Equal("HYDEPB", opened.EcuModelCode);
            Assert.Equal("LvTong", opened.CustomerCode);
            Assert.True(File.Exists(manifest));
            Assert.False(File.Exists(Path.Combine(root, "绿通 EPB.autotest")));
            Assert.True(original.Assets.SequenceEqual(opened.Assets));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("Lv-Tong")]
    [InlineData("客户")]
    [InlineData("")]
    public void CustomerCodeCannotContainBarcodeSeparatorOrBeEmpty(string code)
    {
        var project = ProjectDefinition.Create("任意工程") with { CustomerCode = code };
        Assert.Throws<ProjectDataException>(() => project.Validate());
    }

    [Theory]
    [InlineData("epba")]
    [InlineData("EPB-A")]
    [InlineData("")]
    public void InvalidModelCodeIsNeverStoredAsProductionIdentity(string code)
    {
        var project = ProjectDefinition.Create("任意工程") with { EcuModelCode = code };
        Assert.Throws<ProjectDataException>(() => project.Validate());
    }
}
