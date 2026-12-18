using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AutoTest.Specialists.Flash;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Projects;

public sealed record ProductionPackageFile(string RelativePath, string Sha256, long Length);
public sealed record ProductionPackageManifest(
    int SchemaVersion, Guid ProjectId, int ProjectRevision, string ProjectName,
    string ManifestSha256, string FlashJobFingerprint,
    IReadOnlyList<ProductionPackageFile> Files)
{
    public const int CurrentSchema = 1;
}
public sealed record InstalledProductionPackage(
    Guid ProjectId, string ProjectName, int ProjectRevision, string PackageSha256,
    string ManifestPath, DateTimeOffset InstalledAtUtc);

/// <summary>
/// The engineering export and production import use the same canonical TEST/DBC,
/// WAVE and native FLASH validators. No mock resources, external paths or source
/// workspace references are allowed in an installed package.
/// </summary>
public static class ProductionProjectPackageService
{
    public const string Extension = ".atpkg";
    public const string MetadataEntry = "autotest-package.json";
    public static string ProjectManifestName(string projectName) =>
        ProjectStorageLayout.ProjectFileName(projectName);
    private const int MaxEntries = 4096;
    private const long MaxFileBytes = 128L * 1024 * 1024;
    private const long MaxTotalBytes = 512L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task<ProductionPackageManifest> ExportAsync(
        string projectManifestPath, string destination, CancellationToken ct = default)
    {
        var manifestPath = Path.GetFullPath(projectManifestPath);
        var root = Path.GetDirectoryName(manifestPath)!;
        var (project, frozenManifestSha256) =
            await ProjectRepository.OpenWithFingerprintAsync(manifestPath, ct);
        // Project display name may change without renaming the physical entry
        // file. Normalize only the archived name; never modify source files.
        if (!string.Equals(Path.GetExtension(manifestPath),
                ProjectStorageLayout.ProjectExtension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 .autotest 工程入口文件。");
        var manifestName = ProjectManifestName(project.Name);
        await ProjectBundleContractAudit.ValidateAsync(project, manifestPath, ct);
        // Every exported package is intended for formal production, not a
        // developer's action-only bench run. The same closure/semantics will
        // be verified again after installation and before physical START.
        var formalTest = await AutomaticTestResourceContract.ResolveAsync(
            new OpenProjectContext(project, manifestPath, frozenManifestSha256),
            ct, requireProductionJudgement: true);
        formalTest.RequireExecutable();
        var draft = await NativeFlashProfileStore.LoadAsync(root, ct)
            ?? throw new InvalidDataException("工程尚未保存原生 FLASH 参数。");
        draft.Profile.RequireProjectModel(project.EcuModelCode);
        var job = NativeFlashJobBuilder.Freeze(draft.Profile, root);

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            manifestName,
            NativeFlashProfileStore.RelativeProfilePath
        };
        foreach (var item in project.Assets) paths.Add(item.RelativePath.Replace('\\', '/'));
        paths.Add(draft.Profile.FirmwareRelativePath
            ?? throw new InvalidDataException("缺少工程固件资源。"));

        // Reference waveforms live in their own specialized catalog rather
        // than ProjectDefinition.Assets. Copy the complete, validated standard
        // catalog into the installed project; TEST and WAVE must see identical
        // reference IDs, metadata, samples and SHA sidecars after routing.
        var standardsDir = Path.Combine(root, "WAVE", "标准波形", "references");
        if (File.Exists(Path.Combine(standardsDir, "index.json")))
        {
            var waveCatalog = new WaveReferenceCatalog(standardsDir);
            var entries = waveCatalog.List();
            paths.Add("WAVE/标准波形/references/index.json");
            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                _ = waveCatalog.Load(entry.Reference);
                var refName = entry.Reference.Asset.Id.Value.ToString("N") +
                    "-r" + entry.Reference.Asset.Revision.Value + ".wfm.json";
                var relative = "WAVE/标准波形/references/assets/" + refName;
                paths.Add(relative);
                paths.Add(relative + ".sha256");
            }
        }
        // SafetyFile is embedded in AutoTest itself, not another asset selected
        // for each ECU project or included in the production engineering bundle.

        if (paths.Count > MaxEntries)
            throw new InvalidDataException("工程文件数量超过导入限制。");
        var files = new List<ProductionPackageFile>();
        long total = 0;
        foreach (var relative in paths.OrderBy(x => x, StringComparer.Ordinal))
        {
            var safe = SafeRelative(relative);
            var full = string.Equals(safe, manifestName, StringComparison.OrdinalIgnoreCase)
                ? manifestPath : NativeFlashProfileStore.InsideRoot(root, safe);
            if (!File.Exists(full))
                throw new FileNotFoundException("工程依赖文件不存在：" + safe, full);
            var info = new FileInfo(full);
            if (info.Length is <= 0 or > MaxFileBytes ||
                checked(total + info.Length) > MaxTotalBytes)
                throw new InvalidDataException("工程资源大小超出安全限制：" + safe);
            total += info.Length;
            await using var stream = File.OpenRead(full);
            var sha = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            var asset = project.Assets.FirstOrDefault(x =>
                string.Equals(x.RelativePath.Replace('\\', '/'), safe,
                    StringComparison.OrdinalIgnoreCase));
            if (asset is not null && !string.Equals(asset.Sha256, sha,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("工程资源已被修改：" + asset.Name);
            files.Add(new(safe, sha, info.Length));
        }
        var manifestFile = files.Single(x => x.RelativePath == manifestName);
        // Export must describe the SAME project revision that was parsed
        // before the resource closure audit. Otherwise an engineer's save
        // during export can produce a hash-valid but uninstallable package.
        if (!string.Equals(manifestFile.Sha256, frozenManifestSha256,
                StringComparison.OrdinalIgnoreCase))
            throw new IOException(
                "导出期间工程定义已更新；请重新导出当前工程。");
        var profileFile = files.Single(x => string.Equals(
            x.RelativePath, NativeFlashProfileStore.RelativeProfilePath,
            StringComparison.OrdinalIgnoreCase));
        if (!string.Equals(profileFile.Sha256, draft.ProfileSha256,
                StringComparison.OrdinalIgnoreCase))
            throw new IOException(
                "导出期间工程烧录参数已更新；请重新导出当前工程。");
        // An edited firmware can be hashed into a structurally valid ZIP
        // after the job was frozen from the old bytes. Compare the actual
        // archived firmware pin to the exact image used by the job builder.
        var firmwareRelative = SafeRelative(draft.Profile.FirmwareRelativePath!);
        var firmwareFile = files.Single(x => string.Equals(
            x.RelativePath, firmwareRelative, StringComparison.OrdinalIgnoreCase));
        if (!string.Equals(firmwareFile.Sha256, job.FirmwareSha256,
                StringComparison.OrdinalIgnoreCase))
            throw new IOException(
                "导出期间固件内容已更新，与冻结烧录任务不一致；请重新导出。");
        var package = new ProductionPackageManifest(
            ProductionPackageManifest.CurrentSchema, project.Id.Value,
            project.Revision, project.Name, manifestFile.Sha256,
            job.Fingerprint, files);
        var target = Path.GetFullPath(destination);
        if (!string.Equals(Path.GetExtension(target), Extension, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请导出 .atpkg 工程包。");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: false))
            {
                var header = zip.CreateEntry(MetadataEntry, CompressionLevel.Optimal);
                header.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                await using (var headerOutput = header.Open())
                    await JsonSerializer.SerializeAsync(headerOutput, package, Json, ct);
                foreach (var file in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var entry = zip.CreateEntry(file.RelativePath, CompressionLevel.Optimal);
                    entry.LastWriteTime = header.LastWriteTime;
                    await using var source = File.OpenRead(
                        string.Equals(file.RelativePath, manifestName, StringComparison.OrdinalIgnoreCase)
                            ? manifestPath
                            : NativeFlashProfileStore.InsideRoot(root, file.RelativePath));
                    await using var destinationStream = entry.Open();
                    await source.CopyToAsync(destinationStream, ct);
                    if (source.Length != file.Length)
                        throw new IOException("工程资源在导出期间发生变化。");
                    source.Position = 0;
                    if (!string.Equals(Convert.ToHexString(
                            await SHA256.HashDataAsync(source, ct)), file.Sha256,
                            StringComparison.OrdinalIgnoreCase))
                        throw new IOException("工程资源在导出期间被修改。");
                }
            }
            // A structurally valid ZIP can still contain a mismatched
            // TEST/wave/FLASH resource closure. Before exposing it to a
            // production operator, run the EXACT production installer and
            // executable-plan validator against an isolated disposable root.
            // This never registers the project in the station catalog.
            var validationRoot = target + "." + Guid.NewGuid().ToString("N") + ".verify";
            try
            {
                _ = await InstallAsync(temporary, validationRoot, ct);
            }
            finally
            {
                if (Directory.Exists(validationRoot))
                    Directory.Delete(validationRoot, recursive: true);
            }
            File.Move(temporary, target, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return package;
    }

    public static async Task<ProductionPackageManifest> ValidateArchiveAsync(
        string archivePath, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        return await ReadAndValidateArchiveAsync(zip, extractionRoot: null, ct);
    }

    /// <summary>
    /// Atomic immutable install. A corrupt or incomplete archive never replaces
    /// a previously installed version. The returned path is application-owned.
    /// </summary>
    public static async Task<InstalledProductionPackage> InstallAsync(
        string archivePath, string libraryRoot, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(libraryRoot);
        Directory.CreateDirectory(root);
        // Hash and inspect the SAME physical archive handle. The package ID,
        // verified manifest and extracted bytes must describe one immutable
        // input, even if a removable drive or another process changes the
        // pathname between separate opens.
        await using var packageStream = new FileStream(archivePath,
            FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var packageHash = Convert.ToHexString(
            await SHA256.HashDataAsync(packageStream, ct));
        packageStream.Position = 0;
        using var archive = new ZipArchive(packageStream, ZipArchiveMode.Read,
            leaveOpen: true);
        var header = await ReadHeaderAsync(archive, ct);
        var projectDir = Path.Combine(root, header.ProjectId.ToString("N"));
        var target = Path.Combine(projectDir, packageHash);
        if (Directory.Exists(target))
        {
            await ValidateInstalledAsync(target, header, ct);
            return new(header.ProjectId, header.ProjectName,
                header.ProjectRevision, packageHash,
                Path.Combine(target, ProjectManifestName(header.ProjectName)), DateTimeOffset.UtcNow);
        }
        Directory.CreateDirectory(projectDir);
        var stage = Path.Combine(projectDir, ".incoming-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var extracted = await ReadAndValidateArchiveAsync(archive, stage, ct);
            await ValidateInstalledAsync(stage, extracted, ct);
            await File.WriteAllBytesAsync(Path.Combine(stage, MetadataEntry),
                JsonSerializer.SerializeToUtf8Bytes(extracted, Json), ct);
            ct.ThrowIfCancellationRequested();
            // Directory rename is atomic on the local Windows volume.
            if (Directory.Exists(target))
            {
                await ValidateInstalledAsync(target, extracted, ct);
            }
            else
            {
                try { Directory.Move(stage, target); }
                catch (IOException) when (Directory.Exists(target))
                {
                    // Another engineering/production process published the
                    // identical immutable package between our existence
                    // check and atomic directory rename. Accept only if its
                    // independently hashed contents match this exact header.
                    // Never suppress unrelated IO failures or a damaged
                    // already-installed package.
                    await ValidateInstalledAsync(target, extracted, ct);
                }
            }
            return new(extracted.ProjectId, extracted.ProjectName,
                extracted.ProjectRevision, packageHash,
                Path.Combine(target, ProjectManifestName(extracted.ProjectName)), DateTimeOffset.UtcNow);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            // Validation failure must not leave a phantom ECU model folder
            // in the installed-project library. Never recurse into the
            // stable ProjectId folder: another process may have installed a
            // valid version while this archive was being checked.
            if (Directory.Exists(projectDir))
            {
                try { Directory.Delete(projectDir, recursive: false); }
                catch (IOException) { } // non-empty: valid version or another writer
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public static async Task ValidateInstalledAsync(
        string root, ProductionPackageManifest expected, CancellationToken ct = default)
    {
        var manifestPath = Path.Combine(root, ProjectManifestName(expected.ProjectName));
        var definition = await ProjectRepository.OpenDefinitionAsync(manifestPath, ct);
        if (definition.Id.Value != expected.ProjectId ||
            definition.Revision != expected.ProjectRevision ||
            definition.Name != expected.ProjectName)
            throw new InvalidDataException("工程包身份与内容不一致。");
        foreach (var file in expected.Files)
        {
            var path = NativeFlashProfileStore.InsideRoot(root, SafeRelative(file.RelativePath));
            if (!File.Exists(path)) throw new InvalidDataException("工程包缺少：" + file.RelativePath);
            await using var stream = File.OpenRead(path);
            if (stream.Length != file.Length || !string.Equals(Convert.ToHexString(
                    await SHA256.HashDataAsync(stream, ct)), file.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("工程包资源已损坏：" + file.RelativePath);
        }
        await ProjectBundleContractAudit.ValidateAsync(definition, manifestPath, ct);
        // The saved TEST is the executable authority. Ensure all consumed
        // wave references actually resolve inside THIS installed package,
        // not only in the engineer's source directory.
        var projectSnapshot = new OpenProjectContext(definition, manifestPath,
            expected.ManifestSha256);
        var executable = await AutomaticTestResourceContract.ResolveAsync(
            projectSnapshot, ct, requireProductionJudgement: true)
            .ConfigureAwait(false);
        executable.RequireExecutable();
        var profile = await NativeFlashProfileStore.LoadAsync(root, ct)
            ?? throw new InvalidDataException("工程包缺少原生 FLASH 配置。");
        profile.Profile.RequireProjectModel(definition.EcuModelCode);
        var job = NativeFlashJobBuilder.Freeze(profile.Profile, root);
        if (job.Fingerprint != expected.FlashJobFingerprint)
            throw new InvalidDataException("工程包烧录版本不一致。");
    }

    private static async Task<ProductionPackageManifest> ReadHeaderAsync(
        ZipArchive archive, CancellationToken ct)
    {
        var entries = archive.Entries;
        if (entries.Count is < 2 or > MaxEntries + 1)
            throw new InvalidDataException("工程包文件数量无效。");
        var headers = entries.Where(x => x.FullName == MetadataEntry).ToArray();
        if (headers.Length != 1)
            throw new InvalidDataException("工程包目录文件缺失或重复。");
        var metadata = headers[0];
        if (metadata.Length is < 1 or > 2_000_000)
            throw new InvalidDataException("工程包目录无效。");
        ProductionPackageManifest header;
        try
        {
            await using var stream = metadata.Open();
            header = await JsonSerializer.DeserializeAsync<ProductionPackageManifest>(
                stream, Json, ct) ?? throw new InvalidDataException("工程包目录为空。");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("工程包目录内容损坏，未导入任何工程。", error);
        }
        if (header.SchemaVersion != ProductionPackageManifest.CurrentSchema ||
            header.ProjectId == Guid.Empty || header.ProjectRevision < 1 ||
            string.IsNullOrWhiteSpace(header.ProjectName) ||
            header.Files is null || header.Files.Count is < 2 or > MaxEntries ||
            !ValidHash(header.ManifestSha256) ||
            !ValidHash(header.FlashJobFingerprint))
            throw new InvalidDataException("工程包版本或身份无效。");
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long size = 0;
        foreach (var file in header.Files)
        {
            if (file is null || !unique.Add(SafeRelative(file.RelativePath)) ||
                !ValidHash(file.Sha256) || file.Length is <= 0 or > MaxFileBytes ||
                checked(size += file.Length) > MaxTotalBytes)
                throw new InvalidDataException("工程包资源目录无效。");
        }
        string projectFile;
        try { projectFile = ProjectManifestName(header.ProjectName); }
        catch (ArgumentException error)
        {
            throw new InvalidDataException("工程包内的 ECU 工程名称不合法。", error);
        }
        if (!unique.Contains(projectFile) ||
            !string.Equals(header.Files.Single(x =>
                string.Equals(x.RelativePath, projectFile,
                    StringComparison.OrdinalIgnoreCase)).Sha256,
                header.ManifestSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("工程包清单身份不一致。");
        return header;
    }

    private static async Task<ProductionPackageManifest> ReadAndValidateArchiveAsync(
        ZipArchive archive, string? extractionRoot, CancellationToken ct)
    {
        var header = await ReadHeaderAsync(archive, ct);
        var members = archive.Entries.Where(x => x.FullName != MetadataEntry).ToArray();
        if (members.Length != header.Files.Count)
            throw new InvalidDataException("工程包文件数量与目录不符。");
        var expected = header.Files.ToDictionary(x => x.RelativePath,
            StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in members)
        {
            ct.ThrowIfCancellationRequested();
            var name = SafeRelative(entry.FullName);
            var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixType == 0xA000 || !visited.Add(name) ||
                !expected.TryGetValue(name, out var file) ||
                entry.Length != file.Length)
                throw new InvalidDataException("工程包包含非法、重复或未登记的文件。");
            await using var input = entry.Open();
            if (extractionRoot is null)
            {
                using var hash = SHA256.Create();
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    total += read;
                    if (total > file.Length) throw new InvalidDataException("工程包内容超出声明长度。");
                    hash.TransformBlock(buffer, 0, read, buffer, 0);
                }
                hash.TransformFinalBlock([], 0, 0);
                if (total != file.Length || !string.Equals(
                        Convert.ToHexString(hash.Hash!), file.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("工程包资源校验失败：" + name);
            }
            else
            {
                var full = ProjectPathPolicy.Normalize(extractionRoot, name);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                await using (var output = new FileStream(full, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    var buffer = new byte[81920];
                    long total = 0;
                    int read;
                    using var hash = SHA256.Create();
                    while ((read = await input.ReadAsync(buffer.AsMemory(), ct)) > 0)
                    {
                        total += read;
                        if (total > file.Length)
                            throw new InvalidDataException("工程包内容超出声明长度。");
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        hash.TransformBlock(buffer, 0, read, buffer, 0);
                    }
                    hash.TransformFinalBlock([], 0, 0);
                    if (total != file.Length || !string.Equals(
                            Convert.ToHexString(hash.Hash!), file.Sha256,
                            StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("工程包资源校验失败：" + name);
                }
            }
        }
        return header;
    }

    private static string SafeRelative(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains(':') ||
            path.StartsWith('/') || path.StartsWith('\\') ||
            path.Contains('\\') ||
            path.Split('/').Any(ProjectPathPolicy.IsInvalidWindowsSegment))
            throw new InvalidDataException("工程包内含非法文件路径。");
        return path;
    }

    private static bool ValidHash(string? hash) =>
        hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
}
