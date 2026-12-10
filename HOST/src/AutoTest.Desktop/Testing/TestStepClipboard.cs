using System.Collections.Immutable;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// Detached, immutable authoring selection. It can be copied between TEST tabs
/// without retaining a live row, source editor or WPF control reference.
/// </summary>
public sealed record TestStepClipboardSnapshot(Guid SourceProjectId,
    ImmutableArray<StepNode> Trees, ImmutableArray<TestTargetMapping> RequiredMappings)
{
    public TestStepClipboardSnapshot(Guid projectId, StepNode tree,
        ImmutableArray<TestTargetMapping> mappings)
        : this(projectId, [tree], mappings) { }

    // Compatibility for existing single-step actions and tests.
    public StepNode Tree => Trees[0];

    public static TestStepClipboardSnapshot Capture(Guid projectId,
        TestDocument source, StepNode tree) =>
        Capture(projectId, source, new[] { tree });

    public static TestStepClipboardSnapshot Capture(Guid projectId,
        TestDocument source, IReadOnlyList<StepNode> trees)
    {
        if (projectId == Guid.Empty) throw new ArgumentException("缺少来源工程。");
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(trees);
        if (trees.Count == 0 || trees.Any(x => x is null))
            throw new ArgumentException("必须选择有效的测试步骤。", nameof(trees));
        var usedNames = trees.SelectMany(root => TestDocument.WalkNodes([root]))
            .SelectMany(step => new[]
            {
                step.Properties.GetValueOrDefault("target", ""),
                step.Properties.GetValueOrDefault("profile", "")
            })
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(projectId, trees.ToImmutableArray(),
            source.Mappings.Where(m => usedNames.Contains(m.Name)).ToImmutableArray());
    }

    public bool CanPasteInto(Guid projectId)
    {
        if (projectId == SourceProjectId) return true;
        // Project-bound actions must be explicitly rebound; never silently
        // carry a different ECU's CAN, waveform or flow resource reference.
        return RequiredMappings.IsEmpty &&
            !Trees.SelectMany(root => TestDocument.WalkNodes([root])).Any(step =>
                step.Type is "CallPublicFlow" or "WaveCheck" ||
                step.Properties.ContainsKey("target") ||
                step.Properties.ContainsKey("profile") ||
                step.Properties.ContainsKey("standardId") ||
                step.Properties.ContainsKey("flowAssetId"));
    }
}

public static class TestStepClipboard
{
    public static TestStepClipboardSnapshot? Current { get; private set; }
    public static event Action? Changed;

    public static void Copy(TestStepClipboardSnapshot snapshot)
    {
        Current = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        Changed?.Invoke();
    }
}
