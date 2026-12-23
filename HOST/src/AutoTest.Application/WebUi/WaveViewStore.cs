using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AutoTest.Projects.Project;

namespace AutoTest.Application.WebUi;

/// <summary>Project-local display preferences. A signal identity is physical,
/// independent of a capture, display name, colour, or sample order.</summary>
public static class WaveViewStore
{
    public sealed record SignalKey(string Role, uint CanId, string SignalName, string Unit);
    public sealed record Channel(SignalKey Signal, int Panel, string Color, double Width,
        bool Visible, double? Minimum = null, double? Maximum = null);
    public sealed record View(Guid Id, string Name, Channel[] Channels);
    public sealed record Document(int Schema, View[] Views);
    public sealed record Snapshot(Document Document, string? Sha256);
    private const int MaxBytes = 262144;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static void Validate(Document document)
    {
        if (document.Schema != 1 || document.Views is null || document.Views.Length > 64 ||
            document.Views.Any(v => v is null) ||
            document.Views.Select(v => v.Id).Distinct().Count() != document.Views.Length ||
            document.Views.Select(v => v.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != document.Views.Length)
            throw new InvalidDataException("波形视图身份或名称重复，或数量超出限制。");
        foreach (var view in document.Views)
        {
            if (view.Id == Guid.Empty || string.IsNullOrWhiteSpace(view.Name) || view.Name.Length > 120 ||
                view.Channels is null || view.Channels.Length is < 1 or > 12 ||
                view.Channels.Any(c => c is null || c.Signal is null) ||
                view.Channels.Select(c => c.Signal).Distinct().Count() != view.Channels.Length)
                throw new InvalidDataException("波形视图名称或通道无效。");
            foreach (var c in view.Channels)
            {
                if (c.Signal.Role is not ("DutCan" or "KeypadCan") || c.Signal.CanId > 0x1FFFFFFF ||
                    string.IsNullOrWhiteSpace(c.Signal.SignalName) || c.Signal.SignalName.Length > 256 ||
                    c.Signal.Unit is null || c.Signal.Unit.Length > 128 || c.Panel is < 0 or > 3 ||
                    c.Color is null || c.Color.Length != 7 || c.Color[0] != '#' ||
                    !c.Color[1..].All(Uri.IsHexDigit) || !double.IsFinite(c.Width) || c.Width is < 1 or > 5 ||
                    c.Minimum is double lo && !double.IsFinite(lo) ||
                    c.Maximum is double hi && !double.IsFinite(hi) ||
                    c.Minimum.HasValue != c.Maximum.HasValue || c.Minimum >= c.Maximum)
                    throw new InvalidDataException("波形视图通道或坐标轴配置无效。");
            }
            // One axis per unit on each panel. Conflicting ranges would make
            // the same unit appear at different heights without explanation.
            foreach (var group in view.Channels.GroupBy(c => (c.Panel, c.Signal.Unit)))
                if (group.Select(c => (c.Minimum, c.Maximum)).Distinct().Count() != 1)
                    throw new InvalidDataException("同图同单位的通道必须使用相同坐标轴范围。");
        }
    }

    public static async Task<Snapshot> LoadAsync(string root, CancellationToken ct = default)
    {
        var path = ProjectPathPolicy.Normalize(root, ".autotest/wave-views.v1.json");
        if (!File.Exists(path)) return new(new(1, []), null);
        var bytes = await ProjectPathPolicy.ReadBoundedAsync(path, MaxBytes, ct);
        var doc = JsonSerializer.Deserialize<Document>(bytes, Json) ?? throw new InvalidDataException("波形视图文件为空。");
        Validate(doc);
        return new(doc, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    public static async Task<Snapshot> SaveAsync(string root, Document doc, string? expectedSha,
        CancellationToken ct = default)
    {
        Validate(doc);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(doc, Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("波形视图文件过大。");
        async Task Check()
        {
            var actual = await LoadAsync(root, ct);
            if (!string.Equals(actual.Sha256, expectedSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("波形视图已被外部修改，请重新打开。");
        }
        await Check();
        var path = ProjectPathPolicy.Normalize(root, ".autotest/wave-views.v1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, ct); await stream.FlushAsync(ct); stream.Flush(true);
            }
            await Check();
            if (expectedSha is null) File.Move(temp, path);
            else File.Replace(temp, path, null, ignoreMetadataErrors: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        var saved = await LoadAsync(root, ct);
        if (saved.Sha256 != Convert.ToHexString(SHA256.HashData(bytes)))
            throw new InvalidDataException("波形视图保存后已被外部修改。");
        return saved;
    }
}
