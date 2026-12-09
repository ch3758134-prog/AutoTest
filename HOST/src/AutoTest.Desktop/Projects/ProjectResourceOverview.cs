using System.IO;
using AutoTest.FlashLab.Programming;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// The only read model for a project's real TEST, DBC, wave and FLASH contents.
/// Counts use the executable invocation tree and the specialist-owned standard
/// catalog, never a guess based on filename or manifest asset kind prefixes.
/// </summary>
public sealed record ProjectResourceOverview(
    int ExecutionCount, int CaseDefinitionCount, int FlowCount,
    string DbcName, int WaveStandardCount, int WaveRuleCount,
    string FlashStatus)
{
    public string OperatorSummary =>
        "执行用例：" + ExecutionCount +
        "\nDBC：" + DbcName +
        "\n标准波形：" + WaveStandardCount + " 组" +
        "\n波形判定配置：" + WaveRuleCount + " 项" +
        "\nFLASH：" + FlashStatus;

    public string EngineeringSummary =>
        "TEST " + ExecutionCount + " 次调用 / " + CaseDefinitionCount + " 份定义" +
        " · 公共流程 " + FlowCount + " 项" +
        " · 标准波形 " + WaveStandardCount + " 组";
}

public static class ProjectResourceOverviewReader
{
    public static async Task<ProjectResourceOverview> ReadAsync(
        ProjectDefinition project, string manifestPath, CancellationToken ct = default)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(manifestPath)) ??
            throw new InvalidDataException("找不到工程根目录。");
        var plans = project.Assets.Where(x =>
            x.Kind == ProjectWorkspaceService.TestProjectKind).ToArray();
        if (plans.Length != 1)
            throw new InvalidDataException("当前工程必须包含一份正式 TEST 顺序。");
        var path = ProjectPathPolicy.Normalize(root, plans[0].RelativePath);
        var bytes = await File.ReadAllBytesAsync(path, ct);
        if (!plans[0].VerifyHash(bytes))
            throw new InvalidDataException("正式 TEST 顺序已变更，请重新打开工程检查。");
        var order = TestProjectCodec.Decode(bytes);
        var count = order.AutomaticRunEntries().Count;
        var definitions = project.Assets.Count(x =>
            x.Kind == ProjectWorkspaceService.TestProgramKind);
        var flows = project.Assets.Count(x =>
            x.Kind == ProjectWorkspaceService.PublicFlowKind);
        var dbcs = project.Assets.Where(x =>
            x.Kind == ProjectWorkspaceService.DbcKind).ToArray();
        var dbc = dbcs.Length switch
        {
            0 => "未绑定",
            1 => dbcs[0].Name,
            _ => "DBC 数量异常"
        };
        var standardCatalog = new WaveReferenceCatalog(
            ProjectWavePaths.References(root));
        var standards = standardCatalog.ListStandards().Count;
        var rules = project.Assets.Count(x =>
            x.Kind == ProjectWorkspaceService.WaveSettingsKind);
        var flash = await NativeFlashProfileStore.LoadAsync(root, ct);
        var flashStatus = flash is null ? "未配置" :
            string.IsNullOrWhiteSpace(flash.Profile.FirmwareRelativePath)
                ? "未选择固件" : "已选择固件";
        return new(count, definitions, flows, dbc, standards, rules, flashStatus);
    }
}
