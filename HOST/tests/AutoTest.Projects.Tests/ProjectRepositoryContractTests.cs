using System.Collections.Immutable;
using AutoTest.Core;
using AutoTest.Contracts;
using AutoTest.Projects.Project;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;
using System.Text;
using Xunit;
namespace AutoTest.Projects.Tests;
public sealed class ProjectRepositoryContractTests
{
    [Fact]
    public void SavedOrderedTestProjectInputMatchesActualCodecLimit()
    {
        const int limit = 2 * 1024 * 1024;
        Assert.Equal(limit,
            ProjectPathPolicy.MaximumResourceBytes("test-project"));
        Assert.Throws<InvalidDataException>(() =>
            TestProjectCodec.Decode(new byte[limit + 1]));
    }

    [Theory]
    [InlineData("controller")]
    [InlineData("wave-settings")]
    [InlineData("flash-settings")]
    [InlineData("inspection-station")]
    public void SavedConfigurationInputLimitMatchesActualDecoder(string kind)
    {
        const int allowed = 2 * 1024 * 1024;
        Assert.Equal(allowed, ProjectPathPolicy.MaximumResourceBytes(kind));
        var error = Assert.Throws<ProjectDataException>(() =>
            ProjectConfigurationCodec.Decode(kind, new byte[allowed + 1]));
        Assert.Equal("CONFIG_SIZE", error.Code);
    }

