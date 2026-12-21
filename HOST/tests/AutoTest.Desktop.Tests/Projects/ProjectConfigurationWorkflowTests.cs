using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Text;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.ControllerConfig;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Scan;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectConfigurationWorkflowTests
{
    private static string Parent()
    {
        var path = Path.Combine(Path.GetTempPath(), "autotest-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Theory]
    [InlineData(ProjectWorkspaceService.ControllerKind)]
    [InlineData(ProjectWorkspaceService.WaveSettingsKind)]
    public async Task CreateReopen_CurrentConfigurationKinds_AreFormalAssets(string kind)
    {
        var parent = Parent();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("Lab", parent);
            var created = await workspace.CreateConfigurationAsync(kind, "配置甲");
            Assert.True(File.Exists(Path.Combine(project.RootDirectory, created.RelativePath)));
            var opened = await workspace.OpenConfigurationAsync(created.Id);
            Assert.Equal(kind, opened.Kind);
            var other = new ProjectWorkspaceService();
            await other.OpenAsync(project.ManifestPath);
            var reloaded = await other.OpenConfigurationAsync(created.Id);
            Assert.Equal(opened.FileSha256, reloaded.FileSha256);
            Assert.Equal(opened.AssetRevision, reloaded.AssetRevision);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Theory]
    [InlineData(ProjectWorkspaceService.FlashSettingsKind)]
    [InlineData(ProjectWorkspaceService.InspectionKind)]
    public async Task RetiredParallelFlashAndStationConfigurationsAreNotCreated(string kind)
    {
        var parent = Parent();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Lab", parent);
            var before = workspace.Current!.Definition.Revision;
            var error = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.CreateConfigurationAsync(kind, "旧配置"));
            Assert.Equal("LEGACY_CONFIGURATION_RETIRED", error.Code);
            Assert.Equal(before, workspace.Current!.Definition.Revision);
            Assert.DoesNotContain(workspace.Current.Definition.Assets,
                asset => asset.Kind == kind);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task ControllerProfile_UsesActualControllerRepositoryAndPersistsKeyMask()
    {
        var parent = Parent();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("Lab", parent);
            var asset = await workspace.CreateConfigurationAsync(ProjectWorkspaceService.ControllerKind, "EcuA");
            var session = await workspace.OpenConfigurationAsync(asset.Id);
            var edit = new ControllerEditSession((EcuControlProfile)session.Document);
            edit.AddController("驻车开关");
            var controller = Assert.Single(edit.Current.Controllers);
            edit.AddState(controller.Id, "驻车请求", 0x00012);
            var state = edit.Current.Controllers.Single().States.Last();
            edit.SetWindow(controller.Id, state.Id, new VoltageWindow(1, 1.3, 1.2, 1.4));
            var saved = await workspace.SaveConfigurationAsync(session, edit.Current);
            Assert.Equal(2, saved.AssetRevision);

            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(project.ManifestPath);
            var loaded = await reopened.OpenConfigurationAsync(asset.Id);
            var profile = (EcuControlProfile)loaded.Document;
            Assert.Equal(0x00012u, profile.Controllers.Single().States.Last().KeyMask);
            Assert.Equal(1.3, profile.Controllers.Single().States.Last().Windows.Single().TargetVolts);
            Assert.Equal(saved.FileSha256, loaded.FileSha256, ignoreCase: true);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task ExternalConfigWrite_CannotOverwriteFileOrAdvanceManifest()
    {
        var parent = Parent();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Lab", parent);
            var asset = await workspace.CreateConfigurationAsync(ProjectWorkspaceService.WaveSettingsKind, "Wave");
            var opened = await workspace.OpenConfigurationAsync(asset.Id);
            var edited = ((WaveSettingsDocument)opened.Document) with { SignalName = "MotorCurrent" };
            await File.AppendAllTextAsync(opened.FilePath, "\n ", Encoding.UTF8);
            var before = workspace.Current!.Definition.Revision;
            var error = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.SaveConfigurationAsync(opened, edited));
            Assert.Equal("FILE_CHANGED", error.Code);
            Assert.Equal(before, workspace.Current!.Definition.Revision);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task WaveSettingsCannotSaveObsoleteDbcPinAfterActualProjectDbcReplacement()
    {
        var parent = Parent();
        try
        {
            var source = Path.Combine(parent, "motor.dbc");
            const string firstDbc = """
                VERSION "1.0"
                BU_: ECU Tester
                BO_ 291 MotorStatus: 8 ECU
                 SG_ Current : 0|16@1+ (0.1,0) [0|6553.5] "A" Tester
                """;
            await File.WriteAllTextAsync(source, firstDbc);
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("EPB", parent);
            var dbc = await workspace.ImportDbcAsync(source);
            var wave = await workspace.CreateConfigurationAsync(
                ProjectWorkspaceService.WaveSettingsKind, "左电机");
            var opened = await workspace.OpenConfigurationAsync(wave.Id);
            var selected = ((WaveSettingsDocument)opened.Document) with
            {
                DbcAssetId = dbc.Id.Value, DbcAssetRevision = dbc.Revision,
                DbcAssetFingerprint = dbc.Sha256,
                CanId = 291, SignalName = "Current", Unit = "A"
            };
            var saved = await workspace.SaveConfigurationAsync(opened, selected);
            Assert.Equal(dbc.Id.Value,
                ((WaveSettingsDocument)saved.Document).DbcAssetId);

            // Replacing the real project DBC advances its pinned revision;
            // the configuration must not silently keep the old fingerprint.
            await File.WriteAllTextAsync(source,
                firstDbc.Replace("(0.1,0)", "(0.2,0)"));
            var revisedDbc = await workspace.ImportDbcAsync(source);
            Assert.Equal(dbc.Id, revisedDbc.Id);
            Assert.True(revisedDbc.Revision > dbc.Revision);

            // A no-op 'Save' must not claim this obsolete DBC binding is valid.
            var noOp = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.SaveConfigurationAsync(saved, saved.Document));
            Assert.Equal("CONFIG_ASSET_STALE", noOp.Code);

            var beforeRevision = workspace.Current!.Definition.Revision;
            var beforeBytes = await File.ReadAllBytesAsync(saved.FilePath);
            var obsolete = selected with { Name = "旧指纹草稿" };
            var error = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.SaveConfigurationAsync(saved, obsolete));
            Assert.Equal("CONFIG_ASSET_STALE", error.Code);
            Assert.Equal(beforeRevision, workspace.Current!.Definition.Revision);
            Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(saved.FilePath));

            var rebound = obsolete with
            {
                DbcAssetRevision = revisedDbc.Revision,
                DbcAssetFingerprint = revisedDbc.Sha256
            };
            var current = await workspace.SaveConfigurationAsync(saved, rebound);
            Assert.Equal(saved.AssetRevision + 1, current.AssetRevision);
            Assert.Equal(revisedDbc.Sha256,
                ((WaveSettingsDocument)current.Document).DbcAssetFingerprint);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public async Task WaveSettingsCannotSaveMissingOrForgedEvidencePin()
    {
        var parent = Parent();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("EPB", parent);
            var asset = await workspace.CreateConfigurationAsync(
                ProjectWorkspaceService.WaveSettingsKind, "电流分析");
            var opened = await workspace.OpenConfigurationAsync(asset.Id);
            var modified = ((WaveSettingsDocument)opened.Document) with
            {
                EvidenceAssetId = Guid.NewGuid(),
                EvidenceAssetRevision = 1,
                EvidenceAssetFingerprint = new string('A', 64)
            };
            var previous = workspace.Current!.Definition.Revision;
            var error = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.SaveConfigurationAsync(opened, modified));
            Assert.Equal("CONFIG_ASSET_STALE", error.Code);
            Assert.Equal(previous, workspace.Current!.Definition.Revision);
        }
        finally { Directory.Delete(parent, true); }
    }

    [Fact]
    public void FlashSettings_DoNotContainExecutablePhysicalAuthorization()
    {
        var profile = FlashSettingsDocument.Create("Flash");
        Assert.Throws<ProjectDataException>(() =>
            (profile with { ApprovedByOperator = true }).Validate());
    }
}
