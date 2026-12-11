using System.Collections.Immutable;
using System.IO;
using System.Text;
using AutoTest.Core;
using AutoTest.Contracts;
using AutoTest.Specialists.Wave;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

public sealed class ResourceLibraryWorkflowTests
{
    private static string CreateTempRoot()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-library-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public async Task TestFromLibraryIsCopiedAsNewDefinitionAndOneOrderedInvocation()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("HydEPB", root);
            var first = Assert.Single(project.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProgramKind);
            var original = await workspace.OpenTestEditorAsync(first.Id);
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var saved = await library.SaveProjectResourceAsync(project, first);
            Assert.Single(library.List());
            Assert.Equal("TEST 用例", saved.KindLabel);

            var copied = await library.AddToProjectAsync(workspace, saved);
            Assert.NotEqual(first.Id, copied.Id);
            Assert.Equal("测试用例 01 (2)", copied.Name);
            var copiedEditor = await workspace.OpenTestEditorAsync(copied.Id);
            Assert.NotEqual(original.Document.Id, copiedEditor.Document.Id);

            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(project.ManifestPath);
            var plan = Assert.Single(reopened.Current!.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProjectKind);
            var sequence = await reopened.OpenTestProjectEditorAsync(plan.Id);
            Assert.Equal(2, sequence.Document.AutomaticRunEntries().Count);
            Assert.Contains(sequence.Document.Packages,
                x => x.PackageAssetId == copied.Id.Value);

