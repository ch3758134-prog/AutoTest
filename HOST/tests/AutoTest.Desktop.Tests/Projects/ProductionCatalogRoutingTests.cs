using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using Xunit;

namespace AutoTest.Desktop.Tests.Projects;

/// <summary>
/// 使用真正保存的 ECU 工程验证工位目录、固定编号和工程资源完整性。
/// 不生成假 ECU、不修改主控协议。
/// </summary>
public sealed class ProductionCatalogRoutingTests
{
    [Fact]
    public async Task StationModelSelectionPersistsOneCompleteRegistryAcrossRestart()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", root);
            var registryPath = Path.Combine(root, "station.json");
            var registry = new StationEcuProjectRegistry(registryPath);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(
                created.ManifestPath);
            await registry.AddAsync(project);
            var before = File.ReadAllBytes(registryPath);

            await registry.SelectAsync(project);
            using (var document = System.Text.Json.JsonDocument.Parse(
                File.ReadAllBytes(registryPath)))
            {
                Assert.Equal(project.ProjectId,
                    document.RootElement.GetProperty("Selected")
                        .GetProperty("ProjectId").GetGuid());
            }
            Assert.Equal(before, File.ReadAllBytes(registryPath + ".bak"));
            Assert.Empty(Directory.EnumerateFiles(root, "station.json.*.tmp"));
            var reopened = new StationEcuProjectRegistry(registryPath);
            Assert.Equal(project.ProjectId,
                (await reopened.GetSelectedAsync())?.ProjectId);
            Assert.Single(await reopened.ListAsync());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task CancelledWaitForAnotherStationOwnerDoesNotWriteOrStrandRegistry()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", root);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(
                created.ManifestPath);
            var registryFile = Path.Combine(root, "station.json");
            var registry = new StationEcuProjectRegistry(registryFile);
            var gateName = (string)typeof(StationEcuProjectRegistry)
                .GetProperty("CrossProcessGateName",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance)!
                .GetValue(registry)!;
            using var locked = new ManualResetEventSlim();
            using var released = new ManualResetEventSlim();
            var owner = Task.Run(() =>
            {
                // A different thread represents the other EXE. A Windows
                // mutex must be released on that SAME owner thread.
                using var otherWindow = new Mutex(false, gateName);
                otherWindow.WaitOne();
                locked.Set();
                try { released.Wait(); }
                finally { otherWindow.ReleaseMutex(); }
            });
            try
            {
                Assert.True(locked.Wait(TimeSpan.FromSeconds(5)));
                using var deadline = new CancellationTokenSource(
                    TimeSpan.FromMilliseconds(250));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    registry.AddAsync(project, deadline.Token));
                Assert.False(File.Exists(registryFile));
                Assert.Empty(Directory.EnumerateFiles(root,
                    "station.json.*.tmp"));
            }
            finally
            {
                released.Set();
                await owner;
            }
            await registry.AddAsync(project);
            Assert.Equal(project.ProjectId,
                Assert.Single(await registry.ListAsync()).ProjectId);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task StationRegistryRecoversAnAbandonedWindowsWriterMutex()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("ECU", root);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(
                created.ManifestPath);
            var file = Path.Combine(root, "station.json");
            var registry = new StationEcuProjectRegistry(file);
            var name = (string)typeof(StationEcuProjectRegistry)
                .GetProperty("CrossProcessGateName",
                    System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance)!
                .GetValue(registry)!;
            // Keep one kernel handle alive while the owner thread exits:
            // otherwise the named mutex object could disappear and the test
            // would exercise a fresh lock instead of abandoned ownership.
            using var persistentHandle = new Mutex(false, name);
            // The owner thread terminates without releasing its mutex,
            // just as a production process can crash during a registry edit.
            var acquired = false;
            var owner = new Thread(() =>
            {
                using var gate = new Mutex(false, name);
                acquired = gate.WaitOne(0);
            });
            owner.Start();
            Assert.True(owner.Join(TimeSpan.FromSeconds(5)));
            Assert.True(acquired);

            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await registry.AddAsync(project, limit.Token);
            Assert.Equal(project.ProjectId,
                Assert.Single(await registry.ListAsync()).ProjectId);
            Assert.False(File.Exists(file + ".bak"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task EngineeringAndProductionRegistryInstancesCannotLoseConcurrentRoutes()
    {
        var root = TempDirectory();
        try
        {
            var firstWorkspace = new ProjectWorkspaceService();
            var secondWorkspace = new ProjectWorkspaceService();
            var firstProject = await firstWorkspace.CreateAsync("FirstECU", root);
            var secondProject = await secondWorkspace.CreateAsync("SecondECU", root);
            var left = await StationEcuProjectRegistry.OpenProjectAsync(firstProject.ManifestPath);
            var right = await StationEcuProjectRegistry.OpenProjectAsync(secondProject.ManifestPath);
            var registryFile = Path.Combine(root, "station.json");
            var engineer = new StationEcuProjectRegistry(registryFile);
            var production = new StationEcuProjectRegistry(registryFile);

            // Two independent registry services have no shared instance gate.
            // Named kernel coordination must preserve BOTH real project IDs.
            await Task.WhenAll(engineer.AddAsync(left), production.AddAsync(right));
            for (var i = 0; i < 5; i++)
            {
                await Task.WhenAll(engineer.SelectAsync(left),
                    production.SelectAsync(right));
                var reopened = new StationEcuProjectRegistry(registryFile);
                var routes = await reopened.ListAsync();
                Assert.Equal(2, routes.Count);
                Assert.Contains(routes, x => x.ProjectId == left.ProjectId);
                Assert.Contains(routes, x => x.ProjectId == right.ProjectId);
                var selected = await reopened.GetSelectedAsync();
                Assert.True(selected?.ProjectId == left.ProjectId ||
                    selected?.ProjectId == right.ProjectId);
                Assert.True(new FileInfo(registryFile + ".bak").Length > 2);
                Assert.Empty(Directory.EnumerateFiles(root, "station.json.*.tmp"));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task EngineeringActionOnlyPlanRemainsEditableButCannotBeExportedForProduction()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var caseAsset = Assert.Single(workspace.Current!.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var opened = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var authored = opened.Document with
            {
                Phases = opened.Document.Phases.SetItem(
                    AutoTest.Testing.Authoring.TestPhase.Test,
                    opened.Document.Get(AutoTest.Testing.Authoring.TestPhase.Test)
                        .Add(AutoTest.Testing.Authoring.StepNode.Create("Wait")
                            .WithProperty("milliseconds", "10")))
            };
            await workspace.SaveTestEditorAsync(opened, authored);
            var engineering = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!);
            Assert.True(engineering.CanExecute, string.Join("；", engineering.Issues));
            var formal = await AutomaticTestResourceContract.ResolveAsync(
                workspace.Current!, requireProductionJudgement: true);
            Assert.False(formal.CanExecute);
            Assert.Contains(formal.Issues, x =>
                x.Contains("没有启用的功能判定步骤", StringComparison.Ordinal));
            var engineeringPlan = new AutoTest.Desktop.Shell.AutomaticTestPlanService();
            await engineeringPlan.RestoreAsync(workspace.Current);
            Assert.True(engineeringPlan.Current?.ResourceReady);
            var productionPlan = new AutoTest.Desktop.Shell.AutomaticTestPlanService(
                formalProduction: true);
            await productionPlan.RestoreAsync(workspace.Current);
            Assert.False(productionPlan.Current?.ResourceReady);
            Assert.Contains("没有启用的功能判定步骤", productionPlan.Issue);

            var archive = Path.Combine(root, "incomplete.atpkg");
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.ExportAsync(
                    workspace.Current!.ManifestPath, archive));
            Assert.Contains("没有启用的功能判定步骤", error.Message);
            Assert.False(File.Exists(archive));
            Assert.Empty(Directory.EnumerateFiles(root, "incomplete.atpkg.*"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task RealSavedTestAndFirmwareExportInstallAndReopenAsOneProject()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var caseAsset = Assert.Single(workspace.Current!.Definition.Assets,
                item => item.Kind == ProjectWorkspaceService.TestProgramKind);
            var opened = await workspace.OpenTestEditorAsync(caseAsset.Id);
            var actualStep = AutoTest.Testing.Authoring.StepNode.Create("Wait")
                .WithProperty("milliseconds", "10");
            var judgment = AutoTest.Testing.Authoring.StepNode.Create("Expect")
                .WithProperty("left", "1")
                .WithProperty("operator", "==")
                .WithProperty("right", "1");
            // An authored predicate is required for a formal TEST plan.
            // These file-only tests neither contact an ECU nor claim PASS.
            var authored = opened.Document with
            {
                Phases = opened.Document.Phases.SetItem(
                    AutoTest.Testing.Authoring.TestPhase.Test,
                    opened.Document.Get(AutoTest.Testing.Authoring.TestPhase.Test)
                        .Add(actualStep).Add(judgment))
            };
            await workspace.SaveTestEditorAsync(opened, authored);
            var source = workspace.Current!;
            var sourceExecution = await AutomaticTestResourceContract.ResolveAsync(source);
            Assert.True(sourceExecution.CanExecute,
                string.Join("；", sourceExecution.Issues));

            const string relative = "FLASH/固件/production-test.bin";
            var firmware = new byte[] { 0x10, 0x20, 0x30, 0x40 };
            var firmwarePath = Path.Combine(source.RootDirectory, "FLASH",
                "固件", "production-test.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(firmwarePath)!);
            await File.WriteAllBytesAsync(firmwarePath, firmware);
            var firmwareHash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(firmware));
            var flash = AutoTest.Specialists.Flash.NativeFlashProfileDocument
                .CreateHydEpbReferenceDraft() with
            {
                FirmwareRelativePath = relative,
                FirmwareSha256 = firmwareHash,
                BinBaseAddress = "0x10008000"
            };
            await AutoTest.Specialists.Flash.NativeFlashProfileStore.SaveDraftAsync(
                source.RootDirectory, flash, expectedSha256: null);

            var archivePath = Path.Combine(root, "release.atpkg");
            var exported = await ProductionProjectPackageService.ExportAsync(
                source.ManifestPath, archivePath);
            Assert.True(File.Exists(archivePath));
            Assert.Equal(source.Definition.Id.Value, exported.ProjectId);
            var installed = await ProductionProjectPackageService.InstallAsync(
                archivePath, Path.Combine(root, "installed"));
            Assert.Equal(exported.ProjectId, installed.ProjectId);
            Assert.True(File.Exists(installed.ManifestPath));
            var definition = await ProjectRepository.OpenDefinitionAsync(
                installed.ManifestPath);
            Assert.Equal("HYDEPB", definition.EcuModelCode);
            Assert.Equal("LvTong", definition.CustomerCode);
            var installedContext = new OpenProjectContext(definition,
                installed.ManifestPath, exported.ManifestSha256);
            var installedExecution = await AutomaticTestResourceContract.ResolveAsync(
                installedContext);
            Assert.True(installedExecution.CanExecute,
                string.Join("；", installedExecution.Issues));
            Assert.Equal(sourceExecution.Cases.Select(x => x.Entry.ItemId),
                installedExecution.Cases.Select(x => x.Entry.ItemId));
            var installedProfile =
                await AutoTest.Specialists.Flash.NativeFlashProfileStore.LoadAsync(
                    installedContext.RootDirectory);
            Assert.NotNull(installedProfile);
            Assert.Equal(firmwareHash, installedProfile.Profile.FirmwareSha256);
            await ProductionProjectPackageService.ValidateInstalledAsync(
                installedContext.RootDirectory, exported);

            // Two application EXEs importing this exact package at the
            // same time must converge to ONE immutable installed version.
            // The test verifies on-disk identity; it does not operate ECU.
            var parallelRoot = Path.Combine(root, "installed-concurrently");
            var concurrent = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                ProductionProjectPackageService.InstallAsync(
                    archivePath, parallelRoot)));
            Assert.All(concurrent, version =>
            {
                Assert.Equal(exported.ProjectId, version.ProjectId);
                Assert.Equal(installed.PackageSha256, version.PackageSha256);
                Assert.True(File.Exists(version.ManifestPath));
            });
            var projectVersions = Path.Combine(parallelRoot,
                exported.ProjectId.ToString("N"));
            Assert.Single(Directory.EnumerateDirectories(projectVersions));
            Assert.Empty(Directory.EnumerateDirectories(projectVersions,
                ".incoming-*"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task WrongFlashModelCannotActivateProjectOrChangeControllerCanRate()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "OTHER", "LvTong");
            await AutoTest.Specialists.Flash.NativeFlashProfileStore.SaveDraftAsync(
                workspace.Current!.RootDirectory,
                AutoTest.Specialists.Flash.NativeFlashProfileDocument
                    .CreateHydEpbReferenceDraft(), expectedSha256: null);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var exact = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            var plans = new AutoTest.Desktop.Shell.AutomaticTestPlanService();
            await using var hardware =
                new AutoTest.Application.Production.HardwareConnectionService();
            var originalRate = hardware.RequestedEcuCanBitrateKbps;
            var activation = new AutoTest.Application.Production
                .ProductionStationProjectActivationService(hardware, plans, registry);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                activation.ActivateAsync(exact));
            Assert.Contains("工程型号与烧录配置型号不一致", error.Message);
            Assert.Null(plans.Current);
            Assert.Equal(originalRate, hardware.RequestedEcuCanBitrateKbps);
            Assert.Null(await registry.GetSelectedAsync());
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ExportRejectsProjectModelDifferentFromSavedFlashProfile()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPC", "LvTong");
            var testAsset = Assert.Single(workspace.Current!.Definition.Assets,
                asset => asset.Kind == ProjectWorkspaceService.TestProgramKind);
            var testEditor = await workspace.OpenTestEditorAsync(testAsset.Id);
            var executableTest = testEditor.Document with
            {
                Phases = testEditor.Document.Phases.SetItem(TestPhase.Test,
                    [StepNode.Create("Expect", "验证定义")
                        .WithProperty("left", "1")
                        .WithProperty("operator", "==")
                        .WithProperty("right", "1")])
            };
            await workspace.SaveTestEditorAsync(testEditor, executableTest);
            await AutoTest.Specialists.Flash.NativeFlashProfileStore.SaveDraftAsync(
                workspace.Current!.RootDirectory,
                AutoTest.Specialists.Flash.NativeFlashProfileDocument
                    .CreateHydEpbReferenceDraft(),
                expectedSha256: null);
            var archive = Path.Combine(root, "wrong-model.atpkg");
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.ExportAsync(
                    workspace.Current.ManifestPath, archive));
            Assert.Contains("工程型号与烧录配置型号不一致", error.Message);
            Assert.False(File.Exists(archive));
            Assert.Empty(Directory.EnumerateFileSystemEntries(root,
                "wrong-model.atpkg.*"));
            Assert.Equal("HYDEPC", workspace.Current.Definition.EcuModelCode);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ExportRejectsHashValidArchiveWithNonExecutableTestPlan()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            await workspace.CreateAsync("Hyd", root);
            await workspace.SaveProjectInfoAsync("Hyd", "HYDEPB", "LvTong");
            var plan = Assert.Single(workspace.Current!.Definition.Assets,
                item => item.Kind == ProjectWorkspaceService.TestProjectKind);
            var opened = await workspace.OpenTestProjectEditorAsync(plan.Id);
            // An author may save an incomplete TEST plan for later editing,
            // but it cannot be installed or exported as a production package.
            await workspace.SaveTestProjectEditorAsync(opened,
                opened.Document with { Packages = [] });

            var projectRoot = workspace.Current!.RootDirectory;
            var firmware = new byte[] { 0x10, 0x20, 0x30, 0x40 };
            const string firmwareRelative = "FLASH/固件/fixture.bin";
            var firmwarePath = Path.Combine(projectRoot, "FLASH", "固件", "fixture.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(firmwarePath)!);
            await File.WriteAllBytesAsync(firmwarePath, firmware);
            var profile = AutoTest.Specialists.Flash.NativeFlashProfileDocument
                .CreateHydEpbReferenceDraft() with
            {
                FirmwareRelativePath = firmwareRelative,
                FirmwareSha256 = Convert.ToHexString(
                    System.Security.Cryptography.SHA256.HashData(firmware)),
                BinBaseAddress = "0x10008000"
            };
            await AutoTest.Specialists.Flash.NativeFlashProfileStore.SaveDraftAsync(
                projectRoot, profile, expectedSha256: null);
            var destination = Path.Combine(root, "release.atpkg");

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.ExportAsync(
                    workspace.Current.ManifestPath, destination));
            Assert.Contains("自动测试资源未准备完成", error.Message);
            Assert.False(File.Exists(destination));
            Assert.Empty(Directory.EnumerateFileSystemEntries(root, "release.atpkg.*"));
            // Export validation is filesystem-only: no ECU, MCU or successful
            // real FLASH claim was fabricated for this regression.
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DamagedOrDuplicatedPackageHeaderCannotBeAccepted(bool duplicateHeader)
    {
        var root = TempDirectory();
        try
        {
            var archive = Path.Combine(root, "invalid-header.atpkg");
            var target = Path.Combine(root, "installed");
            using (var zip = System.IO.Compression.ZipFile.Open(
                       archive, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var data = zip.CreateEntry(
                           ProductionProjectPackageService.MetadataEntry).Open())
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes("{broken");
                    data.Write(bytes);
                }
                if (duplicateHeader)
                    using (var other = zip.CreateEntry(
                               ProductionProjectPackageService.MetadataEntry).Open())
                        other.WriteByte(0x7B);
                else
                    using (var other = zip.CreateEntry("unrelated.bin").Open())
                        other.WriteByte(0x42);
            }
            var before = File.ReadAllBytes(archive);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.InstallAsync(archive, target));
            Assert.Equal(before, File.ReadAllBytes(archive));
            Assert.Empty(Directory.EnumerateFileSystemEntries(target));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("CON.hex")]
    [InlineData("DEVICE/LPT1.json")]
    [InlineData("FLASH/固件/firmware.bin:shadow")]
    [InlineData("WAVE/采集/record.json. ")]
    public async Task PackagePreflightRejectsReservedWindowsResourcePaths(
        string invalidEntry)
    {
        var root = TempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "invalid-path.atpkg");
            var manifestName = ProductionProjectPackageService.ProjectManifestName("HydEPB");
            var bytes = new byte[] { 0x12, 0x34 };
            var sha = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(bytes));
            var package = new ProductionPackageManifest(
                ProductionPackageManifest.CurrentSchema,
                Guid.NewGuid(), 1, "HydEPB", sha, new string('B', 64),
                [
                    new ProductionPackageFile(manifestName, sha, bytes.Length),
                    new ProductionPackageFile(invalidEntry, sha, bytes.Length)
                ]);
            using (var zip = System.IO.Compression.ZipFile.Open(
                       archivePath, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var header = zip.CreateEntry(
                           ProductionProjectPackageService.MetadataEntry).Open())
                    System.Text.Json.JsonSerializer.Serialize(header, package);
                using (var manifest = zip.CreateEntry(manifestName).Open())
                    manifest.Write(bytes);
                using (var resource = zip.CreateEntry(invalidEntry).Open())
                    resource.Write(bytes);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.ValidateArchiveAsync(archivePath));
            Assert.False(Directory.Exists(Path.Combine(root, "installed")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ValidPackageHeaderButCorruptPayloadLeavesNoProjectDirectory()
    {
        var root = TempDirectory();
        try
        {
            var destination = Path.Combine(root, "installed");
            var archivePath = Path.Combine(root, "bad-payload.atpkg");
            var manifestName = ProductionProjectPackageService.ProjectManifestName("HydEPB");
            var manifestBytes = System.Text.Encoding.UTF8.GetBytes("{broken");
            var manifestSha = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(manifestBytes));
            var profileBytes = new byte[] { 0x12, 0x34 };
            var package = new ProductionPackageManifest(
                ProductionPackageManifest.CurrentSchema, Guid.NewGuid(), 1,
                "HydEPB", manifestSha, new string('A', 64),
                [
                    new ProductionPackageFile(manifestName, manifestSha,
                        manifestBytes.Length),
                    // The expected hash intentionally does not match the
                    // actual ZIP member, although length and header are valid.
                    new ProductionPackageFile(
                        AutoTest.Specialists.Flash.NativeFlashProfileStore.RelativeProfilePath,
                        new string('B', 64), profileBytes.Length)
                ]);
            using (var zip = System.IO.Compression.ZipFile.Open(
                       archivePath, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var header = zip.CreateEntry(
                           ProductionProjectPackageService.MetadataEntry).Open())
                    System.Text.Json.JsonSerializer.Serialize(header, package);
                using (var manifest = zip.CreateEntry(manifestName).Open())
                    manifest.Write(manifestBytes);
                using (var profile = zip.CreateEntry(
                           AutoTest.Specialists.Flash.NativeFlashProfileStore
                               .RelativeProfilePath).Open())
                    profile.Write(profileBytes);
            }
            var original = File.ReadAllBytes(archivePath);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.InstallAsync(
                    archivePath, destination));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            Assert.Equal(original, File.ReadAllBytes(archivePath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task MalformedImportedPackageNeverCreatesAnInstalledProject()
    {
        var root = TempDirectory();
        try
        {
            var archivePath = Path.Combine(root, "invalid.atpkg");
            var destination = Path.Combine(root, "installed");
            var manifestName = ProductionProjectPackageService.ProjectManifestName("HydEPB");
            var raw = new byte[] { (byte)'{' };
            var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(raw));
            var package = new ProductionPackageManifest(
                ProductionPackageManifest.CurrentSchema,
                Guid.NewGuid(), 1, "HydEPB", hash, new string('A', 64),
                [
                    new ProductionPackageFile(manifestName, hash, raw.Length),
                    new ProductionPackageFile("../outside.hex", hash, raw.Length)
                ]);
            using (var archive = System.IO.Compression.ZipFile.Open(
                       archivePath, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var metadata = archive.CreateEntry(
                           ProductionProjectPackageService.MetadataEntry).Open())
                    System.Text.Json.JsonSerializer.Serialize(metadata, package);
                using (var manifest = archive.CreateEntry(manifestName).Open())
                    manifest.Write(raw);
                using (var traversal = archive.CreateEntry("../outside.hex").Open())
                    traversal.Write(raw);
            }
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                ProductionProjectPackageService.InstallAsync(archivePath, destination));
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
            Assert.False(File.Exists(Path.Combine(root, "outside.hex")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task InvalidTextDisguisedAsProjectIsRejected()
    {
        var root = TempDirectory();
        try
        {
            var path = Path.Combine(root, "HydEPB.autotest");
            await File.WriteAllTextAsync(path, "Invalid project file");
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                StationEcuProjectRegistry.OpenProjectAsync(path));
            Assert.Contains("无法读取 ECU 工程", error.Message);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task BrokenLegacyStationRoutesNeverCrashOrRewriteOriginalRegistry()
    {
        var root = TempDirectory();
        try
        {
            var file = Path.Combine(root, "station.json");
            var samples = new[]
            {
                "{\"Schema\":1,\"Selected\":null,\"Routes\":[null]}",
                "{\"Schema\":1,\"Selected\":null,\"Routes\":[{\"Marker\":\"OLD\",\"Project\":null}]}",
                "{\"Schema\":1,\"Selected\":null,\"Routes\":null}"
            };
            foreach (var raw in samples)
            {
                await File.WriteAllTextAsync(file, raw);
                var registry = new StationEcuProjectRegistry(file);
                var failure = await Assert.ThrowsAsync<InvalidDataException>(
                    () => registry.ListAsync());
                Assert.Contains("旧工位工程目录", failure.Message);
                Assert.Equal(raw, await File.ReadAllTextAsync(file));
                Assert.False(File.Exists(file + ".bak"));
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"Schema\":\"x\",\"Projects\":[]}")]
    public async Task MalformedStationRegistryPreservesOriginalBytesAndReportsFormatError(
        string content)
    {
        var root = TempDirectory();
        try
        {
            var file = Path.Combine(root, "station.json");
            await File.WriteAllTextAsync(file, content);
            var registry = new StationEcuProjectRegistry(file);
            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => registry.ListAsync());
            Assert.Contains("格式版本", error.Message);
            Assert.Equal(content, await File.ReadAllTextAsync(file));
            Assert.False(File.Exists(file + ".bak"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task AddingProjectDoesNotGuessModelOrCustomer()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var created = await editor.CreateAsync("HydEPB_绿通", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var added = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await registry.AddAsync(added);
            Assert.Single(await registry.ListAsync());
            var fields = await registry.GetDetailsAsync(added);
            Assert.Equal("", fields.ModelCode);
            Assert.Equal("", fields.CustomerCode);
            var unmatched = await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001");
            Assert.False(unmatched.Accepted);
            Assert.Equal("PROJECT_UNBOUND", unmatched.Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task StartCannotReuseScanAfterProjectRouteIsRemovedOrRelocated()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var context = await workspace.CreateAsync("ECU", root);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(
                context.ManifestPath);
            var registry = new StationEcuProjectRegistry(
                Path.Combine(root, "station.json"));
            await registry.AddAsync(project);
            await registry.RequireUnchangedBindingAsync(
                project.ProjectId, project.ManifestPath);

            await registry.RemoveAsync(project.ProjectId);
            var removed = await Assert.ThrowsAsync<InvalidDataException>(() =>
                registry.RequireUnchangedBindingAsync(
                    project.ProjectId, project.ManifestPath));
            Assert.Contains("绑定已被移除或重新定位", removed.Message);

            await registry.AddAsync(project);
            var relocatedFolder = Path.Combine(root, "relocated");
            Directory.CreateDirectory(relocatedFolder);
            var relocatedManifest = Path.Combine(relocatedFolder,
                Path.GetFileName(project.ManifestPath));
            File.Copy(project.ManifestPath, relocatedManifest);
            await registry.RelocateAsync(project.ProjectId, relocatedManifest);
            var moved = await Assert.ThrowsAsync<InvalidDataException>(() =>
                registry.RequireUnchangedBindingAsync(
                    project.ProjectId, project.ManifestPath));
            Assert.Contains("重新定位", moved.Message);
            await registry.RequireUnchangedBindingAsync(
                project.ProjectId, relocatedManifest);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task FixedModelAndCustomerChooseUniqueEngineeringProject()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var epb = await workspace.CreateAsync("HydEPB_绿通", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var source = await StationEcuProjectRegistry.OpenProjectAsync(epb.ManifestPath);
            await registry.AddAsync(source);
            var updated = await registry.UpdateProjectAsync(source.ProjectId,
                "绿通 EPB 工程", "HYDEPB", "LvTong");

            // 改名不迁移工程目录，不删除 TEST、DBC 等原有资源。
            Assert.Equal(epb.ManifestPath, updated.ManifestPath);
            Assert.True(File.Exists(epb.ManifestPath));
            var definition = await ProjectRepository.OpenDefinitionAsync(epb.ManifestPath);
            Assert.Equal(source.ProjectId, definition.Id.Value);
            Assert.Equal("绿通 EPB 工程", definition.Name);
            Assert.Equal("HYDEPB", definition.EcuModelCode);
            Assert.Equal("LvTong", definition.CustomerCode);
            Assert.Single(definition.Assets.Where(a => a.Kind == ProjectWorkspaceService.TestProjectKind));
            var reloaded = await new ProjectWorkspaceService().OpenAsync(epb.ManifestPath);
            Assert.Equal("绿通 EPB 工程", reloaded.Definition.Name);
            Assert.Equal(epb.ManifestPath, reloaded.ManifestPath);

            var matched = await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001");
            Assert.True(matched.Accepted, matched.Message);
            Assert.Equal(source.ProjectId, matched.Project!.ProjectId);
            Assert.Equal("HYDEPB-LvTong", matched.MatchKey);
            Assert.Equal("HYDEPB-LvTong-20261130-00001", matched.FullBarcode);
            Assert.Equal(updated.ProjectName, matched.Project.ProjectName);
            Assert.Equal("PROJECT_UNBOUND",
                (await registry.ResolveAsync("HYDEPB-Other-20261130-00001")).Code);
            Assert.Equal("PROJECT_UNBOUND",
                (await registry.ResolveAsync("ABS-LvTong-20261130-00001")).Code);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task DuplicateModelCustomerCannotBeBoundToTwoProjects()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var first = await workspace.CreateAsync("HydEPB-A", root);
            var second = await workspace.CreateAsync("HydEPB-B", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var a = await StationEcuProjectRegistry.OpenProjectAsync(first.ManifestPath);
            var b = await StationEcuProjectRegistry.OpenProjectAsync(second.ManifestPath);
            await registry.AddAsync(a);
            await registry.AddAsync(b);
            await registry.UpdateProjectAsync(a.ProjectId, "HydEPB-A", "HYDEPB", "LvTong");
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                registry.UpdateProjectAsync(b.ProjectId, "HydEPB-B", "HYDEPB", "LvTong"));
            Assert.Null((await ProjectRepository.OpenDefinitionAsync(second.ManifestPath))
                .CustomerCode);
            Assert.True((await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001"))
                .Accepted);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task BarcodeRoutingDoesNotInventSerialLengthOrModifyStationList()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("HydEPB", root);
            var registryFile = Path.Combine(root, "station.json");
            var registry = new StationEcuProjectRegistry(registryFile);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await registry.AddAsync(project);
            await registry.UpdateProjectAsync(project.ProjectId, "HydEPB", "HYDEPB", "LvTong");
            var before = await File.ReadAllBytesAsync(registryFile);

            // Length of a serial suffix is not a separate production matching rule.
            var matchedShortSerial = await registry.ResolveAsync("HYDEPB-LvTong-20261130-0001");
            Assert.True(matchedShortSerial.Accepted);
            var malformed = await registry.ResolveAsync("HYDEPB-LvTong-20261130-0001\r");
            Assert.False(malformed.Accepted);
            Assert.Equal("BARCODE_INVALID", malformed.Code);
            for (var i = 0; i < 2; i++)
                Assert.True((await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001")).Accepted);
            Assert.Equal(before, await File.ReadAllBytesAsync(registryFile));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task MoveProjectCanBeRelocatedButNotSwappedForAnotherProject()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var a = await workspace.CreateAsync("HydEPB", root);
            var b = await workspace.CreateAsync("Other", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var pa = await StationEcuProjectRegistry.OpenProjectAsync(a.ManifestPath);
            await registry.AddAsync(pa);
            await registry.UpdateProjectAsync(pa.ProjectId, "HydEPB", "HYDEPB", "LvTong");

            await Assert.ThrowsAsync<InvalidDataException>(() =>
                registry.RelocateAsync(pa.ProjectId, b.ManifestPath));
            var folder = Path.Combine(root, "moved");
            Directory.Move(a.RootDirectory, folder);
            var relocated = Path.Combine(folder, Path.GetFileName(a.ManifestPath));
            Assert.Equal("PROJECT_UNAVAILABLE",
                (await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001")).Code);
            await registry.RelocateAsync(pa.ProjectId, relocated);
            var matched = await registry.ResolveAsync("HYDEPB-LvTong-20261130-00001");
            Assert.True(matched.Accepted, matched.Message);
            Assert.Equal(relocated, matched.Project!.ManifestPath);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ReaddingMovedSelectedProjectRefreshesStartupLocationAndRegistry()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var created = await workspace.CreateAsync("HydEPB", root);
            var registryPath = Path.Combine(root, "station.json");
            var registry = new StationEcuProjectRegistry(registryPath);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await registry.AddAsync(project);
            await registry.SelectAsync(project);

            var folder = Path.Combine(root, "relocated-ecu");
            Directory.Move(created.RootDirectory, folder);
            var newManifest = Path.Combine(folder, Path.GetFileName(created.ManifestPath));
            var moved = await StationEcuProjectRegistry.OpenProjectAsync(newManifest);
            Assert.Equal(project.ProjectId, moved.ProjectId);
            await registry.AddAsync(moved);

            var reopened = new StationEcuProjectRegistry(registryPath);
            Assert.Equal(newManifest, (await reopened.GetSelectedAsync())?.ManifestPath);
            var registered = Assert.Single(await reopened.ListAsync());
            Assert.Equal(newManifest, registered.ManifestPath);
            Assert.Equal(project.ProjectId, registered.ProjectId);

            // A station file written before the route-sync fix may still
            // contain a selected path that no longer exists. The catalog's
            // current location is authoritative, including after restart.
            await File.WriteAllTextAsync(registryPath,
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    Schema = 2,
                    Selected = project,
                    Projects = new[] { moved }
                }));
            var legacySelection = new StationEcuProjectRegistry(registryPath);
            Assert.Equal(newManifest,
                (await legacySelection.GetSelectedAsync())?.ManifestPath);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task RemovingStationProjectNeverDeletesEngineeringFiles()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var created = await editor.CreateAsync("HydEPB", root);
            var station = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var project = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await station.AddAsync(project);
            await station.RemoveAsync(project.ProjectId);
            Assert.Empty(await station.ListAsync());
            Assert.True(File.Exists(created.ManifestPath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ExistingStationFileKeepsProjectsWithoutUsingFormerMarkers()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var created = await editor.CreateAsync("HydEPB", root);
            var project = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            var stationPath = Path.Combine(root, "station.json");
            var legacy = new
            {
                Schema = 1,
                Selected = project,
                Routes = new[] { new { Marker = "LVTONG", Project = project } }
            };
            await File.WriteAllTextAsync(stationPath,
                System.Text.Json.JsonSerializer.Serialize(legacy));
            var station = new StationEcuProjectRegistry(stationPath);
            Assert.Single(await station.ListAsync());
            Assert.Equal("PROJECT_UNBOUND",
                (await station.ResolveAsync("HYDEPB-LvTong-20261130-00001")).Code);
            await station.UpdateProjectAsync(project.ProjectId, "HydEPB", "HYDEPB", "LvTong");
            Assert.True((await station.ResolveAsync("HYDEPB-LvTong-20261130-00001")).Accepted);
            await station.AddAsync(project); // subsequent station write uses the new list format
            Assert.Contains("\"Schema\": 2", await File.ReadAllTextAsync(stationPath));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task ExternalResourceChangesRemainUnderExistingProjectValidation()
    {
        var root = TempDirectory();
        try
        {
            var editor = new ProjectWorkspaceService();
            var created = await editor.CreateAsync("HydEPB", root);
            var registry = new StationEcuProjectRegistry(Path.Combine(root, "station.json"));
            var project = await StationEcuProjectRegistry.OpenProjectAsync(created.ManifestPath);
            await registry.AddAsync(project);
            var oldAssets = (await ProjectRepository.OpenDefinitionAsync(created.ManifestPath))
                .Assets.ToArray();
            await registry.UpdateProjectAsync(project.ProjectId, "新显示名称", "HYDEPB", "LvTong");
            var after = await ProjectRepository.OpenDefinitionAsync(created.ManifestPath);
            Assert.True(after.Assets.SequenceEqual(oldAssets));
            Assert.True(after.Assets.All(a =>
                File.Exists(Path.Combine(created.RootDirectory,
                    a.RelativePath.Replace('/', Path.DirectorySeparatorChar)))));
            Assert.True((await registry.ResolveAsync("HYDEPB-LvTong-20261130-00002")).Accepted);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string TempDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(),
            "autotest-station-projects-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }
    [Fact]
    public async Task UnrelatedMissingProjectCannotBlockActivationOfMatchedLiveEcu()
    {
        var root = TempDirectory();
        try
        {
            var workspace = new ProjectWorkspaceService();
            var valid = await workspace.CreateAsync("HydEPB-Live", root);
            var unused = await workspace.CreateAsync("Unused-Draft", root);
            var registry = new StationEcuProjectRegistry(
                Path.Combine(root, "station.json"));
            var live = await StationEcuProjectRegistry.OpenProjectAsync(
                valid.ManifestPath);
            var draft = await StationEcuProjectRegistry.OpenProjectAsync(
                unused.ManifestPath);
            await registry.AddAsync(live);
            await registry.AddAsync(draft);
            await registry.UpdateProjectAsync(live.ProjectId,
                "HydEPB-Live", "HYDEPB", "LvTong");
            await registry.UpdateProjectAsync(draft.ProjectId,
                "Unused-Draft", "OTHER", "Customer");

            // A discontinued or accidentally moved unrelated project is
            // still listed, not silently deleted from the station database.
            File.Move(unused.ManifestPath, unused.ManifestPath + ".offline");
            var matched = await registry.ResolveAsync(
                "HYDEPB-LvTong-20261130-00001");
            Assert.True(matched.Accepted, matched.Message);
            await registry.SelectAsync(matched.Project!);
            Assert.Equal(live.ProjectId,
                (await registry.GetSelectedAsync())?.ProjectId);
            Assert.Equal(2, (await registry.ListAsync()).Count);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

}
