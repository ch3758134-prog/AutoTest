using System.ComponentModel;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// The transient engineer selection is separate from the authoritative formal TEST order.
/// Navigation and project editor observe the same entry identity.
/// </summary>
public sealed class ProjectRunSelectionState
{
    private readonly Dictionary<(Guid Project, Guid Entry), ProjectRunSelectionItem> _items = new();
    public event Action<Guid>? Changed;
    private int _batchDepth;
    private readonly HashSet<Guid> _changedProjects = new();

    public void SetAll(Guid projectId, IEnumerable<Guid> entryIds, bool selected)
    {
        // Row bindings still observe their own values immediately, but
        // project-level observers receive a single completed selection.
        _batchDepth++;
        try
        {
            foreach (var entryId in entryIds)
                Get(projectId, entryId, true).IsSelected = selected;
        }
        finally
        {
            if (--_batchDepth == 0)
            {
                var changed = _changedProjects.ToArray();
                _changedProjects.Clear();
                foreach (var id in changed) Changed?.Invoke(id);
            }
        }
    }

    private void NotifyChanged(Guid projectId)
    {
        if (_batchDepth > 0) _changedProjects.Add(projectId);
        else Changed?.Invoke(projectId);
    }
    public ProjectRunSelectionItem Get(Guid projectId, Guid entryId, bool enabled)
    {
        var key = (projectId, entryId);
        if (_items.TryGetValue(key, out var item)) return item;
        item = new ProjectRunSelectionItem(enabled);
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ProjectRunSelectionItem.IsSelected))
                NotifyChanged(projectId);
        };
        _items[key] = item;
        return item;
    }
}
public sealed class ProjectRunSelectionItem : INotifyPropertyChanged
{
    private bool _selected;
    public ProjectRunSelectionItem(bool selected) => _selected = selected;
    public bool IsSelected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
