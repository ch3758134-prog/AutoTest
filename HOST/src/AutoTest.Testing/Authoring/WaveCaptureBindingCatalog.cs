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
    public static WaveCaptureOptions Before(TestDocument document, StepId targetId) =>
        Index(document).TryGetValue(targetId, out var found)
            ? found : new WaveCaptureOptions([], false);

    /// <summary>
    /// One pass through each sibling sequence for all wave-step choices.
    /// Building this index once during TEST projection avoids searching the
    /// full case separately for each WaveStop/WaveCompare row.
    /// </summary>
    public static IReadOnlyDictionary<StepId, WaveCaptureOptions> Index(
        TestDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var result = new Dictionary<StepId, WaveCaptureOptions>();

        void Visit(IEnumerable<StepNode> nodes, bool repeatedLoop)
        {
            var active = new Dictionary<string, StepNode>(
                StringComparer.OrdinalIgnoreCase);
            var completed = new Dictionary<string, WaveCaptureSource>(
                StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ambiguous = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var node in nodes)
            {
                WaveCaptureSource[] available = repeatedLoop ? [] :
                    node.Type == "WaveStop"
                        ? active.Where(x => !ambiguous.Contains(x.Key))
                            .Select(x => new WaveCaptureSource(x.Key, x.Value.Id,
                                null, x.Value.Name,
                                x.Value.Properties.GetValueOrDefault("target", ""),
                                null)).ToArray()
                        : node.Type is "WaveAnalyze" or "WaveCompare"
                            ? completed.Where(x => !ambiguous.Contains(x.Key))
                                .Select(x => x.Value).ToArray()
                            : [];
                result.TryAdd(node.Id, new WaveCaptureOptions(available, repeatedLoop));

                var nestedRepeated = repeatedLoop || node.Type == "Loop" &&
                    (!int.TryParse(
                        node.Properties.GetValueOrDefault("count", "1"),
                        out var count) || count > 1);
                foreach (var slot in node.Slots.Values)
                    Visit(slot, nestedRepeated);

                if (!StepExecutionPolicy.IsEnabled(node)) continue;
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
                    if (active.Remove(key, out var first) &&
                        !ambiguous.Contains(key))
                        completed[key] = new WaveCaptureSource(key, first.Id,
                            node.Id, first.Name,
                            first.Properties.GetValueOrDefault("target", ""),
                            node.Name);
                    else
                        completed.Remove(key);
                }
            }
        }

        foreach (var phase in new[]
                 { TestPhase.Prepare, TestPhase.Test, TestPhase.Cleanup })
            Visit(document.Get(phase), repeatedLoop: false);
        return result;
    }

    // A condition or loop that only changes IGN/KEY/variables cannot erase
    // an already-completed waveform. Unknown frozen public-flow calls remain
    // barriers because their effect is not proven in this local document.
    private static bool MayChangeWaveState(StepNode node) =>
        node.Type == "CallPublicFlow" ||
        node.Slots.Values.Any(children => children.Any(child =>
            child.Type is "WaveStart" or "WaveStop" ||
            MayChangeWaveState(child)));

}
