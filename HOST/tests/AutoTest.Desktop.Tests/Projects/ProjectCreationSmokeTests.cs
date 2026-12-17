using System.IO;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectCreationSmokeTests
{
    [Fact]
    public async Task CreateProject_PersistsAndReopensSameIdentity()
    {
        var parent = Path.Combine(Path.GetTempPath(), "at-project-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var current = await workspace.CreateAsync("EPB_Test", parent);

            Assert.Equal("EPB_Test", current.Definition.Name);
            Assert.Equal(current, workspace.Current);
            Assert.Equal(Path.Combine(parent, "EPB_Test", ProjectStorageLayout.ProjectFileName("EPB_Test")),
                current.ManifestPath);
            Assert.True(File.Exists(current.ManifestPath));

            var reopened = await ProjectRepository.OpenDefinitionAsync(current.ManifestPath);
            Assert.Equal(current.Definition.Id, reopened.Id);
            Assert.Equal(current.Definition.Revision, reopened.Revision);
            Assert.Equal(2, reopened.Assets.Length);
            Assert.Single(reopened.Assets, a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            Assert.Single(reopened.Assets, a => a.Kind == ProjectWorkspaceService.TestProgramKind);
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task DesktopNewProject_CreatesOneOrderedTestAndOneLinkedEditableCase()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-ready-to-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("HydEPB", parent);
            Assert.Null(created.Definition.EcuModelCode);
            var firstCase = Assert.Single(created.Definition.Assets.Where(x =>
                x.Kind == ProjectWorkspaceService.TestProgramKind));
            var plan = Assert.Single(created.Definition.Assets.Where(x =>
                x.Kind == ProjectWorkspaceService.TestProjectKind));
            var path = ProjectPathPolicy.Normalize(created.RootDirectory, plan.RelativePath);
            var content = await File.ReadAllBytesAsync(path);
            Assert.True(plan.VerifyHash(content));
            var testProject = TestProjectCodec.Decode(content);
            Assert.Equal(firstCase.Id.Value, Assert.Single(testProject.Packages).PackageAssetId);
            // A second TEST creation request selects the sole project; it cannot
            // add a new invocation structure or a second schema path.
            var sameProject = await workspace.CreateTestProjectAsync("Duplicate TEST");
            Assert.Equal(plan.Id, sameProject.Id);
            Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var reopened = await workspace.OpenAsync(created.ManifestPath);
            Assert.Equal(2, reopened.Definition.Assets.Length);
            Assert.Equal(created.Definition.Id, reopened.Definition.Id);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task DuplicateName_DoesNotOverwriteOriginalOrSwitchWorkspace()
    {
        var parent = Path.Combine(Path.GetTempPath(), "at-project-collision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var original = await workspace.CreateAsync("Fixture", parent);
            var before = await File.ReadAllBytesAsync(original.ManifestPath);

            await Assert.ThrowsAsync<IOException>(() => workspace.CreateAsync("Fixture", parent));

            Assert.Equal(original.Definition.Id, workspace.Current!.Definition.Id);
            Assert.Equal(before, await File.ReadAllBytesAsync(original.ManifestPath));
            Assert.Single(Directory.GetDirectories(parent));
        }
        finally
        {
            Directory.Delete(parent, recursive: true);
        }
    }

    [Fact]
    public async Task OlderTestFormatIsRejectedBeforeProjectSwitchWithoutReplacingAnyFile()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-strict-format-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var setup = new ProjectWorkspaceService();
            var valid = await setup.CreateAsync("Current", parent);
            var invalid = await setup.CreateAsync("Invalid", parent);
            var project = Assert.Single(invalid.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var path = ProjectPathPolicy.Normalize(invalid.RootDirectory, project.RelativePath);
            var bytes = await File.ReadAllBytesAsync(path);
            var current = "\"SchemaVersion\": " + TestProjectDocument.CurrentSchema;
            var older = "\"SchemaVersion\": " + (TestProjectDocument.CurrentSchema - 1);
            var text = Encoding.UTF8.GetString(bytes);
            Assert.Contains(current, text);
            var changed = Encoding.UTF8.GetBytes(text.Replace(current, older));
            await File.WriteAllBytesAsync(path, changed);
            var indexed = project with
            {
                Sha256 = Convert.ToHexString(SHA256.HashData(changed)).ToLowerInvariant(),
                Revision = project.Revision + 1
            };
            var definition = (invalid.Definition with
            {
                Assets = invalid.Definition.Assets
                    .Select(a => a.Id == project.Id ? indexed : a).ToImmutableArray()
            }).WithRevision().Validate();
            await ProjectRepository.SaveDefinitionAsync(definition, invalid.ManifestPath);

            var open = new ProjectWorkspaceService();
            await open.OpenAsync(valid.ManifestPath);
            await Assert.ThrowsAsync<ProjectDataException>(
                () => open.OpenAsync(invalid.ManifestPath));
            Assert.Equal(valid.Definition.Id, open.Current!.Definition.Id);
            Assert.Equal(changed, await File.ReadAllBytesAsync(path));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task MutatedResourceCannotBeSilentlyReidentifiedDuringProjectOpen()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-no-auto-hash-rebind-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("ECU", parent);
            var plan = Assert.Single(project.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var path = ProjectPathPolicy.Normalize(project.RootDirectory, plan.RelativePath);
            await File.AppendAllTextAsync(path, " ");
            var opener = new ProjectWorkspaceService();
            await Assert.ThrowsAsync<ProjectDataException>(
                () => opener.OpenAsync(project.ManifestPath));
            Assert.Null(opener.Current);
            Assert.Equal(plan.Sha256, project.Definition.Assets
                .Single(a => a.Id == plan.Id).Sha256);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task LargeVerifiedFirmwareAdmissionUsesSameBoundedShaWithoutDecodingIt()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-large-resource-admission-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", parent);
            var firmware = Enumerable.Repeat((byte)0x5A, 5 * 1024 * 1024).ToArray();
            const string relative = "assets/flash/firmware/large.hex";
            var path = ProjectPathPolicy.Normalize(created.RootDirectory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, firmware);
            var asset = AssetEntry.Create("firmware", "Large firmware", relative,
                firmware);
            var next = (created.Definition with
            {
                Assets = created.Definition.Assets.Add(asset)
            }).WithRevision().Validate();
            await ProjectRepository.SaveDefinitionAsync(next,
                created.ManifestPath,
                expectedManifestSha256: created.ManifestSha256);

            var reopened = new ProjectWorkspaceService();
            var loaded = await reopened.OpenAsync(created.ManifestPath);
            Assert.Contains(loaded.Definition.Assets,
                x => x.Id == asset.Id && x.Sha256 == asset.Sha256);

            // Both the direct checksum and the no-allocation opening path
            // must reject changed bytes, not reinterpret them as approved.
            await using (var stream = new FileStream(path,
                       FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                stream.Position = 2 * 1024 * 1024;
                stream.WriteByte(0xA5);
            }
            var invalid = await Assert.ThrowsAsync<ProjectDataException>(
                () => new ProjectWorkspaceService().OpenAsync(
                    created.ManifestPath));
            Assert.Equal("ECU_ASSET_CHANGED", invalid.Code);

            // A sparse file larger than the format bound must be rejected
            // before any large allocation or source migration.
            using (var stream = new FileStream(path,
                       FileMode.Open, FileAccess.Write, FileShare.Read))
                stream.SetLength(ProjectPathPolicy.MaximumResourceBytes(
                    asset.Kind) + 1L);
            var oversized = await Assert.ThrowsAsync<ProjectDataException>(
                () => new ProjectWorkspaceService().OpenAsync(
                    created.ManifestPath));
            Assert.Equal("ECU_ASSET_SIZE", oversized.Code);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("..")]
    [InlineData("CON")]
    [InlineData("A/B")]
    [InlineData("name.")]
    public void InvalidName_ProducesValidationMessage(string name)
    {
        Assert.NotEmpty(ProjectWorkspaceService.ValidateInput(name, Path.GetTempPath()));
    }
}
