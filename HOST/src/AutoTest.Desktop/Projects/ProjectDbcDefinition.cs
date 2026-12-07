using System.IO;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// TEST references the ECU project's current DBC. The DBC file is the single
/// authority for frame formats, bit layout, units and scaling. At execution
/// the project snapshot freezes file bytes; TEST does not own a DBC version.
/// </summary>
public static class ProjectDbcDefinition
{
    public static AssetEntry CurrentAsset(OpenProjectContext project) =>
        project.Definition.Assets.SingleOrDefault(asset =>
            asset.Kind == ProjectWorkspaceService.DbcKind)
        ?? throw new InvalidDataException("当前工程没有绑定 DBC 文件。");

    public static DbcMessage Message(DbcDatabase dbc, TestTargetMapping mapping) =>
        dbc.Messages.SingleOrDefault(message =>
            message.ArbitrationId == mapping.CanId &&
            message.IsExtended == mapping.Extended)
        ?? throw new InvalidDataException("当前 DBC 没有 CAN ID 0x" +
            mapping.CanId.ToString("X") +
            (mapping.Extended ? "（扩展帧）。" : "（标准帧）。"));

    public static DbcSignal Signal(DbcMessage message, TestTargetMapping mapping) =>
        message.Signals.SingleOrDefault(signal =>
            string.Equals(signal.Name, mapping.SignalName, StringComparison.Ordinal))
        ?? throw new InvalidDataException("当前 DBC 报文 0x" +
            mapping.CanId.ToString("X") + " 中没有信号 " + mapping.SignalName + "。");
}
