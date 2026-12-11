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
                var label = DbcPresentation.MessageName(message, first.DisplayNames);
                var canId = DbcPresentation.CanId(first.Mapping.CanId);
                var detail = DbcPresentation.FrameDetail(first.Mapping.Extended,
                    message.Dlc, message.Name, label);
                var signals = group.OrderBy(x => SignalTitle(x),
                    StringComparer.CurrentCultureIgnoreCase).ToArray();
                return new DbcSignalGroup(
                    first.Mapping.Asset + "/" + canId + "/" +
                        first.Mapping.Extended + "/" + message.Name,
                    DbcPresentation.FrameTitle(first.Mapping.CanId, label),
                    detail,
                    canId + " " + first.Mapping.CanId.ToString(
                        CultureInfo.InvariantCulture) + " " + label + " " +
                        message.Name,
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
            ? DbcPresentation.SignalName(choice.Message, signal, choice.DisplayNames)
            : choice.Mapping.SignalName ?? choice.Mapping.Name;
    }

    public static string SignalDetail(MappingChoice choice)
    {
        var original = choice.Mapping.SignalName ?? "";
        var displayed = SignalTitle(choice);
        return DbcPresentation.SignalDetail(original, displayed, choice.Mapping.Unit);
    }

    public static string SignalSearchText(MappingChoice choice) =>
        SignalTitle(choice) + " " + choice.Mapping.SignalName + " " +
        choice.Mapping.Name + " " + choice.Label;

    public static string[] SearchTerms(string? query) =>
        (query ?? "").Trim().Split([' ', '\t', ',', '，'],
            StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);

    public static bool MatchesTerms(string candidate, IReadOnlyList<string> terms)
    {
        foreach (var term in terms)
            if (!candidate.Contains(term, StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    public static bool Matches(string candidate, string? query) =>
        MatchesTerms(candidate, SearchTerms(query));

    public static IReadOnlyList<MappingChoice> VisibleSignals(
        DbcSignalGroup group, string? query)
    {
        if (Matches(group.SearchText, query)) return group.Signals;
        return group.Signals.Where(signal =>
            Matches(group.SearchText + " " + SignalSearchText(signal), query))
            .ToArray();
    }
}
