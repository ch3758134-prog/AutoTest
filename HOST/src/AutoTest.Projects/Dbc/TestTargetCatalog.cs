using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.ControllerConfig;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Dbc.Editing;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;
using AutoTest.Specialists.Uds.Workbench;

namespace AutoTest.Desktop.Testing;

public sealed record MappingChoice(string Label, TestTargetMapping Mapping, DbcMessage? Message = null,
    DbcDisplayNames? DisplayNames = null, IReadOnlyDictionary<long, string>? ValueLabels = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<long, string>>? MessageValueLabels = null,
    WaveSettingsDocument? WaveSettings = null, string? WaveProjectRoot = null)
{
    public override string ToString() => Label;
}

/// <summary>
/// Enumerate operations from the DBC and resources currently in the project.
/// DBC choices provide live definitions; TEST persists only semantic identity.
/// </summary>
public static class TestTargetCatalog
{
    /// <summary>
    /// Only the saved WAVE comparison resources. The TEST wave selector must
    /// never disappear because an unrelated DBC/controller catalog fails to
    /// parse or because its cached revision predates reference publication.
    /// </summary>
    public static async Task<IReadOnlyList<MappingChoice>> LoadWaveProfilesAsync(
        ProjectWorkspaceService workspace, CancellationToken ct = default)
    {
        var context = workspace.Current ??
            throw new InvalidOperationException("请先打开 ECU 工程。");
        var choices = new List<MappingChoice>();
        foreach (var asset in context.Definition.Assets.Where(a =>
            a.Kind == ProjectWorkspaceService.WaveSettingsKind))
        {
            ct.ThrowIfCancellationRequested();
            var path = ProjectPathPolicy.Normalize(context.RootDirectory, asset.RelativePath);
            var bytes = await BoundedProjectFileReader.ReadAsync(
                path, BoundedProjectFileReader.MaximumForKind(asset.Kind), ct)
                .ConfigureAwait(false);
            if (!asset.VerifyHash(bytes))
                throw new ProjectDataException("WAVE_PROFILE_CHANGED",
                    "工程波形判定配置已被外部修改：" + asset.Name);
            var config = (WaveSettingsDocument)ProjectConfigurationCodec.Decode(
                asset.Kind, bytes);
            choices.Add(new MappingChoice(
                "波形判定 / " + asset.Name +
                (config.IsComparisonReviewCurrent ? "" : " · 判据尚未确认") +
                (string.IsNullOrWhiteSpace(config.SignalName) ? "" :
                    " · " + config.SignalName),
                new TestTargetMapping(asset.Name, TestTargetKind.WaveProfile,
                    asset.Id, asset.Revision, asset.Sha256),
                WaveSettings: config, WaveProjectRoot: context.RootDirectory));
        }
        var current = workspace.Current;
        if (current is null || current.ManifestPath != context.ManifestPath ||
            current.ManifestSha256 != context.ManifestSha256)
            throw new ProjectDataException("PROJECT_CHANGED",
                "读取波形判定标准期间工程资源已变化，请刷新列表。");
        return choices;
    }

