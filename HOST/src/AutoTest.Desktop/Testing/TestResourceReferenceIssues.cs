using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// Fast editor feedback for pinned TEST resource mismatches. This uses only
/// manifest identities; runtime additionally verifies bytes and semantics
/// before granting any physical write. Raw ECU CAN and KEY never need DBC.
/// </summary>
public static class TestResourceReferenceIssues
{
    public sealed record Issue(string Target, string StepName, string Reason)
    {
        public override string ToString() =>
            "步骤「" + StepName + "」 · " + Target + "：" + Reason;
    }

    public static IReadOnlyList<Issue> Find(TestDocument document,
        OpenProjectContext? project)
    {
        if (project is null) return [];
        var issues = new List<Issue>();
        var required = TestRunStepScope.RequiredMappings(document);
        var steps = TestRunStepScope.EnabledSteps(document).ToArray();
        foreach (var mapping in required)
        {
            // Physical raw frames are literal and independent of DBC assets.
            if (mapping.Kind is TestTargetKind.RawCan or TestTargetKind.RawKey or
                TestTargetKind.Ignition) continue;
            var pinned = project.Definition.Assets.SingleOrDefault(a =>
                a.Id == mapping.Asset);
            string? reason = pinned is null
                ? "原工程资源已不存在。"
                : pinned.Revision != mapping.AssetRevision ||
                  !string.Equals(pinned.Sha256, mapping.AssetSha256,
                    StringComparison.OrdinalIgnoreCase)
                ? "原工程资源已更新，当前步骤仍固定在旧版本。"
                : null;
            if (reason is null) continue;
            var kind = mapping.Kind == TestTargetKind.CanMessage
                ? "CAN 发送" : mapping.Kind == TestTargetKind.Signal
                ? "DBC 信号" : mapping.Kind == TestTargetKind.WaveProfile
                ? "波形判定" : "工程资源";
            if (mapping.Kind == TestTargetKind.CanMessage)
                reason += DirectCanSendMigration.Candidates(document).Any(x =>
                    string.Equals(x.Original.Name, mapping.Name,
                        StringComparison.OrdinalIgnoreCase))
                    ? "可点击「修复 CAN 发送」保持原始字节并解除 DBC 依赖。"
                    : "此步骤没有可直接转换的完整 HEX 字节；请双击步骤核对 CAN ID、帧格式和 DATA。";
            else
                reason += "请双击相关步骤，重新选择当前工程资源后保存。";
            var owner = steps.FirstOrDefault(n =>
                string.Equals(n.Properties.GetValueOrDefault("target",
                    n.Properties.GetValueOrDefault("profile", "")),
                    mapping.Name, StringComparison.OrdinalIgnoreCase));
            issues.Add(new(mapping.Name, owner?.Name ?? kind, reason));
        }
        return issues;
    }
}
