using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// UI lookup against the current engineering project DBC. No TEST-owned
/// DBC revision comparison is needed to restore an existing signal.
/// </summary>
public static class DbcCurrentSelection
{
    public static bool SameOperation(TestTargetMapping original,
        TestTargetMapping current)
    {
        if (original.Kind is not (TestTargetKind.Signal or TestTargetKind.CanMessage) ||
            original.Kind != current.Kind || original.Role != current.Role ||
            original.CanId != current.CanId || original.Extended != current.Extended)
            return false;
        return original.Kind != TestTargetKind.Signal ||
            string.Equals(original.SignalName, current.SignalName,
                StringComparison.Ordinal);
    }

    public static MappingChoice? Find(IReadOnlyList<MappingChoice> choices,
        TestTargetMapping original)
    {
        var matches = choices.Where(choice =>
            choice.Message is not null &&
            SameOperation(original, choice.Mapping)).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }
}
