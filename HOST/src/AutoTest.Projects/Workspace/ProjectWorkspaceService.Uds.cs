using System.Security.Cryptography;
using AutoTest.Core;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Specialists.Uds.Workbench;

namespace AutoTest.Desktop.Projects;

public sealed record UdsProjectEditorSession(
    ProjectId ProjectId, string ManifestPath, AssetId AssetId, int AssetRevision,
    string AssetName, string FilePath, string FileSha256, UdsToolDocument Document);

public sealed partial class ProjectWorkspaceService
{
    // Adoption copies a validated document into the project. Subsequent edits
    // to the source file do not change this asset or its identity.
    public Task<AssetEntry> AdoptUdsAsync(string name, UdsToolDocument document,
        CancellationToken ct = default) =>
        AddAssetAsync(UdsKind, name, ".uds.json", UdsToolDocumentStore.Encode(document), ct);

    public async Task<UdsProjectEditorSession> OpenUdsAsync(
        AssetId id, CancellationToken ct = default)
    {
        var current = Current ?? throw new InvalidOperationException("请先打开工程。");
        var asset = current.Definition.Assets.SingleOrDefault(a => a.Id == id && a.Kind == UdsKind)
            ?? throw new ProjectDataException("UDS_ASSET_MISSING", "工程诊断资源不存在。");
        var path = ProjectPathPolicy.Normalize(current.RootDirectory, asset.RelativePath);
        var bytes = await BoundedProjectFileReader.ReadAsync(path,
            BoundedProjectFileReader.MaximumForKind(UdsKind), ct);
        var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        VerifyEditorAssetReceipt(asset, sha);
        return new(current.Definition.Id, current.ManifestPath, asset.Id, asset.Revision,
            asset.Name, path, sha, UdsToolDocumentStore.Decode(bytes));
    }

    public async Task<UdsProjectEditorSession> SaveUdsAsync(
        UdsProjectEditorSession opened, UdsToolDocument document, CancellationToken ct = default)
    {
        var bytes = UdsToolDocumentStore.Encode(document);
        await _writeLock.WaitAsync(ct);
        try
        {
            var current = Current ?? throw new InvalidOperationException("工程已关闭。");
            if (current.Definition.Id != opened.ProjectId ||
                !current.ManifestPath.Equals(opened.ManifestPath, StringComparison.OrdinalIgnoreCase))
                throw new ProjectDataException("UDS_PROJECT_CHANGED", "工程已切换。");
            var asset = current.Definition.Assets.SingleOrDefault(a => a.Id == opened.AssetId && a.Kind == UdsKind)
                ?? throw new ProjectDataException("UDS_ASSET_MISSING", "工程诊断资源已移除。");
            RequireCurrentEditorAsset(current, asset, opened.AssetRevision, opened.FileSha256, opened.FilePath);
            var next = await SaveEditedResourceAsync(current, asset, bytes, opened.FileSha256, ct);
            var updated = next.Definition.Assets.Single(a => a.Id == asset.Id);
            var path = ProjectPathPolicy.Normalize(next.RootDirectory, updated.RelativePath);
            // SaveEditedResourceAsync verifies the original manifest and file
            // even for an unchanged save. Decode the exact validated bytes.
            var result = new UdsProjectEditorSession(next.Definition.Id, next.ManifestPath,
                updated.Id, updated.Revision, updated.Name, path, updated.Sha256,
                UdsToolDocumentStore.Decode(bytes));
            Current = next;
            NotifyCurrentChanged();
            return result;
        }
        finally { _writeLock.Release(); }
    }
}
