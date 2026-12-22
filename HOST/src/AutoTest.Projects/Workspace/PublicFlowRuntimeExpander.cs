using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AutoTest.Core;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// Exactly one TEST interpreter: resolved public-flow steps are materialized
/// into a pinned canonical TEST before the first hardware lease or FLASH.
/// There is no second flow executor, implicit revision upgrade or runtime
/// file lookup from a physical step.
///
/// Current executable public flows are parameterless. Formal parameterized
/// flows fail closed until an explicit input/output binding contract is added.
/// Each call receives deterministic, isolated mapping/variable/capture aliases;
/// independent calls cannot accidentally share a TEST variable or wave buffer.
/// </summary>
public static class PublicFlowRuntimeExpander
{
    private const int MaxDepth = 16;
    private const int MaxLoadedReferences = 256;
    private const int MaxExpandedNodes = 12000;

    public static TestDocument Expand(OpenProjectContext project, TestDocument source,
        Action<AssetEntry>? onPinnedReference = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Walk().Any(n =>
            n.Type == "CallPublicFlow" && StepExecutionPolicy.IsEnabled(n)))
            return source;

        var mappings = source.Mappings.ToList();
        var cache = new Dictionary<Guid, (string Sha, PublicFlowDocument Flow)>();
        var stack = new HashSet<Guid>();
        var count = 0;