    public static async Task<IReadOnlyList<MappingChoice>> LoadAsync(
        ProjectWorkspaceService workspace, CancellationToken ct = default,
        bool includeAllDbcSignals = false)
    {
        var context = workspace.Current ?? throw new InvalidOperationException("工程未打开。");
        return await Task.Run(async () =>
        {
            var choices = new List<MappingChoice>
            {
                new("台架 / IGN", new TestTargetMapping("IGN", TestTargetKind.Ignition,
                    default, 0, ""))
            };
            foreach (var asset in context.Definition.Assets)
            {
                if (asset.Kind is not (ProjectWorkspaceService.DbcKind or
                    ProjectWorkspaceService.ControllerKind or
                    ProjectWorkspaceService.WaveSettingsKind or ProjectWorkspaceService.UdsKind)) continue;
                if (includeAllDbcSignals && asset.Kind != ProjectWorkspaceService.DbcKind)
                    continue;
                ct.ThrowIfCancellationRequested();
                var path = ProjectPathPolicy.Normalize(context.RootDirectory, asset.RelativePath);
                var bytes = await BoundedProjectFileReader.ReadAsync(
                    path, BoundedProjectFileReader.MaximumForKind(asset.Kind), ct)
                    .ConfigureAwait(false);
                if (!asset.VerifyHash(bytes))
                    throw new ProjectDataException("MAPPING_ASSET_CHANGED", asset.Name);
                if (asset.Kind == ProjectWorkspaceService.DbcKind)
                {
                    var source = DbcSource.Load(bytes);
                    // Present all messages for operator repair/selection, even when an
                    // imported DBC has overlapping fields. Real decode/encode paths
                    // continue to use the STRICT parser and reject it before any run.
                    var dbc = DbcParserAdapter.Parse(source.Text, asset.Name,
                        allowSignalOverlaps: true);
                    var displayNames = DbcDisplayNames.Parse(source.Text);
                    // Existing DBC VAL_ definitions are the only authoritative
                    // source of symbolic states such as 驻车=2.
                    var valueTables = DbcWorkbenchDocument.Import(asset.Name, source.Text).ValueTables;
                    foreach (var msg in dbc.Messages)
                    {
                        var frameId = msg.ArbitrationId;
                        var msgAlias = asset.Name + "." + msg.Name;
                        var messageSummary = displayNames.MessageSummary(msg.Id);
                        choices.Add(new MappingChoice("CAN 报文 / " +
                            displayNames.MessageLabel(msg) + " · " + asset.Name +
                            " [0x" + frameId.ToString("X") + "]" +
                            (messageSummary.Length == 0 ? "" : " — " +
                             (messageSummary.Length > 48 ? messageSummary[..48] + "…" : messageSummary)),
                            new TestTargetMapping(
                                msgAlias, TestTargetKind.CanMessage, asset.Id,
                                asset.Revision, asset.Sha256, BusRole.DutCan,
                                frameId, msg.IsExtended), msg, displayNames, null,
                            valueTables.Where(x => x.MessageId == msg.Id).ToDictionary(
                                x => x.SignalName, x => (IReadOnlyDictionary<long, string>)x.Labels,
                                StringComparer.Ordinal)));
                        foreach (var signal in msg.Signals)
                        {
                            var alias = msgAlias + "." + signal.Name;
                            choices.Add(new MappingChoice("信号 / " +
                                displayNames.MessageLabel(msg) + " / " +
                                displayNames.SignalLabel(msg, signal) +
                                (signal.Unit.Length == 0 ? "" : " (" + signal.Unit + ")") +
                                (string.IsNullOrWhiteSpace(displayNames.SignalSummary(msg.Id, signal.Name))
                                    ? "" : " — " + displayNames.SignalSummary(msg.Id, signal.Name)),
                                new TestTargetMapping(alias, TestTargetKind.Signal, asset.Id,
                                    asset.Revision, asset.Sha256, BusRole.DutCan,
                                    frameId, msg.IsExtended, signal.Name, signal.Unit), msg, displayNames,
                                valueTables.FirstOrDefault(x =>
                                    x.MessageId == msg.Id && x.SignalName == signal.Name)?.Labels));
                        }
                    }
                }
                else if (asset.Kind == ProjectWorkspaceService.UdsKind)
                {
                    var uds = UdsToolDocumentStore.Decode(bytes);
                    foreach (var service in uds.Services)
                    {
                        var request = UdsHex.Parse(service.RequestHex);
                        // Security and programming require their dedicated tools.
                        if (request[0] is 0x27 or 0x34 or 0x35 or 0x36 or 0x37 or 0x38 or 0x3D)
                            continue;
                        var name = asset.Name + " / " + service.Name;
                        if (name.Length > 128) continue;
                        choices.Add(new MappingChoice("UDS / " + name + " · r" + asset.Revision,
                            new TestTargetMapping(name, TestTargetKind.UdsPreset, asset.Id,
                                asset.Revision, asset.Sha256, OperationName: service.Name)));
                    }
                }
                else if (asset.Kind == ProjectWorkspaceService.WaveSettingsKind)
                {
                    var analysis = (WaveSettingsDocument)ProjectConfigurationCodec.Decode(asset.Kind, bytes);
                    choices.Add(new MappingChoice("波形判定 / " + asset.Name +
                        (analysis.IsComparisonReviewCurrent ? " · 可用于 TEST" :
                        " · 待配置判据") +
                        (string.IsNullOrWhiteSpace(analysis.SignalName) ? "" :
                        " · " + analysis.SignalName),
                        new TestTargetMapping(asset.Name, TestTargetKind.WaveProfile,
                            asset.Id, asset.Revision, asset.Sha256),
                        WaveSettings: analysis, WaveProjectRoot: context.RootDirectory));
                }
                else
                {
                    var profile = ControllerRepository.Decode(bytes);
                    foreach (var controller in profile.Controllers)
                        foreach (var state in controller.States)
                        {
                            var alias = controller.Name + "." + state.Name;
                            choices.Add(new MappingChoice("按键 / " + alias,
                                new TestTargetMapping(alias, TestTargetKind.Button, asset.Id,
                                    asset.Revision, asset.Sha256, ControllerId: controller.Id,
                                    StateId: state.Id)));
                        }
                }
            }
            var latest = workspace.Current;
            if (latest is null || latest.ManifestPath != context.ManifestPath ||
                latest.ManifestSha256 != context.ManifestSha256)
                throw new ProjectDataException("PROJECT_CHANGED",
                    "加载测试对象期间 ECU 工程或资源修订发生变化。");
            return (IReadOnlyList<MappingChoice>)choices;
        }, ct);
    }
}
