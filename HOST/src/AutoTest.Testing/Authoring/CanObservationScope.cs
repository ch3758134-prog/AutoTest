using System.Collections.Immutable;

namespace AutoTest.Testing.Authoring;

/// <summary>Observation names are local to this execution. Only origins
/// guaranteed on every incoming path may be referenced after a branch.</summary>
public static class CanObservationScope
{
    public static ImmutableArray<string> Validate(TestDocument document)
    {
        var errors = ImmutableArray.CreateBuilder<string>();
        static Dictionary<string, string> Copy(Dictionary<string, string> source) =>
            new(source, StringComparer.OrdinalIgnoreCase);
        void Walk(IEnumerable<StepNode> nodes, Dictionary<string, string> origins)
        {
            foreach (var node in nodes)
            {
                if (!StepExecutionPolicy.IsEnabled(node)) continue;
                var key = node.Properties.GetValueOrDefault("observation", "").Trim();
                var target = node.Properties.GetValueOrDefault("target", "");
                if (node.Type == "CanObserveStart" && key.Length > 0)
                    origins[key] = target;
                else if (node.Type is "Read" or "WaitUntil" or "AssertSignal" && key.Length > 0)
                {
                    if (!origins.TryGetValue(key, out var source) ||
                        !source.Equals(target, StringComparison.OrdinalIgnoreCase))
                        errors.Add(node.Name + ": 观察引用没有同一信号的可保证上游起点：" + key);
                    if (node.Type == "Read" &&
                        node.Properties.GetValueOrDefault("mode", "Next") != "Next")
                        errors.Add(node.Name + ": 指定观察引用时必须使用 Next 读取。");
                }
                if (node.Type == "If")
                {
                    var yes = Copy(origins); var no = Copy(origins);
                    if (node.Slots.TryGetValue("then", out var then)) Walk(then, yes);
                    if (node.Slots.TryGetValue("else", out var otherwise)) Walk(otherwise, no);
                    origins.Clear();
                    foreach (var entry in yes)
                        if (no.TryGetValue(entry.Key, out var value) &&
                            value.Equals(entry.Value, StringComparison.OrdinalIgnoreCase))
                            origins[entry.Key] = value;
                }
                else if (node.Type == "Switch" && node.Slots.TryGetValue("cases", out var cases))
                {
                    var exits = new List<Dictionary<string, string>>();
                    bool hasDefault = false;
                    foreach (var arm in cases.Where(StepExecutionPolicy.IsEnabled))
                    {
                        hasDefault |= arm.Properties.GetValueOrDefault("equals", "")
                            .Equals("default", StringComparison.OrdinalIgnoreCase);
                        var branch = Copy(origins);
                        if (arm.Slots.TryGetValue("body", out var body)) Walk(body, branch);
                        exits.Add(branch);
                    }
                    if (!hasDefault) exits.Add(Copy(origins));
                    if (exits.Count > 0)
                    {
                        origins.Clear();
                        foreach (var entry in exits[0])
                            if (exits.All(e => e.TryGetValue(entry.Key, out var value) &&
                                value.Equals(entry.Value, StringComparison.OrdinalIgnoreCase)))
                                origins[entry.Key] = entry.Value;
                    }
                }
                else if (node.Type == "Loop" && node.Slots.TryGetValue("body", out var loop))
                {
                    var branch = Copy(origins);
                    Walk(loop, branch);
                    // Zero iterations are possible. A replacement in the loop
                    // cannot guarantee the original origin after the loop.
                    foreach (var name in origins.Keys.ToArray())
                        if (!branch.TryGetValue(name, out var value) ||
                            !value.Equals(origins[name], StringComparison.OrdinalIgnoreCase))
                            origins.Remove(name);
                }
                else if (node.Type == "Sequence" && node.Slots.TryGetValue("body", out var body))
                    Walk(body, origins);
            }
        }
        var prepare = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Walk(document.Get(TestPhase.Prepare), prepare);
        Walk(document.Get(TestPhase.Test), Copy(prepare));
        Walk(document.Get(TestPhase.Cleanup), Copy(prepare));
        return errors.ToImmutable();
    }
}
