using System.Collections.ObjectModel;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using Prism.Mvvm;

namespace AutoTest.Desktop.Testing;

public enum StepTreeItemKind { Phase, Slot, Step }

/// <summary>Tree coordinates are presentation-only; IDs are canonical StepId.</summary>
public sealed class StepTreeItem : BindableBase
{
    private bool _isSelected;
    public StepTreeItemKind Kind { get; }
    public TestPhase Phase { get; }
    public StepNode? Step { get; }
    public StepTreeItem? Parent { get; }
    public string? SlotName { get; }
    public int Index { get; }
    public ObservableCollection<StepTreeItem> Children { get; } = new();

    public StepTreeItem(StepTreeItemKind kind, TestPhase phase, string label,
        StepTreeItem? parent = null, StepNode? step = null,
        string? slot = null, int index = 0)
    {
        Kind = kind;
        Phase = phase;
        Label = label;
        Parent = parent;
        Step = step;
        SlotName = slot;
        Index = index;
    }

    private bool _isExpanded;
    public bool HasChildren => Children.Count != 0;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
                RaisePropertyChanged(nameof(ExpanderLabel));
        }
    }
    public string ExpanderLabel => IsExpanded ? "▾" : "▸";
    public System.Windows.Thickness TreeIndent
    {
        get
        {
            int depth = 0;
            for (var parent = Parent; parent is not null; parent = parent.Parent) depth++;
            return new System.Windows.Thickness(depth * 16, 0, 0, 0);
        }
    }
    public string Label { get; }
    private bool _searchMatch;
    // The running tree is the only visible TEST step list. Distinguish an
    // engineering breakpoint from a search hit without a second UI model.
    public bool HasEngineeringBreakpoint =>
        Kind == StepTreeItemKind.Step && Phase == TestPhase.Test &&
        Step?.Properties.GetValueOrDefault("editor.breakpoint", "false") == "true";
    public string DisplayLabel =>
        (HasEngineeringBreakpoint ? "◆ " : "") +
        (_searchMatch ? "● " : "") + Label;
    public void UpdateSearchMatch(bool matching)
    {
        if (_searchMatch == matching) return;
        _searchMatch = matching;
        RaisePropertyChanged(nameof(DisplayLabel));
    }
    // The professional TreeGrid observes the same status and summary as the
    // original TEST row projection. Real execution is never simulated here.
    private string _status = "";
    private string _details = "";
    public string Status => _status;
    public string Details => _details;
    private string _inlineQuickValue = "";
    private bool _quickEditEnabled;
    private bool _ignEditEnabled;

    public string InlineQuickValue
    {
        get => _inlineQuickValue;
        set => SetProperty(ref _inlineQuickValue, value);
    }

    public bool IsNumericQuickEditable => _quickEditEnabled && !_ignEditEnabled;
    public bool IsIgnQuickEditable => _quickEditEnabled && _ignEditEnabled;
    public bool IsSummaryOnly => !_quickEditEnabled;

    public void ConfigureQuickEditing(bool canEdit, bool isIgnition, string initialValue)
    {
        if (_quickEditEnabled != canEdit || _ignEditEnabled != isIgnition)
        {
            _quickEditEnabled = canEdit;
            _ignEditEnabled = isIgnition;
            RaisePropertyChanged(nameof(IsNumericQuickEditable));
            RaisePropertyChanged(nameof(IsIgnQuickEditable));
            RaisePropertyChanged(nameof(IsSummaryOnly));
        }
        if (InlineQuickValue != initialValue)
            InlineQuickValue = initialValue;
    }

    public string Sequence => Kind == StepTreeItemKind.Step
        ? (Index + 1).ToString("D2") : "";
    public void UpdatePresentation(string details, string status)
    {
        if (_details != details)
        {
            _details = details;
            RaisePropertyChanged(nameof(Details));
        }
        if (_status != status)
        {
            _status = status;
            RaisePropertyChanged(nameof(Status));
        }
    }
    public string Icon => Kind switch
    {
        StepTreeItemKind.Phase => "▣",
        StepTreeItemKind.Slot => "↳",
        _ => Step?.Type switch
        {
            "If" => "◇",
            "Loop" => "↻",
            "Wait" => "◷",
            "Assert" => "✓",
            _ => "·"
        }
    };
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public (StepId? ParentId, string? Slot, int Index) CoordinatesForAppend()
    {
        if (Kind == StepTreeItemKind.Phase)
            return (null, null, Children.Count);
        if (Kind == StepTreeItemKind.Slot && Parent?.Step is { } container)
            return (container.Id, SlotName, Children.Count);
        throw new InvalidOperationException("请先选择阶段或子分支，再添加子步骤。");
    }

    public (StepId? ParentId, string? Slot, int Index) CoordinatesForSibling(int delta = 1)
    {
        if (Kind != StepTreeItemKind.Step || Parent is null)
            throw new InvalidOperationException("请选择一个步骤。");
        return Parent.Kind switch
        {
            StepTreeItemKind.Phase => (null, null, Index + delta),
            StepTreeItemKind.Slot => (Parent.Parent?.Step?.Id, Parent.SlotName, Index + delta),
            _ => throw new InvalidOperationException("步骤父层级不合法。")
        };
    }

    public static IEnumerable<StepTreeItem> Walk(IEnumerable<StepTreeItem> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in Walk(node.Children)) yield return child;
        }
    }
}
