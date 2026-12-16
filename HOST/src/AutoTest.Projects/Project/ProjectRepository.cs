using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using AutoTest.Core;
using AutoTest.Contracts;
using AutoTest.Projects.Resources;

namespace AutoTest.Projects.Project;

public sealed class ProjectRepository : IProjectService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private sealed record StoredProject(int SchemaVersion, string Id, int Revision, string Name,
        StoredAsset[] Assets, StoredDependency[] Dependencies, string? EcuModelCode = null, ProjectBarcodeExpectation? BarcodeExpectation = null,
        string? CustomerCode = null);
    private sealed record StoredAsset(string Id, int Revision, string Kind, string Name, string RelativePath, string Sha256);
    private sealed record StoredDependency(string From, string To, int RequiredRevision, string Purpose);
    public static ProjectDefinition Create(string name) => ProjectDefinition.Create(name);

    private static async Task<byte[]> ReadManifestBytesAsync(
        string path, CancellationToken ct)
    {
        var limit = BoundedProjectFileReader.MaximumForKind("manifest");
        var info = new FileInfo(path);
        if (info.Length < 1)
            throw new ProjectDataException("PROJECT_CORRUPT",
                "工程入口文件为空，不能打开。");
        if (info.Length > limit)
            throw new ProjectDataException("PROJECT_TOO_LARGE",
                "工程入口文件超出允许大小，不能读取。");
        try
        {
            return await BoundedProjectFileReader.ReadAsync(path, limit, ct)
                .ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            // The file grew after its metadata was checked. Preserve the
            // repository's existing machine-readable corruption policy.
            throw new ProjectDataException("PROJECT_TOO_LARGE",
                "工程文件读取期间大小发生变化，不能打开。");
        }
    }

    public static async Task SaveDefinitionAsync(ProjectDefinition project, string path,
        CancellationToken ct = default, string? expectedManifestSha256 = null)
    {
        project.Validate();
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full) ?? throw new ProjectDataException("PROJECT_PATH", "Invalid project path.");
        Directory.CreateDirectory(dir);
        foreach (var asset in project.Assets) ProjectPathPolicy.Normalize(dir, asset.RelativePath);
        var data = new StoredProject(project.SchemaVersion, project.Id.Value.ToString("D"), project.Revision, project.Name,
            project.Assets.Select(a => new StoredAsset(a.Id.Value.ToString("D"), a.Revision, a.Kind, a.Name, a.RelativePath, a.Sha256)).ToArray(),
            project.Dependencies.Select(d => new StoredDependency(d.From.Value.ToString("D"), d.To.Value.ToString("D"), d.RequiredRevision, d.Purpose)).ToArray(),
            project.EcuModelCode, project.BarcodeExpectation, project.CustomerCode);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        if (bytes.Length > BoundedProjectFileReader.MaximumForKind("manifest"))
            throw new ProjectDataException("PROJECT_TOO_LARGE",
                "工程资源索引超过允许的工程入口大小，不能保存无法重新打开的工程。");
        // Inspect a single current manifest image before writing. Never
        // overwrite another project's file, or treat an unchanged Save as a
        // new revision/backup. Keep this fingerprint until atomic replacement.
        string? observedSha = null;
        if (!File.Exists(full) && expectedManifestSha256 is not null)
            throw new ProjectDataException("PROJECT_CONFLICT",
                "编辑期间原 ECU 工程入口已消失，禁止重新创建为另一份工程。");
        if (File.Exists(full))
        {
            var (existing, fingerprint) =
                await OpenWithFingerprintAsync(full, ct).ConfigureAwait(false);
            if (existing.Id != project.Id)
                throw new ProjectDataException("PROJECT_ID_CHANGED",
                    "目标路径已有另一个 ECU 工程，禁止覆盖。");
            observedSha = fingerprint;
            if (expectedManifestSha256 is not null &&
                !string.Equals(expectedManifestSha256, observedSha,
                    StringComparison.OrdinalIgnoreCase))
                throw new ProjectDataException("PROJECT_CONFLICT",
                    "工程自打开后已发生外部修改，禁止覆盖其他编辑。");
            if (string.Equals(observedSha,
                    Convert.ToHexString(SHA256.HashData(bytes)),
                    StringComparison.OrdinalIgnoreCase))
                return;
        }
        var temporary = Path.Combine(dir, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, ct); await stream.FlushAsync(ct);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            if (observedSha is not null)
            {
                if (!File.Exists(full))
                    throw new ProjectDataException("PROJECT_CONFLICT",
                        "保存期间 ECU 工程入口已被移走，禁止重新创建覆盖。");
                // The original definition must be the SAME byte image that
                // was checked before we wrote the temporary replacement.
                // Matching only ProjectId would silently discard external
                // authoring changes to TEST/DBC/wave resource pins.
                var (previous, latestSha) =
                    await OpenWithFingerprintAsync(full, ct).ConfigureAwait(false);
                if (previous.Id != project.Id)
                    throw new ProjectDataException("PROJECT_ID_CHANGED",
                        "目标路径已有另一个 ECU 工程，禁止覆盖。");
                if (!string.Equals(observedSha, latestSha,
                        StringComparison.OrdinalIgnoreCase))
                    throw new ProjectDataException("PROJECT_CONFLICT",
                        "保存期间工程清单已被外部修改，请重新打开工程。");
                var recovery = ProjectStorageLayout.ManifestRecoveryPath(
                    dir, Path.GetFileName(full));
                Directory.CreateDirectory(Path.GetDirectoryName(recovery)!);
                File.Replace(temporary, full, recovery);
            }
            else
            {
                if (File.Exists(full))
                    throw new ProjectDataException("PROJECT_CONFLICT",
                        "保存期间目标工程路径出现其他文件，禁止覆盖。");
                File.Move(temporary, full);
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    /// <summary>
    /// Read one immutable manifest byte image and return its parsed definition
    /// and fingerprint together. Both production and engineering must use
    /// this same fact, never hash a separate read of the file.
    /// </summary>
    public static async Task<(ProjectDefinition Definition, string Sha256)> OpenWithFingerprintAsync(
        string path, CancellationToken ct = default)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var bytes = await ReadManifestBytesAsync(full, ct).ConfigureAwait(false);
            var definition = DecodeDefinition(bytes, full);
            return (definition, Convert.ToHexString(SHA256.HashData(bytes)));
        }
        catch (JsonException error)
        {
            throw new ProjectDataException("PROJECT_CORRUPT",
                "工程入口文件内容无法解析：" + error.Message);
        }
    }

    public static async Task<ProjectDefinition> OpenDefinitionAsync(
        string path, CancellationToken ct = default) =>
        (await OpenWithFingerprintAsync(path, ct).ConfigureAwait(false)).Definition;

    private static ProjectDefinition DecodeDefinition(ReadOnlySpan<byte> bytes, string full)
    {
        if (bytes.Length > BoundedProjectFileReader.MaximumForKind("manifest"))
            throw new ProjectDataException("PROJECT_TOO_LARGE", "工程文件超出允许大小。");
        var stored = JsonSerializer.Deserialize<StoredProject>(bytes, Json)
            ?? throw new ProjectDataException("PROJECT_CORRUPT", "Project JSON is null.");
        if (stored.SchemaVersion != ProjectDefinition.CurrentSchema)
            throw new ProjectDataException("PROJECT_VERSION", "Unsupported project format version.");
        if (!ProjectId.TryParse(stored.Id, out var id) ||
            stored.Assets is null || stored.Dependencies is null)
            throw new ProjectDataException("PROJECT_CORRUPT", "Invalid project identifier or collections.");
        var root = Path.GetDirectoryName(full)!;
        var assets = stored.Assets.Select(asset =>
        {
            if (asset is null || !AssetId.TryParse(asset.Id, out var assetId))
                throw new ProjectDataException("PROJECT_CORRUPT", "Invalid asset id.");
            ProjectPathPolicy.Normalize(root, asset.RelativePath);
            return new AssetEntry(assetId, asset.Revision, asset.Kind, asset.Name,
                asset.RelativePath, asset.Sha256);
        }).ToImmutableArray();
        var dependencies = stored.Dependencies.Select(dependency =>
        {
            if (dependency is null || !AssetId.TryParse(dependency.From, out var from) ||
                !AssetId.TryParse(dependency.To, out var to))
                throw new ProjectDataException("PROJECT_CORRUPT", "Invalid dependency identifier.");
            return new AssetDependency(from, to, dependency.RequiredRevision,
                dependency.Purpose);
        }).ToImmutableArray();
        return new ProjectDefinition(id, stored.SchemaVersion, stored.Revision,
            stored.Name, assets, dependencies, stored.EcuModelCode,
            stored.BarcodeExpectation, stored.CustomerCode).Validate();
    }
    public async ValueTask<OperationResult<ProjectSnapshot>> OpenAsync(string path, CancellationToken ct)
    {
        try
        {
            var (definition, manifestSha256) =
                await OpenWithFingerprintAsync(path, ct).ConfigureAwait(false);
            var fingerprint = RevisionFingerprint.FromSha256(manifestSha256);
            return OperationResult<ProjectSnapshot>.Accepted(new ProjectSnapshot(definition.Id,
                new ProjectRevision(definition.Revision), fingerprint,
                definition.Assets.Select(a => a.ToReference()).ToImmutableArray(), definition.SchemaVersion));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ProjectDataException or JsonException)
        { return OperationResult<ProjectSnapshot>.Rejected(e is ProjectDataException x ? x.Code : "PROJECT_IO", e.Message); }
    }
    public async ValueTask<OperationResult<SaveReceipt>> SaveAsync(ProjectSaveRequest request, CancellationToken ct)
    {
        try
        {
            var path = Path.GetFullPath(request.Path);
            if (!File.Exists(path))
                return OperationResult<SaveReceipt>.Rejected("PROJECT_DEFINITION_REQUIRED",
                    "无法从资源快照创建 ECU 工程。请使用完整的工程定义保存。");

            var bytes = await ReadManifestBytesAsync(path, ct);
            var fingerprint = RevisionFingerprint.FromBytes(bytes);
            if (!fingerprint.Matches(request.ExpectedOnDisk))
                return OperationResult<SaveReceipt>.Rejected("PROJECT_CONFLICT",
                    "ECU 工程已在磁盘上发生变化，请重新打开工程。");

            // Compare the snapshot against the SAME bounded manifest bytes
            // already fingerprinted above, not a second independently read
            // project. The final byte recheck below catches concurrent edits.
            var stored = DecodeDefinition(bytes, path);
            var expected = request.ExpectedSnapshot;
            // ProjectSnapshot contains only IDs, revisions and hashes. It has
            // NO resource kinds, names, paths, dependency links or scan rules.
            // It must never be serialized as a replacement for the full
            // ProjectDefinition (that would destroy a real ECU project).
            if (!expected.Fingerprint.Matches(fingerprint) ||
                stored.Id != expected.Id ||
                stored.SchemaVersion != expected.SchemaVersion ||
                stored.Revision != expected.Revision.Value ||
                expected.Assets.IsDefault ||
                !stored.Assets.Select(asset => asset.ToReference())
                    .SequenceEqual(expected.Assets))
                return OperationResult<SaveReceipt>.Rejected("PROJECT_CONFLICT",
                    "工程快照与磁盘上的完整工程定义不一致，请重新打开后编辑。");

            // Idempotent save: the complete definition is already durable.
            // Check again because OpenDefinitionAsync reads the path separately;
            // a concurrent edit must not receive an accepted stale receipt.
            var after = await ReadManifestBytesAsync(path, ct);
            if (!bytes.AsSpan().SequenceEqual(after))
                return OperationResult<SaveReceipt>.Rejected("PROJECT_CONFLICT",
                    "工程在保存核对期间发生变化，请重新打开工程。");
            // Actual resource edits use SaveDefinitionAsync, where the full
            // definition and its dependency information are available.
            return OperationResult<SaveReceipt>.Accepted(
                new SaveReceipt(stored.Id, fingerprint, true, path));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
            ArgumentException or ProjectDataException or JsonException)
        {
            return OperationResult<SaveReceipt>.Rejected(
                e is ProjectDataException x ? x.Code : "PROJECT_IO", e.Message);
        }
    }
}
