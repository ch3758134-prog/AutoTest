using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Uds.Workbench;
using Xunit;

namespace AutoTest.Projects.Tests;

public sealed class UdsProjectResourceTests
{
    [Fact]
    public async Task AdoptionIsAnIndependentPinnedResourceAndRejectsStaleOrExternalEdits()
    {
        var root = Directory.CreateTempSubdirectory("autotest-uds-project-").FullName;
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("诊断工程", root);
            var source = new UdsToolDocument(1,
                new UdsToolProfile("版本读取", "测试 ECU", 0x7E0, 0x7E8, 1000, 5000),
                [new UdsServiceDefinition("版本", "22 F1 90", "62 F1 90")]);
            var asset = await workspace.AdoptUdsAsync("版本预设", source);
            var opened = await workspace.OpenUdsAsync(asset.Id);
            Assert.Equal(1, opened.AssetRevision);
            Assert.StartsWith("UDS", asset.RelativePath);
            var edited = source with { Profile = source.Profile with { Name = "新名称" } };
            var saved = await workspace.SaveUdsAsync(opened, edited);
            Assert.Equal(2, saved.AssetRevision);
            await Assert.ThrowsAsync<ProjectDataException>(() => workspace.SaveUdsAsync(opened, source));
            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(project.ManifestPath);
            var restored = await reopened.OpenUdsAsync(asset.Id);
            Assert.Equal("新名称", restored.Document.Profile.Name);
            Assert.Equal(saved.FileSha256, restored.FileSha256);
            await File.WriteAllTextAsync(saved.FilePath, "external change");
            await Assert.ThrowsAsync<ProjectDataException>(() => workspace.SaveUdsAsync(saved, edited));
            Assert.Equal("external change", await File.ReadAllTextAsync(saved.FilePath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
