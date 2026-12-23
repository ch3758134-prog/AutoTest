using System.Collections.Immutable;
using AutoTest.Core;

namespace AutoTest.Testing.Authoring;

/// <summary>Names refer to a particular periodic start occurrence. A reference
/// must be available on every path reaching its use. Runtime also checks the
/// acknowledged task generation before stopping any physical task.</summary>
public static class CanTaskScope
{
    public static ImmutableArray<string> Validate(TestDocument document)
    {
        var errors = ImmutableArray.CreateBuilder<string>();
        static Dictionary<string, StepId> Copy(Dictionary<string, StepId> source) =>
            new(source, StringComparer.OrdinalIgnoreCase);
        static void Intersect(Dictionary<string, StepId> target, List<Dictionary<string, StepId>> exits)
        {
            target.Clear();
            foreach (var item in exits[0])
                if (exits.All(e => e.TryGetValue(item.Key, out var id) && id == item.Value))
                    target[item.Key] = item.Value;
        }
        void Walk(IEnumerable<StepNode> nodes, Dictionary<string, StepId> tasks)
        {
            foreach (var node in nodes)
            {
                if (!StepExecutionPolicy.IsEnabled(node)) continue;
                var name = node.Properties.GetValueOrDefault("task", "").Trim();
                if (node.Type == "Write" && name.Length > 0)
                    tasks[name] = node.Id;
                if (node.Type == "CanStopPeriodic")
                {
                    var mode = node.Properties.GetValueOrDefault("mode", "All");
                    if (mode == "Task")
                    {
                        if (!tasks.Remove(name))
                            errors.Add(node.Name + ": 周期任务引用没有可保证的上游启动：" + name);
                    }
                    else tasks.Clear(); // legacy ID and all-stop may invalidate any name
                }
                if (node.Type == "If")
                {
                    var yes = Copy(tasks); var no = Copy(tasks);
                    if (node.Slots.TryGetValue("then", out var then)) Walk(then, yes);
                    if (node.Slots.TryGetValue("else", out var otherwise)) Walk(otherwise, no);
                    Intersect(tasks, [yes, no]);
                }
                else if (node.Type == "Switch" && node.Slots.TryGetValue("cases", out var cases))
                {
                    var exits = new List<Dictionary<string, StepId>>();
                    bool hasDefault = false;
                    foreach (var arm in cases.Where(StepExecutionPolicy.IsEnabled))
                    {
                        hasDefault |= arm.Properties.GetValueOrDefault("equals", "")
                            .Equals("default", StringComparison.OrdinalIgnoreCase);
                        var branch = Copy(tasks);
                        if (arm.Slots.TryGetValue("body", out var body)) Walk(body, branch);
                        exits.Add(branch);
                    }
                    if (!hasDefault || exits.Count == 0) exits.Add(Copy(tasks));
                    Intersect(tasks, exits);
                }
                else if (node.Type == "Loop" && node.Slots.TryGetValue("body", out var loop))
                {
                    var branch = Copy(tasks); Walk(loop, branch);
                    Intersect(tasks, [Copy(tasks), branch]);
                }
                else if (node.Type == "Sequence" && node.Slots.TryGetValue("body", out var body))
                    Walk(body, tasks);
            }
        }
        var prepare = new Dictionary<string, StepId>(StringComparer.OrdinalIgnoreCase);
        Walk(document.Get(TestPhase.Prepare), prepare);
        var test = Copy(prepare);
        Walk(document.Get(TestPhase.Test), test);
        // Cleanup may be reached before any test-phase start. A task started
        // in Prepare remains available only if Test could not replace it.
        Intersect(prepare, [Copy(prepare), test]);
        Walk(document.Get(TestPhase.Cleanup), prepare);
        return errors.ToImmutable();
    }
}
