using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// Specialist CAN-monitor DBC reader. No TEST case, ordered test project or
/// step-selection catalog participates in CAN observation. The resulting
/// runtime mapping is solely the existing DBC decoder adapter contract.
/// </summary>
public static class EngineeringCanDecodeCatalog
{
    /// <summary>Only a different DBC revision or project changes a live
    /// CAN decoder. A TEST case save is never a decoder reset.</summary>
    public static string Fingerprint(OpenProjectContext? project)
    {
        if (project is null) return "";
        return project.Definition.Id.Value + "|" + project.ManifestPath + "|" +
            string.Join("|", project.Definition.Assets
                .Where(a => a.Kind == ProjectWorkspaceService.DbcKind)
                .OrderBy(a => a.Id.Value)
                .Select(a => a.Id.Value + ":" + a.Revision + ":" + a.Sha256));
    }

    public static async Task<IReadOnlyList<TestTargetMapping>> LoadAsync(
        ProjectWorkspaceService workspace, CancellationToken ct = default)
    {
        var current = workspace.Current ??
            throw new InvalidOperationException("请先打开 ECU 工程。");
        var mapped = new List<TestTargetMapping>();
        foreach (var asset in current.Definition.Assets.Where(a =>
            a.Kind == ProjectWorkspaceService.DbcKind))
        {
            ct.ThrowIfCancellationRequested();
            var path = ProjectPathPolicy.Normalize(current.RootDirectory, asset.RelativePath);
            var bytes = await File.ReadAllBytesAsync(path, ct);
            if (!asset.VerifyHash(bytes))
                throw new ProjectDataException("MONITOR_DBC_CHANGED",
                    "CAN 监视 DBC 文件内容与当前工程资源记录不一致。");
            var dbc = DbcSource.Load(bytes).Parse(asset.Name);
            foreach (var message in dbc.Messages)
                foreach (var signal in message.Signals)
                    mapped.Add(new TestTargetMapping(
                        asset.Name + "." + message.Name + "." + signal.Name,
                        TestTargetKind.Signal, asset.Id, asset.Revision, asset.Sha256,
                        BusRole.DutCan, message.ArbitrationId, message.IsExtended,
                        signal.Name, signal.Unit));
        }
        if (workspace.Current?.Definition.Id != current.Definition.Id ||
            !string.Equals(workspace.Current?.ManifestPath,
                current.ManifestPath, StringComparison.OrdinalIgnoreCase) ||
            workspace.Current?.ManifestSha256 != current.ManifestSha256)
            throw new ProjectDataException("MONITOR_PROJECT_CHANGED",
                "CAN 监视加载 DBC 期间工程资源已变化。");
        return mapped;
    }
}
