namespace AutoTest.Desktop.Testing;

/// <summary>
/// Compact command picker over canonical TEST actions. Only a frequent subset
/// is shown initially; searching never requires navigating a category first.
/// </summary>
public static class StepActionPaletteCatalog
{
    // Stable, operator-oriented order. Do not alphabetize a test-program
    // command grid: the first row contains the most frequent physical actions.
    private static readonly string[] QuickOrder =
    [
        "can", "key", "ign", "wait", "read", "assert-signal",
        "wave-start", "wave-stop", "wave-compare", "if", "loop",
        "call-public-flow", "wait-signal", "stop-can",
        "if-signal", "expect", "wave-analyze", "switch",
        "variable", "calculate", "stop-one-can", "sequence", "case"
    ];

    private static int Rank(string key)
    {
        var position = Array.IndexOf(QuickOrder, key);
        return position < 0 ? QuickOrder.Length : position;
    }

    public static TestActionOption[] Filter(IReadOnlyList<TestActionOption> actions,
        bool showAll, string? query)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var search = (query ?? "").Trim();
        return actions
            .Where(action => search.Length > 0
                ? (action.Title + " " + action.Category + " " +
                   action.Description + " " + action.Key)
                    .Contains(search, StringComparison.CurrentCultureIgnoreCase)
                : showAll || action.IsFrequent || action.ContextualOnly ||
                    action.Key == "wave-stop")
            .OrderBy(action => Rank(action.Key))
            .ThenBy(action => action.Title, StringComparer.CurrentCulture)
            .ToArray();
    }
}
