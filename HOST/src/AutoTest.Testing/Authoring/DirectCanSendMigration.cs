using System.Collections.Immutable;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Testing.Authoring;

/// <summary>
/// CAN sending is the literal frame on the ECU CAN bus. DBC assistance can
/// edit these bytes, but it must not make a finished send step depend on a
/// mutable DBC asset revision. No signal reads or wave references are changed.
/// </summary>
public static class DirectCanSendMigration
{
    public sealed record Candidate(StepId StepId, string StepName,
        TestTargetMapping Original, TestTargetMapping Direct, string HexPayload);

    public static TestTargetMapping DirectTarget(uint canId, bool extended)
    {
        if (canId > (extended ? 0x1FFFFFFFu : 0x7FFu))
            throw new ArgumentOutOfRangeException(nameof(canId),
                "CAN ID 与标准帧/扩展帧范围不匹配。");
        return new TestTargetMapping(
            "RAW-ECU-CAN-0x" + canId.ToString("X") + (extended ? "-EXT" : "-STD"),
            TestTargetKind.RawCan, default, 0, "", BusRole.DutCan, canId, extended);
    }

    public static IReadOnlyList<Candidate> Candidates(TestDocument document)
    {
        var byName = document.Mappings.ToDictionary(x => x.Name,
            StringComparer.OrdinalIgnoreCase);
        var candidates = new List<Candidate>();
        foreach (var step in document.Walk())
        {
            if (step.Type != "Write" || !step.Properties.TryGetValue("target", out var name) ||
                !byName.TryGetValue(name, out var source) ||
                source.Kind != TestTargetKind.CanMessage || source.Role != BusRole.DutCan ||
                !step.Properties.TryGetValue("value", out var value) ||
                !value.StartsWith("HEX:", StringComparison.OrdinalIgnoreCase))
                continue;
            byte[] payload;
            try
            {
                payload = System.Convert.FromHexString(string.Concat(value[4..]
                    .Where(c => !char.IsWhiteSpace(c))));
            }
            catch (FormatException) { continue; }
            if (payload.Length > 8 ||
                source.CanId > (source.Extended ? 0x1FFFFFFFu : 0x7FFu))
                continue;
            var direct = DirectTarget(source.CanId, source.Extended);
            candidates.Add(new(step.Id, step.Name, source, direct,
                "HEX:" + System.Convert.ToHexString(payload)));
        }
        return candidates;
    }

    /// <summary>
    /// A single undoable TEST document edit. Only Write target mappings move
    /// to raw ECU CAN; literal payload, period, duration, enabled flag, step ID
    /// and ordering remain byte-for-byte untouched. Old DBC mappings remain
    /// available if another real DBC-dependent node refers to them.
    /// </summary>
    public static (TestDocument Document, int Converted) Convert(TestDocument document)
    {
        var candidates = Candidates(document);
        if (candidates.Count == 0) return (document, 0);
        var maps = document.Mappings.ToBuilder();
        foreach (var candidate in candidates)
        {
            var existing = maps.FirstOrDefault(x =>
                string.Equals(x.Name, candidate.Direct.Name,
                    StringComparison.OrdinalIgnoreCase));
            if (existing is not null && existing != candidate.Direct)
                throw new InvalidOperationException(
                    "直接 CAN 目标名称已被其他操作对象占用：" + candidate.Direct.Name);
            if (existing is null) maps.Add(candidate.Direct);
        }
        var changes = candidates.ToDictionary(x => x.StepId, x => x.Direct.Name);
        StepNode Update(StepNode node)
        {
            var edited = changes.TryGetValue(node.Id, out var raw)
                ? node.WithProperty("target", raw) : node;
            if (edited.Slots.Count == 0) return edited;
            return edited with
            {
                Slots = edited.Slots.ToImmutableDictionary(
                    slot => slot.Key,
                    slot => slot.Value.Select(Update).ToImmutableArray(),
                    StringComparer.Ordinal)
            };
        }
        var phases = document.Phases.ToImmutableDictionary(
            phase => phase.Key,
            phase => phase.Value.Select(Update).ToImmutableArray());
        var result = document with
        {
            Phases = phases,
            Mappings = maps.ToImmutable()
        };
        var errors = TestTargetMappings.Validate(result.Mappings);
        if (!errors.IsEmpty)
            throw new InvalidDataException("CAN 发送修正未通过映射检查：" +
                string.Join("；", errors));
        return (result, candidates.Count);
    }
}
