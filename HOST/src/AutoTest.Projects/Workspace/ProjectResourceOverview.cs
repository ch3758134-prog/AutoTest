using System.IO;
using AutoTest.Specialists.Flash;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// One read-only view of the ECU's actual resources. A broken WAVE index must
/// not erase readable TEST and DBC details in the project manager.
/// </summary>
public sealed record ProjectResourceOverview(
    int ExecutionCount, int CaseDefinitionCount, int FlowCount,
    string DbcName, int WaveStandardCount, int WaveRuleCount,
    string FlashStatus)
{
    public string? TestIssue { get; init; }
    public string? WaveIssue { get; init; }

    public string TestLabel => TestIssue is null
        ? ExecutionCount + " 次调用"
        : "无法读取：" + TestIssue;
    public string WaveLabel => WaveIssue is null
        ? WaveStandardCount + " 组" : "无法读取：" + WaveIssue;

    public string OperatorSummary =>
        "TEST：" + TestLabel +
        "\nDBC：" + DbcName +
        "\n标准波形：" + WaveLabel +
        "\n波形判定配置：" + WaveRuleCount + " 项" +
        "\n烧录：" + FlashStatus;

    public string EngineeringSummary =>
        "TEST " + TestLabel + " / " + CaseDefinitionCount + " 份定义" +
        " · 公共流程 " + FlowCount + " 项" +
        " · 标准波形 " + WaveLabel;
}

public static class ProjectResourceOverviewReader
{
    public static async Task<ProjectResourceOverview> ReadAsync(
        ProjectDefinition project, string manifestPath, CancellationToken ct = default)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(manifestPath)) ??
            throw new InvalidDataException("找不到工程根目录。");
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
        var rules = project.Assets.Count(x =>
            x.Kind == ProjectWorkspaceService.WaveSettingsKind);

        // Loading or displaying a project is not its physical-run approval.
        // Each specialist failure is shown in its own row, not disguised as 0.
        var count = -1;
        string? testIssue = null;
        try
        {
            var plans = project.Assets.Where(x =>
                x.Kind == ProjectWorkspaceService.TestProjectKind).ToArray();
            if (plans.Length != 1)
                throw new InvalidDataException("缺少唯一的正式 TEST 顺序。");
            var path = ProjectPathPolicy.Normalize(root, plans[0].RelativePath);
            var bytes = await BoundedProjectFileReader.ReadAsync(
                path, BoundedProjectFileReader.MaximumForKind(plans[0].Kind), ct);
            if (!plans[0].VerifyHash(bytes))
                throw new InvalidDataException("正式 TEST 顺序与工程登记不一致。");
            count = TestProjectCodec.Decode(bytes).AutomaticRunEntries().Count;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException)
        {
            testIssue = error.Message;
        }

        var standards = -1;
        string? waveIssue = null;
        try
        {
            standards = new WaveReferenceCatalog(ProjectWavePaths.References(root))
                .ListStandards().Count;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or FormatException or
            System.Text.Json.JsonException)
        {
            waveIssue = error.Message;
        }

        string flashStatus;
        try
        {
            var flash = await NativeFlashProfileStore.LoadAsync(root, ct);
            flashStatus = flash is null ? "未配置" :
                string.IsNullOrWhiteSpace(flash.Profile.FirmwareRelativePath)
                    ? "未选择固件" : "已选择固件";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or FormatException or
            System.Text.Json.JsonException)
        {
            flashStatus = "无法读取：" + error.Message;
        }
        return new(count, definitions, flows, dbc, standards, rules, flashStatus)
        {
            TestIssue = testIssue,
            WaveIssue = waveIssue
        };
    }
}
