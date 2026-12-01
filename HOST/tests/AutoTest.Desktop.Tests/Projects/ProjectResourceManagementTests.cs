using System.IO;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectResourceManagementTests
{
    [Fact]
    public async Task OpenExistingProject_SharesStoredProjectIdentity()
    {
        var parent = TemporaryDirectory();
        try
        {
            var first = new ProjectWorkspaceService();
            var created = await first.CreateAsync("EPB_Test", parent);
            var second = new ProjectWorkspaceService();
            var opened = await second.OpenAsync(created.ManifestPath);
            Assert.Equal(created.Definition.Id, opened.Definition.Id);
            Assert.Equal("EPB_Test", opened.Definition.Name);
            Assert.Equal(2, opened.Definition.Assets.Length);
            Assert.Single(opened.Definition.Assets, a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            Assert.Single(opened.Definition.Assets, a => a.Kind == ProjectWorkspaceService.TestProgramKind);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task NewTestAndImportedDbc_AreFormalResources_AndSurviveReopen()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", parent);
            var source = Path.Combine(parent, "known.dbc");
            await File.WriteAllTextAsync(source, """
                VERSION "1.0"
                BU_: ECU Tester
                BO_ 291 Status: 8 ECU
                 SG_ Speed : 0|16@1+ (0.1,0) [0|6553.5] "km/h" Tester
                """);
            var test = await workspace.CreateTestProgramAsync("诊断步骤");
            var dbc = await workspace.ImportDbcAsync(source);
            Assert.Equal(ProjectWorkspaceService.TestProgramKind, test.Kind);
            Assert.Equal(ProjectWorkspaceService.DbcKind, dbc.Kind);
            Assert.True(File.Exists(Path.Combine(created.RootDirectory, test.RelativePath)));
            var copied = Path.Combine(created.RootDirectory, dbc.RelativePath);
            Assert.True(File.Exists(copied));

            var reopened = await new ProjectWorkspaceService().OpenAsync(created.ManifestPath);
            Assert.Equal(4, reopened.Definition.Assets.Length);
            Assert.Equal(4, reopened.Definition.Revision);
            Assert.Contains(reopened.Definition.Assets, a => a.Id == test.Id);
            Assert.Contains(reopened.Definition.Assets, a => a.Id == dbc.Id);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task RenameAndRemoveReference_ChangeManifestButNeverDeleteTheFile()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var test = await workspace.CreateTestProgramAsync("初始名称");
            var target = Path.Combine(workspace.Current!.RootDirectory, test.RelativePath);
            await workspace.RenameAssetAsync(test.Id, "新名称");
            var renamedTest = Assert.Single(workspace.Current!.Definition.Assets, x =>
                x.Id == test.Id && x.Name == "新名称");
            Assert.Equal("TEST/用例/新名称.test.json", renamedTest.RelativePath);
            var renamedFile = Path.Combine(workspace.Current.RootDirectory, renamedTest.RelativePath);
            Assert.True(File.Exists(renamedFile));
            Assert.False(File.Exists(target));
            await workspace.RemoveAssetReferenceAsync(test.Id);
            Assert.Equal(2, workspace.Current!.Definition.Assets.Length);
            Assert.True(File.Exists(renamedFile));
            Assert.DoesNotContain(workspace.Current.Definition.Assets, x => x.Id == test.Id);
            var reopened = await ProjectRepository.OpenDefinitionAsync(workspace.Current.ManifestPath);
            Assert.Equal(2, reopened.Assets.Length);
            Assert.DoesNotContain(reopened.Assets, x => x.Id == test.Id);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task ExternalManifestMutation_RejectsStaleWrite()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", parent);
            await File.AppendAllTextAsync(created.ManifestPath, "\n ");
            await Assert.ThrowsAsync<IOException>(
                () => workspace.CreateTestProgramAsync("不得覆盖旧文件"));
            Assert.Equal(2, workspace.Current!.Definition.Assets.Length);
            Assert.True(Directory.Exists(Path.Combine(created.RootDirectory, "TEST")));
            Assert.DoesNotContain(workspace.Current.Definition.Assets,
                x => x.Name == "不得覆盖旧文件");
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task OpenExternalProject_RejectsAlteredTestAssetBeforeWorkspaceIsPublished()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("ExternalContract", parent);
            var asset = await workspace.CreateTestProgramAsync("PhysicalTest");
            var resourcePath = Path.Combine(workspace.Current!.RootDirectory, asset.RelativePath);
            await File.AppendAllTextAsync(resourcePath, " ");
            var target = new ProjectWorkspaceService();
            var error = await Assert.ThrowsAsync<ProjectDataException>(
                () => target.OpenAsync(project.ManifestPath));
            Assert.Equal("ECU_ASSET_CHANGED", error.Code);
            Assert.Contains(asset.Name, error.Message);
            Assert.Null(target.Current);
        }
        finally { Directory.Delete(parent, true); }
    }

    private static string TemporaryDirectory()
    {
        var p = Path.Combine(Path.GetTempPath(), "autotest-resources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        return p;
    }
}
