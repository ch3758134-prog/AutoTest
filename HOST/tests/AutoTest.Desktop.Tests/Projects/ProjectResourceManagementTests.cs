using System.IO;
using System.Collections.Immutable;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Projects.KeyActions;
using AutoTest.Testing.Authoring;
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

    [Fact]
    public async Task KeyActionCatalogCannotOpenUnregisteredExternalContent()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var opened = await workspace.CreateKeyActionsAsync();
            var asset = Assert.Single(workspace.Current!.Definition.Assets,
                x => x.Id == opened.AssetId);
            var file = ProjectPathPolicy.Normalize(
                workspace.Current.RootDirectory, asset.RelativePath);
            // A valid JSON document with different bytes is still not the
            // project-approved resource. It must not become a new edit base.
            await File.AppendAllTextAsync(file, " ");
            var error = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.OpenKeyActionsAsync());
            Assert.Equal("KEY_CATALOG_FILE_CONFLICT", error.Code);
            Assert.Equal(asset.Sha256,
                Assert.Single(workspace.Current.Definition.Assets,
                    x => x.Id == opened.AssetId).Sha256);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task KeyActionSaveUpdatesManifestAndRemovesOnlyItsTransactionBackup()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var opened = await workspace.CreateKeyActionsAsync();
            var changed = opened.Document with
            {
                Actions = opened.Document.Actions.Add(
                    KeyActionDefinition.Create("组合按键", 0))
            };
            var saved = await workspace.SaveKeyActionsAsync(opened, changed);
            Assert.Equal(opened.AssetRevision + 1, saved.AssetRevision);
            Assert.Single(saved.Document.Actions);
            var project = workspace.Current!;
            var asset = Assert.Single(project.Definition.Assets,
                x => x.Id == opened.AssetId);
            Assert.Equal(saved.AssetRevision, asset.Revision);
            Assert.Equal(saved.FileSha256, asset.Sha256);
            Assert.Single((await new ProjectWorkspaceService()
                .OpenAsync(project.ManifestPath)).Definition.Assets,
                x => x.Id == opened.AssetId);
            Assert.Single((await workspace.OpenKeyActionsAsync()).Document.Actions);
            var file = ProjectPathPolicy.Normalize(project.RootDirectory,
                asset.RelativePath);
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(file)!,
                Path.GetFileName(file) + ".*.bak"));
            Assert.False(File.Exists(file + ".bak"));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task OpenEditorsRejectExternalTestCaseAndExecutionOrderChangesInLiveWorkspace()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var context = workspace.Current!;
            var testCase = Assert.Single(context.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProgramKind);
            var order = Assert.Single(context.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProjectKind);

            // These are syntactically valid changes after the whole project
            // was opened. Editor admission must still reject both SHA drifts.
            await File.AppendAllTextAsync(ProjectPathPolicy.Normalize(
                context.RootDirectory, testCase.RelativePath), " ");
            await File.AppendAllTextAsync(ProjectPathPolicy.Normalize(
                context.RootDirectory, order.RelativePath), " ");

            var caseError = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.OpenTestEditorAsync(testCase.Id));
            var orderError = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.OpenTestProjectEditorAsync(order.Id));
            Assert.Equal("RESOURCE_CHANGED", caseError.Code);
            Assert.Equal("RESOURCE_CHANGED", orderError.Code);
            Assert.Equal(context.Definition.Id, workspace.Current!.Definition.Id);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task DbcAndConfigurationEditorsRejectExternalFileChangesWithoutReopeningProject()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var source = Path.Combine(parent, "known.dbc");
            await File.WriteAllTextAsync(source, """
                VERSION "1.0"
                BU_: ECU Tester
                BO_ 291 Status: 8 ECU
                 SG_ Speed : 0|16@1+ (0.1,0) [0|6553.5] "km/h" Tester
                """);
            var dbc = await workspace.ImportDbcAsync(source);
            var controller = await workspace.CreateConfigurationAsync(
                ProjectWorkspaceService.ControllerKind, "按键板");
            var context = workspace.Current!;
            await File.AppendAllTextAsync(ProjectPathPolicy.Normalize(
                context.RootDirectory, dbc.RelativePath), "\n");
            await File.AppendAllTextAsync(ProjectPathPolicy.Normalize(
                context.RootDirectory, controller.RelativePath), " ");

            var dbcError = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.OpenDbcEditorAsync(dbc.Id));
            var configError = await Assert.ThrowsAsync<ProjectDataException>(
                () => workspace.OpenConfigurationAsync(controller.Id));
            Assert.Equal("RESOURCE_CHANGED", dbcError.Code);
            Assert.Equal("RESOURCE_CHANGED", configError.Code);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task OldTestEditorCannotOverwriteNewRevisionWhoseBytesReturnToOriginal()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var asset = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var original = await workspace.OpenTestEditorAsync(asset.Id);
            var first = await workspace.SaveTestEditorAsync(original,
                original.Document with { Name = "暂时修改" });
            var restored = await workspace.SaveTestEditorAsync(first,
                original.Document);
            Assert.Equal(original.FileHash, restored.FileHash, ignoreCase: true);
            Assert.True(restored.AssetRevision > original.AssetRevision);
            var revision = workspace.Current!.Definition.Revision;

            var stale = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.SaveTestEditorAsync(original,
                    original.Document with { Name = "旧窗口再次覆盖" }));
            Assert.Equal("EDITOR_SESSION_STALE", stale.Code);
            Assert.Equal(revision, workspace.Current!.Definition.Revision);
            Assert.Equal(original.Document.Name,
                (await workspace.OpenTestEditorAsync(asset.Id)).Document.Name);
            var staleNoOp = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.SaveTestEditorAsync(original, original.Document));
            Assert.Equal("EDITOR_SESSION_STALE", staleNoOp.Code);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task EditorSessionCannotSaveAfterSameAssetIsMovedWithoutByteChanges()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var asset = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var original = await workspace.OpenTestEditorAsync(asset.Id);
            await workspace.RenameAssetAsync(asset.Id, "测试用例改名");
            var renamed = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Id == asset.Id);
            Assert.Equal(asset.Sha256, renamed.Sha256);
            var failed = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.SaveTestEditorAsync(original,
                    original.Document with { Name = "过期位置写入" }));
            Assert.Equal("EDITOR_SESSION_STALE", failed.Code);
            var noOp = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.SaveTestEditorAsync(original, original.Document));
            Assert.Equal("EDITOR_SESSION_STALE", noOp.Code);
            Assert.Equal(renamed.Sha256,
                Assert.Single(workspace.Current!.Definition.Assets,
                    a => a.Id == asset.Id).Sha256);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Theory]
    [InlineData("test-program")]
    [InlineData("test-project")]
    [InlineData("dbc")]
    [InlineData("wave-settings")]
    [InlineData("public-flow")]
    public async Task UnchangedEditorSaveCannotAcknowledgeModifiedDiskResource(
        string kind)
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            AssetEntry asset;
            Func<Task> saveUnchanged;
            switch (kind)
            {
                case "test-program":
                    asset = Assert.Single(workspace.Current!.Definition.Assets,
                        a => a.Kind == ProjectWorkspaceService.TestProgramKind);
                    var test = await workspace.OpenTestEditorAsync(asset.Id);
                    saveUnchanged = async () =>
                        { _ = await workspace.SaveTestEditorAsync(test, test.Document); };
                    break;
                case "test-project":
                    asset = Assert.Single(workspace.Current!.Definition.Assets,
                        a => a.Kind == ProjectWorkspaceService.TestProjectKind);
                    var plan = await workspace.OpenTestProjectEditorAsync(asset.Id);
                    saveUnchanged = async () =>
                        { _ = await workspace.SaveTestProjectEditorAsync(plan, plan.Document); };
                    break;
                case "dbc":
                    var source = Path.Combine(parent, "demo.dbc");
                    await File.WriteAllTextAsync(source, """
                        VERSION "1"
                        BU_: ECU Tester
                        BO_ 291 Status: 8 ECU
                         SG_ Speed : 0|16@1+ (0.1,0) [0|6553.5] "km/h" Tester
                        """);
                    asset = await workspace.ImportDbcAsync(source);
                    var dbc = await workspace.OpenDbcEditorAsync(asset.Id);
                    saveUnchanged = async () =>
                        { _ = await workspace.SaveDbcEditorAsync(dbc); };
                    break;
                case "wave-settings":
                    asset = await workspace.CreateConfigurationAsync(
                        ProjectWorkspaceService.WaveSettingsKind, "电流配置");
                    var config = await workspace.OpenConfigurationAsync(asset.Id);
                    saveUnchanged = async () =>
                        { _ = await workspace.SaveConfigurationAsync(config, config.Document); };
                    break;
                case "public-flow":
                    asset = await workspace.CreatePublicFlowAsync("公共流程");
                    var flow = await workspace.OpenPublicFlowEditorAsync(asset.Id);
                    saveUnchanged = async () =>
                        { _ = await workspace.SavePublicFlowEditorAsync(flow, flow.Document); };
                    break;
                default:
                    throw new InvalidOperationException("Unexpected test kind");
            }

            var resource = ProjectPathPolicy.Normalize(
                workspace.Current!.RootDirectory, asset.RelativePath);
            var revision = workspace.Current.Definition.Revision;
            // Still valid UTF-8/JSON/DBC, but no longer the indexed bytes.
            await File.AppendAllTextAsync(resource, " ");
            var error = await Assert.ThrowsAsync<ProjectDataException>(
                saveUnchanged);
            Assert.Equal("RESOURCE_CHANGED", error.Code);
            Assert.Equal(revision, workspace.Current.Definition.Revision);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task NoOpSaveOfPreviousProjectCannotClaimCurrentProjectWasSaved()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("First ECU", parent);
            var first = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProgramKind);
            var editor = await workspace.OpenTestEditorAsync(first.Id);
            var second = await workspace.CreateAsync("Second ECU", parent);
            var error = await Assert.ThrowsAsync<ProjectDataException>(() =>
                workspace.SaveTestEditorAsync(editor, editor.Document));
            Assert.Equal("EDITOR_PROJECT_CHANGED", error.Code);
            Assert.Equal(second.Definition.Id, workspace.Current!.Definition.Id);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task FailedKeyActionManifestReplacementRestoresOriginalResource()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var opened = await workspace.CreateKeyActionsAsync();
            var context = workspace.Current!;
            var asset = Assert.Single(context.Definition.Assets,
                x => x.Id == opened.AssetId);
            var path = ProjectPathPolicy.Normalize(
                context.RootDirectory, asset.RelativePath);
            var before = await File.ReadAllBytesAsync(path);
            var manifestBefore = await File.ReadAllBytesAsync(context.ManifestPath);
            var edited = opened.Document with
            {
                Actions = opened.Document.Actions.Add(
                    KeyActionDefinition.Create("需回滚", 0))
            };

            // The manifest can be read but must not be replaced while open
            // without FileShare.Delete. This forces a real Windows filesystem
            // commit failure AFTER the action file has been replaced.
            using (var manifestLease = new FileStream(context.ManifestPath,
                       FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Assert.ThrowsAnyAsync<IOException>(() =>
                    workspace.SaveKeyActionsAsync(opened, edited));
            }

            Assert.Equal(before, await File.ReadAllBytesAsync(path));
            Assert.Equal(manifestBefore,
                await File.ReadAllBytesAsync(context.ManifestPath));
            Assert.Equal(context.Definition.Revision,
                workspace.Current!.Definition.Revision);
            Assert.Empty((await workspace.OpenKeyActionsAsync()).Document.Actions);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task FailedTestSaveManifestReplacementDoesNotStrandUnindexedCaseBytes()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var caseAsset = Assert.Single(workspace.Current!.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProgramKind);
            var opened = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var originalBytes = await File.ReadAllBytesAsync(opened.FilePath);
            var originalManifest = await File.ReadAllBytesAsync(
                workspace.Current!.ManifestPath);
            var modified = opened.Document with { Name = "未提交的新名称" };

            using (var manifestLease = new FileStream(
                       workspace.Current.ManifestPath,
                       FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Assert.ThrowsAnyAsync<IOException>(() =>
                    workspace.SaveTestEditorAsync(opened, modified));
            }
            Assert.Equal(originalBytes,
                await File.ReadAllBytesAsync(opened.FilePath));
            Assert.Equal(originalManifest, await File.ReadAllBytesAsync(
                workspace.Current!.ManifestPath));
            var reopened = await workspace.OpenTestEditorAsync(caseAsset.Id);
            Assert.Equal(opened.Document.Name, reopened.Document.Name);
            Assert.Equal(opened.AssetRevision, reopened.AssetRevision);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Fact]
    public async Task EngineeringEditorsRejectOversizedProjectPlanAndConfigurationBeforeDecoding()
    {
        var parent = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", parent);
            var plan = Assert.Single(workspace.Current!.Definition.Assets,
                a => a.Kind == ProjectWorkspaceService.TestProjectKind);
            var wave = await workspace.CreateConfigurationAsync(
                ProjectWorkspaceService.WaveSettingsKind, "电流设置");
            var context = workspace.Current!;
            foreach (var asset in new[] { plan, wave })
            {
                var path = ProjectPathPolicy.Normalize(
                    context.RootDirectory, asset.RelativePath);
                // Valid assets in both formats have a 2 MiB decoder bound.
                // The editor must reject growth before allocating 8 MiB.
                await using (var stream = new FileStream(
                    path, FileMode.Open, FileAccess.Write, FileShare.Read))
                    stream.SetLength(ProjectPathPolicy.MaximumResourceBytes(asset.Kind) + 1);
            }

            await Assert.ThrowsAsync<InvalidDataException>(
                () => workspace.OpenTestProjectEditorAsync(plan.Id));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => workspace.OpenConfigurationAsync(wave.Id));
            Assert.Equal(context.Definition.Revision,
                workspace.Current!.Definition.Revision);
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    [Theory]
    [InlineData("CONIN$")]
    [InlineData("CONOUT$")]
    [InlineData("part:variant")]
    [InlineData("LPT1.")]
    public async Task ProjectNameRejectedAtAuthoringInsteadOfFailingDuringExport(
        string invalidName)
    {
        var root = TemporaryDirectory();
        try
        {
            Assert.NotEqual("", ProjectWorkspaceService.ValidateInput(
                invalidName, root));
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var manifest = workspace.Current!.ManifestPath;
            var bytes = File.ReadAllBytes(manifest);
            await Assert.ThrowsAsync<ArgumentException>(() =>
                workspace.SaveProjectInfoAsync(invalidName, null, null));
            Assert.Equal(bytes, File.ReadAllBytes(manifest));
            Assert.Equal("ECU", workspace.Current!.Definition.Name);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("CONIN$")]
    [InlineData("CONOUT$")]
    [InlineData("LPT1.test")]
    public void ProjectResourceNamesRejectReservedWin32DeviceStems(string name)
    {
        Assert.Throws<ArgumentException>(() =>
            ProjectStorageLayout.TestCasePath(name));
    }

    [Theory]
    [InlineData("DBC/curve.dbc:shadow")]
    [InlineData("TEST/用例/CON.test.json")]
    [InlineData("FLOW/LPT1.flow.json")]
    [InlineData("WAVE/配置/plan.json. ")]
    [InlineData("FLASH/固件/test?.hex")]
    [InlineData("DEVICE/AUX.json")]
    public void SavedProjectResourcesCannotUseWin32DeviceAliasesOrAlternateStreams(
        string relative)
    {
        var root = TemporaryDirectory();
        try
        {
            var failure = Assert.Throws<ProjectDataException>(() =>
                ProjectPathPolicy.Normalize(root, relative));
            Assert.Equal("PATH_OUTSIDE_ROOT", failure.Code);
            Assert.Empty(Directory.EnumerateFileSystemEntries(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task InitialBlankCaseCanBeEditedButDoesNotAuthorizePhysicalProduction()
    {
        var root = TemporaryDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", root);
            var draft = await AutomaticTestResourceContract.ResolveAsync(created);
            Assert.Single(draft.Cases);
            Assert.False(draft.CanExecute);
            Assert.Contains(draft.Issues, issue =>
                issue.Contains("尚未编写启用的 TEST 步骤", StringComparison.Ordinal));
            Assert.Throws<InvalidDataException>(draft.RequireExecutable);

            var caseAsset = Assert.Single(created.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var session = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var enabledStep = StepNode.Create("Wait", "等待采集")
                .WithProperty("milliseconds", "10");
            var withStep = session.Document with
            {
                Phases = session.Document.Phases.SetItem(
                    TestPhase.Test, session.Document.Get(TestPhase.Test).Add(enabledStep))
            };
            await workspace.SaveTestEditorAsync(session, withStep);
            var actionOnly = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!, requireProductionJudgement: true);
            Assert.False(actionOnly.CanExecute);
            var engineeringActionOnly = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!);
            Assert.True(engineeringActionOnly.CanExecute,
                string.Join("；", engineeringActionOnly.Issues));
            Assert.Contains(actionOnly.Issues, issue =>
                issue.Contains("没有启用的功能判定步骤", StringComparison.Ordinal));
            // A draft may contain only instructions to drive or observe an ECU.
            // The user can add a real predicate later without recreating it.
            var judgementEditor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var predicate = StepNode.Create("Expect", "期望值检查")
                .WithProperty("left", "1")
                .WithProperty("operator", "==")
                .WithProperty("right", "1");
            var withPredicate = judgementEditor.Document with
            {
                Phases = judgementEditor.Document.Phases.SetItem(TestPhase.Test,
                    judgementEditor.Document.Get(TestPhase.Test).Add(predicate))
            };
            await workspace.SaveTestEditorAsync(judgementEditor, withPredicate);
            var executable = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!, requireProductionJudgement: true);
            Assert.True(executable.CanExecute,
                string.Join("；", executable.Issues));

            var reopened = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var disabled = reopened.Document with
            {
                Phases = reopened.Document.Phases.SetItem(TestPhase.Test,
                    reopened.Document.Get(TestPhase.Test)
                        .Select(step => step.WithProperty("enabled", "false"))
                        .ToImmutableArray())
            };
            await workspace.SaveTestEditorAsync(reopened, disabled);
            var noActiveSteps = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!, requireProductionJudgement: true);
            Assert.False(noActiveSteps.CanExecute);

            // A saved empty flow container is still editable, but it is not
            // an executed TEST action even though its root node is enabled.
            var emptyContainerEditor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var onlyEmptySequence = emptyContainerEditor.Document with
            {
                Phases = emptyContainerEditor.Document.Phases.SetItem(
                    TestPhase.Test, ImmutableArray.Create(
                        StepNode.Create("Sequence").WithSlot("body")))
            };
            await workspace.SaveTestEditorAsync(emptyContainerEditor, onlyEmptySequence);
            var structuralOnly = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!, requireProductionJudgement: true);
            Assert.False(structuralOnly.CanExecute);
            Assert.Contains(structuralOnly.Issues, issue =>
                issue.Contains("尚未编写启用的 TEST 步骤", StringComparison.Ordinal));

            var zeroLoopEditor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var zeroLoop = StepNode.Create("Loop")
                .WithProperty("count", "0")
                .WithSlot("body", StepNode.Create("Expect")
                    .WithProperty("left", "1")
                    .WithProperty("operator", "==")
                    .WithProperty("right", "1"));
            var neverExecuted = zeroLoopEditor.Document with
            {
                Phases = zeroLoopEditor.Document.Phases.SetItem(
                    TestPhase.Test, ImmutableArray.Create(zeroLoop))
            };
            await workspace.SaveTestEditorAsync(zeroLoopEditor, neverExecuted);
            var loopNotRun = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!, requireProductionJudgement: true);
            Assert.False(loopNotRun.CanExecute);
            Assert.Contains(loopNotRun.Issues, issue =>
                issue.Contains("尚未编写启用的 TEST 步骤", StringComparison.Ordinal));

            var activeLoopEditor = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var once = activeLoopEditor.Document with
            {
                Phases = activeLoopEditor.Document.Phases.SetItem(
                    TestPhase.Test, ImmutableArray.Create(
                        zeroLoop.WithProperty("count", "1")))
            };
            await workspace.SaveTestEditorAsync(activeLoopEditor, once);
            var active = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!, requireProductionJudgement: true);
            Assert.True(active.CanExecute, string.Join("；", active.Issues));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ProjectManifestPublishCannotBeReclassifiedAsCancelledDuringPostCommitReadback()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "SourceContracts", "ProjectWorkspaceService.cs"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var publish = source.IndexOf("Directory.Move(staging, target);",
            StringComparison.Ordinal);
        Assert.True(publish > 0);
        Assert.Contains("HashFileAsync(finalManifest, CancellationToken.None)",
            source[publish..Math.Min(source.Length, publish + 400)]);

        // The main resource-creation and general project editor paths must
        // refresh from committed bytes with an independent completion token.
        // Pre-commit checks and authoring remain cancellable as before.
        Assert.Contains("ProjectRepository.OpenDefinitionAsync(current.ManifestPath,\n                        CancellationToken.None)", source);
        Assert.Contains("ProjectRepository.OpenDefinitionAsync(current.ManifestPath,\n                    CancellationToken.None)", source);
    }

    private static string TemporaryDirectory()
    {
        var p = Path.Combine(Path.GetTempPath(), "autotest-resources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(p);
        return p;
    }
}
