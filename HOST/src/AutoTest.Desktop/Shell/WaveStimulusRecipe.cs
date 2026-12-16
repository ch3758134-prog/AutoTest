using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using AutoTest.Projects.Project;
using System.Text.Json;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Devices.Station;
using AutoTest.Testing.Authoring;

namespace AutoTest.Desktop.Shell;

/// <summary>A small engineering-only stimulus recipe for collecting reference
/// waves. It is not a TEST program and never participates in production.</summary>
public sealed record WaveStimulusStepData(string Kind, string Target,
    string Data, string Milliseconds, bool Extended = false,
    Guid? DbcAssetId = null, uint? DbcMessageId = null,
    string? DbcMessageTitle = null);

/// <summary>
 /// ResponseTailSeconds is independent of action timing. Zero means the
 /// engineer ends recording explicitly after the DUT response is complete.
 /// Positive values are optional post-action recording windows in seconds.
 /// </summary>
public sealed record WaveStimulusRecipe(Guid Id, string Name,
    WaveStimulusStepData[] Steps, string[] Signals, int ResponseTailSeconds = 0);

public static class WaveStimulusRecipeStore
{
    private sealed record Book(int Schema, WaveStimulusRecipe[] Recipes);
    private static bool ValidResponseTail(int seconds) =>
        seconds is 0 or 3 or 5 or 10 or 20 or 30 or 60 or 120 or 300;
    private static string FileAt(string waveRoot) =>
        Path.Combine(waveRoot, "acquisition-recipes.json");

    public static WaveStimulusRecipe[] Load(string waveRoot)
    {
        var path = FileAt(waveRoot);
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length is <= 0 or > 1024 * 1024)
            throw new InvalidDataException("采集动作文件大小或内容异常。");
        var book = JsonSerializer.Deserialize<Book>(ProjectPathPolicy.ReadBounded(path, 1024 * 1024))
            ?? throw new InvalidDataException("采集动作文件为空。");
        if (book.Schema != 1 || book.Recipes is null || book.Recipes.Length > 64 ||
            book.Recipes.Any(r => r is null || r.Id == Guid.Empty ||
                string.IsNullOrWhiteSpace(r.Name) || r.Name.Length > 80 ||
                r.Steps is null || r.Steps.Length > 100 ||
                r.Signals is null || r.Signals.Length > 12 ||
                !ValidResponseTail(r.ResponseTailSeconds)) ||
            book.Recipes.Select(r => r.Id).Distinct().Count() != book.Recipes.Length)
            throw new InvalidDataException("采集动作文件的结构不合法。");
        return book.Recipes;
    }

    public static void Save(string waveRoot, IReadOnlyList<WaveStimulusRecipe> recipes)
    {
        if (recipes.Count > 64 || recipes.Any(r =>
            r.Id == Guid.Empty || string.IsNullOrWhiteSpace(r.Name) ||
            r.Name.Length > 80 || r.Steps.Length > 100 || r.Signals.Length > 12 ||
            !ValidResponseTail(r.ResponseTailSeconds)))
            throw new InvalidDataException("采集用例数量或内容超出限制。");
        Directory.CreateDirectory(waveRoot);
        var path = FileAt(waveRoot);
        var temp = path + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(
                new Book(1, recipes.ToArray()), new JsonSerializerOptions
                {
                    WriteIndented = true
                }));
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}

