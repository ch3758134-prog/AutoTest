namespace AutoTest.Desktop.Testing;

/// <summary>
/// Compact command picker over canonical TEST actions. Only a frequent subset
/// is shown initially; searching never requires navigating a category first.
/// </summary>
public static class StepActionPaletteCatalog
{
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
                : showAll || action.IsFrequent || action.ContextualOnly)
            .OrderBy(action => action.Title, StringComparer.CurrentCulture)
            .ToArray();
    }
}
