using System.Globalization;
using System.Text.Json;

namespace AutoTest.Testing.Authoring;

/// <summary>Explicit, bounded public-flow call bindings. Values remain TEST expressions.</summary>
public static class PublicFlowParameters
{
    public sealed record ReturnBinding(string Source, string Target, string Type);
    public static bool IsName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= 128 && (char.IsLetter(name[0]) || name[0] == '_') &&
        name.All(c => char.IsLetterOrDigit(c) || c is '_' or '.');

    public static bool IsType(string? type) => type is "string" or "number" or "integer" or "boolean";
    public static bool IsValue(string type, string value) => type switch
    {
        "string" => true,
        "number" => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n),
        "integer" => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        "boolean" => bool.TryParse(value, out _),
        _ => false
    };

    public static Dictionary<string, string> ReadBindings(string? json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(json)) return result;
        if (json.Length > 16384) throw new FormatException("公共流程参数映射过长。");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("参数映射必须是对象。");
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            var value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
            if (!IsName(property.Name) || value is null || value.Length > 4096 ||
                result.Count >= 128 || !result.TryAdd(property.Name, value))
                throw new FormatException("公共流程参数映射无效或重复。");
        }
        return result;
    }

    public static void ValidateCall(PublicFlowDocument flow, Dictionary<string, string> inputs,
        Dictionary<string, string> outputs)
    {
        var inputNames = flow.Parameters.Where(p => p.Direction == PublicFlowParameterDirection.Input)
            .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outputNames = flow.Parameters.Where(p => p.Direction == PublicFlowParameterDirection.Output)
            .Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (inputs.Keys.Any(k => !inputNames.Contains(k)) || outputs.Keys.Any(k => !outputNames.Contains(k)) ||
            outputs.Values.Any(v => !IsName(v)) ||
            outputs.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count() != outputs.Count)
            throw new InvalidDataException("公共流程参数目标无效、重复或不属于声明。");
        foreach (var p in flow.Parameters)
        {
            if (!IsName(p.Name) || !IsType(p.Type) || !Enum.IsDefined(p.Direction))
                throw new InvalidDataException("公共流程参数类型或名称无效：" + p.Name);
            if (p.Direction == PublicFlowParameterDirection.Output)
            {
                if (!outputs.ContainsKey(p.Name)) throw new InvalidDataException("缺少输出目标：" + p.Name);
            }
            else
            {
                var value = inputs.TryGetValue(p.Name, out var supplied) ? supplied : p.DefaultValue;
                if (value is null && p.Required) throw new InvalidDataException("缺少输入：" + p.Name);
                if (value is not null && (value.StartsWith("$", StringComparison.Ordinal)
                    ? !IsName(value[1..]) : !IsValue(p.Type, value)))
                    throw new InvalidDataException("输入类型不匹配：" + p.Name);
            }
        }
        var doc = TestDocument.Create(flow.Name);
        doc = doc with { Phases = doc.Phases.SetItem(TestPhase.Test, flow.Body) };
        var guaranteed = TestVariableFlowValidator.GuaranteedAfter(doc, inputNames)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in flow.Parameters.Where(p => p.Direction == PublicFlowParameterDirection.Output))
            if (!guaranteed.Contains(p.Name))
                throw new InvalidDataException("公共流程输出在所有正常路径上均须赋值：" + p.Name);
    }

    public static ReturnBinding[] ReadReturns(string json)
    {
        var values = JsonSerializer.Deserialize<ReturnBinding[]>(json) ?? throw new FormatException("输出绑定为空。");
        if (values.Length > 128 || values.Any(x => !IsName(x.Source) || !IsName(x.Target) || !IsType(x.Type)) ||
            values.Select(x => x.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count() != values.Length)
            throw new FormatException("输出绑定无效。");
        return values;
    }
}
