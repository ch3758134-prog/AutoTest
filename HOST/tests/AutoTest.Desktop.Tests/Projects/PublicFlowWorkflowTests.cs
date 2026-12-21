using AutoTest.Desktop.Projects;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class PublicFlowWorkflowTests
{
    [Fact]
    public async Task CreateSaveReopenKeepsIdentityAndRevision()
    {
        var root = Path.Combine(Path.GetTempPath(), "at-public-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("FlowProject", root);
            var asset = await workspace.CreatePublicFlowAsync("动作组");
            Assert.Equal(ProjectWorkspaceService.PublicFlowKind, asset.Kind);
            var session = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            Assert.Empty(session.Document.Body);
            var step = StepNode.Create("Wait", "等待")
                .WithProperty("milliseconds", "300");
            var edited = session.Document with { Body = [step] };
            var saved = await workspace.SavePublicFlowEditorAsync(session, edited);
            Assert.Equal(2, saved.AssetRevision);
            Assert.Equal(session.Document.FlowId, saved.Document.FlowId);
            var other = new ProjectWorkspaceService();
            await other.OpenAsync(project.ManifestPath);
            var reread = await other.OpenPublicFlowEditorAsync(asset.Id);
            Assert.Equal(step.Id, Assert.Single(reread.Document.Body).Id);
            Assert.Equal("300", reread.Document.Body[0].Properties["milliseconds"]);
            Assert.Equal(saved.FileHash, reread.FileHash, ignoreCase: true);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task TransitiveCycleIsRejectedBeforeAnyFileWrite()
    {
        var root = Path.Combine(Path.GetTempPath(), "at-flow-cycle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Cycles", root);
            var a = await workspace.CreatePublicFlowAsync("A");
            var b = await workspace.CreatePublicFlowAsync("B");
            var openB = await workspace.OpenPublicFlowEditorAsync(b.Id);
            var bSaved = await workspace.SavePublicFlowEditorAsync(openB,
                openB.Document with
                {
                    References = [new PublicFlowReference(a.Id.Value, a.Revision, a.Sha256)]
                });
            // A has an incoming pinned flow call and cannot be silently
            // removed from the project manifest via the generic resource UI.
            var deleteError = await Assert.ThrowsAsync<AutoTest.Projects.Project.ProjectDataException>(
                () => workspace.RemoveAssetReferenceAsync(a.Id));
            Assert.Equal("ASSET_REFERENCED", deleteError.Code);
            var openA = await workspace.OpenPublicFlowEditorAsync(a.Id);
            var revision = workspace.Current!.Definition.Revision;
            var error = await Assert.ThrowsAsync<AutoTest.Projects.Project.ProjectDataException>(
                () => workspace.SavePublicFlowEditorAsync(openA,
                    openA.Document with
                    {
                        References = [new PublicFlowReference(
                            b.Id.Value, bSaved.AssetRevision, bSaved.FileHash)]
                    }));
            Assert.Equal("FLOW_CALL_CYCLE", error.Code);
            Assert.Equal(revision, workspace.Current!.Definition.Revision);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task OpenPublicFlowEditorRejectsExternalChangeEvenIfJsonRemainsValid()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-public-flow-drift-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var flow = await workspace.CreatePublicFlowAsync("流程");
            var path = AutoTest.Projects.Project.ProjectPathPolicy.Normalize(
                workspace.Current!.RootDirectory, flow.RelativePath);
            await File.AppendAllTextAsync(path, " ");
            var error = await Assert.ThrowsAsync<AutoTest.Projects.Project.ProjectDataException>(
                () => workspace.OpenPublicFlowEditorAsync(flow.Id));
            Assert.Equal("RESOURCE_CHANGED", error.Code);
            Assert.Equal(flow.Sha256, Assert.Single(
                workspace.Current.Definition.Assets, a => a.Id == flow.Id).Sha256);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ForgedEditorFingerprintCannotPromoteUnapprovedFlowFileIntoProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-public-flow-unauthorized-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var flow = await workspace.CreatePublicFlowAsync("流程");
            var opened = await workspace.OpenPublicFlowEditorAsync(flow.Id);
            await File.AppendAllTextAsync(opened.FilePath, " ");
            var externalBytes = await File.ReadAllBytesAsync(opened.FilePath);
            var externalSha = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(externalBytes));

            // Even if a caller presents the drifted bytes as its own edit
            // session, the saved project SHA remains the sole write authority.
            var unauthorisedSession = opened with { FileHash = externalSha };
            var edited = opened.Document with { Name = "不得接纳的外部草稿" };
            var originalRevision = workspace.Current!.Definition.Revision;
            var error = await Assert.ThrowsAsync<AutoTest.Projects.Project.ProjectDataException>(
                () => workspace.SavePublicFlowEditorAsync(unauthorisedSession, edited));
            Assert.Equal("EDITOR_SESSION_STALE", error.Code);
            Assert.Equal(originalRevision, workspace.Current!.Definition.Revision);
            Assert.Equal(flow.Sha256, Assert.Single(
                workspace.Current.Definition.Assets, a => a.Id == flow.Id).Sha256);
            Assert.Equal(externalSha, Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    await File.ReadAllBytesAsync(opened.FilePath))), ignoreCase: true);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ExternalFileChangeRejectsStaleSave()
    {
        var root = Path.Combine(Path.GetTempPath(), "at-public-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("FlowProject", root);
            var asset = await workspace.CreatePublicFlowAsync("流程");
            var opened = await workspace.OpenPublicFlowEditorAsync(asset.Id);
            await File.AppendAllTextAsync(opened.FilePath, " ");
            var edited = opened.Document with { Name = "更名草稿" };
            var error = await Assert.ThrowsAsync<AutoTest.Projects.Project.ProjectDataException>(
                () => workspace.SavePublicFlowEditorAsync(opened, edited));
            Assert.Equal("FILE_CHANGED", error.Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
