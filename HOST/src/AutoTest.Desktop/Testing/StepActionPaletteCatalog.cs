namespace AutoTest.Desktop.Testing;

/// <summary>Ordering only: executable actions and defaults come from the TEST catalog.</summary>
public static class StepActionPaletteCatalog
{
    private static readonly string[] OperatorOrder =
    [
        "can", "key", "ign", "wait",
        "read", "assert-signal", "wave-start", "wave-stop",
        "wave-compare", "if", "loop", "call-public-flow",
        "wait-signal", "stop-can", "if-signal", "expect",
        "wave-analyze", "switch", "variable", "calculate",
        "stop-one-can", "sequence", "case"
    ];

    private static int Rank(string key)
    {
        var index = Array.IndexOf(OperatorOrder, key);
        return index >= 0 ? index : OperatorOrder.Length;
    }

    public static TestActionOption[] Filter(IReadOnlyList<TestActionOption> actions,
        bool showAll, string? query)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var search = (query ?? "").Trim();
        return actions.Where(action => search.Length > 0
                ? (action.Title + " " + action.Category + " " +
                   action.Description + " " + action.Key)
                    .Contains(search, StringComparison.CurrentCultureIgnoreCase)
                : showAll || action.IsFrequent || action.ContextualOnly)
            .OrderBy(action => Rank(action.Key))
            .ThenBy(action => action.Title, StringComparer.CurrentCulture)
            .ToArray();
    }
}
