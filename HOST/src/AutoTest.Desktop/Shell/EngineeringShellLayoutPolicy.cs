namespace AutoTest.Desktop.Shell;

/// <summary>
/// Keeps the engineering CAN monitor readable while preserving enough room for
/// the active editor. Hiding remains an explicit shell action or a temporary
/// consequence of the available window width.
/// </summary>
internal static class EngineeringShellLayoutPolicy
{
    internal const double MinimumVisibleCanWidth = 320;
    internal const double DefaultCanWidth = 400;
    private const double CanSplitterWidth = 5;

    internal static double GetAvailableCanWidth(
        double shellWidth,
        double treeWidth,
        double treeSplitterWidth,
        double minimumEditorWidth)
    {
        if (!double.IsFinite(shellWidth) || !double.IsFinite(treeWidth) ||
            !double.IsFinite(treeSplitterWidth) ||
            !double.IsFinite(minimumEditorWidth))
            return 0;

        return Math.Max(0, shellWidth - treeWidth - treeSplitterWidth -
            minimumEditorWidth - CanSplitterWidth);
    }

    internal static double GetVisibleCanWidth(
        double requestedWidth,
        double availableWidth)
    {
        if (!double.IsFinite(availableWidth) ||
            availableWidth < MinimumVisibleCanWidth)
            return 0;

        var requested = double.IsFinite(requestedWidth) && requestedWidth > 0
            ? requestedWidth
            : DefaultCanWidth;
        return Math.Min(availableWidth,
            Math.Max(MinimumVisibleCanWidth, requested));
    }
}
