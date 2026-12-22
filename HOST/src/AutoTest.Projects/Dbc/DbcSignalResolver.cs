using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Projects.Project;
namespace AutoTest.Projects.Dbc;
public static class DbcSignalResolver
{
    // A wire ID alone can name both a standard and an extended message in a
    // valid DBC. Resolve using the authored frame format when it is known.
    internal static DbcMessage Message(SignalRef reference, AssetEntryWithDbc source,
        bool extended) => source.Database.Messages.SingleOrDefault(message =>
            message.ArbitrationId == reference.FrameId && message.IsExtended == extended)
        ?? throw new ProjectDataException("DBC_MESSAGE_MISSING",
            "The requested CAN ID and frame format are absent from the DBC.");

    public static DbcSignal Resolve(SignalRef reference, AssetEntryWithDbc source,
        bool extended)
    {
        if (source.Asset.Id != reference.DbcAsset.Id ||
            source.Asset.Revision != reference.DbcAsset.Revision.Value ||
            !string.Equals(source.Asset.Sha256, reference.DbcAsset.Fingerprint.Sha256,
                StringComparison.OrdinalIgnoreCase))
            throw new ProjectDataException("REFERENCE_STALE", "DBC asset identity, revision or hash mismatch.");
        var signal = Message(reference, source, extended).Signals.SingleOrDefault(s =>
            string.Equals(s.Name, reference.SignalName, StringComparison.Ordinal))
            ?? throw new ProjectDataException("DBC_SIGNAL_MISSING", "Signal not found.");
        if (!string.Equals(signal.Unit, reference.Unit, StringComparison.Ordinal))
            throw new ProjectDataException("REFERENCE_STALE", "DBC signal unit changed.");
        return signal;
    }

    public static DbcSignal Resolve(SignalRef reference, AssetEntryWithDbc source)
    {
        if (source.Asset.Id != reference.DbcAsset.Id || source.Asset.Revision != reference.DbcAsset.Revision.Value ||
            !string.Equals(source.Asset.Sha256, reference.DbcAsset.Fingerprint.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new ProjectDataException("REFERENCE_STALE", "DBC asset identity, revision or hash mismatch.");
        var signal = source.Database.FindSignal(reference.FrameId, reference.SignalName);
        if (!string.Equals(signal.Unit, reference.Unit, StringComparison.Ordinal))
            throw new ProjectDataException("REFERENCE_STALE", "DBC signal unit changed.");
        return signal;
    }
    public static bool DetectStale(SignalRef reference, AssetEntryWithDbc source)
    {
        try { Resolve(reference, source); return false; } catch (ProjectDataException) { return true; }
    }
}
public sealed record AssetEntryWithDbc(AutoTest.Projects.Resources.AssetEntry Asset, DbcDatabase Database);
