using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class TestEditorWorkflowTests
{
    private static string Fresh()
    {
        var folder = Path.Combine(Path.GetTempPath(), "at-test-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public async Task AuthorIfElseLoopWait_SaveCloseAndReopen_UsesCanonicalStepTree()
    {
        var parent = Fresh();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("TestEditor", parent);
            var asset = await workspace.CreateTestProgramAsync("MainTest");
            var editor = await workspace.OpenTestEditorAsync(asset.Id);
            var tx = new StepEditTransaction(editor.Document);

            var setup = StepUiCatalog.NewNode("SetVariable");
            var condition = StepUiCatalog.NewNode("If");
            var loop = StepUiCatalog.NewNode("Loop");
            var wait = StepUiCatalog.NewNode("Wait");
            var fallback = StepUiCatalog.NewNode("Expect");

            tx.Insert(TestPhase.Prepare, null, null, 0, setup);
            tx.Insert(TestPhase.Test, null, null, 0, condition);
            tx.Insert(TestPhase.Test, condition.Id, "then", 0, loop);
            tx.Insert(TestPhase.Test, loop.Id, "body", 0, wait);
            tx.Insert(TestPhase.Test, condition.Id, "else", 0, fallback);
            tx.ApplyProperties(wait.Id, "等待 300 ms",
                new Dictionary<string, string> { ["milliseconds"] = "300" });
            var expected = tx.Current;
            Assert.Empty(StepTreeValidator.ValidateTree(expected, StepDescriptorCatalog.Builtins()));

            tx.Undo();
            Assert.Equal("500", tx.Current.Walk().Single(x => x.Id == wait.Id).Properties["milliseconds"]);
            tx.Redo();
            Assert.Equal("300", tx.Current.Walk().Single(x => x.Id == wait.Id).Properties["milliseconds"]);

            var saved = await workspace.SaveTestEditorAsync(editor, tx.Current);
            Assert.Equal(2, saved.AssetRevision);
            Assert.Equal(expected.Id, saved.Document.Id);

            var checkProject = await ProjectRepository.OpenDefinitionAsync(project.ManifestPath);
            var updatedAsset = Assert.Single(checkProject.Assets, a => a.Id == asset.Id);
            Assert.Equal(2, updatedAsset.Revision);
            Assert.Equal(saved.FileHash, updatedAsset.Sha256, ignoreCase: true);

            var anotherWorkspace = new ProjectWorkspaceService();
            await anotherWorkspace.OpenAsync(project.ManifestPath);
            var reopened = await anotherWorkspace.OpenTestEditorAsync(asset.Id);
            Assert.Equal(expected.Id, reopened.Document.Id);
            Assert.Equal(expected.Walk().Count(), reopened.Document.Walk().Count());
            var actualIf = Assert.Single(reopened.Document.Get(TestPhase.Test));
            Assert.Equal("If", actualIf.Type);
            Assert.Single(actualIf.Slots["then"]);
            Assert.Single(actualIf.Slots["else"]);
            Assert.Equal("Expect", actualIf.Slots["else"][0].Type);
            var savedLoop = Assert.Single(actualIf.Slots["then"]);
            Assert.Equal("Loop", savedLoop.Type);
            Assert.Equal("300", Assert.Single(savedLoop.Slots["body"]).Properties["milliseconds"]);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task ExternalFileChange_RefusesSave_AndKeepsProjectRevision()
    {
        var parent = Fresh();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("TestEditor", parent);
            var asset = await workspace.CreateTestProgramAsync("Main");
            var editor = await workspace.OpenTestEditorAsync(asset.Id);
            var tx = new StepEditTransaction(editor.Document);
            tx.Insert(TestPhase.Test, null, null, 0, StepUiCatalog.NewNode("Wait"));
            await File.AppendAllTextAsync(editor.FilePath, "\n ");
            var revision = workspace.Current!.Definition.Revision;

            var error = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.SaveTestEditorAsync(editor, tx.Current));
            Assert.Equal("TEST_FILE_CONFLICT", error.Code);
            Assert.Equal(revision, workspace.Current!.Definition.Revision);
            Assert.Contains(" ", await File.ReadAllTextAsync(editor.FilePath));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public void EmptyBranchesAndUnknownProperty_AreValidatedByTestingBackend()
    {
        var tx = new StepEditTransaction(TestDocument.Create("Case"));
        var condition = StepUiCatalog.NewNode("If");
        tx.Insert(TestPhase.Test, null, null, 0, condition);
        Assert.Empty(StepTreeValidator.ValidateTree(tx.Current, StepDescriptorCatalog.Builtins()));

        var branch = StepUiCatalog.NewNode("Loop");
        tx.Insert(TestPhase.Test, condition.Id, "else", 0, branch);
        tx.Insert(TestPhase.Test, branch.Id, "body", 0, StepUiCatalog.NewNode("Wait"));
        Assert.Empty(StepTreeValidator.ValidateTree(tx.Current, StepDescriptorCatalog.Builtins()));

        var saved = TestDocumentCodec.Deserialize(TestDocumentCodec.Serialize(tx.Current));
        Assert.Equal(tx.Current.Walk().Count(), saved.Walk().Count());
    }

    [Fact]
    public void RecentProjectStore_PersistsAbsolutePath_WithoutCreatingProjectFiles()
    {
        var parent = Fresh();
        try
        {
            var store = new RecentProjectStore(Path.Combine(parent, "settings.json"));
            var manifest = Path.Combine(parent, "LvTong", "LvTong.autotest");
            store.Remember(manifest);
            Assert.Equal(Path.GetFullPath(manifest), store.GetLastProjectManifest());
            Assert.Single(Directory.GetFiles(parent));
            var second = new RecentProjectStore(Path.Combine(parent, "settings.json"));
            Assert.Equal(manifest, second.GetLastProjectManifest());
        }
        finally { Directory.Delete(parent, recursive: true); }
    }
    [Fact]
    public async Task ProductionResourceClosureExecutesLiteralCanWithoutDbcDependency()
    {
        var root = Fresh();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("HydEPB", root);
            var caseAsset = project.Definition.Assets.Single(
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var editor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var oldDbc = new TestTargetMapping("历史 DBC 辅助发送",
                TestTargetKind.CanMessage, AssetId.New(), 1, new string('a', 64),
                BusRole.DutCan, 0x321, false);
            var original = StepNode.Create("Write", "发送独立字节")
                .WithProperty("target", oldDbc.Name)
                .WithProperty("value", "HEX:0020320000000000");
            var tx = new StepEditTransaction(editor.Document);
            tx.InsertWithMapping(TestPhase.Test, null, null, 0, original, oldDbc);
            await workspace.SaveTestEditorAsync(editor, tx.Current);

            var resolved = await AutomaticTestResourceContract.ResolveAsync(workspace.Current!);
            Assert.Empty(resolved.Issues);
            var program = Assert.Single(resolved.Cases).Program;
            var send = Assert.Single(program.Walk(), x => x.Id == original.Id);
            Assert.Equal("HEX:0020320000000000", send.Properties["value"]);
            var target = program.Mappings.Single(x =>
                x.Name == send.Properties["target"]);
            Assert.Equal(TestTargetKind.RawCan, target.Kind);
            Assert.Equal(0x321u, target.CanId);
            Assert.False(target.Extended);
            Assert.DoesNotContain(
                TestRunStepScope.RequiredMappings(program),
                x => x.Kind == TestTargetKind.CanMessage);

            // Production normalizes the executable view only. It must not
            // silently rewrite the engineer's saved TEST file or asset hash.
            var persisted = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var saved = persisted.Document.Walk().Single(x => x.Id == original.Id);
            Assert.Equal(oldDbc.Name, saved.Properties["target"]);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ResourcePreflight_ReportsOnlyDbcDependentStepAndNeverRawCan()
    {
        var parent = Fresh();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("TestResourceBinding", parent);
            var raw = DirectCanSendMigration.DirectTarget(0x7B0, false);
            var oldDbc = new TestTargetMapping("HydEPB.VCU_EPB_Command2",
                TestTargetKind.CanMessage, AutoTest.Core.AssetId.New(), 1,
                new string('a', 64), AutoTest.Contracts.BusRole.DutCan,
                0x18FF5027, true);
            var tx = new StepEditTransaction(TestDocument.Create("Test"));
            var first = StepNode.Create("Write", "无需 DBC 的原始 CAN")
                .WithProperty("target", raw.Name)
                .WithProperty("value", "HEX:FFEE000000000000");
            var second = StepNode.Create("Write", "旧 DBC 辅助 CAN")
                .WithProperty("target", oldDbc.Name)
                .WithProperty("value", "HEX:0020320000000000");
            tx.InsertWithMapping(TestPhase.Test, null, null, 0, first, raw);
            tx.InsertWithMapping(TestPhase.Test, null, null, 1, second, oldDbc);

            var issues = TestResourceReferenceIssues.Find(tx.Current, project);
            var issue = Assert.Single(issues);
            Assert.Equal(oldDbc.Name, issue.Target);
            Assert.Equal("旧 DBC 辅助 CAN", issue.StepName);
            Assert.Contains("修复 CAN 发送", issue.Reason);

            var rawOnly = TestRunStepScope.ForSingleStep(tx.Current, first.Id);
            Assert.Empty(TestResourceReferenceIssues.Find(rawOnly, project));
            Assert.Empty(DirectCanSendMigration.Candidates(rawOnly));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

}
