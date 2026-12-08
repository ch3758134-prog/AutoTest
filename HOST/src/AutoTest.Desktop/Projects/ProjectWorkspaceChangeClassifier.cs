namespace AutoTest.Desktop.Projects;

/// <summary>Pure classification of engineering resource changes.</summary>
public sealed record ProjectWorkspaceDelta(
    bool ProjectIdentityChanged, bool ResourceCatalogChanged,
    bool OrderedTestChanged, IReadOnlySet<Guid> ChangedAssetIds)
{
    public bool NeedsTreeRebuild =>
        ProjectIdentityChanged || ResourceCatalogChanged || OrderedTestChanged;
}

public static class ProjectWorkspaceChangeClassifier
{
    /// <summary>
    /// A TEST/DBC autosave or a project display-name edit is not a project
    /// switch. The shell must retain the operator's status and navigation.
    /// </summary>
    public static bool IsProjectSwitch(
        OpenProjectContext? previous, OpenProjectContext? current)
    {
        if (previous is null || current is null)
            return (previous is null) != (current is null);
        return previous.Definition.Id != current.Definition.Id ||
            !string.Equals(previous.ManifestPath, current.ManifestPath,
                StringComparison.OrdinalIgnoreCase);
    }

    public static ProjectWorkspaceDelta Compare(
        OpenProjectContext? previous, OpenProjectContext? current)
    {
        if (previous is null || current is null ||
            previous.Definition.Id != current.Definition.Id ||
            !string.Equals(previous.ManifestPath, current.ManifestPath,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(previous.Definition.Name, current.Definition.Name,
                StringComparison.Ordinal))
            return new(true, true, true, new HashSet<Guid>());

        var before = previous.Definition.Assets.ToDictionary(a => a.Id.Value);
        var after = current.Definition.Assets.ToDictionary(a => a.Id.Value);
        var catalogChanged = before.Count != after.Count;
        var orderedTestChanged = false;
        var changed = new HashSet<Guid>();
        foreach (var (id, asset) in after)
        {
            if (!before.TryGetValue(id, out var old))
            {
                catalogChanged = true;
                if (asset.Kind == ProjectWorkspaceService.TestProjectKind)
                    orderedTestChanged = true;
                changed.Add(id);
                continue;
            }
            if (old.Kind != asset.Kind || old.Name != asset.Name ||
                old.RelativePath != asset.RelativePath)
                catalogChanged = true;
            if (old.Revision != asset.Revision ||
                !string.Equals(old.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase) ||
                old.Kind != asset.Kind || old.Name != asset.Name ||
                old.RelativePath != asset.RelativePath)
            {
                changed.Add(id);
                if (old.Kind == ProjectWorkspaceService.TestProjectKind ||
                    asset.Kind == ProjectWorkspaceService.TestProjectKind)
                    orderedTestChanged = true;
            }
        }
        foreach (var (id, asset) in before)
            if (!after.ContainsKey(id))
            {
                catalogChanged = true;
                if (asset.Kind == ProjectWorkspaceService.TestProjectKind)
                    orderedTestChanged = true;
            }
        return new(false, catalogChanged, orderedTestChanged, changed);
    }
}
