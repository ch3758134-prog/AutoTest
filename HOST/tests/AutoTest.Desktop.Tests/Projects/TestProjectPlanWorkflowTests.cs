using System.IO;
using System.Text;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class TestProjectPlanWorkflowTests
{
    [Fact]
    public async Task NewEngineeringProjectOpensDirectlyIntoItsFirstRealEditableCase()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-project-new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("ECU Engineer", parent);
            Assert.Equal(2, project.Definition.Assets.Length);
            var ordered = Assert.Single(project.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProjectKind);
            var caseAsset = Assert.Single(project.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var sequence = await workspace.OpenTestProjectEditorAsync(ordered.Id);
            Assert.Equal(TestProjectDocument.CurrentSchema, sequence.Document.SchemaVersion);
            var invocation = Assert.Single(sequence.Document.Packages);
            Assert.Equal(caseAsset.Id.Value, invocation.PackageAssetId);
            var editor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            Assert.Equal(TestDocument.CurrentFormat, editor.Document.FormatVersion);
            Assert.Empty(editor.Document.Walk());
            Assert.Equal("测试用例 01", editor.Document.Name);
            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(project.ManifestPath);
            var reloaded = await reopened.OpenTestProjectEditorAsync(ordered.Id);
            Assert.Equal(invocation.PackageAssetId,
                Assert.Single(reloaded.Document.Packages).PackageAssetId);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task AddingCaseCommitsTheDefinitionAndItsUniqueProjectInvocationTogether()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-atomic-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var initial = await workspace.CreateAsync("ECU", parent);
            var project = Assert.Single(initial.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var created = await workspace.CreateAndAppendTestProgramAsync(
                project.Id, project.Revision, "功能测试");
            Assert.Equal(ProjectWorkspaceService.TestProgramKind, created.Kind);
            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(initial.ManifestPath);
            var loaded = await reopened.OpenTestProjectEditorAsync(project.Id);
            Assert.Equal(2, loaded.Document.Packages.Count);
            Assert.Contains(loaded.Document.Packages,
                x => x.PackageAssetId == created.Id.Value);
            Assert.Equal(2, reopened.Current!.Definition.Assets.Count(
                x => x.Kind == ProjectWorkspaceService.TestProgramKind));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                workspace.CreateAndAppendTestProgramAsync(
                    project.Id, project.Revision, "不应创建"));
            Assert.DoesNotContain(reopened.Current.Definition.Assets,
                x => x.Name == "不应创建");
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task FailedManifestAppendRollsBackOrderedTestAndNewCaseTogether()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-test-append-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", root);
            var plan = Assert.Single(created.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProjectKind);
            var planPath = AutoTest.Projects.Project.ProjectPathPolicy.Normalize(
                created.RootDirectory, plan.RelativePath);
            var originalPlan = await File.ReadAllBytesAsync(planPath);
            var originalManifest = await File.ReadAllBytesAsync(created.ManifestPath);

            using (var manifestLease = new FileStream(created.ManifestPath,
                       FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Assert.ThrowsAnyAsync<IOException>(() =>
                    workspace.CreateAndAppendTestProgramAsync(
                        plan.Id, plan.Revision, "回滚的新用例"));
            }
            Assert.Equal(originalPlan, await File.ReadAllBytesAsync(planPath));
            Assert.Equal(originalManifest,
                await File.ReadAllBytesAsync(created.ManifestPath));
            Assert.Equal(created.Definition.Revision,
                workspace.Current!.Definition.Revision);
            Assert.Single(Directory.EnumerateFiles(created.RootDirectory,
                "*.test.json", SearchOption.AllDirectories));
            var reopened = await new ProjectWorkspaceService()
                .OpenAsync(created.ManifestPath);
            Assert.Equal(2, reopened.Definition.Assets.Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task RepeatedTestInvocationsSharePinnedDefinitionButRetainDistinctExecutionInstances()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-test-resolution-reuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var caseAsset = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var caseEditor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var actualCheck = StepUiCatalog.NewNode("Expect")
                .WithProperty("left", "1").WithProperty("right", "1");
            await workspace.SaveTestEditorAsync(caseEditor,
                caseEditor.Document with
                {
                    Phases = caseEditor.Document.Phases.SetItem(
                        TestPhase.Test, [actualCheck])
                });
            var plan = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var original = await workspace.OpenTestProjectEditorAsync(plan.Id);
            var entry = Assert.Single(original.Document.Packages);
            var second = entry with { ItemId = Guid.NewGuid(), DisplayName = "二次复核" };
            await workspace.SaveTestProjectEditorAsync(original,
                original.Document with { Packages = [entry, second] });

            var resolved = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!);
            Assert.True(resolved.CanExecute, string.Join("; ", resolved.Issues));
            Assert.Equal(2, resolved.Cases.Count);
            Assert.Equal(entry.ItemId, resolved.Cases[0].Entry.ItemId);
            Assert.Equal(second.ItemId, resolved.Cases[1].Entry.ItemId);
            Assert.Equal(resolved.Cases[0].Asset.Id, resolved.Cases[1].Asset.Id);
            Assert.Equal(resolved.Cases[0].ContentSha256,
                resolved.Cases[1].ContentSha256);
            Assert.Equal(resolved.Cases[0].Program.Id, resolved.Cases[1].Program.Id);
            Assert.Equal(2, resolved.RequiredAssetIds.Count);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ProjectContainsOnlyOrderedCasesAndCanInvokeSameDefinitionTwice()
    {
        var target = Guid.NewGuid();
        var a = new TestProjectEntry(Guid.NewGuid(), target, "驻车");
        var b = new TestProjectEntry(Guid.NewGuid(), Guid.NewGuid(), "释放");
        var c = new TestProjectEntry(Guid.NewGuid(), target, "驻车复核");
        var document = TestProjectDocument.Create("HydEPB TEST") with
        { Packages = [a, b, c] };
        var reopened = TestProjectCodec.Decode(TestProjectCodec.Encode(document));
        Assert.Equal(TestProjectDocument.CurrentSchema, reopened.SchemaVersion);
        Assert.Equal(new[] { a.ItemId, b.ItemId, c.ItemId },
            reopened.AutomaticRunEntries().Select(x => x.ItemId).ToArray());
        Assert.Equal(a.PackageAssetId, reopened.Packages[2].PackageAssetId);
    }

    [Fact]
    public void OldSchemasAndUnrecognizedLegacyFlagsAreRejected()
    {
        var v2 = new TestProjectDocument(2, Guid.NewGuid(), "Old TEST", []);
        Assert.Throws<InvalidDataException>(() => TestProjectCodec.Encode(v2));
        var newDocument = TestProjectDocument.Create("New TEST");
        var json = Encoding.UTF8.GetString(TestProjectCodec.Encode(newDocument));
        var legacy = json.Replace("\"Packages\": []", "\"Packages\": [], \"Enabled\": false");
        Assert.Throws<InvalidDataException>(() =>
            TestProjectCodec.Decode(Encoding.UTF8.GetBytes(legacy)));
    }

    [Fact]
    public void InvalidOrDuplicateInvocationIdCannotBePersisted()
    {
        var entry = new TestProjectEntry(Guid.NewGuid(), Guid.NewGuid(), "驻车");
        Assert.Throws<InvalidDataException>(() =>
            TestProjectCodec.Encode(TestProjectDocument.Create("TEST") with
            { Packages = [entry, entry] }));
        Assert.Throws<InvalidDataException>(() =>
            TestProjectCodec.Encode(TestProjectDocument.Create("TEST") with
            { Packages = [entry with { ItemId = Guid.Empty }] }));
    }

    [Fact]
    public async Task ProductionResourceResolverHonorsGuaranteedVariablesAcrossOrderedCases()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-continuous-resolution-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("Continuous", parent);
            var setup = await workspace.CreateTestProgramAsync("准备");
            var verify = await workspace.CreateTestProgramAsync("后续判定");
            var first = await workspace.OpenTestEditorAsync(setup.Id);
            var setter = StepUiCatalog.NewNode("SetVariable")
                .WithProperty("variable", "projectState")
                .WithProperty("value", "READY");
            var firstTx = new StepEditTransaction(first.Document);
            firstTx.Insert(TestPhase.Test, null, null, 0, setter);
            await workspace.SaveTestEditorAsync(first, firstTx.Current);

            var second = await workspace.OpenTestEditorAsync(verify.Id);
            var predicate = StepUiCatalog.NewNode("Expect")
                .WithProperty("left", "$projectState")
                .WithProperty("right", "READY");
            var secondTx = new StepEditTransaction(second.Document);
            secondTx.Insert(TestPhase.Test, null, null, 0, predicate);
            await workspace.SaveTestEditorAsync(second, secondTx.Current);

            var project = await workspace.CreateTestProjectAsync("TEST");
            var open = await workspace.OpenTestProjectEditorAsync(project.Id);
            await workspace.SaveTestProjectEditorAsync(open, open.Document with
            {
                Packages =
                [
                    new TestProjectEntry(Guid.NewGuid(), setup.Id.Value, "准备"),
                    new TestProjectEntry(Guid.NewGuid(), verify.Id.Value, "后续判定")
                ]
            });
            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(created.ManifestPath);
            var snapshot = await AutomaticTestResourceContract.ResolveAsync(reopened.Current!);
            Assert.True(snapshot.CanExecute, string.Join("; ", snapshot.Issues));
            Assert.Equal(2, snapshot.Cases.Count);
            Assert.Contains(snapshot.TestProjectAsset.Id.Value, snapshot.RequiredAssetIds);
            Assert.All(snapshot.Cases, item =>
                Assert.Contains(item.Asset.Id.Value, snapshot.RequiredAssetIds));
            Assert.Equal(3, snapshot.RequiredAssetIds.Count);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task EditedCaseIsAutomaticallyResolvedByCurrentDefinitionWithoutAdoption()
    {
        var parent = Path.Combine(Path.GetTempPath(),
            "at-current-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("Suite", parent);
            var source = await workspace.CreateTestProgramAsync("驻车");
            var project = await workspace.CreateTestProjectAsync("TEST");
            var edit = await workspace.OpenTestProjectEditorAsync(project.Id);
            var item = new TestProjectEntry(Guid.NewGuid(), source.Id.Value, "驻车");
            await workspace.SaveTestProjectEditorAsync(edit, edit.Document with
            { Packages = [item] });

            var caseEditor = await workspace.OpenTestEditorAsync(source.Id);
            await workspace.SaveTestEditorAsync(caseEditor,
                caseEditor.Document with { Name = "驻车 - 已编辑" });

            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(created.ManifestPath);
            var selected = await reopened.OpenTestProjectEditorAsync(project.Id);
            Assert.Equal(item, Assert.Single(selected.Document.Packages));
            var live = await AutomaticTestResourceContract.ResolveAsync(reopened.Current!);
            Assert.Equal("驻车 - 已编辑", Assert.Single(live.Cases).Program.Name);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }
    [Fact]
    public async Task ProductionArchiveClosureNeverRequiresUnusedCorruptFlowDraft()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-active-closure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var original = Assert.Single(workspace.Current!.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var editor = await workspace.OpenTestEditorAsync(original.Id);
            var predicate = StepUiCatalog.NewNode("Expect")
                .WithProperty("left", "1")
                .WithProperty("right", "1");
            await workspace.SaveTestEditorAsync(editor,
                editor.Document with
                {
                    Phases = editor.Document.Phases.SetItem(TestPhase.Test, [predicate])
                });
            var unused = await workspace.CreatePublicFlowAsync("未使用草稿");
            var asset = Assert.Single(workspace.Current!.Definition.Assets,
                entry => entry.Id == unused.Id);
            var staleFile = Path.Combine(workspace.Current.RootDirectory,
                asset.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            await File.AppendAllTextAsync(staleFile, "stale extra bytes");

            var snapshot = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!);
            Assert.True(snapshot.CanExecute, string.Join("；", snapshot.Issues));
            Assert.DoesNotContain(unused.Id.Value, snapshot.RequiredAssetIds);
            Assert.Contains(original.Id.Value, snapshot.RequiredAssetIds);
            Assert.Contains(snapshot.TestProjectAsset.Id.Value,
                snapshot.RequiredAssetIds);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task FrozenProductionAssetClosureRejectsTamperedFilesWithoutRecompilingCases()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "at-frozen-real-resources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("FreezeAssets", root);
            var snapshot = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!);
            var frozen = AutomaticTestResourceContract.ResolveFrozenAssets(
                workspace.Current!, snapshot.RequiredAssetIds);
            Assert.Contains(frozen, x =>
                x.Kind == ProjectWorkspaceService.TestProjectKind);
            await AutomaticTestResourceContract.VerifyFrozenAssetsAsync(
                workspace.Current!, frozen);
            Assert.Throws<InvalidDataException>(() =>
                AutomaticTestResourceContract.ResolveFrozenAssets(
                    workspace.Current!, [Guid.NewGuid()]));
            var originalCase = Assert.Single(frozen, x =>
                x.Kind == ProjectWorkspaceService.TestProgramKind);
            var path = Path.Combine(workspace.Current!.RootDirectory,
                originalCase.RelativePath.Replace('/',
                    Path.DirectorySeparatorChar));
            await File.AppendAllTextAsync(path, "external mutation");
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                AutomaticTestResourceContract.VerifyFrozenAssetsAsync(
                    workspace.Current!, frozen));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}
