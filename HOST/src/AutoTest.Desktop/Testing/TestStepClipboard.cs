using System.Collections.Immutable;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Testing;

/// <summary>
/// An immutable, in-process TEST authoring clipboard. Unlike a StepId, a
/// snapshot survives switching or closing the source case. It is never an
/// executable resource, and copying never modifies the source document.
/// </summary>
public sealed record TestStepClipboardSnapshot(Guid SourceProjectId,
    StepNode Tree, ImmutableArray<TestTargetMapping> RequiredMappings)
{
    public static TestStepClipboardSnapshot Capture(Guid projectId,
        TestDocument source, StepNode tree)
    {
        if (projectId == Guid.Empty) throw new ArgumentException("缺少来源工程。");
        var usedNames = TestDocument.WalkNodes([tree])
            .SelectMany(step => new[]
            {
                step.Properties.GetValueOrDefault("target", ""),
                step.Properties.GetValueOrDefault("profile", "")
            })
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new(projectId, tree,
            source.Mappings.Where(m => usedNames.Contains(m.Name)).ToImmutableArray());
    }

    public bool CanPasteInto(Guid projectId)
    {
        if (projectId == SourceProjectId) return true;
        // A cross-project paste may bring only literal, project-independent
        // steps. DBC, ECU actions, wave standards and flow calls must first
        // be explicitly imported/bound to the destination ECU project.
        return RequiredMappings.IsEmpty &&
            !TestDocument.WalkNodes([Tree]).Any(step =>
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
