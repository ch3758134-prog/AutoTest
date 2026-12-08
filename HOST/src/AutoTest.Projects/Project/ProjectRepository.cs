using System.Collections.Immutable;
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
    public static async Task SaveDefinitionAsync(ProjectDefinition project, string path, CancellationToken ct = default)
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
        // An unchanged save is a no-op: don't rewrite the manifest or create
        // another backup just because the user pressed Save.
        if (File.Exists(full))
        {
            var existing = await OpenDefinitionAsync(full, ct);
            if (existing.Id != project.Id)
                throw new ProjectDataException("PROJECT_ID_CHANGED",
                    "目标路径已有另一个 ECU 工程，禁止覆盖。");
            var currentBytes = await File.ReadAllBytesAsync(full, ct);
            if (currentBytes.AsSpan().SequenceEqual(bytes))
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
            if (File.Exists(full))
            {
                // Saving is a replacement of THIS project, never a migration
                // or a rewrite of an unreadable file. Preserve exactly one
                // last-known-good copy using Windows' atomic File.Replace.
                var previous = await OpenDefinitionAsync(full, ct);
                if (previous.Id != project.Id)
                    throw new ProjectDataException("PROJECT_ID_CHANGED",
                        "目标路径已有另一个 ECU 工程，禁止覆盖。");
                // Retain exactly one recoverable manifest inside the SAME
                // internal history directory used by engineering assets.
                var recovery = ProjectStorageLayout.ManifestRecoveryPath(
                    dir, Path.GetFileName(full));
                Directory.CreateDirectory(Path.GetDirectoryName(recovery)!);
                File.Replace(temporary, full, recovery);
            }
            else
            {
                File.Move(temporary, full);
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static async Task<ProjectDefinition> OpenDefinitionAsync(string path, CancellationToken ct = default)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var bytes = await File.ReadAllBytesAsync(full, ct);
            if (bytes.Length > 16 * 1024 * 1024)
                throw new ProjectDataException("PROJECT_TOO_LARGE", "工程文件超出允许大小。");
            var stored = JsonSerializer.Deserialize<StoredProject>(bytes, Json)
                ?? throw new ProjectDataException("PROJECT_CORRUPT", "Project JSON is null.");
            if (stored.SchemaVersion != ProjectDefinition.CurrentSchema)
                throw new ProjectDataException("PROJECT_VERSION", "Unsupported project format version.");
            if (!ProjectId.TryParse(stored.Id, out var id) || stored.Assets is null || stored.Dependencies is null)
                throw new ProjectDataException("PROJECT_CORRUPT", "Invalid project identifier or collections.");
            var assets = stored.Assets.Select(a =>
            {
                if (a is null || !AssetId.TryParse(a.Id, out var assetId)) throw new ProjectDataException("PROJECT_CORRUPT", "Invalid asset id.");
                ProjectPathPolicy.Normalize(Path.GetDirectoryName(full)!, a.RelativePath);
                return new AssetEntry(assetId, a.Revision, a.Kind, a.Name, a.RelativePath, a.Sha256);
            }).ToImmutableArray();
            var dependencies = stored.Dependencies.Select(d =>
            {
                if (d is null || !AssetId.TryParse(d.From, out var from) || !AssetId.TryParse(d.To, out var to))
                    throw new ProjectDataException("PROJECT_CORRUPT", "Invalid dependency identifier.");
                return new AssetDependency(from, to, d.RequiredRevision, d.Purpose);
            }).ToImmutableArray();
            return new ProjectDefinition(id, stored.SchemaVersion, stored.Revision, stored.Name, assets, dependencies,
                stored.EcuModelCode, stored.BarcodeExpectation, stored.CustomerCode).Validate();
        }
        catch (JsonException e) { throw new ProjectDataException("PROJECT_CORRUPT", "工程入口文件内容无法解析：" + e.Message); }
    }
    public async ValueTask<OperationResult<ProjectSnapshot>> OpenAsync(string path, CancellationToken ct)
    {
        try
        {
            var definition = await OpenDefinitionAsync(path, ct);
            var fingerprint = RevisionFingerprint.FromBytes(await File.ReadAllBytesAsync(path, ct));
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

            var bytes = await File.ReadAllBytesAsync(path, ct);
            var fingerprint = RevisionFingerprint.FromBytes(bytes);
            if (!fingerprint.Matches(request.ExpectedOnDisk))
                return OperationResult<SaveReceipt>.Rejected("PROJECT_CONFLICT",
                    "ECU 工程已在磁盘上发生变化，请重新打开工程。");

            var stored = await OpenDefinitionAsync(path, ct);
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
            var after = await File.ReadAllBytesAsync(path, ct);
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
