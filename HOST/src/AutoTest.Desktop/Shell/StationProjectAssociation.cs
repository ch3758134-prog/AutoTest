using System.Windows;
using AutoTest.Desktop.Projects;

namespace AutoTest.Desktop.Shell;

/// <summary>
/// 添加 ECU 工程只是关联本机已保存的工程。型号和客户属于 .autotest，
/// 不再要求操作员填写任意关键词或另外设置生产发布状态。
/// </summary>
internal static class StationProjectAssociation
{
    public static async Task<bool> EnsureRegisteredAsync(
        StationEcuProjectRegistry registry, StationEcuProject project, Window? owner)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(project);
        await registry.AddAsync(project);
        return true;
    }
}
