using System.Collections.Immutable;
using AutoTest.Core;

namespace AutoTest.Testing.Authoring;

/// <summary>All edits produce new trees. Failed edits leave history and current document untouched.</summary>
public sealed class StepEditTransaction
{
    private readonly Stack<TestDocument> _undo = new(), _redo = new();
    public TestDocument Current { get; private set; }
    public StepEditTransaction(TestDocument document) => Current = document;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    private void Apply(TestDocument next)
    {
        _undo.Push(Current); Current = next; _redo.Clear();
    }
    public void Undo()
    {
        if (!CanUndo) throw new InvalidOperationException("No undo history");
        _redo.Push(Current); Current = _undo.Pop();
    }
    public void Redo()
    {
        if (!CanRedo) throw new InvalidOperationException("No redo history");
        _undo.Push(Current); Current = _redo.Pop();
    }
    public void Insert(TestPhase phase, StepId? parent, string? slot, int index, StepNode node) =>
        ChangeList(phase, parent, slot, nodes =>
        {
            if (index < 0 || index > nodes.Length) throw new ArgumentOutOfRangeException(nameof(index));
            if (TestDocument.WalkNodes([node]).Any(n => Current.Walk().Any(x => x.Id == n.Id)))
                throw new InvalidOperationException("StepId already exists; use Copy");
            return nodes.Insert(index, node);
        });
    /// <summary>
    /// Insert a user-selected operation and its automatically resolved object mapping
    /// as ONE undoable transaction. Never silently replace an existing binding revision.
    /// </summary>
    public void InsertWithMapping(TestPhase phase, StepId? parent, string? slot, int index,
        StepNode node, TestTargetMapping? mapping)
    {
        var baseDocument = WithMapping(Current, mapping);
        var existingIds = Current.Walk().Select(n => n.Id).ToHashSet();
        if (TestDocument.WalkNodes([node]).Any(n => existingIds.Contains(n.Id)))
            throw new InvalidOperationException("StepId already exists.");
        Apply(EditList(baseDocument, phase, parent, slot, nodes =>
        {
            if (index < 0 || index > nodes.Length) throw new ArgumentOutOfRangeException(nameof(index));
            return nodes.Insert(index, node);
        }));
    }

    /// <summary>
    /// Paste a detached step subtree together with its referenced TEST mappings.
    /// Reject mismatched existing mappings instead of silently rebinding an
    /// action to a different ECU. The entire operation is one Undo entry.
    /// </summary>
    public StepId PasteSnapshot(TestPhase phase, StepId? parent, string? slot,
        int index, StepNode copied, IReadOnlyList<TestTargetMapping> mappings) =>
        PasteSnapshots(phase, parent, slot, index, [copied], mappings)[0];

