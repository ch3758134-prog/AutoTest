namespace AutoTest.Desktop.Testing;

/// <summary>
/// Presentation-only grouping for the single canonical TEST step catalog.
/// No step kinds, default parameters or execution behavior are defined here.
/// </summary>
public sealed record StepPaletteSection(string Key, string Title, int Count)
{
    public string Label => Title + "  " + Count;
}

public static class StepActionPaletteCatalog
{
    private static readonly string[] OperatorOrder =
    [
        "can", "key", "ign", "wait",
        "read", "assert-signal", "wave-check",
        "if", "loop", "call-public-flow",
        "wait-signal", "stop-can", "if-signal", "expect",
        "switch", "variable", "calculate",
        "stop-one-can", "sequence", "case"
    ];

    private static readonly (string Key, string Label)[] SectionOrder =
    [
        ("can", "CAN 通信"),
        ("bench", "工位动作"),
        ("observe", "读取与观察"),
        ("analysis", "信号与判定"),
        ("wave", "波形"),
        ("flow", "流程控制")
    ];

    private static int Rank(string key)
    {
        var index = Array.IndexOf(OperatorOrder, key);
        return index >= 0 ? index : OperatorOrder.Length;
    }

    public static string SectionOf(TestActionOption action) =>
        SectionOfKey(action.Key, action.Category);

    private static string SectionOfKey(string key, string fallbackCategory) => key switch
    {
        "can" or "stop-can" or "stop-one-can" => "can",
        "key" or "ign" => "bench",
        "read" or "wait-signal" => "observe",
        "assert-signal" or "expect" or "calculate" or "variable" => "analysis",
        "wave-check" => "wave",
        "if" or "if-signal" or "switch" or "case" or "loop" or
            "sequence" or "call-public-flow" or "wait" => "flow",
        // Future canonical actions remain discoverable instead of silently
        // disappearing because the palette does not know their group.
        _ => fallbackCategory
    };

    public static string Hint(string key, string description) => key switch
    {
        "can" => "CAN ID / DATA · 单次 / 周期",
        "key" => "KEY 组合 · 保持时间",
        "ign" => "点火输出 ON / OFF",
        "stop-can" => "停止全部周期报文",
        "stop-one-can" => "按 ID 停止周期报文",
        "read" => "读取 DBC 信号到变量",
        "wait-signal" => "观察信号直到满足条件",
        "assert-signal" => "信号条件 · 时间窗判定",
        "wave-check" => "标准波形整体比较",
        "wait" => "等待指定毫秒",
        "if" => "按变量进入 THEN / ELSE",
        "if-signal" => "按 DBC 信号选择分支",
        "switch" => "按变量进入 CASE",
        "case" => "当前 SWITCH 的一个分支",
        "loop" => "重复执行子步骤",
        "call-public-flow" => "调用已绑定的公共流程",
        "sequence" => "将步骤整理为有序分组",
        "expect" => "比较已有测量值",
        "calculate" => "计算并保存变量",
        "variable" => "设置后续步骤使用的变量",
        _ => description
    };

    public static string Accent(string key) => SectionOfKey(key, "") switch
    {
        "can" => "#2478B8",
        "bench" => "#C78A36",
        "observe" => "#218681",
        "analysis" => "#7959B2",
        "wave" => "#5078CA",
        "flow" => "#667D96",
        _ => "#667D96"
    };

    public static TestActionOption[] Filter(IReadOnlyList<TestActionOption> actions,
        bool showAll, string? query)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var search = (query ?? "").Trim();
        return actions.Where(action => search.Length > 0
                ? (action.Title + " " + action.Category + " " +
                   action.Description + " " + action.Key + " " +
                   SectionTitle(SectionOf(action)))
                    .Contains(search, StringComparison.CurrentCultureIgnoreCase)
                : showAll || action.IsFrequent || action.ContextualOnly)
            .OrderBy(action => Rank(action.Key))
            .ThenBy(action => action.Title, StringComparer.CurrentCulture)
            .ToArray();
    }

    private static string SectionTitle(string key) =>
        SectionOrder.FirstOrDefault(section => section.Key == key).Label ?? key;

    public static StepPaletteSection[] Sections(IReadOnlyList<TestActionOption> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        var common = Math.Min(8, actions.Count(action => action.IsFrequent ||
            action.ContextualOnly));
        var result = new List<StepPaletteSection>
        {
            new("common", "常用步骤", common),
            new("all", "全部步骤", actions.Count)
        };
        foreach (var section in SectionOrder)
        {
            var count = actions.Count(action => SectionOf(action) == section.Key);
            if (count > 0)
                result.Add(new StepPaletteSection(section.Key, section.Label, count));
        }
        foreach (var category in actions.Select(SectionOf).Distinct())
        {
            if (result.Any(section => section.Key == category)) continue;
            result.Add(new StepPaletteSection(category, SectionTitle(category),
                actions.Count(action => SectionOf(action) == category)));
        }
        return result.ToArray();
    }

    public static TestActionOption[] ForSection(IReadOnlyList<TestActionOption> actions,
        string section, string? query)
    {
        var matches = Filter(actions, showAll: true, query: query);
        if (!string.IsNullOrWhiteSpace(query) || section == "all")
            return matches;
        if (section == "common")
            return matches.Where(action => action.IsFrequent || action.ContextualOnly)
                .Take(8).ToArray();
        return matches.Where(action => SectionOf(action) == section).ToArray();
    }
}
