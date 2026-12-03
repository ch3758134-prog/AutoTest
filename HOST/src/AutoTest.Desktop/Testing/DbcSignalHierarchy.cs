using System.Globalization;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// DBC browsing projection shared by TEST signal authoring and waveform tools.
/// Identity comes from the actual DBC asset and CAN frame; this class does not
/// create TEST mappings, change DBC content, or infer ECU measurements.
/// </summary>
public sealed record DbcSignalGroup(
    string Key, string Title, string Detail, string SearchText,
    IReadOnlyList<MappingChoice> Signals);

public static class DbcSignalHierarchy
{
    public static IReadOnlyList<DbcSignalGroup> GroupSignals(
        IEnumerable<MappingChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices
            .Where(x => x.Mapping.Kind == TestTargetKind.Signal && x.Message is not null)
            .GroupBy(x => (x.Mapping.Asset, x.Mapping.CanId,
                x.Mapping.Extended, x.Message!.Name))
            .Select(group =>
            {
                var first = group.First();
                var message = first.Message!;
                var label = first.DisplayNames?.MessageLabel(message) ?? message.Name;
                var canId = "0x" + first.Mapping.CanId.ToString("X",
                    CultureInfo.InvariantCulture);
                var detail = (first.Mapping.Extended ? "扩展帧" : "标准帧") +
                    " · DLC " + message.Dlc.ToString(CultureInfo.InvariantCulture);
                var signals = group.OrderBy(x => SignalTitle(x),
                    StringComparer.CurrentCultureIgnoreCase).ToArray();
                return new DbcSignalGroup(
                    first.Mapping.Asset + "/" + canId + "/" +
                        first.Mapping.Extended + "/" + message.Name,
                    canId + "  " + label,
                    detail + (label == message.Name ? "" : " · " + message.Name),
                    canId + " " + first.Mapping.CanId.ToString(
                        CultureInfo.InvariantCulture) + " " + label + " " +
                        message.Name + " " + first.Mapping.Name + " " +
                        first.Label,
                    signals);
            })
            .OrderBy(x => x.Signals[0].Mapping.CanId)
            .ThenBy(x => x.Signals[0].Mapping.Extended)
            .ThenBy(x => x.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public static string SignalTitle(MappingChoice choice)
    {
        var signal = choice.Message?.Signals.FirstOrDefault(
            x => x.Name == choice.Mapping.SignalName);
        return signal is not null && choice.Message is not null
            ? choice.DisplayNames?.SignalLabel(choice.Message, signal) ??
              signal.Name
            : choice.Mapping.SignalName ?? choice.Mapping.Name;
    }

    public static string SignalDetail(MappingChoice choice)
    {
        var original = choice.Mapping.SignalName ?? "";
        var displayed = SignalTitle(choice);
        return (displayed == original ? "" : original) +
            (string.IsNullOrWhiteSpace(choice.Mapping.Unit) ? "" :
                (displayed == original ? "" : " · ") + choice.Mapping.Unit);
    }

    public static string SignalSearchText(MappingChoice choice) =>
        SignalTitle(choice) + " " + choice.Mapping.SignalName + " " +
        choice.Mapping.Name + " " + choice.Label;

    public static bool Matches(string candidate, string? query)
    {
        var terms = (query ?? "").Trim().Split([' ', '\t', ',', '，'],
            StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);
        return terms.All(term => candidate.Contains(term,
            StringComparison.OrdinalIgnoreCase));
    }

    public static IReadOnlyList<MappingChoice> VisibleSignals(
        DbcSignalGroup group, string? query)
    {
        if (Matches(group.SearchText, query)) return group.Signals;
        return group.Signals.Where(signal =>
            Matches(group.SearchText + " " + SignalSearchText(signal), query))
            .ToArray();
    }
}