    /// <summary>
    /// Paste an ordered selection as ONE immutable authoring operation.
    /// All selected roots share a single ID/capture-key remap, so internal
    /// waveform references still point to the pasted selection. Failed
    /// resource binding leaves the target document and undo stack untouched.
    /// </summary>
    public ImmutableArray<StepId> PasteSnapshots(TestPhase phase, StepId? parent,
        string? slot, int index, IReadOnlyList<StepNode> copied,
        IReadOnlyList<TestTargetMapping> mappings)
    {
        ArgumentNullException.ThrowIfNull(copied);
        ArgumentNullException.ThrowIfNull(mappings);
        if (copied.Count == 0)
            throw new ArgumentException("至少选择一个步骤。", nameof(copied));
        if (copied.Any(x => x is null))
            throw new ArgumentException("复制内容含有空步骤。", nameof(copied));
        var document = Current;
        foreach (var mapping in mappings)
        {
            mapping.Validate();
            var existing = document.Mappings.FirstOrDefault(x =>
                string.Equals(x.Name, mapping.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (existing != mapping)
                    throw new InvalidOperationException(
                        "目标用例的操作对象与复制步骤不一致：" + mapping.Name +
                        "。请先核对工程资源，不会自动替换。");
                continue;
            }
            document = document with { Mappings = document.Mappings.Add(mapping) };
        }
        var errors = TestTargetMappings.Validate(document.Mappings);
        if (errors.Length > 0)
            throw new InvalidDataException(string.Join("；", errors));
        var clones = CloneBatchForReuse(copied);
        var originalIds = Current.Walk().Select(x => x.Id).ToHashSet();
        if (clones.SelectMany(x => TestDocument.WalkNodes([x]))
            .Any(x => originalIds.Contains(x.Id)))
            throw new InvalidOperationException("复制步骤的身份重复。");
        var next = EditList(document, phase, parent, slot, nodes =>
        {
            if (index < 0 || index > nodes.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            return nodes.InsertRange(index, clones);
        });
        Apply(next);
        return clones.Select(x => x.Id).ToImmutableArray();
    }

    /// <summary>Existing step edit and a newly selected object use the same atomic history entry.</summary>
    public void ReplaceWithMapping(StepId id, StepNode edited, TestTargetMapping? mapping)
    {
        if (id != edited.Id) throw new ArgumentException("Step identity changed.");
        var baseDocument = WithMapping(Current, mapping);
        var (phase, parent, slot, index) = Find(id);
        Apply(EditList(baseDocument, phase, parent, slot, nodes => nodes.SetItem(index, edited)));
    }

    /// <summary>
    /// Non-DBC resources with independent provenance (e.g. wave standards)
    /// can be replaced as one operator-approved, undoable transaction.
    /// Ordinary project DBC signals use WithMapping instead.
    /// </summary>
    public static bool CanRebindSamePhysicalIdentity(
        TestTargetMapping existing, TestTargetMapping proposed) =>
        string.Equals(existing.Name, proposed.Name, StringComparison.OrdinalIgnoreCase) &&
        (existing.Kind is TestTargetKind.Button or TestTargetKind.WaveProfile) &&
        existing.Kind == proposed.Kind && existing.Asset == proposed.Asset &&
        existing.Role == proposed.Role && existing.CanId == proposed.CanId &&
        existing.Extended == proposed.Extended &&
        existing.SignalName == proposed.SignalName &&
        existing.ControllerId == proposed.ControllerId &&
        existing.StateId == proposed.StateId;

    public void ReplaceWithExplicitRebind(StepId id, StepNode edited,
        TestTargetMapping proposed)
    {
        if (id != edited.Id) throw new ArgumentException("Step identity changed.");
        proposed.Validate();
        var index = Array.FindIndex(Current.Mappings.ToArray(),
            m => string.Equals(m.Name, proposed.Name,
                StringComparison.OrdinalIgnoreCase));
        if (index < 0 || !CanRebindSamePhysicalIdentity(Current.Mappings[index], proposed))
            throw new InvalidOperationException(
                "仅允许在确认后更新同一硬件身份、同一工程资产的修订；不同资产或 CAN 信号须分别建立独立绑定。");
        var updated = Current.Mappings.SetItem(index, proposed);
        var errors = TestTargetMappings.Validate(updated);
        if (errors.Length != 0)
            throw new InvalidDataException(string.Join("; ", errors));
        var (phase, parent, slot, position) = Find(id);
        var document = Current with { Mappings = updated };
        Apply(EditList(document, phase, parent, slot,
            nodes => nodes.SetItem(position, edited)));
    }

    private static TestDocument WithMapping(TestDocument doc, TestTargetMapping? mapping)
    {
        if (mapping is null) return doc;
        mapping.Validate();
        var existing = doc.Mappings.FirstOrDefault(m =>
            string.Equals(m.Name, mapping.Name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            if (existing == mapping) return doc;
            if ((existing.Kind is TestTargetKind.Signal or TestTargetKind.CanMessage) &&
                existing.Kind == mapping.Kind)
            {
                // DBC definition belongs to the current project, not each
                // individual TEST step. Keep the shared name across steps.
                var index = doc.Mappings.IndexOf(existing);
                return doc with { Mappings = doc.Mappings.SetItem(index, mapping) };
            }
            throw new InvalidOperationException(
                "同名操作对象指向不同的工程资源：" + mapping.Name);
        }
        var updated = doc.Mappings.Add(mapping);
        var errors = TestTargetMappings.Validate(updated);
        if (errors.Length != 0) throw new ArgumentException(string.Join("; ", errors));
        return doc with { Mappings = updated };
    }

    /// <summary>
    /// Engineer-approved repair of legacy DBC-backed CAN SEND nodes. All
    /// convertible steps are changed together and one Undo restores them.
    /// Signal reads, comparisons and other DBC-dependent steps are untouched.
    /// </summary>
    public int ConvertDbcCanSendsToRaw()
    {
        var (document, count) = DirectCanSendMigration.Convert(Current);
        if (count > 0) Apply(document);
        return count;
    }

    public void Delete(StepId id)
    {
        var (phase, parent, slot, index) = Find(id);
        ChangeList(phase, parent, slot, nodes => nodes.RemoveAt(index));
    }
    /// <summary>Delete a batch of siblings in one undoable document transaction.</summary>
    public void DeleteMany(IReadOnlyCollection<StepId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var distinct = ids.Distinct().ToArray();
        if (distinct.Length == 0)
            throw new ArgumentException("至少选择一个步骤。", nameof(ids));
        var first = Find(distinct[0]);
        foreach (var id in distinct.Skip(1))
        {
            var next = Find(id);
            if (next.phase != first.phase || next.parent != first.parent ||
                next.slot != first.slot)
                throw new InvalidOperationException("批量删除只能操作同一层级的步骤。");
        }
        var lookup = distinct.ToHashSet();
        ChangeList(first.phase, first.parent, first.slot, nodes =>
        {
            var updated = nodes.Where(node => !lookup.Contains(node.Id)).ToImmutableArray();
            if (nodes.Length - updated.Length != distinct.Length)
                throw new InvalidOperationException("选中步骤与当前文档不一致。");
            return updated;
        });
    }

    /// <summary>
    /// Replace a contiguous run of sibling steps with one public-flow call.
    /// The entire change is undoable and never alters the source until the
    /// reusable flow has been persisted and its pinned identity is known.
    /// </summary>
    public void ReplaceSelectionWithCall(IReadOnlyCollection<StepId> selectedIds,
        StepNode call)
    {
        ArgumentNullException.ThrowIfNull(selectedIds);
        ArgumentNullException.ThrowIfNull(call);
        if (call.Type != "CallPublicFlow")
            throw new ArgumentException("只能替换为公共流程调用。", nameof(call));
        var distinct = selectedIds.Distinct().ToArray();
        if (distinct.Length == 0)
            throw new ArgumentException("必须选择有效步骤。", nameof(selectedIds));
        var locations = distinct.Select(Find).ToArray();
        var first = locations[0];
        if (locations.Any(x => x.phase != first.phase ||
            x.parent != first.parent || x.slot != first.slot))
            throw new InvalidOperationException("只能将同一层级的连续步骤提取为公共流程。");
        var indices = locations.Select(x => x.index).OrderBy(x => x).ToArray();
        if (indices[^1] - indices[0] + 1 != indices.Length)
            throw new InvalidOperationException("请连续选择需要提取的步骤。");
        if (Current.Walk().Any(x => x.Id == call.Id))
            throw new InvalidOperationException("公共流程调用身份已存在。");
        ChangeList(first.phase, first.parent, first.slot, nodes =>
        {
            if (indices[^1] >= nodes.Length || indices.Where((index, i) =>
                index != indices[0] + i || !distinct.Contains(nodes[index].Id)).Any())
                throw new InvalidOperationException("源步骤已变化，请重新选择。");
            return nodes.RemoveRange(indices[0], indices.Length)
                .Insert(indices[0], call);
        });
    }

    public void Copy(StepId id, TestPhase targetPhase, StepId? parent, string? slot, int index) =>
        Insert(targetPhase, parent, slot, index,
            CloneForReuse(Current.Walk().First(x => x.Id == id)));

    /// <summary>Copy sibling steps together, preserving links between the copied steps.</summary>
    public void CopySelection(IReadOnlyCollection<StepId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var selected = ids.Distinct().ToArray();
        if (selected.Length == 0)
            throw new ArgumentException("至少选择一个步骤。", nameof(ids));
        var locations = selected.Select(id => (id, location: Find(id))).OrderBy(x => x.location.index).ToArray();
        var first = locations[0].location;
        if (locations.Any(x => x.location.phase != first.phase || x.location.parent != first.parent || x.location.slot != first.slot))
            throw new InvalidOperationException("只能同时复制同一层级的步骤。");
        var nodes = Current.Walk().ToDictionary(x => x.Id);
        var ordered = locations.Select(x => nodes[x.id]).ToArray();
        PasteSnapshots(first.phase, first.parent, first.slot, locations[^1].location.index + 1, ordered, []);
    }

    /// <summary>
    /// Copy internal links as well as recursive step IDs. A copied WaveCheck
    /// must refer to the copied capture anchor, not the original case's StepId.
    /// Physical wave capture names created in the copy must not collide with
    /// another instance of the same action tree.
    /// </summary>
    private static StepNode CloneForReuse(StepNode original) =>
        CloneBatchForReuse([original])[0];

    private static ImmutableArray<StepNode> CloneBatchForReuse(IReadOnlyList<StepNode> originals)
    {
        var ids = new Dictionary<StepId, StepId>();
        var captureKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        StepNode CloneIds(StepNode step)
        {
            var nextId = StepId.New();
            ids.Add(step.Id, nextId);
            if (step.Type == "WaveStart" &&
                step.Properties.GetValueOrDefault("captureKey") is { Length: > 0 } key)
                captureKeys.TryAdd(key, "capture_" + nextId.Value.ToString("N"));
            return step with
            {
                Id = nextId,
                Slots = step.Slots.ToImmutableDictionary(
                    slot => slot.Key,
                    slot => slot.Value.Select(CloneIds).ToImmutableArray())
            };
        }

        StepNode RemapLinks(StepNode step)
        {
            var properties = step.Properties;
            if (properties.TryGetValue("startStepId", out var start) &&
                StepId.TryParse(start, out var oldId) &&
                ids.TryGetValue(oldId, out var copiedStart))
                properties = properties.SetItem("startStepId", copiedStart.ToString());
            if (properties.TryGetValue("captureKey", out var key) &&
                captureKeys.TryGetValue(key, out var copiedKey))
                properties = properties.SetItem("captureKey", copiedKey);
            return step with
            {
                Properties = properties,
                Slots = step.Slots.ToImmutableDictionary(
                    slot => slot.Key,
                    slot => slot.Value.Select(RemapLinks).ToImmutableArray())
            };
        }
        return originals.Select(CloneIds).Select(RemapLinks).ToImmutableArray();
    }
    public void UpsertMapping(TestTargetMapping mapping)
    {
        mapping.Validate();
        var index = Array.FindIndex(Current.Mappings.ToArray(), x =>
            string.Equals(x.Name, mapping.Name, StringComparison.OrdinalIgnoreCase));
        var next = index < 0 ? Current.Mappings.Add(mapping)
            : Current.Mappings.SetItem(index, mapping);
        var errors = TestTargetMappings.Validate(next);
        if (errors.Length > 0) throw new ArgumentException(string.Join("; ", errors));
        Apply(Current with { Mappings = next });
    }
    public void RemoveMapping(string name)
    {
        if (Current.Walk().Any(n =>
            (n.Properties.TryGetValue("target", out var target) ||
             n.Properties.TryGetValue("profile", out target)) &&
            string.Equals(target, name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Mapping is still referenced by a test step.");
        var index = Array.FindIndex(Current.Mappings.ToArray(), x =>
            string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new KeyNotFoundException("Mapping not found.");
        Apply(Current with { Mappings = Current.Mappings.RemoveAt(index) });
    }
    public void Rename(StepId id, string name) => Update(id, x => x with { Name = name });
    public void SetProperty(StepId id, string key, string value) =>
        Update(id, x => x.WithProperty(key, value));
    /// <summary>One UI inspector Apply is one undoable authoring transaction.</summary>
    public void ApplyProperties(StepId id, string name, IReadOnlyDictionary<string, string> properties)
    {
        if (string.IsNullOrWhiteSpace(name) || properties is null)
            throw new ArgumentException("Step name and properties are required");
        Update(id, x => x with { Name = name,
            Properties = properties.ToImmutableDictionary(StringComparer.Ordinal) });
    }
    /// <summary>
    /// Move a selected group by one sibling position while preserving relative
    /// order and enclosing all document changes in one undo transaction.
    /// Does not cross TEST phases or container slots.
    /// </summary>
    /// <summary>
    /// Drag an ordered selection above or below an existing sibling. This
    /// replaces exactly one immutable TEST document and one undo record.
    /// The grid must never mutate StepRoots itself.
    /// </summary>
    public void MoveSelectionRelative(IReadOnlyCollection<StepId> selectedIds,
        StepId targetId, bool after)
    {
        ArgumentNullException.ThrowIfNull(selectedIds);
        var ids = selectedIds.Distinct().ToArray();
        if (ids.Length == 0)
            throw new ArgumentException("至少需要选择一个测试步骤。", nameof(selectedIds));
        var target = Find(targetId);
        var selection = ids.Select(Find).ToArray();
        if (selection.Any(x => x.phase != target.phase ||
            x.parent != target.parent || x.slot != target.slot))
            throw new InvalidOperationException("拖动仅可调整同一层级的步骤顺序。");
        var lookup = ids.ToHashSet();
        if (lookup.Contains(targetId))
            throw new InvalidOperationException("不能将步骤放到自身选择范围内。");
        ChangeList(target.phase, target.parent, target.slot, nodes =>
        {
            var moved = nodes.Where(x => lookup.Contains(x.Id)).ToImmutableArray();
            if (moved.Length != lookup.Count)
                throw new InvalidOperationException("所选步骤已变化，请重新操作。");
            var remainder = nodes.Where(x => !lookup.Contains(x.Id)).ToImmutableArray();
            var index = -1;
            for (var i = 0; i < remainder.Length; i++)
                if (remainder[i].Id == targetId) { index = i; break; }
            if (index < 0)
                throw new InvalidOperationException("目标位置不属于当前步骤层级。");
            var next = remainder.InsertRange(index + (after ? 1 : 0), moved);
            if (next.Select(x => x.Id).SequenceEqual(nodes.Select(x => x.Id)))
                throw new InvalidOperationException("所选步骤已经位于该位置。");
            return next;
        });
    }

    public void MoveSelection(IReadOnlyCollection<StepId> stepIds, int direction)
    {
        ArgumentNullException.ThrowIfNull(stepIds);
        if (direction is not (-1 or 1))
            throw new ArgumentOutOfRangeException(nameof(direction));
        var selected = stepIds.Distinct().ToArray();
        if (selected.Length == 0)
            throw new ArgumentException("请选择测试步骤。", nameof(stepIds));
        var first = Find(selected[0]);
        foreach (var id in selected.Skip(1))
        {
            var other = Find(id);
            if (other.phase != first.phase || other.parent != first.parent ||
                other.slot != first.slot)
                throw new InvalidOperationException("只能同时移动同一层级的步骤。");
        }
        var lookup = selected.ToHashSet();
        ChangeList(first.phase, first.parent, first.slot, nodes =>
        {
            var list = nodes.ToList();
            if (list.Count(node => lookup.Contains(node.Id)) != lookup.Count)
                throw new InvalidOperationException("选中步骤已变化，请重新选择。");
            if (direction < 0)
            {
                for (var i = 1; i < list.Count; i++)
                {
                    if (lookup.Contains(list[i].Id) &&
                        !lookup.Contains(list[i - 1].Id))
                        (list[i - 1], list[i]) = (list[i], list[i - 1]);
                }
            }
            else
            {
                for (var i = list.Count - 2; i >= 0; i--)
                {
                    if (lookup.Contains(list[i].Id) &&
                        !lookup.Contains(list[i + 1].Id))
                        (list[i + 1], list[i]) = (list[i], list[i + 1]);
                }
            }
            if (list.Select(node => node.Id).SequenceEqual(nodes.Select(node => node.Id)))
                throw new InvalidOperationException("所选步骤已到达当前层级的边界。");
            return list.ToImmutableArray();
        });
    }

    public void Move(StepId id, TestPhase phase, StepId? parent, string? slot, int index)
    {
        var node = Current.Walk().First(x => x.Id == id);
        if (TestDocument.WalkNodes([node]).Any(x => x.Id == parent))
            throw new InvalidOperationException("Cannot move node into its own subtree");
        var (oldPhase, oldParent, oldSlot, oldIndex) = Find(id);
        var source = Current;
        try
        {
            // Remove+insert as one history entry, with index correction for same list.
            var removed = EditList(Current, oldPhase, oldParent, oldSlot, a => a.RemoveAt(oldIndex));
            if (phase == oldPhase && parent == oldParent && slot == oldSlot && index > oldIndex) index--;
            var moved = EditList(removed, phase, parent, slot, a => a.Insert(index, node));
            Apply(moved);
        }
        catch { Current = source; throw; }
    }
    private (TestPhase phase, StepId? parent, string? slot, int index) Find(StepId id)
    {
        foreach (var phase in Enum.GetValues<TestPhase>())
        {
            var found = FindIn(Current.Get(phase), id, null, null);
            if (found is { } x) return (phase, x.parent, x.slot, x.index);
        }
        throw new KeyNotFoundException($"Step {id} not found");
    }
    private static (StepId? parent, string? slot, int index)? FindIn(
        ImmutableArray<StepNode> nodes, StepId id, StepId? parent, string? slot)
    {
        for (var i = 0; i < nodes.Length; i++)
        {
            if (nodes[i].Id == id) return (parent, slot, i);
            foreach (var child in nodes[i].Slots)
            {
                var result = FindIn(child.Value, id, nodes[i].Id, child.Key);
                if (result is not null) return result;
            }
        }
        return null;
    }
    private void Update(StepId id, Func<StepNode, StepNode> update)
    {
        var (phase, parent, slot, index) = Find(id);
        ChangeList(phase, parent, slot, a => a.SetItem(index, update(a[index])));
    }
    private void ChangeList(TestPhase phase, StepId? parent, string? slot,
        Func<ImmutableArray<StepNode>, ImmutableArray<StepNode>> edit) =>
        Apply(EditList(Current, phase, parent, slot, edit));
    private static TestDocument EditList(TestDocument doc, TestPhase phase, StepId? parent,
        string? slot, Func<ImmutableArray<StepNode>, ImmutableArray<StepNode>> edit)
    {
        if (parent is null) return doc with { Phases = doc.Phases.SetItem(phase, edit(doc.Get(phase))) };
        if (string.IsNullOrWhiteSpace(slot)) throw new ArgumentException("Child slot required");
        var found = false;
        ImmutableArray<StepNode> Change(ImmutableArray<StepNode> nodes) => nodes.Select(n =>
        {
            if (n.Id == parent)
            {
                if (!n.Slots.TryGetValue(slot, out var children))
                    throw new ArgumentException($"Missing child slot {slot}");
                found = true; return n with { Slots = n.Slots.SetItem(slot, edit(children)) };
            }
            return n with { Slots = n.Slots.ToImmutableDictionary(s => s.Key, s => Change(s.Value)) };
        }).ToImmutableArray();
        var updated = Change(doc.Get(phase));
        if (!found) throw new KeyNotFoundException("Parent not found in specified phase");
        return doc with { Phases = doc.Phases.SetItem(phase, updated) };
    }
}
