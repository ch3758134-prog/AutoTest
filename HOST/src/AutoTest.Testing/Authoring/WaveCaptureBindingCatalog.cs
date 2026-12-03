using AutoTest.Core;

namespace AutoTest.Testing.Authoring;

/// <summary>
/// A capture offered by the TEST editor. This is a projection of real sibling
/// steps and their persisted captureKey, not a second runtime capture model.
/// </summary>
public sealed record WaveCaptureSource(
    string CaptureKey, StepId StartStepId, StepId? StopStepId,
    string StartName, string SignalMappingName, string? StopName)
{
    public string Label => StopStepId.HasValue
        ? StartName + " → " + StopName
        : StartName + "（尚未结束）";
}

public sealed record WaveCaptureOptions(
    IReadOnlyList<WaveCaptureSource> Sources, bool InRepeatedLoop);

/// <summary>
/// Conservatively resolves captures before a WaveStop/Analyze/Compare step in
/// the SAME straight-line sibling sequence. Conditional/flow-call boundaries
/// are barriers: a capture from a different execution path is never guessed.
/// </summary>
public static class WaveCaptureBindingCatalog
{
    public static WaveCaptureOptions Before(TestDocument document, StepId targetId)
    {
        ArgumentNullException.ThrowIfNull(document);
        Located? place = null;
        foreach (var phase in new[] { TestPhase.Prepare, TestPhase.Test, TestPhase.Cleanup })
            if (TryFind(document.Get(phase), targetId, false, out place))
                break;
        if (place is null) return new WaveCaptureOptions([], false);
        if (place.RepeatedLoop) return new WaveCaptureOptions([], true);

        var active = new Dictionary<string, StepNode>(StringComparer.OrdinalIgnoreCase);
        var completed = new Dictionary<string, WaveCaptureSource>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < place.Index; ++i)
        {
            var node = place.Siblings[i];
            if (!StepExecutionPolicy.IsEnabled(node)) continue;
            // A nested flow could start, stop or replace a capture conditionally.
            // Existing links that cross this boundary are preserved elsewhere,
            // but this picker does not claim to prove their validity.
            if (MayChangeWaveState(node))
            {
                active.Clear();
                completed.Clear();
                continue;
            }
            var key = node.Properties.GetValueOrDefault("captureKey", "").Trim();
            if (key.Length == 0) continue;

            if (node.Type == "WaveStart")
            {
                if (!used.Add(key))
                {
                    ambiguous.Add(key);
                    active.Remove(key);
                    completed.Remove(key);
                }
                else if (!ambiguous.Contains(key))
                {
                    active[key] = node;
                    completed.Remove(key);
                }
            }
            else if (node.Type == "WaveStop")
            {
                if (active.Remove(key, out var start) && !ambiguous.Contains(key))
                    completed[key] = new WaveCaptureSource(key, start.Id, node.Id,
                        start.Name, start.Properties.GetValueOrDefault("target", ""), node.Name);
                else
                    completed.Remove(key);
            }
        }

        WaveCaptureSource[] sources = place.Target.Type == "WaveStop"
            ? active.Where(x => !ambiguous.Contains(x.Key))
                .Select(x => new WaveCaptureSource(x.Key, x.Value.Id, null,
                    x.Value.Name, x.Value.Properties.GetValueOrDefault("target", ""), null))
                .ToArray()
            : place.Target.Type is "WaveAnalyze" or "WaveCompare"
                ? completed.Where(x => !ambiguous.Contains(x.Key))
                    .Select(x => x.Value).ToArray()
                : [];
        return new WaveCaptureOptions(sources, false);
    }

    // A condition or loop that only changes IGN/KEY/variables cannot erase
    // an already-completed waveform. Unknown frozen public-flow calls remain
    // barriers because their effect is not proven in this local document.
    private static bool MayChangeWaveState(StepNode node) =>
        node.Type == "CallPublicFlow" ||
        node.Slots.Values.Any(children => children.Any(child =>
            child.Type is "WaveStart" or "WaveStop" ||
            MayChangeWaveState(child)));

    private sealed record Located(StepNode[] Siblings, int Index, StepNode Target,
        bool RepeatedLoop);

    private static bool TryFind(IEnumerable<StepNode> nodes, StepId id,
        bool repeatedLoop, out Located? found)
    {
        var siblings = nodes.ToArray();
        for (var i = 0; i < siblings.Length; ++i)
        {
            var step = siblings[i];
            if (step.Id == id)
            {
                found = new Located(siblings, i, step, repeatedLoop);
                return true;
            }
            var loopRepeats = step.Type == "Loop" &&
                (!int.TryParse(step.Properties.GetValueOrDefault("count", "1"), out var count)
                    || count > 1);
            foreach (var childSlot in step.Slots.Values)
                if (TryFind(childSlot, id, repeatedLoop || loopRepeats, out found))
                    return true;
        }
        found = null;
        return false;
    }
}
