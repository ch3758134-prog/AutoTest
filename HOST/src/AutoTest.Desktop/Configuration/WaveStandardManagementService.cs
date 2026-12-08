using System.IO;
using System.Text;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Configuration;

/// <summary>
/// Manage the current ECU project's standard-wave INDEX, never its original
/// capture/evidence files. A TEST uses the stable group ID and a saved WAVE
/// profile pins the exact reference asset. Replacing/removing either while
/// referenced would silently change an approved production test.
/// </summary>
public static class WaveStandardManagementService
{
    private static (OpenProjectContext Project, WaveReferenceCatalog Catalog,
        WaveStandardGroup Current) Locate(ProjectWorkspaceService workspace,
        WaveStandardGroup selection)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(selection);
        var project = workspace.Current ??
            throw new InvalidOperationException("请先打开 ECU 工程。");
        var catalog = new WaveReferenceCatalog(
            ProjectWavePaths.References(project.RootDirectory));
        var key = WaveReferenceCatalog.Identity(selection);
        var current = catalog.ListStandards().SingleOrDefault(group =>
            WaveReferenceCatalog.Identity(group) == key) ??
            throw new InvalidDataException("标准已被修改或删除，请刷新后重试。");
        if (!current.Channels.Select(x => x.Reference).SequenceEqual(
                selection.Channels.Select(x => x.Reference)))
            throw new InvalidDataException("标准资源已经变化，请刷新列表后重新操作。");
        // Verify the catalog's SHA-pinned physical reference assets before
        // modifying any index entry. Never manage a corrupt or stale asset.
        foreach (var channel in current.Channels)
        {
            var stored = catalog.Load(channel.Reference);
            if (stored.Series.Signal != channel.Signal)
                throw new InvalidDataException(
                    "标准索引与物理波形信号不一致，请检查工程资源。");
        }
        return (project, catalog, current);
    }

    private static async Task CheckUsageAsync(OpenProjectContext project,
        WaveStandardGroup group, bool disallowTestUsage, CancellationToken ct)
    {
        var key = WaveReferenceCatalog.Identity(group);
        var referenceIds = group.Channels.Select(x =>
            x.Reference.Asset.Id.Value).ToHashSet();
        foreach (var asset in project.Definition.Assets)
        {
            ct.ThrowIfCancellationRequested();
            if (asset.Kind is not (
                ProjectWorkspaceService.TestProgramKind or
                ProjectWorkspaceService.PublicFlowKind or
                ProjectWorkspaceService.WaveSettingsKind))
                continue;
            var bytes = await AutomaticTestResourceContract.ReadPinnedAsync(
                project, asset, ct).ConfigureAwait(false);
            if (asset.Kind == ProjectWorkspaceService.WaveSettingsKind)
            {
                var settings = (WaveSettingsDocument)ProjectConfigurationCodec.Decode(
                    asset.Kind, bytes);
                if (settings.ApprovedReferenceAssetId is { } id &&
                    referenceIds.Contains(id))
                    throw new InvalidDataException("标准已被波形判定配置“" +
                        asset.Name + "”引用；请先解除或更新该配置。");
            }
            else if (disallowTestUsage)
            {
                var steps = asset.Kind == ProjectWorkspaceService.TestProgramKind
                    ? TestDocumentCodec.Deserialize(
                        new UTF8Encoding(false, true).GetString(bytes)).Walk()
                    : PublicFlowCodec.Deserialize(
                        new UTF8Encoding(false, true).GetString(bytes)).Walk();
                if (steps.Any(step => step.Type == "WaveCheck" &&
                    Guid.TryParse(step.Properties.GetValueOrDefault("standardId", ""),
                        out var selectedKey) && selectedKey == key))
                    throw new InvalidDataException("标准已被测试资源“" + asset.Name +
                        "”中的波形判定步骤引用；请先改绑对应 TEST 步骤。");
            }
        }
    }

    public static async Task<WaveStandardGroup> RenameAsync(
        ProjectWorkspaceService workspace, WaveStandardGroup selection,
        string name, CancellationToken ct = default)
    {
        var (project, catalog, current) = Locate(workspace, selection);
        // A frozen WAVE profile stores a reviewed ReferenceName. Its display
        // metadata cannot be changed independently of its approved criteria.
        await CheckUsageAsync(project, current, disallowTestUsage: false, ct);
        ct.ThrowIfCancellationRequested();
        return catalog.RenameStandard(WaveReferenceCatalog.Identity(current), name);
    }

    public static async Task RemoveAsync(ProjectWorkspaceService workspace,
        WaveStandardGroup selection, CancellationToken ct = default)
    {
        var (project, catalog, current) = Locate(workspace, selection);
        await CheckUsageAsync(project, current, disallowTestUsage: true, ct);
        ct.ThrowIfCancellationRequested();
        catalog.RemoveStandard(WaveReferenceCatalog.Identity(current));
    }

    public static async Task<WaveStandardGroup> ReplaceAsync(
        ProjectWorkspaceService workspace, WaveStandardGroup selection,
        IReadOnlyList<WaveSeries> sources, CancellationToken ct = default)
    {
        var (project, catalog, current) = Locate(workspace, selection);
        await CheckUsageAsync(project, current, disallowTestUsage: true, ct);
        if (sources.Count != current.Channels.Count)
            throw new InvalidDataException("替换记录的信号路数不同。");
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            if (source.Origin.Source is not (
                AutoTest.Contracts.TimeSource.HostArrival or
                AutoTest.Contracts.TimeSource.DeviceSample))
                throw new InvalidDataException("只能使用真实 ECU 采集替换标准。");
            await ProjectDbcSignalCompatibility.VerifyAsync(
                project, source.Signal, ct);
        }
        ct.ThrowIfCancellationRequested();
        return catalog.ReplaceStandard(
            WaveReferenceCatalog.Identity(current), sources);
    }
}
