using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using AutoTest.Core;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

public sealed partial class ProjectWorkspaceService
{
    // TEST DBC references use the project's current definition. Other resource
    // kinds retain their independent acquisition and approval semantics.
    internal static TestDocument BindCurrentRunResources(TestDocument document, OpenProjectContext? project)
    {
        if (project is null) return document;
        var required = TestRunStepScope.RequiredMappings(document).Select(m => m.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return document with
        {
            Mappings = document.Mappings.Select(mapping =>
            {
                if (!required.Contains(mapping.Name)) return mapping;
                if (mapping.Kind is TestTargetKind.Signal or TestTargetKind.CanMessage)
                    return mapping.ForCurrentProjectDbc();
                if (mapping.Asset.Value == Guid.Empty) return mapping;
                var asset = project.Definition.Assets.SingleOrDefault(a => a.Id == mapping.Asset);
                return asset is null ? mapping : mapping with
                { AssetRevision = asset.Revision, AssetSha256 = asset.Sha256 };
            }).ToImmutableArray()
        };
    }

    /// <summary>
    /// The asset's SHA is not a complete editing-session version: another
    /// user may save a new revision and then restore the original bytes, or
    /// rename/move an asset without changing its content.
    /// </summary>
    private static void RequireCurrentEditorAsset(
        OpenProjectContext project, AssetEntry asset, int expectedRevision,
        string expectedSha256, string expectedPath)
    {
        var actualPath = ProjectPathPolicy.Normalize(
            project.RootDirectory, asset.RelativePath);
        if (asset.Revision != expectedRevision ||
            !string.Equals(asset.Sha256, expectedSha256,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actualPath, Path.GetFullPath(expectedPath),
                StringComparison.OrdinalIgnoreCase))
            throw new ProjectDataException("EDITOR_SESSION_STALE",
                "资源已经更新或移动，请重新打开编辑器再保存。");
    }

    /// <summary>
    /// An unchanged document is still an editor SAVE request. It must not
    /// report success after a project switch, a newer asset revision, an
    /// external manifest replacement or a file change on disk.
    /// This path performs no writes and shares the active writer's lock.
    /// </summary>
    private async Task VerifyUnchangedEditorSessionAsync(
        ProjectId projectId, string manifestPath, AssetId assetId,
        int revision, string savedSha256, string expectedPath, CancellationToken ct,
        Action<ProjectDefinition>? validateReferences = null)
    {
        await _writeLock.WaitAsync(ct);
        try
        {
            var current = Current ??
                throw new InvalidOperationException("当前 ECU 工程已经关闭。");
            if (current.Definition.Id != projectId ||
                !string.Equals(current.ManifestPath, manifestPath,
                    StringComparison.OrdinalIgnoreCase))
                throw new ProjectDataException("EDITOR_PROJECT_CHANGED",
                    "工程已经切换，请重新打开对应资源。");
            await EnsureManifestUnchangedAsync(current, ct).ConfigureAwait(false);
            var asset = current.Definition.Assets.SingleOrDefault(
                a => a.Id == assetId);
            if (asset is null)
                throw new ProjectDataException("EDITOR_SESSION_STALE",
                    "该资源已从当前工程移除，请重新打开编辑器。");
            RequireCurrentEditorAsset(current, asset, revision,
                savedSha256, expectedPath);
            var path = ProjectPathPolicy.Normalize(current.RootDirectory,
                asset.RelativePath);
            var actual = await HashFileAsync(path, ct).ConfigureAwait(false);
            VerifyEditorAssetReceipt(asset, actual);
            validateReferences?.Invoke(current.Definition);
        }
        finally { _writeLock.Release(); }
    }

    // Save one edited file, not a recursive rewrite of the project.
    // The editor's observed content is used only to prevent lost updates.
    private static async Task<OpenProjectContext> SaveEditedResourceAsync(
        OpenProjectContext current, AssetEntry source, byte[] replacement,
        string expectedFileHash, CancellationToken ct)
    {
        // A successful edit must remain reopenable by the same ECU project's
        // formal resource admission and physical execution readers.
        BoundedProjectFileReader.RequireStorable(source.Kind, replacement.LongLength);
        await EnsureManifestUnchangedAsync(current, ct).ConfigureAwait(false);
        var path = ProjectPathPolicy.Normalize(current.RootDirectory, source.RelativePath);
        var actual = await HashFileAsync(path, ct).ConfigureAwait(false);
        if (!actual.Equals(expectedFileHash, StringComparison.OrdinalIgnoreCase))
            throw new ProjectDataException("FILE_CHANGED", "文件在编辑期间被其他操作修改，请重新打开：" + source.Name);
        // A caller's edit-session fingerprint is not an authorization to
        // replace arbitrary bytes. The manifest is the single authority for
        // every resource save, including programmatically supplied sessions.
        VerifyEditorAssetReceipt(source, actual);
        var hash = Convert.ToHexString(SHA256.HashData(replacement)).ToLowerInvariant();
        if (actual.Equals(hash, StringComparison.OrdinalIgnoreCase)) return current;
        var updated = source with { Revision = checked(source.Revision + 1), Sha256 = hash };
        var next = (current.Definition with
        {
            Assets = current.Definition.Assets.Select(a => a.Id == source.Id ? updated : a).ToImmutableArray()
        }).WithRevision().Validate();
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
        var replaced = false;
        var committed = false;
        try
        {
            await File.WriteAllBytesAsync(temporary, replacement, ct).ConfigureAwait(false);
            await EnsureManifestUnchangedAsync(current, ct).ConfigureAwait(false);
            if (!(await HashFileAsync(path, ct).ConfigureAwait(false)).Equals(actual, StringComparison.OrdinalIgnoreCase))
                throw new IOException("保存前文件发生变化：" + source.Name);
            // A normal edit is not version control. TEST, FLOW and other
            // resources retain only the transaction backup until commit.
            // One old DBC is retained only when a saved reference waveform
            // actually names that exact decoder source and needs to compare
            // its signal semantics after a DBC edit.
            if (source.Kind == DbcKind)
            {
                var catalog = new AutoTest.Specialists.Wave.WaveReferenceCatalog(
                    ProjectWavePaths.References(current.RootDirectory));
                var requiredByStandard = catalog.List().Any(reference =>
                    reference.Signal.DbcAsset.Id == source.Id &&
                    reference.Signal.DbcAsset.Revision.Value == source.Revision &&
                    string.Equals(reference.Signal.DbcAsset.Fingerprint.Sha256,
                        source.Sha256, StringComparison.OrdinalIgnoreCase));
                if (requiredByStandard)
                    await ProjectResourceRevisionArchive.PreserveCurrentAsync(
                        current.RootDirectory, source, path, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            File.Replace(temporary, path, backup);
            replaced = true;
            await ProjectRepository.SaveDefinitionAsync(next, current.ManifestPath,
                    ct, expectedManifestSha256: current.ManifestSha256).ConfigureAwait(false);
            committed = true;
            return new OpenProjectContext(next, current.ManifestPath,
                await HashFileAsync(current.ManifestPath, CancellationToken.None).ConfigureAwait(false));
        }
        catch
        {
            if (replaced && !committed && File.Exists(backup) && File.Exists(path))
            {
                // The original commit may have failed because another process
                // advanced the manifest. Restore the prior asset only when the
                // latest readable manifest STILL references those prior bytes;
                // otherwise a stale rollback could destroy the other writer's
                // newly committed file. Keep the backup for explicit recovery.
                try
                {
                    var observed = await HashFileAsync(
                        path, CancellationToken.None).ConfigureAwait(false);
                    if (string.Equals(observed, hash, StringComparison.OrdinalIgnoreCase))
                    {
                        var latest = await ProjectRepository.OpenDefinitionAsync(
                            current.ManifestPath, CancellationToken.None).ConfigureAwait(false);
                        var pinned = latest.Assets.SingleOrDefault(a => a.Id == source.Id);
                        if (pinned is not null && pinned.Kind == source.Kind &&
                            pinned.Revision == source.Revision &&
                            string.Equals(pinned.RelativePath, source.RelativePath,
                                StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(pinned.Sha256, source.Sha256,
                                StringComparison.OrdinalIgnoreCase))
                            File.Replace(backup, path, null);
                    }
                }
                catch (Exception recoveryError) when (
                    recoveryError is IOException or UnauthorizedAccessException or
                    InvalidDataException or ProjectDataException)
                {
                    // The original failed save is authoritative. Never guess
                    // another process's manifest or erase the recovery backup.
                }
            }
            throw;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (committed && File.Exists(backup))
            {
                try { File.Delete(backup); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
