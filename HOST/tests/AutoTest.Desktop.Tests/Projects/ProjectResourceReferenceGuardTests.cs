using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ProjectResourceReferenceGuardTests
{
    [Fact]
    public async Task RootTestAndItsLinkedCaseCannotBeRemovedFromECUProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-references-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var rootTest = Assert.Single(workspace.Current!.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProjectKind);
            var actualCase = Assert.Single(workspace.Current.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProgramKind);
            var rootError = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.RemoveAssetReferenceAsync(rootTest.Id));
            Assert.Equal("ECU_TEST_REQUIRED", rootError.Code);
            var caseError = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.RemoveAssetReferenceAsync(actualCase.Id));
            Assert.Equal("ASSET_REFERENCED", caseError.Code);
            Assert.Equal(2, workspace.Current.Definition.Assets.Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task CalledPublicFlowRequiresExplicitUnlinkBeforeResourceRemoval()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-references-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var flow = await workspace.CreatePublicFlowAsync("可复用按键流程");
            var opened = await workspace.OpenPublicFlowEditorAsync(flow.Id);
            var saved = await workspace.SavePublicFlowEditorAsync(opened,
                opened.Document with
                {
                    Body = [StepNode.Create("Wait", "保持").WithProperty("milliseconds", "100")]
                });

            var program = Assert.Single(workspace.Current!.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProgramKind);
            var editor = await workspace.OpenTestEditorAsync(program.Id);
            var call = StepNode.Create("CallPublicFlow", "启动公共流程")
                .WithProperty("flowAssetId", flow.Id.Value.ToString("D"))
                .WithProperty("flowRevision", saved.AssetRevision.ToString())
                .WithProperty("flowSha", saved.FileHash);
            await workspace.SaveTestEditorAsync(editor,
                editor.Document with
                {
                    Phases = editor.Document.Phases.SetItem(TestPhase.Test, [call])
                });

            var originalRevision = workspace.Current!.Definition.Revision;
            var blocked = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.RemoveAssetReferenceAsync(flow.Id));
            Assert.Equal("ASSET_REFERENCED", blocked.Code);
            Assert.Equal(originalRevision, workspace.Current!.Definition.Revision);

            var unused = await workspace.CreatePublicFlowAsync("未引用的流程");
            await workspace.RemoveAssetReferenceAsync(unused.Id);
            Assert.DoesNotContain(workspace.Current!.Definition.Assets,
                a => a.Id == unused.Id);
            Assert.Contains(workspace.Current.Definition.Assets,
                a => a.Id == flow.Id);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
