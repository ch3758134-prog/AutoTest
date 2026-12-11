using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace AutoTest.Projects.Project;

/// <summary>One complete barcode, ordered fields, explicit expected values.
/// The project declares applicability; barcode data cannot select individual resources.</summary>
public sealed record ProjectBarcodeField(string Name, string Purpose, string Expected = "");
public sealed record ProjectBarcodeMatch(bool Accepted, string Explanation,
    IReadOnlyDictionary<string, string> Fields);

public sealed record ProjectBarcodeExpectation(string Separator,
    ImmutableArray<ProjectBarcodeField> Fields)
{
    public const string Match = "Match", Identity = "Identity", Record = "Record";
    public const string Model = "ModelCode", Customer = "CustomerCode",
        Hardware = "HardwareCode", Serial = "DutSerial";

    public const string ExampleTemplate =
        "{ModelCode}-{CustomerCode}-{ProductionDate}-{DutSerial}";

    public static ProjectBarcodeExpectation CreateDraft(string? model,
        string? customer = null) => new("-",
        [new(Model, Match, model ?? ""), new(Customer, Match, customer ?? ""),
         new("ProductionDate", Record), new(Serial, Identity)]);

    /// <summary>Human-editable field order; all physical matching still uses
    /// the validated immutable ProjectBarcodeExpectation saved in the project.</summary>
    public string ToTemplate() => string.Join(Separator, Fields.Select(field =>
        "{" + field.Name +
        (field.Purpose == Match && field.Name is not (Model or Customer)
            ? "=" + field.Expected : "") + "}"));

    public static ProjectBarcodeExpectation FromTemplate(string template,
        string model, string customer)
    {
        if (string.IsNullOrWhiteSpace(template) || template.Length > 2048)
            throw new ProjectDataException("PROJECT_SCAN_EXPECTATION",
                "请输入扫码字段结构。");
        var closing = template.IndexOf('}');
        if (closing < 0 || closing + 1 >= template.Length)
            throw new ProjectDataException("PROJECT_SCAN_EXPECTATION",
                "请按 {字段名}-{字段名} 输入扫码字段。");
        var separator = template[closing + 1].ToString();
        if (separator[0] is < '!' or > '~' ||
            char.IsLetterOrDigit(separator[0]) || separator[0] is '{' or '}')
            throw new ProjectDataException("PROJECT_SCAN_EXPECTATION",
                "扫码字段分隔符必须是一个可打印符号。");
        var fields = new List<ProjectBarcodeField>();
        foreach (var token in template.Split(separator, StringSplitOptions.None))
        {
            if (!token.StartsWith('{') || !token.EndsWith('}') || token.Length < 3)
                throw new ProjectDataException("PROJECT_SCAN_EXPECTATION",
                    "每个扫码字段需使用 {字段名}，固定期望值使用 {字段名=值}。");
            var body = token[1..^1];
            var split = body.IndexOf('=');
            var name = split < 0 ? body : body[..split];
            if (!Regex.IsMatch(name, @"^[A-Za-z][A-Za-z0-9_]*$",
                    RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
                throw new ProjectDataException("PROJECT_SCAN_EXPECTATION",
                    "扫码字段名称只能使用英文字母、数字和下划线。");
            var purpose = split >= 0 || name is Model or Customer
                ? Match : name == Serial ? Identity : Record;
            var expected = split >= 0 ? body[(split + 1)..]
                : name == Model ? model : name == Customer ? customer : "";
            fields.Add(new ProjectBarcodeField(name, purpose, expected));
        }
        var rule = new ProjectBarcodeExpectation(separator, [.. fields]);
        rule.Validate(model, customer);
        return rule;
    }

    public string ExpectedModel => Fields.First(x => x.Name == Model).Expected;
    public void Validate(string? model, string? customer = null)
    {
        void Bad(string message) => throw new ProjectDataException("PROJECT_SCAN_EXPECTATION", message);
        if (Separator is null || Separator.Length != 1 ||
            Separator[0] is < '!' or > '~' || char.IsLetterOrDigit(Separator[0])) 
            throw new ProjectDataException("PROJECT_SCAN_EXPECTATION",
                "分隔符必须为一个可打印的非字母数字字符。");
        if (Fields.IsDefault || Fields.Length is < 2 or > 32)
            Bad("请配置 2～32 个有序字段。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in Fields)
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Name) ||
                field.Name.Length > 64 || field.Name.Any(char.IsControl) ||
                !names.Add(field.Name))
                Bad("字段名称不能为空、重复或包含控制字符。");
            if (field!.Purpose is not (Match or Identity or Record))
                Bad("请选择字段用途：" + field.Name);
            if (field.Purpose == Match && (string.IsNullOrWhiteSpace(field.Expected) ||
                field.Expected.Any(c => c is < ' ' or > '~') ||
                field.Expected.Contains(Separator) || field.Expected != field.Expected.Trim()))
                Bad("精确匹配字段必须填写有效的期望内容：" + field.Name);
            if (field.Purpose != Match && !string.IsNullOrEmpty(field.Expected))
                Bad("仅匹配字段可以填写固定期望：" + field.Name);
        }
        if (Fields.Count(x => x.Purpose == Identity) != 1 ||
            !Fields.Any(x => x.Name == Serial && x.Purpose == Identity))
            Bad("必须且只能有一个 DutSerial 唯一身份字段。");
        if (!Fields.Any(x => x.Name == Model && x.Purpose == Match))
            Bad("产品型号 ModelCode 必须是精确匹配字段。");
        if (!string.IsNullOrWhiteSpace(customer) &&
            !Fields.Any(x => x.Name == Customer && x.Purpose == Match &&
                string.Equals(x.Expected, customer, StringComparison.Ordinal)))
            Bad("本工程的客户代码必须在扫码字段中精确匹配。");
        if (!Regex.IsMatch(ExpectedModel, @"^[A-Z0-9]{2,16}$",
                RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))
            Bad("产品型号必须为 2～16 位大写字母或数字。");
        if (!string.Equals(ExpectedModel, model, StringComparison.Ordinal))
            Bad("扫码期望型号必须与 ECU 工程型号一致。");
    }

    public ProjectBarcodeMatch Evaluate(string? raw, string? model,
        string? customer = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        ProjectBarcodeMatch Reject(string reason) => new(false, reason, values);
        try { Validate(model, customer); }
        catch (ProjectDataException error) { return Reject(error.Message); }
        if (string.IsNullOrEmpty(raw) || raw.Length > 512 ||
            raw.Any(c => c is < ' ' or > '~') || raw != raw.Trim())
            return Reject("条码为空、过长或含非法字符。");
        var segments = raw.Split(Separator, StringSplitOptions.None);
        if (segments.Length != Fields.Length)
            return Reject("期望 " + Fields.Length + " 个字段，实际收到 " + segments.Length + " 个。");
        var failures = new List<string>();
        for (var i = 0; i < Fields.Length; i++)
        {
            var field = Fields[i];
            var actual = segments[i];
            values.Add(field.Name, actual);
            if (string.IsNullOrWhiteSpace(actual) || actual != actual.Trim())
                failures.Add(field.Name + "：内容为空或包含首尾空白");
            else if (field.Purpose == Match && !string.Equals(actual, field.Expected, StringComparison.Ordinal))
                failures.Add(field.Name + "：期望 " + field.Expected + "，实际 " + actual);
            else if (field.Purpose == Identity && (actual.Length > 64 ||
                !Regex.IsMatch(actual, @"^[A-Za-z0-9][A-Za-z0-9_.-]*$",
                    RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100))))
                failures.Add(field.Name + "：唯一编号格式不合法");
        }
        return failures.Count == 0
            ? new(true, "所有期望字段匹配，已提取唯一编号与追溯字段。", values)
            : Reject(string.Join("；", failures));
    }
}
