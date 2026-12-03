using System.IO;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Resources;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Configuration;

/// <summary>
/// Explicit authoring of a verified physical capture as an engineering
/// standard AND a set of per-signal, revision-pinned TEST comparison profiles.
/// It does not operate the ECU, does not fabricate data, and never automatically
/// blesses the latest recording: invoked only by the operator's save action.
/// </summary>
public static class WaveStandardAuthoringService
{
    public sealed record Published(WaveStandardGroup Standard,
        IReadOnlyList<string> TestProfiles);

    public static string ProfileName(string standardName, SignalRef signal, int position)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var prefix = string.Concat((standardName.Trim() + " · " + signal.SignalName)
            .Where(c => !invalid.Contains(c) && !char.IsControl(c))).Trim().TrimEnd('.');
        if (prefix.Length > 76) prefix = prefix[..76].TrimEnd();
        if (prefix.Length == 0) throw new ArgumentException("标准名称无法形成合法的工程资源名。");
        // A signal name alone is not a stable identity: message ID and index
        // distinguish same-named signals in different DBC messages.
        return prefix + " · " + signal.FrameId.ToString("X") + "-" +
            position.ToString("D2");
    }

    public static async Task<Published> SaveAndBindAsync(
        ProjectWorkspaceService workspace, string standardName,
        IReadOnlyList<WaveSeries> recorded, WaveComparisonConfig comparison,
        CancellationToken ct = default)
    {
        var project = workspace.Current ??
            throw new InvalidOperationException("请先打开当前 ECU 工程。");
        if (string.IsNullOrWhiteSpace(standardName) ||
            standardName != standardName.Trim() || standardName.Length > 80)
            throw new ArgumentException("标准名称应为 1～80 个字符，不能首尾留空。");
        if (recorded is null || recorded.Count is < 1 or > 12)
            throw new InvalidDataException("必须选择同一次真实采集的 1～12 路有效波形。");
        if (comparison.ValidateThresholds() is { } ruleError)
            throw new InvalidDataException("波形整体比较参数无效：" + ruleError);

        var dbc = project.Definition.Assets
            .Where(a => a.Kind == ProjectWorkspaceService.DbcKind).ToArray();
        if (dbc.Length != 1)
            throw new InvalidDataException("当前工程必须绑定唯一 DBC，才能建立 TEST 波形标准。");
        var names = recorded.Select((wave, i) =>
        {
            if (wave is null || !WaveTimeQuality.Describe(wave).CanJudge)
                throw new InvalidDataException("存在无法判定时间质量的真实采集，不能设为标准。");
            if (wave.Origin.Source is not (TimeSource.HostArrival or TimeSource.DeviceSample))
                throw new InvalidDataException(
                    "TEST 正式标准只能由实际 ECU 接收或硬件采样建立；回放/仿真数据不得直接发布为生产标准。");
            var refDbc = wave.Signal.DbcAsset;
            if (refDbc.Id != dbc[0].Id || refDbc.Revision != dbc[0].Revision ||
                !string.Equals(refDbc.Fingerprint.Sha256, dbc[0].Sha256,
                    StringComparison.OrdinalIgnoreCase) ||
                wave.Signal.Role != BusRole.DutCan)
                throw new InvalidDataException("采集信号与当前 ECU DBC 资源修订不一致。");
            return ProfileName(standardName, wave.Signal, i + 1);
        }).ToArray();

        if (names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length ||
            names.Any(n => project.Definition.Assets.Any(a =>
                a.Kind == ProjectWorkspaceService.WaveSettingsKind &&
                string.Equals(a.Name, n, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("工程中已存在同名波形判定配置，请重新命名本次标准。");
        var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(project.RootDirectory));
        if (catalog.ListStandards().Any(g =>
            string.Equals(g.Name, standardName, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("已有同名标准；请选择一个新名称，不能覆盖原始标准及其版本。");

        ct.ThrowIfCancellationRequested();
        var standard = await Task.Run(() => catalog.SaveStandard(standardName, recorded), ct);
        var saved = new List<string>();
        // The physical standard index is committed before any project manifest
        // revision, so each generated profile can pin a real immutable asset.
        // On a later write failure the standard remains valid; never claim that
        // uncreated TEST profiles exist. The error lists the completed profiles.
        try
        {
            for (var i = 0; i < standard.Channels.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (workspace.Current?.ManifestPath != project.ManifestPath ||
                    workspace.Current.Definition.Id != project.Definition.Id)
                    throw new InvalidOperationException("保存判定资源期间 ECU 工程发生切换。");
                var entry = standard.Channels[i];
                var signal = entry.Signal;
                var asset = entry.Reference.Asset;
                var title = names[i];
                var created = await workspace.CreateConfigurationAsync(
                    ProjectWorkspaceService.WaveSettingsKind, title, ct);
                var session = await workspace.OpenConfigurationAsync(created.Id, ct);
                var settings = (WaveSettingsDocument.Create(title) with
                {
                    DbcAssetId = signal.DbcAsset.Id.Value,
                    DbcAssetRevision = signal.DbcAsset.Revision.Value,
                    DbcAssetFingerprint = signal.DbcAsset.Fingerprint.Sha256,
                    Bus = signal.Role,
                    CanId = signal.FrameId,
                    SignalName = signal.SignalName,
                    Unit = signal.Unit,
                    ReferenceName = standard.Name,
                    Comparison = comparison,
                    ApprovedReferenceAssetId = asset.Id.Value,
                    ApprovedReferenceAssetRevision = asset.Revision.Value,
                    ApprovedReferenceAssetSha256 = asset.Fingerprint.Sha256
                }).ApproveCurrentComparison();
                await workspace.SaveConfigurationAsync(session, settings, ct);
                saved.Add(title);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new InvalidOperationException("标准波形“" + standardName +
                "”已真实保存，但 TEST 配置仅完成 " + saved.Count + "/" +
                names.Length + " 项。未完成配置不能用于生产；可在工程资源中检查："+
                error.Message, error);
        }
        return new(standard, saved);
    }
}