/// <summary>Translate acquisition actions to the ONE real TEST interpreter and
/// station permission gate. This document is transient; it is never saved as a
/// production TEST asset and contains no invented waveform verdict.</summary>
public static class WaveStimulusRecipeCompiler
{
    public static TestDocument Compile(WaveStimulusRecipe recipe)
    {
        if (recipe.Steps is null || recipe.Steps.Length is < 1 or > 100)
            throw new InvalidDataException("采集用例至少需要一个动作，最多 100 个。");
        var catalog = StepDescriptorCatalog.Builtins();
        var nodes = new List<StepNode>();
        var mappings = new Dictionary<string, TestTargetMapping>(
            StringComparer.OrdinalIgnoreCase);
        void Map(TestTargetMapping mapping) => mappings.TryAdd(mapping.Name, mapping);
        foreach (var (step, index) in recipe.Steps.Select((x, i) => (x, i)))
        {
            if (step is null)
                throw new InvalidDataException("采集动作不能是空值。");
            var kind = step.Kind;
            var title = (index + 1).ToString("D2", CultureInfo.InvariantCulture);
            StepNode node;
            if (kind is "CanOnce" or "CanPeriodic")
            {
                if (!step.Target.Trim().StartsWith("0x",
                        StringComparison.OrdinalIgnoreCase) ||
                    !CanFrameIdentifier.TryParse(step.Target, step.Extended, out var id))
                    throw new FormatException("第 " + title +
                        " 步：CAN ID 使用明确的十六进制 0x...；请检查标准帧/扩展帧范围。");
                byte[] bytes;
                try
                {
                    var hex = string.Concat(step.Data.Where(ch =>
                        !char.IsWhiteSpace(ch) && ch != '-'));
                    bytes = Convert.FromHexString(hex);
                }
                catch (FormatException)
                {
                    throw new FormatException("第 " + title + " 步：DATA 必须是完整十六进制字节。");
                }
                if (bytes.Length > 8)
                    throw new FormatException("第 " + title + " 步：经典 CAN 最多 8 字节。");
                var period = kind == "CanPeriodic" ? Milliseconds(step.Milliseconds,
                    5, 60000, title, "CAN 周期") : 0;
                var name = "RAW-ECU-CAN-0x" + id.ToString("X", CultureInfo.InvariantCulture) +
                    (step.Extended ? "-EXT" : "-STD");
                Map(new TestTargetMapping(name, TestTargetKind.RawCan,
                    default, 0, "", BusRole.DutCan, id, step.Extended));
                node = catalog.CreateNodeForAction("can").WithProperty("target", name)
                    .WithProperty("value", "HEX:" + Convert.ToHexString(bytes))
                    .WithProperty("periodMs", period.ToString(CultureInfo.InvariantCulture))
                    .WithProperty("durationMs", "0");
                node = node with { Name = kind == "CanPeriodic"
                    ? "周期 CAN · 0x" + id.ToString("X")
                    : "发送 CAN · 0x" + id.ToString("X") };
            }
            else if (kind == "KeyHold")
            {
                var mask = ParseKeys(step.Target, title);
                var duration = Milliseconds(step.Milliseconds, 1, 600000, title,
                    "按键保持时间");
                const string name = "RAW-KEY-20";
                Map(new TestTargetMapping(name, TestTargetKind.RawKey,
                    default, 0, "", BusRole.KeypadCan));
                node = catalog.CreateNodeForAction("key").WithProperty("target", name)
                    .WithProperty("value", "Hold:0x" + mask.ToString("X5",
                        CultureInfo.InvariantCulture) + ":" +
                        duration.ToString(CultureInfo.InvariantCulture));
                node = node with { Name = "保持 KEY · " + step.Target };
            }
            else if (kind == "KeyRelease")
            {
                const string name = "RAW-KEY-20";
                Map(new TestTargetMapping(name, TestTargetKind.RawKey,
                    default, 0, "", BusRole.KeypadCan));
                node = catalog.CreateNodeForAction("key").WithProperty("target", name)
                    .WithProperty("value", "Release");
                node = node with { Name = "释放全部 KEY" };
            }
            else if (kind is "IgnOn" or "IgnOff")
            {
                const string name = "IGN";
                Map(new TestTargetMapping(name, TestTargetKind.Ignition,
                    default, 0, ""));
                node = catalog.CreateNodeForAction("ign").WithProperty("target", name)
                    .WithProperty("value", kind == "IgnOn" ? "ON" : "OFF");
                node = node with { Name = kind == "IgnOn" ? "IGN ON" : "IGN OFF" };
            }
            else if (kind == "Wait")
            {
                var duration = Milliseconds(step.Milliseconds, 0, 60000, title,
                    "等待时间");
                node = catalog.CreateNodeForAction("wait")
                    .WithProperty("milliseconds", duration.ToString(
                        CultureInfo.InvariantCulture));
                node = node with { Name = "等待 " + duration + " ms" };
            }
            else if (kind == "StopCan")
            {
                node = catalog.CreateNodeForAction("stop-can");
                node = node with { Name = "停止全部周期 CAN" };
            }
            else
                throw new InvalidDataException("第 " + title + " 步：不支持此动作：" + kind);
            nodes.Add(node);
        }
        var document = TestDocument.Create(recipe.Name);
        return document with
        {
            Phases = document.Phases.SetItem(TestPhase.Test,
                nodes.ToImmutableArray()),
            Mappings = mappings.Values.ToImmutableArray()
        };
    }

    private static int Milliseconds(string value, int min, int max,
        string step, string description)
    {
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
                out var result) || result < min || result > max)
            throw new FormatException("第 " + step + " 步：" + description +
                "须在 " + min + "～" + max + " ms。");
        return result;
    }

    private static uint ParseKeys(string keys, string step)
    {
        uint mask = 0;
        foreach (var token in keys.Split([',', '，', ';', '；', ' ', '+', '、'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var value = token.StartsWith('K') || token.StartsWith('k')
                ? token[1..] : "";
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
                    out var index) || index is < 1 or > 20)
                throw new FormatException("第 " + step +
                    " 步：按键填写 K1～K20，以逗号分隔。");
            var flag = 1u << (index - 1);
            if ((mask & flag) != 0)
                throw new FormatException("第 " + step + " 步：按键重复：" + token);
            mask |= flag;
        }
        if (mask == 0)
            throw new FormatException("第 " + step +
                " 步：请选择至少一个 KEY；释放请使用独立的释放动作。");
        _ = RawKeyAction.Parse("Hold:0x" + mask.ToString("X5") + ":1000");
        return mask;
    }
}