        static string Digest(string material)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(material));
            return Convert.ToHexString(bytes).ToLowerInvariant();
        }

        static StepId StableStepId(string scope, StepId original)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(
                "AUTOTEST_FLOW_STEP_V1|" + scope + "|" + original.Value.ToString("N")));
            return StepId.Create(new Guid(hash.AsSpan(0, 16)));
        }

        static string ScopedName(string prefix, string raw)
        {
            var full = prefix + raw;
            return full.Length <= 128 ? full :
                prefix + raw[..Math.Min(65, raw.Length)] + "_" + Digest(raw)[..12];
        }

        static string Value(string raw, string prefix) =>
            raw.StartsWith("$", StringComparison.Ordinal) && raw.Length > 1
                ? "$" + ScopedName(prefix, raw[1..]) : raw;

        (PublicFlowDocument Flow, string Sha) LoadPinned(StepNode call)
        {
            if (!Guid.TryParse(call.Properties.GetValueOrDefault("flowAssetId"), out var id) ||
                id == Guid.Empty ||
                !int.TryParse(call.Properties.GetValueOrDefault("flowRevision"),
                    NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
                revision < 1 ||
                call.Properties.GetValueOrDefault("flowSha") is not { Length: 64 } sha ||
                !sha.All(Uri.IsHexDigit))
                throw new InvalidDataException("公共流程“" + call.Name +
                    "”缺少有效的流程 ID、修订或 SHA；不能执行。");
            var asset = project.Definition.Assets.FirstOrDefault(x =>
                x.Id.Value == id && x.Kind == ProjectWorkspaceService.PublicFlowKind);
            if (asset is null || asset.Revision != revision ||
                !string.Equals(asset.Sha256, sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("公共流程“" + call.Name +
                    "”固定引用已失效；请在 TEST 中显式选择当前流程，不能自动换版本。");
            if (cache.TryGetValue(id, out var saved))
            {
                if (!string.Equals(saved.Sha, sha, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("同一次 TEST 不能将公共流程绑定到两个不同修订。");
                return (saved.Flow, saved.Sha);
            }
            if (cache.Count >= MaxLoadedReferences)
                throw new InvalidDataException("公共流程引用超出单次 TEST 资源上限。");
            var fullPath = ProjectPathPolicy.Normalize(
                project.RootDirectory, asset.RelativePath);
            var bytes = BoundedProjectFileReader.Read(
                fullPath, BoundedProjectFileReader.MaximumForKind(asset.Kind));
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), sha,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    "公共流程“" + asset.Name + "”的文件内容或 SHA 不符合工程固定资源。");
            var flow = PublicFlowCodec.Deserialize(new UTF8Encoding(false, true).GetString(bytes));
            // Validate all declared references, including links in disabled
            // child nodes. The immutable document must not hide stale edges.
            foreach (var reference in flow.References)
            {
                reference.Validate();
                var pinned = project.Definition.Assets.FirstOrDefault(x =>
                    x.Id.Value == reference.AssetId &&
                    x.Kind == ProjectWorkspaceService.PublicFlowKind);
                if (pinned is null || pinned.Revision != reference.Revision ||
                    !string.Equals(pinned.Sha256, reference.Sha256,
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        "公共流程“" + flow.Name + "”中存在未固定到当前工程的引用。");
            }
            cache.Add(id, (sha, flow));
            // Resolve reports exact transitive public-flow assets, including
            // nested calls. Disabled flows and unrelated library drafts are
            // not prerequisites of this physical TEST invocation.
            onPinnedReference?.Invoke(asset);
            return (flow, sha);
        }

        StepNode Rewrite(StepNode node, string scope, bool insideFlow, int depth,
            bool ancestorEnabled = true)
        {
            if (++count > MaxExpandedNodes)
                throw new InvalidDataException("公共流程展开节点过多，禁止授权真实 ECU 操作。");
            var nodeId = insideFlow ? StableStepId(scope, node.Id) : node.Id;
            if (node.Type == "CallPublicFlow")
            {
                // Disabled call does not authorize resource expansion, but
                // remains visible in the same TEST step and audit hierarchy.
                if (!ancestorEnabled || !StepExecutionPolicy.IsEnabled(node))
                    return new StepNode(nodeId, "Sequence", node.Name,
                        ImmutableDictionary<string, string>.Empty.Add("enabled", "false"),
                        ImmutableDictionary<string, ImmutableArray<StepNode>>.Empty
                            .Add("body", ImmutableArray<StepNode>.Empty));
                if (depth >= MaxDepth)
                    throw new InvalidDataException("公共流程调用深度超出限制，不能运行。");
                var (flow, hash) = LoadPinned(node);
                var sourceId = Guid.Parse(node.Properties["flowAssetId"]);
                if (!stack.Add(sourceId))
                    throw new InvalidDataException(
                        "公共流程存在递归调用：" + flow.Name + "，不得启动真实测试。");
                try
                {
                    // Each call site gets a distinct deterministic namespace
                    // and immutable STEP IDs. Two invocations of the same
                    // reusable flow are distinguishable in StepOccurrence/RECORD.
                    // Fixed-width nested namespace. Directly concatenating
                    // ancestor GUIDs would exceed the 128-character TEST
                    // mapping name contract at moderate flow depth.
                    var childScope = "f" + Digest(scope + "/" +
                        nodeId.Value.ToString("N"))[..28] + "_";
                    foreach (var mapping in flow.Mappings)
                        mappings.Add(mapping with
                        {
                            Name = ScopedName(childScope + "m_", mapping.Name)
                        });
                    var inputs = PublicFlowParameters.ReadBindings(node.Properties.GetValueOrDefault("flowInputs"));
                    var outputs = PublicFlowParameters.ReadBindings(node.Properties.GetValueOrDefault("flowOutputs"));
                    PublicFlowParameters.ValidateCall(flow, inputs, outputs);
                    var body = ImmutableArray.CreateBuilder<StepNode>();
                    StepId InternalId(string marker)
                    {
                        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("AUTOTEST_FLOW_INTERNAL_V1|" + childScope + marker));
                        return StepId.Create(new Guid(hash.AsSpan(0, 16)));
                    }
                    foreach (var parameter in flow.Parameters.Where(p => p.Direction == PublicFlowParameterDirection.Input))
                    {
                        var expression = inputs.TryGetValue(parameter.Name, out var supplied) ? supplied : parameter.DefaultValue;
                        if (expression is null) continue;
                        if (insideFlow) expression = Value(expression, scope + "v_");
                        body.Add(new StepNode(InternalId("input:" + parameter.Name), "FlowAssign",
                            "输入 · " + parameter.Name, ImmutableDictionary<string, string>.Empty
                                .Add("variable", ScopedName(childScope + "v_", parameter.Name))
                                .Add("value", expression).Add("valueType", parameter.Type),
                            ImmutableDictionary<string, ImmutableArray<StepNode>>.Empty));
                    }
                    body.AddRange(flow.Body.Select(x => Rewrite(x,
                        childScope, insideFlow: true, depth: depth + 1)));
                    var returns = flow.Parameters.Where(p => p.Direction == PublicFlowParameterDirection.Output)
                        .Select(p => new PublicFlowParameters.ReturnBinding(
                            ScopedName(childScope + "v_", p.Name),
                            insideFlow ? ScopedName(scope + "v_", outputs[p.Name]) : outputs[p.Name], p.Type))
                        .ToArray();
                    if (returns.Length != 0)
                        body.Add(new StepNode(InternalId("return"), "FlowReturn", "公共流程输出",
                            ImmutableDictionary<string, string>.Empty.Add("bindings", JsonSerializer.Serialize(returns)),
                            ImmutableDictionary<string, ImmutableArray<StepNode>>.Empty));
                    var wrapperProperties = node.Properties
                        .Remove("flowAssetId").Remove("flowRevision").Remove("flowSha")
                        .Remove("flowInputs").Remove("flowOutputs")
                        .SetItem("sourceFlowSha256", hash);
                    return new StepNode(nodeId, "Sequence",
                        node.Name + " · " + flow.Name + " · " + hash[..10],
                        wrapperProperties, ImmutableDictionary<string, ImmutableArray<StepNode>>.Empty
                            .Add("body", body.ToImmutable()));
                }
                finally { stack.Remove(sourceId); }
            }

            var properties = node.Properties;
            if (insideFlow)
            {
                var localMaps = new HashSet<string>(mappings.Where(m =>
                        m.Name.StartsWith(scope + "m_", StringComparison.Ordinal))
                    .Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
                foreach (var prop in properties)
                {
                    var value = prop.Value;
                    if (prop.Key is "target" or "profile" &&
                        !string.IsNullOrEmpty(value))
                    {
                        var candidate = ScopedName(scope + "m_", value);
                        if (localMaps.Contains(candidate)) value = candidate;
                    }
                    else if (prop.Key is "captureKey" && value.Length > 0)
                        value = ScopedName(scope + "wave_", value);
                    else if (prop.Key == "variable" && value.Length > 0)
                        value = ScopedName(scope + "v_", value);
                    else if (prop.Key is "value" or "left" or "right" or
                             "equals" or "expected" && value.Length > 0)
                        value = Value(value, scope + "v_");
                    if (value != prop.Value) properties = properties.SetItem(prop.Key, value);
                }
            }
            var enabledChildren = ancestorEnabled && StepExecutionPolicy.IsEnabled(node);
            var slots = node.Slots.ToImmutableDictionary(slot => slot.Key,
                slot => slot.Value.Select(child => Rewrite(child, scope,
                        insideFlow, depth, enabledChildren))
                    .ToImmutableArray(), StringComparer.Ordinal);
            return node with { Id = nodeId, Properties = properties, Slots = slots };
        }

        var phases = source.Phases.ToImmutableDictionary(kv => kv.Key,
            kv => kv.Value.Select(x => Rewrite(x, "", insideFlow: false, depth: 0))
                .ToImmutableArray());
        var expanded = source with
        {
            Phases = phases,
            Mappings = mappings.ToImmutableArray()
        };
        var issues = TestTargetMappings.Validate(expanded.Mappings);
        if (!issues.IsEmpty)
            throw new InvalidDataException(
                "公共流程调用展开后映射身份冲突：" + string.Join("; ", issues));
        return expanded;
    }
}
