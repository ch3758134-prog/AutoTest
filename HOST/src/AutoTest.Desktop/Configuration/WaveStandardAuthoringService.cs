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

    /// <summary>
    /// Save the real, DBC-pinned multi-signal reference alone. Building a
    /// normal reference must NOT require guessed comparison thresholds or
    /// silently publish production TEST verdict rules.
    /// </summary>
    public static async Task<WaveStandardGroup> SaveReferenceOnlyAsync(
        ProjectWorkspaceService workspace, string standardName,
        IReadOnlyList<WaveSeries> recorded, CancellationToken ct = default)
    {
        var project = workspace.Current ??
            throw new InvalidOperationException("请先打开当前 ECU 工程。");
        if (string.IsNullOrWhiteSpace(standardName) ||
            standardName != standardName.Trim() || standardName.Length > 80)
            throw new ArgumentException("标准名称应为 1～80 个字符，不能首尾留空。");
        if (recorded is null || recorded.Count is < 1 or > 12)
            throw new InvalidDataException("必须选择同一次真实采集的 1～12 路有效波形。");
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
            if (refDbc.Id != dbc[0].Id || refDbc.Revision.Value != dbc[0].Revision ||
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
        return standard;
    }

    /// <summary>Optional explicit second stage: reference plus TEST rules.
    /// Kept for consumers that deliberately request both in one action.</summary>
    public static async Task<Published> SaveAndBindAsync(
        ProjectWorkspaceService workspace, string standardName,
        IReadOnlyList<WaveSeries> recorded, WaveComparisonConfig comparison,
        CancellationToken ct = default)
    {
        if (comparison.ValidateThresholds() is { } ruleError)
            throw new InvalidDataException("波形整体比较参数无效：" + ruleError);
        var standard = await SaveReferenceOnlyAsync(
            workspace, standardName, recorded, ct);
        // Physical reference is durable before the approved TEST profiles.
        // If a later manifest write fails, the same existing reference can
        // be explicitly republished through ApplyRulesAsync without recapture.
        try
        {
            var saved = await ApplyRulesAsync(workspace, standard, comparison, ct);
            return new(standard, saved);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            throw new InvalidOperationException("标准波形“" + standardName +
                "”已保存，但 TEST 判定配置未完全发布。" +
                "请在标准波形列表选中此标准，再点击“应用判据到 TEST”修复：" +
                error.Message, error);
        }
    }
    /// <summary>
    /// Explicitly publish/review an ALREADY stored reference group. Also
    /// resumes an interrupted multi-channel publication without overwriting
    /// reference assets or requiring another physical ECU recording.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ApplyRulesAsync(
        ProjectWorkspaceService workspace, WaveStandardGroup selected,
        WaveComparisonConfig comparison, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (comparison.ValidateThresholds() is { } issue)
            throw new InvalidDataException("判定条件无效：" + issue);
        var project = workspace.Current ??
            throw new InvalidOperationException("请先打开当前 ECU 工程。");
        var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(project.RootDirectory));
        var group = catalog.ListStandards().SingleOrDefault(g =>
            g.Name == selected.Name && g.Channels.Count == selected.Channels.Count &&
            g.Channels.Select(x => x.Reference.Asset.Id.Value).SequenceEqual(
                selected.Channels.Select(x => x.Reference.Asset.Id.Value)));
        if (group is null || group.Channels.Count is < 1 or > 12)
            throw new InvalidDataException("所选标准已变化或不属于当前 ECU 工程，不能继续发布。");
        var dbc = project.Definition.Assets.SingleOrDefault(a =>
            a.Kind == ProjectWorkspaceService.DbcKind) ??
            throw new InvalidDataException("当前 ECU 工程尚未绑定 DBC。");
        var published = new List<string>();
        for (var i = 0; i < group.Channels.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (workspace.Current?.ManifestPath != project.ManifestPath ||
                workspace.Current.Definition.Id != project.Definition.Id)
                throw new InvalidOperationException("发布判据期间 ECU 工程已切换。");
            var reference = group.Channels[i];
            // Read+verify original immutable data, not just an index record.
            var sample = catalog.Load(reference.Reference).Series;
            if (!WaveTimeQuality.Describe(sample).CanJudge ||
                sample.Origin.Source is not (TimeSource.HostArrival or TimeSource.DeviceSample))
                throw new InvalidDataException("标准不是有效的实体 ECU 采集：" + reference.Signal.SignalName);
            var signal = reference.Signal;
            if (signal != sample.Signal ||
                signal.DbcAsset.Id != dbc.Id || signal.DbcAsset.Revision.Value != dbc.Revision ||
                !string.Equals(signal.DbcAsset.Fingerprint.Sha256, dbc.Sha256,
                    StringComparison.OrdinalIgnoreCase) ||
                signal.Role != BusRole.DutCan)
                throw new InvalidDataException("标准信号版本与当前 ECU DBC 不一致：" +
                    signal.SignalName);
            var name = ProfileName(group.Name, signal, i + 1);
            var savedAsset = workspace.Current!.Definition.Assets.SingleOrDefault(a =>
                a.Kind == ProjectWorkspaceService.WaveSettingsKind &&
                string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            var opened = savedAsset is null
                ? await workspace.OpenConfigurationAsync(
                    (await workspace.CreateConfigurationAsync(
                        ProjectWorkspaceService.WaveSettingsKind, name, ct)).Id, ct)
                : await workspace.OpenConfigurationAsync(savedAsset.Id, ct);
            var existing = (WaveSettingsDocument)opened.Document;
            if (existing.DbcAssetId.HasValue &&
                (existing.DbcAssetId != signal.DbcAsset.Id.Value ||
                 existing.SignalName != signal.SignalName ||
                 existing.CanId != signal.FrameId ||
                 (existing.ReferenceName.Length > 0 &&
                  !string.Equals(existing.ReferenceName, group.Name,
                      StringComparison.OrdinalIgnoreCase))))
                throw new InvalidDataException(
                    "工程中同名判定配置已有其他信号或参考，不能擅自覆盖：" + name);
            var referenceAsset = reference.Reference.Asset;
            var document = (existing with
            {
                Name = name,
                DbcAssetId = signal.DbcAsset.Id.Value,
                DbcAssetRevision = signal.DbcAsset.Revision.Value,
                DbcAssetFingerprint = signal.DbcAsset.Fingerprint.Sha256,
                Bus = signal.Role,
                CanId = signal.FrameId,
                SignalName = signal.SignalName,
                Unit = signal.Unit,
                ReferenceName = group.Name,
                Comparison = comparison,
                ApprovedReferenceAssetId = referenceAsset.Id.Value,
                ApprovedReferenceAssetRevision = referenceAsset.Revision.Value,
                ApprovedReferenceAssetSha256 = referenceAsset.Fingerprint.Sha256,
                // Each explicit save mints a new approval fingerprint; no
                // previous operator approval is silently inherited.
                ApprovedAlgorithmRevision = 0,
                ReviewedCriteriaSha256 = null
            }).ApproveCurrentComparison();
            await workspace.SaveConfigurationAsync(opened, document, ct);
            published.Add(name);
        }
        return published;
    }

}