    [Fact]
    public async Task SharedDesktopDiskReaderRejectsGrowthAndPreservesUtf8Bom()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-desktop-reader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "draft.json");
            File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, 0x7B, 0x7D]);
            Assert.Equal("{}", ProjectPathPolicy.ReadBoundedText(path, 64));
            Assert.Equal(5, (await ProjectPathPolicy.ReadBoundedAsync(
                path, 64)).Length);
            using (var stream = File.Create(path))
                stream.SetLength(65);
            Assert.Throws<InvalidDataException>(() =>
                ProjectPathPolicy.ReadBounded(path, 64));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProjectPathPolicy.ReadBoundedAsync(path, 64));
            Assert.Equal(65, new FileInfo(path).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void CorruptOrOversizedRecentProjectPreferenceNeverBlocksStartup()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-recent-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "desktop-settings.json");
            var recent = new RecentProjectStore(path);
            using (var stream = File.Create(path))
                stream.SetLength(64L * 1024 + 1);
            Assert.Null(recent.GetLastProjectManifest());
            Assert.Null(recent.GetLastBrowseDirectory());
            File.WriteAllText(path, "{ invalid-json");
            Assert.Null(recent.GetLastProjectManifest());
            // Valid JSON with a corrupt path must be as harmless as invalid
            // JSON. The saved path is not trusted input for Desktop startup.
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new
            {
                Version = 1,
                LastProjectManifest = "C:\\bad" + '\0' + ".autotest",
                LastBrowseDirectory = "C:\\bad" + '\0' + "folder"
            }));
            Assert.Null(recent.GetLastProjectManifest());
            Assert.Null(recent.GetLastBrowseDirectory());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task EngineeringResourceOverviewKeepsVisibleErrorForOversizedTestPlan()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-resource-overview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("HydEPB", root);
            var asset = created.Definition.Assets.Single(x =>
                x.Kind == ProjectWorkspaceService.TestProjectKind);
            var path = ProjectPathPolicy.Normalize(
                created.RootDirectory, asset.RelativePath);
            using (var stream = File.Create(path))
                stream.SetLength(8L * 1024 * 1024 + 1);
            var overview = await ProjectResourceOverviewReader.ReadAsync(
                created.Definition, created.ManifestPath);
            Assert.NotNull(overview.TestIssue);
            Assert.Contains("无法读取", overview.TestLabel);
            Assert.Equal(created.Definition.Assets.Count(x =>
                x.Kind == ProjectWorkspaceService.TestProgramKind),
                overview.CaseDefinitionCount);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task HistoricalAssetPreservationRejectsOversizedSourceBeforeAllocation()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-history-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "too-large.dbc");
            using (var stream = File.Create(file))
                stream.SetLength(4L * 1024 * 1024 + 1);
            var asset = AssetEntry.Create("dbc", "历史 DBC",
                "too-large.dbc", [1]);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProjectResourceRevisionArchive.PreserveCurrentAsync(
                    root, asset, file));
            Assert.True(File.Exists(file));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task OversizedEcuManifestFailsBeforeReadAndCannotBeOverwritten()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-manifest-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "HydEPB.autotest");
            const long tooLarge = 16L * 1024 * 1024 + 1;
            using (var stream = File.Create(path))
                stream.SetLength(tooLarge);
            var openError = await Assert.ThrowsAsync<ProjectDataException>(() =>
                ProjectRepository.OpenWithFingerprintAsync(path));
            Assert.Equal("PROJECT_TOO_LARGE", openError.Code);
            var saveError = await Assert.ThrowsAsync<ProjectDataException>(() =>
                ProjectRepository.SaveDefinitionAsync(
                    ProjectDefinition.Create("HydEPB"), path));
            Assert.Equal("PROJECT_TOO_LARGE", saveError.Code);
            Assert.Equal(tooLarge, new FileInfo(path).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(".dbc", 4L * 1024 * 1024 + 1)]
    [InlineData(".hex", 64L * 1024 * 1024 + 1)]
    [InlineData(".json", 64L * 1024 * 1024 + 1)]
    [InlineData(".flow.json", 8L * 1024 * 1024 + 1)]
    [InlineData(".test.json", 8L * 1024 * 1024 + 1)]
    public async Task DirectEcuResourceImportRejectsOversizedFileBeforeReading(
        string extension, long oversizedBytes)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-ecu-input-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "external" + extension);
            // A sparse file verifies the real disk-input limit without
            // allocating the oversized payload in the regression test.
            using (var stream = File.Create(file))
                stream.SetLength(oversizedBytes);
            var workspace = new ProjectWorkspaceService();
            Func<Task> import = extension switch
            {
                ".dbc" => () => workspace.ImportDbcAsync(file),
                ".hex" => () => workspace.ImportFirmwareAsync(file),
                ".json" => () => workspace.ImportWaveEvidenceAsync(file),
                ".flow.json" => () => workspace.ImportPublicFlowAsync(file),
                ".test.json" => () => workspace.ImportAndAppendTestProgramAsync(file),
                _ => throw new ArgumentOutOfRangeException(nameof(extension))
            };
            await Assert.ThrowsAsync<InvalidDataException>(import);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task OversizedAuthoredTestAssetDoesNotPartiallyOpenAnEcuProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-open-oversized-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var authoring = new ProjectWorkspaceService();
            var created = await authoring.CreateAsync("HydEPB", root);
            var testAsset = created.Definition.Assets.Single(asset =>
                asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var testPath = ProjectPathPolicy.Normalize(
                created.RootDirectory, testAsset.RelativePath);
            using (var stream = File.Create(testPath))
                stream.SetLength(8L * 1024 * 1024 + 1);

            var reopening = new ProjectWorkspaceService();
            var error = await Assert.ThrowsAsync<ProjectDataException>(() =>
                reopening.OpenAsync(created.ManifestPath));
            Assert.Equal("ECU_ASSET_SIZE", error.Code);
            Assert.Null(reopening.Current);
            Assert.True(File.Exists(created.ManifestPath));
            Assert.Equal(8L * 1024 * 1024 + 1, new FileInfo(testPath).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("dbc", ".dbc", 4L * 1024 * 1024 + 1)]
    [InlineData("test-program", ".test.json", 8L * 1024 * 1024 + 1)]
    [InlineData("test-project", ".test-project.json", 8L * 1024 * 1024 + 1)]
    [InlineData("bench-key-actions", ".key-actions.json", 8L * 1024 * 1024 + 1)]
    [InlineData("public-flow", ".flow.json", 8L * 1024 * 1024 + 1)]
    [InlineData("wave", ".wave.json", 64L * 1024 * 1024 + 1)]
    public async Task PinnedEcuExecutionEvidenceRejectsOversizedFileBeforeHashing(
        string kind, string extension, long oversizedBytes)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-pinned-bound-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var fileName = "oversized" + extension;
            using (var stream = File.Create(Path.Combine(root, fileName)))
                stream.SetLength(oversizedBytes);
            var project = new OpenProjectContext(ProjectDefinition.Create("HydEPB"),
                Path.Combine(root, "HydEPB.autotest"), "");
            var asset = AssetEntry.Create(kind, "超限资源", fileName, [1]);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                AutomaticTestResourceContract.ReadPinnedAsync(project, asset));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(".dbc", 4 * 1024 * 1024 + 1)]
    [InlineData(".test.json", 8 * 1024 * 1024 + 1)]
    [InlineData(".wave-standard.json", 64 * 1024 * 1024 + 1)]
    public async Task LargeResourceImportIsRejectedBeforeUnboundedMemoryAllocation(
        string extension, int oversizedBytes)
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-import-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var source = Path.Combine(root, "large" + extension);
            // Sparse extension of a temporary file: never allocate or read
            // the apparent full file in this test.
            using (var handle = File.Create(source))
                handle.SetLength(oversizedBytes);
            var library = new LocalResourceLibrary(Path.Combine(root, "library"));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                library.ImportFileAsync(source));
            Assert.False(Directory.Exists(library.RootDirectory));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task OversizedExistingLibraryEntryCannotBeReadToCompareSameName()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-library-collision-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var library = new LocalResourceLibrary(root);
            var folder = Path.Combine(root, "TEST");
            Directory.CreateDirectory(folder);
            var old = Path.Combine(folder, "检测.test.json");
            // Existing library file may be corrupt or externally replaced.
            // The new validated TEST must be saved under another actual name.
            using (var stream = File.Create(old))
                stream.SetLength(8L * 1024 * 1024 + 1);
            var valid = Encoding.UTF8.GetBytes(TestDocumentCodec.Serialize(
                TestDocument.Create("检测")));
            var saved = await library.StoreAsync(
                ProjectWorkspaceService.TestProgramKind, "检测", valid);
            Assert.Equal("检测 (2)", saved.Name);
            Assert.Equal(valid, await File.ReadAllBytesAsync(saved.FullPath));
            Assert.Equal(8L * 1024 * 1024 + 1, new FileInfo(old).Length);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task WaveLibrarySelectionRejectsOversizedChangedSourceBeforeImport()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-wave-library-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var library = new LocalResourceLibrary(root);
            var folder = Path.Combine(root, "WAVE");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "波形.wave-standard.json");
            using (var stream = File.Create(path))
                stream.SetLength(64L * 1024 * 1024 + 1);
            var selected = new LibraryResource(
                LocalResourceLibrary.WaveStandardKind, "波形", path, "",
                File.GetLastWriteTimeUtc(path));
            // Project is deliberately absent: validation must reject the
            // oversized selected file BEFORE any project operation.
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                library.AddWaveStandardToProjectAsync(null!, selected));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact] public async Task Verify_B1_T01()
    {
        var root = Path.Combine(Path.GetTempPath(), "at-project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "project.json");
            var project = ProjectDefinition.Create("Fixture");
            await ProjectRepository.SaveDefinitionAsync(project, file);
            var read = await ProjectRepository.OpenDefinitionAsync(file);
            Assert.Equal(project.Id, read.Id);
            Assert.Equal(project.Name, read.Name);
            Assert.Equal(project.Revision, read.Revision);
        }
        finally { Directory.Delete(root, true); }
    }
    [Fact]
    public async Task ProjectManifestDefinitionAndHashAlwaysComeFromTheSameRead()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-atomic-project-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = ProjectStorageLayout.ManifestPath(root, "HydEPB");
            var original = ProjectDefinition.Create("HydEPB");
            await ProjectRepository.SaveDefinitionAsync(original, path);

            var first = await ProjectRepository.OpenWithFingerprintAsync(path);
            var actualBytes = await File.ReadAllBytesAsync(path);
            Assert.Equal(original.Id, first.Definition.Id);
            Assert.Equal(Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(actualBytes)), first.Sha256);

            await ProjectRepository.SaveDefinitionAsync(original.WithRevision(), path);
            var second = await ProjectRepository.OpenWithFingerprintAsync(path);
            Assert.Equal(original.Revision + 1, second.Definition.Revision);
            Assert.NotEqual(first.Sha256, second.Sha256);
            Assert.Equal(Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    await File.ReadAllBytesAsync(path))), second.Sha256);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task StaleEditorManifestShaCannotOverwriteANewerEcuProject()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-manifest-stale-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = ProjectStorageLayout.ManifestPath(root, "HydEPB");
            var original = ProjectDefinition.Create("HydEPB");
            await ProjectRepository.SaveDefinitionAsync(original, path);
            var observed = await ProjectRepository.OpenWithFingerprintAsync(path);
            var newer = original.WithRevision();
            await ProjectRepository.SaveDefinitionAsync(
                newer, path, expectedManifestSha256: observed.Sha256);
            var onDisk = await ProjectRepository.OpenWithFingerprintAsync(path);
            var conflict = await Assert.ThrowsAsync<ProjectDataException>(() =>
                ProjectRepository.SaveDefinitionAsync(
                    newer.WithRevision(), path,
                    expectedManifestSha256: observed.Sha256));
            Assert.Equal("PROJECT_CONFLICT", conflict.Code);
            var unchanged = await ProjectRepository.OpenWithFingerprintAsync(path);
            Assert.Equal(onDisk.Sha256, unchanged.Sha256);
            Assert.Equal(newer.Revision, unchanged.Definition.Revision);
            Assert.Equal(original.Id, unchanged.Definition.Id);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact] public void Verify_B1_T02()
    {
        var edit = new ResourceEditService(ProjectDefinition.Create("Test"));
        var asset = edit.Add("dbc", "old", "assets/test.dbc", [1, 2]);
        edit.Rename(asset.Id, "new");
        Assert.Equal(asset.Id, edit.Current.Assets.Single().Id);
        Assert.Equal(asset.Sha256, edit.Current.Assets.Single().Sha256);
    }
    [Fact] public void Verify_B1_T03()
    {
        var edit = new ResourceEditService(ProjectDefinition.Create("Test"));
        var source = edit.Add("test", "step", "assets/step.json", [1]);
        var target = edit.Add("dbc", "signal", "assets/test.dbc", [2]);
        edit.Link(source.Id, target.Id);
        var ex = Assert.Throws<ProjectDataException>(() => edit.Remove(target.Id));
        Assert.Equal("ASSET_REFERENCED", ex.Code);
    }
    [Fact] public async Task Verify_B1_T04()
    {
        Assert.Equal("PATH_OUTSIDE_ROOT", Assert.Throws<ProjectDataException>(() =>
            ProjectPathPolicy.Normalize(Path.GetTempPath(), "../outside.dbc")).Code);
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "{broken");
            var result = await new ProjectRepository().OpenAsync(path, CancellationToken.None);
            Assert.Equal(Outcome.Rejected, result.Outcome);
            Assert.Equal("PROJECT_CORRUPT", result.FailureCode);
        }
        finally { File.Delete(path); }
    }
    [Fact]
    public async Task NtfsIndexRecordCannotBeTreatedAsAnEcuProject()
    {
        var file = Path.Combine(Path.GetTempPath(),
            "autotest-indx-" + Guid.NewGuid().ToString("N") + ".autotest");
        // Same magic as the uploaded damaged project file. The application
        // must not overwrite or "repair" a manifest from unrelated NTFS bytes.
        var ntfsRecord = new byte[] { (byte)'I', (byte)'N', (byte)'D', (byte)'X',
            0x28, 0x00, 0x09, 0x00, 0x00, 0x00 };
        try
        {
            await File.WriteAllBytesAsync(file, ntfsRecord);
            var error = await Assert.ThrowsAsync<ProjectDataException>(() =>
                ProjectRepository.OpenDefinitionAsync(file));
            Assert.Equal("PROJECT_CORRUPT", error.Code);
            Assert.Contains("工程入口文件内容无法解析", error.Message);
            Assert.Equal(ntfsRecord, await File.ReadAllBytesAsync(file));
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }

    [Fact]
    public async Task EveryProjectEditAtomicallyKeepsOnePreviousValidManifest()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-project-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = ProjectStorageLayout.ManifestPath(root, "HydEPB");
            var original = ProjectDefinition.Create("HydEPB");
            await ProjectRepository.SaveDefinitionAsync(original, file);
            var originalBytes = await File.ReadAllBytesAsync(file);

            await ProjectRepository.SaveDefinitionAsync(original.WithRevision(), file);
            var previousFile = ProjectStorageLayout.ManifestRecoveryPath(
                root, Path.GetFileName(file));
            Assert.True(File.Exists(previousFile));
            Assert.False(File.Exists(file + ".bak"));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(previousFile));
            var changed = await File.ReadAllBytesAsync(file);
            // Saving exactly the same definition must neither touch the
            // current project nor rotate/duplicate the recovery copy.
            await ProjectRepository.SaveDefinitionAsync(original.WithRevision(), file);
            Assert.Equal(changed, await File.ReadAllBytesAsync(file));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(previousFile));

            // Unreadable input is NEVER overwritten by another save.
            var corrupt = new byte[] { (byte)'I', (byte)'N', (byte)'D', (byte)'X' };
            await File.WriteAllBytesAsync(file, corrupt);
            var exception = await Assert.ThrowsAsync<ProjectDataException>(() =>
                ProjectRepository.SaveDefinitionAsync(original.WithRevision(), file));
            Assert.Equal("PROJECT_CORRUPT", exception.Code);
            Assert.Equal(corrupt, await File.ReadAllBytesAsync(file));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(previousFile));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SnapshotSavePreservesTheCompleteEcuProjectWithoutRewritingIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "autotest-snapshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var file = ProjectStorageLayout.ManifestPath(root, "HydEPB");
            var dbc = AssetEntry.Create("dbc", "HydEPB 数据库", "assets/HydEPB.dbc", [1, 2, 3]);
            var test = AssetEntry.Create("test-program", "驻车功能", "assets/parking.test", [4, 5]);
            var project = (ProjectDefinition.Create("HydEPB") with
            {
                EcuModelCode = "HYDEPB",
                Assets = ImmutableArray.Create(dbc, test),
                Dependencies = ImmutableArray.Create(
                    new AssetDependency(test.Id, dbc.Id, dbc.Revision, "signal"))
            }).Validate();
            await ProjectRepository.SaveDefinitionAsync(project, file);
            var before = await File.ReadAllBytesAsync(file);
            var hash = RevisionFingerprint.FromBytes(before);
            var snapshot = new ProjectSnapshot(project.Id, new ProjectRevision(project.Revision),
                hash, project.Assets.Select(a => a.ToReference()).ToImmutableArray(),
                project.SchemaVersion);

            var service = new ProjectRepository();
            var receipt = await service.SaveAsync(new ProjectSaveRequest(snapshot, file, hash),
                CancellationToken.None);
            Assert.Equal(Outcome.Accepted, receipt.Outcome);
            Assert.Equal(before, await File.ReadAllBytesAsync(file));
            Assert.False(File.Exists(file + ".bak"));

            var loaded = await ProjectRepository.OpenDefinitionAsync(file);
            Assert.Equal("HydEPB", loaded.Name);
            Assert.Equal("HYDEPB", loaded.EcuModelCode);
            Assert.True(project.Assets.SequenceEqual(loaded.Assets));
            Assert.True(project.Dependencies.SequenceEqual(loaded.Dependencies));

            var changed = snapshot with { Revision = new ProjectRevision(snapshot.Revision.Value + 1) };
            var refused = await service.SaveAsync(new ProjectSaveRequest(changed, file, hash),
                CancellationToken.None);
            Assert.Equal(Outcome.Rejected, refused.Outcome);
            Assert.Equal("PROJECT_CONFLICT", refused.FailureCode);
            Assert.Equal(before, await File.ReadAllBytesAsync(file));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SnapshotCannotCreateAPlaceholderEcuProject()
    {
        var file = Path.Combine(Path.GetTempPath(),
            "autotest-no-synthetic-" + Guid.NewGuid().ToString("N") + ".autotest");
        var project = ProjectDefinition.Create("HydEPB");
        var snapshot = new ProjectSnapshot(project.Id, new ProjectRevision(project.Revision),
            default, ImmutableArray<AssetRef>.Empty, project.SchemaVersion);
        var result = await new ProjectRepository().SaveAsync(
            new ProjectSaveRequest(snapshot, file, default), CancellationToken.None);
        Assert.Equal(Outcome.Rejected, result.Outcome);
        Assert.Equal("PROJECT_DEFINITION_REQUIRED", result.FailureCode);
        Assert.False(File.Exists(file));
    }

    [Fact] public void Verify_B1_T05()
    {
        var catalog = new AssetCatalog();
        var a = catalog.Import("dbc", "db", "assets/db.dbc", [1]);
        var b = catalog.ReplaceRevision(a.Id, [2]);
        Assert.Equal(a.Id, b.Id);
        Assert.Equal(2, b.Revision);
        Assert.NotEqual(a.Sha256, b.Sha256);
        Assert.Equal(Outcome.Rejected, catalog.Resolve(a.Id, AssetRevision.Create(1)).Outcome);
    }
    [Fact] public async Task Verify_B1_T06()
    {
        // Pure filesystem, no network calls, services or hardware dependencies.
        var path = Path.Combine(Path.GetTempPath(), "offline-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await ProjectRepository.SaveDefinitionAsync(ProjectDefinition.Create("Offline"), path);
            Assert.Equal("Offline", (await ProjectRepository.OpenDefinitionAsync(path)).Name);
        }
        finally { File.Delete(path); }
    }
}