            var overview = await ProjectResourceOverviewReader.ReadAsync(
                reopened.Current.Definition, reopened.Current.ManifestPath);
            Assert.Equal(2, overview.ExecutionCount);
            Assert.Equal(2, overview.CaseDefinitionCount);
            Assert.Equal(0, overview.WaveStandardCount);
            Assert.Equal("未配置", overview.FlashStatus);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task LibraryKeepsSameFileIdempotentButNeverOverwritesDifferentContent()
    {
        var root = CreateTempRoot();
        try
        {
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var firstDocument = TestDocument.Create("Case");
            var a = Encoding.UTF8.GetBytes(TestDocumentCodec.Serialize(firstDocument));
            var first = await library.StoreAsync(ProjectWorkspaceService.TestProgramKind,
                "Case", a);
            var duplicate = await library.StoreAsync(
                ProjectWorkspaceService.TestProgramKind, "Case", a);
            Assert.Equal(first.FullPath, duplicate.FullPath);

            var b = Encoding.UTF8.GetBytes(TestDocumentCodec.Serialize(
                firstDocument with { Id = TestDocumentId.New() }));
            var second = await library.StoreAsync(
                ProjectWorkspaceService.TestProgramKind, "Case", b);
            Assert.Equal("Case (2)", second.Name);
            Assert.Equal(a, await File.ReadAllBytesAsync(first.FullPath));
            Assert.Equal(b, await File.ReadAllBytesAsync(second.FullPath));
            Assert.Equal(2, library.List().Count);
            Assert.Single(library.List("case (2)"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task LibraryRejectsAResourceOutsideItsOwnDirectory()
    {
        var root = CreateTempRoot();
        try
        {
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var outside = Path.Combine(root, "outside.test.json");
            await File.WriteAllTextAsync(outside,
                TestDocumentCodec.Serialize(TestDocument.Create("Outside")));
            var forged = new LibraryResource(ProjectWorkspaceService.TestProgramKind,
                "Outside", outside, "", File.GetLastWriteTimeUtc(outside));
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => library.AddToProjectAsync(workspace, forged));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task NestedPhysicalLibraryFolderIsAvailableForImport()
    {
        var root = CreateTempRoot();
        try
        {
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var nested = Path.Combine(library.RootDirectory, "TEST", "Motor");
            Directory.CreateDirectory(nested);
            var filename = Path.Combine(nested, "Lock.test.json");
            await File.WriteAllTextAsync(filename,
                TestDocumentCodec.Serialize(TestDocument.Create("Lock")));
            var row = Assert.Single(library.List("Lock"));
            Assert.Equal("Motor", row.Folder);
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var asset = await library.AddToProjectAsync(workspace, row);
            Assert.Equal(ProjectWorkspaceService.TestProgramKind, asset.Kind);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task LibraryDbcBecomesIndependentProjectFileAfterBinding()
    {
        var root = CreateTempRoot();
        try
        {
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            const string dbc = """
                VERSION ""

                NS_ :

                BS_:

                BU_: ECU Tester

                BO_ 291 MotorStatus: 8 ECU
                 SG_ Mot_L_current : 0|16@1+ (0.1,0) [0|6553.5] "A" Tester
                """;
            var stored = await library.StoreAsync(ProjectWorkspaceService.DbcKind,
                "HydEPB", Encoding.UTF8.GetBytes(dbc));
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("Hyd", root);
            var selected = await library.AddToProjectAsync(workspace, stored);
            var source = ProjectPathPolicy.Normalize(project.RootDirectory,
                selected.RelativePath);
            Assert.Equal(dbc, await File.ReadAllTextAsync(source));
            await File.WriteAllTextAsync(stored.FullPath,
                dbc.Replace("(0.1,0)", "(0.5,0)"));
            Assert.Equal(dbc, await File.ReadAllTextAsync(source));
            var reopened = new ProjectWorkspaceService();
            await reopened.OpenAsync(project.ManifestPath);
            Assert.Single(reopened.Current!.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.DbcKind);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task StandaloneFlowImportsAsNewProjectOwnedResource()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("ECU", root);
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var source = PublicFlowDocument.Create("共用初始化");
            var row = await library.StoreAsync(ProjectWorkspaceService.PublicFlowKind,
                source.Name, Encoding.UTF8.GetBytes(PublicFlowCodec.Serialize(source)));
            var created = await library.AddToProjectAsync(workspace, row);
            var imported = await workspace.OpenPublicFlowEditorAsync(created.Id);
            Assert.NotEqual(source.FlowId, imported.Document.FlowId);
            Assert.Equal("共用初始化", imported.Document.Name);

            var verify = new ProjectWorkspaceService();
            await verify.OpenAsync(project.ManifestPath);
            Assert.Single(verify.Current!.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.PublicFlowKind);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ForeignWaveBindingDoesNotCreateOrphanTestOrChangePlan()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", root);
            var oldCount = created.Definition.Assets.Length;
            var document = TestDocument.Create("Wave") with
            {
                Mappings = ImmutableArray.Create(new TestTargetMapping(
                    "OldStandard", TestTargetKind.WaveProfile,
                    AssetId.New(), 1, new string('a', 64)))
            };
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var row = await library.StoreAsync(ProjectWorkspaceService.TestProgramKind,
                "Wave", Encoding.UTF8.GetBytes(TestDocumentCodec.Serialize(document)));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => library.AddToProjectAsync(workspace, row));
            Assert.Equal(oldCount, workspace.Current!.Definition.Assets.Length);
            Assert.Single(workspace.Current.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProgramKind);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task WaveStandardCanMoveBetweenEquivalentDbcsWithoutHistoricalCopies()
    {
        var root = CreateTempRoot();
        try
        {
            const string dbc = """
                VERSION ""

                NS_ :

                BS_:

                BU_: ECU Tester

                BO_ 291 MotorStatus: 8 ECU
                 SG_ Mot_L_current : 0|16@1+ (0.1,0) [0|6553.5] "A" Tester
                """;
            var dbcPath = Path.Combine(root, "same.dbc");
            await File.WriteAllTextAsync(dbcPath, dbc);
            var originalWorkspace = new ProjectWorkspaceService();
            await originalWorkspace.CreateAsync("Source", root);
            var sourceDbc = await originalWorkspace.ImportDbcAsync(dbcPath);
            var signal = new SignalRef(sourceDbc.ToReference(), BusRole.DutCan,
                291u, "Mot_L_current", "A");
            var origin = new TimePoint(DateTimeOffset.UtcNow, 0,
                TimeSource.HostArrival, TimeQuality.HostArrivalOnly);
            var buffer = new WaveSampleBuffer(signal, origin, 32);
            for (var i = 1; i <= 8; i++)
            {
                buffer.Append(new SignalObservation(signal, i * 0.2, "A",
                    new TimePoint(origin.Utc.AddMilliseconds(i * 100), i,
                        TimeSource.HostArrival, TimeQuality.HostArrivalOnly),
                    EvidenceQuality.Derived, EvidenceRef.New(), false));
            }
            var sourceCatalog = new WaveReferenceCatalog(ProjectWavePaths.References(
                originalWorkspace.Current!.RootDirectory));
            var group = sourceCatalog.SaveStandard("左电机电流", [buffer.Snapshot()]);
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var portable = await library.SaveWaveStandardAsync(
                originalWorkspace.Current, group);
            var savedTwice = await library.SaveWaveStandardAsync(
                originalWorkspace.Current, group);
            Assert.Equal(portable.FullPath, savedTwice.FullPath);
            Assert.Equal("标准波形", portable.KindLabel);
            Assert.Single(library.List("左电机电流"));

            var targetWorkspace = new ProjectWorkspaceService();
            await targetWorkspace.CreateAsync("Target", root);
            var targetDbc = await targetWorkspace.ImportDbcAsync(dbcPath);
            Assert.NotEqual(sourceDbc.Id, targetDbc.Id);
            var imported = await library.AddWaveStandardToProjectAsync(
                targetWorkspace.Current!, portable);
            Assert.Equal("左电机电流", imported.Name);
            var targetCatalog = new WaveReferenceCatalog(ProjectWavePaths.References(
                targetWorkspace.Current!.RootDirectory));
            var target = Assert.Single(targetCatalog.ListStandards());
            Assert.Equal("左电机电流", target.Name);
            var copiedSeries = targetCatalog.Load(
                Assert.Single(target.Channels).Reference).Series;
            Assert.Equal(targetDbc.Id, copiedSeries.Signal.DbcAsset.Id);
            Assert.Equal(8, copiedSeries.Samples.Length);
            Assert.Equal(origin.Utc, copiedSeries.Origin.Utc);
            Assert.Equal(1, (await ProjectResourceOverviewReader.ReadAsync(
                targetWorkspace.Current.Definition,
                targetWorkspace.Current.ManifestPath)).WaveStandardCount);

            var bad = new ProjectWorkspaceService();
            await bad.CreateAsync("WrongDecoder", root);
            var badDbc = Path.Combine(root, "wrong.dbc");
            await File.WriteAllTextAsync(badDbc, dbc.Replace("(0.1,0)", "(0.5,0)"));
            await bad.ImportDbcAsync(badDbc);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                library.AddWaveStandardToProjectAsync(bad.Current!, portable));
            Assert.Empty(new WaveReferenceCatalog(
                ProjectWavePaths.References(bad.Current!.RootDirectory)).ListStandards());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task OrdinaryTestCompositionDoesNotCreatePerRevisionArchive()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var project = await workspace.CreateAsync("ECU", root);
            var plan = Assert.Single(project.Definition.Assets,
                x => x.Kind == ProjectWorkspaceService.TestProjectKind);
            await workspace.CreateAndAppendTestProgramAsync(
                plan.Id, plan.Revision, "Second");
            var oldRevisionDirectory = Path.Combine(project.RootDirectory,
                ".autotest-history", plan.Id.Value.ToString("N"));
            Assert.False(Directory.Exists(oldRevisionDirectory));
            var overview = await ProjectResourceOverviewReader.ReadAsync(
                workspace.Current!.Definition, project.ManifestPath);
            Assert.Equal(2, overview.ExecutionCount);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
    [Fact]
    public async Task LibrarySelectionDoesNotSilentlyImportAChangedResource()
    {
        var root = CreateTempRoot();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("ECU", root);
            var library = new LocalResourceLibrary(Path.Combine(root, "Shared"));
            var saved = await library.StoreAsync(
                ProjectWorkspaceService.TestProgramKind, "Brake",
                Encoding.UTF8.GetBytes(TestDocumentCodec.Serialize(
                    TestDocument.Create("Brake"))));
            var beforeCount = workspace.Current!.Definition.Assets.Length;
            await File.WriteAllTextAsync(saved.FullPath,
                TestDocumentCodec.Serialize(TestDocument.Create("Modified")));
            File.SetLastWriteTimeUtc(saved.FullPath,
                saved.LastEditedUtc.AddSeconds(3));

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                library.AddToProjectAsync(workspace, saved));
            Assert.Equal(beforeCount, workspace.Current!.Definition.Assets.Length);
            Assert.Contains(library.List(), item =>
                item.FullPath == saved.FullPath &&
                item.LastEditedUtc != saved.LastEditedUtc);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}
