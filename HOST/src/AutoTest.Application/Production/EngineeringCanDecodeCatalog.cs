using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// Specialist CAN-monitor DBC reader. No TEST case, ordered test project or
/// step-selection catalog participates in CAN observation. The resulting
/// runtime mapping is solely the existing DBC decoder adapter contract.
/// </summary>
public sealed record EngineeringCanSignalDisplay(string MappingName,
    string Name, string RawName, string Unit);

public sealed record EngineeringCanMessageDisplay(uint CanId, bool Extended,
    string Title, string Detail,
    IReadOnlyList<EngineeringCanSignalDisplay> Signals);

public sealed record EngineeringCanCatalog(
    IReadOnlyList<TestTargetMapping> Mappings,
    IReadOnlyList<EngineeringCanMessageDisplay> Messages);

public static class EngineeringCanDecodeCatalog
{
    /// <summary>Reject a delayed callback from an earlier DBC revision even
    /// when the new catalog happens to reuse the same display mapping name.</summary>
    public static bool MatchesObservation(TestTargetMapping mapping, TestSignalResult result)
    {
        var signal = result.Observation?.Signal;
        return signal is not null && mapping.Kind == TestTargetKind.Signal &&
            signal.DbcAsset.Id == mapping.Asset &&
            signal.DbcAsset.Revision.Value == mapping.AssetRevision &&
            string.Equals(signal.DbcAsset.Fingerprint.Sha256, mapping.AssetSha256,
                StringComparison.OrdinalIgnoreCase) &&
            signal.Role == mapping.Role && signal.FrameId == mapping.CanId &&
            string.Equals(signal.SignalName, mapping.SignalName, StringComparison.Ordinal);
    }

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

    // A single verified DBC read supplies both the real decoder mappings
    // and the monitor's ID-first, bilingual frame/signal presentation.
    // No second decoder, TEST document or mutable user alias is introduced.
    public static async Task<EngineeringCanCatalog> LoadCatalogAsync(
        ProjectWorkspaceService workspace, CancellationToken ct = default)
    {
        var current = workspace.Current ??
            throw new InvalidOperationException("请先打开 ECU 工程。");
        var mapped = new List<TestTargetMapping>();
        var displayed = new List<EngineeringCanMessageDisplay>();
        foreach (var asset in current.Definition.Assets.Where(a =>
            a.Kind == ProjectWorkspaceService.DbcKind))
        {
            ct.ThrowIfCancellationRequested();
            // The monitor and TEST freeze the exact same bounded, SHA-pinned
            // DBC resource; no separate unbounded reader or revision cache.
            var bytes = await AutomaticTestResourceContract.ReadPinnedAsync(
                current, asset, ct);
            var source = DbcSource.Load(bytes);
            var dbc = source.Parse(asset.Name);
            var aliases = DbcDisplayNames.Parse(source.Text);
            foreach (var message in dbc.Messages)
            {
                var name = DbcPresentation.MessageName(message, aliases);
                var signals = new List<EngineeringCanSignalDisplay>();
                foreach (var signal in message.Signals)
                {
                    var mappingName = asset.Name + "." + message.Name + "." + signal.Name;
                    mapped.Add(new TestTargetMapping(
                        mappingName, TestTargetKind.Signal, asset.Id, asset.Revision,
                        asset.Sha256, BusRole.DutCan, message.ArbitrationId,
                        message.IsExtended, signal.Name, signal.Unit));
                    signals.Add(new EngineeringCanSignalDisplay(mappingName,
                        DbcPresentation.SignalName(message, signal, aliases),
                        signal.Name, signal.Unit));
                }
                displayed.Add(new EngineeringCanMessageDisplay(
                    message.ArbitrationId, message.IsExtended,
                    DbcPresentation.FrameTitle(message.ArbitrationId, name),
                    DbcPresentation.FrameDetail(message.IsExtended,
                        message.Dlc, message.Name, name), signals));
            }
        }
        if (workspace.Current?.Definition.Id != current.Definition.Id ||
            !string.Equals(workspace.Current?.ManifestPath,
                current.ManifestPath, StringComparison.OrdinalIgnoreCase) ||
            workspace.Current?.ManifestSha256 != current.ManifestSha256)
            throw new ProjectDataException("MONITOR_PROJECT_CHANGED",
                "CAN 监视加载 DBC 期间工程资源已变化。");
        return new EngineeringCanCatalog(mapped, displayed);
    }

    // Preserve existing projection contract for non-visual consumers.
    public static async Task<IReadOnlyList<TestTargetMapping>> LoadAsync(
        ProjectWorkspaceService workspace, CancellationToken ct = default) =>
        (await LoadCatalogAsync(workspace, ct)).Mappings;
}
