using System.Globalization;
using AutoTest.Projects.Dbc;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// One display rule for DBC identities in TEST, bench, waveform and CAN monitor.
/// Physical identity is CAN ID + IDE + pinned asset; names are presentation only.
/// Never use a translated alias as a transmit ID or persisted mapping key.
/// </summary>
public static class DbcPresentation
{
    public static string CanId(uint id) =>
        "0x" + id.ToString("X", CultureInfo.InvariantCulture);

    public static string FrameTitle(uint id, string displayName) =>
        CanId(id) + "  " + displayName;

    public static string FrameDetail(bool extended, int dlc, string rawName,
        string displayName) =>
        (extended ? "扩展帧" : "标准帧") + " · DLC " +
        dlc.ToString(CultureInfo.InvariantCulture) +
        (rawName == displayName ? "" : " · " + rawName);

    public static string MessageName(DbcMessage message, DbcDisplayNames? names) =>
        names?.MessageLabel(message) ?? message.Name;

    public static string SignalName(DbcMessage message, DbcSignal signal,
        DbcDisplayNames? names) => names?.SignalLabel(message, signal) ?? signal.Name;

    public static string SignalDetail(string rawName, string displayName,
        string? unit) =>
        (rawName == displayName ? "" : rawName) +
        (string.IsNullOrWhiteSpace(unit) ? "" :
            (rawName == displayName ? "" : " · ") + unit);
}
