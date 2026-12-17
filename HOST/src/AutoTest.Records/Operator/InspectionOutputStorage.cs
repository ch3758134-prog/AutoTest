using System.Text;
using System.Text.Json;

namespace AutoTest.Records.Operator;

/// <summary>
/// One user-selected location for inspection results, reports and diagnostics.
/// The location is a station/application setting, never a field of an ECU project.
/// Runtime callers pin GetRoot() at START so changing this setting cannot split
/// an already-running inspection between two disks.
/// </summary>
public static class InspectionOutputStorage
{
    private sealed record Setting(string Directory)
    {
        public string[] PreviousDirectories { get; init; } = [];
    }

    private static string ApplicationData => Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData);

    public static string DefaultRoot =>
        Path.Combine(ApplicationData, "AutoTest", "records");

    private static string SettingsPath =>
        Path.Combine(ApplicationData, "AutoTest", "settings", "data-storage.json");

    private const int MaxSettingsBytes = 1024 * 1024;

    private static Setting? ReadSetting()
    {
        using var file = new FileStream(SettingsPath, FileMode.Open,
            FileAccess.Read, FileShare.Read, 16384, FileOptions.SequentialScan);
        if (file.Length is < 1 or > MaxSettingsBytes)
            throw new InvalidDataException(
                "数据保存位置配置为空或超过允许大小，请重新选择保存目录。");
        using var buffer = new MemoryStream((int)file.Length);
        var chunk = new byte[16384];
        int size;
        while ((size = file.Read(chunk, 0, chunk.Length)) != 0)
        {
            if (buffer.Length + size > MaxSettingsBytes)
                throw new InvalidDataException(
                    "数据存储配置读取期间超过大小上限。");
            buffer.Write(chunk, 0, size);
        }
        return JsonSerializer.Deserialize<Setting>(buffer.ToArray());
    }

    public static string GetRoot()
    {
        if (!File.Exists(SettingsPath)) return DefaultRoot;
        try
        {
            var saved = ReadSetting();
            if (string.IsNullOrWhiteSpace(saved?.Directory))
                throw new InvalidDataException("检测数据存储位置未设置。");
            return Normalize(saved.Directory);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("检测数据存储配置无法读取：" +
                error.Message, error);
        }
    }

    /// <summary>
    /// Search all explicitly selected locations without moving their bytes.
    /// Current output always comes first. Default historical data is always
    /// searchable even after repeated directory changes.
    /// </summary>
    public static IReadOnlyList<string> ReadKnownRoots()
    {
        var roots = new List<string> { GetRoot() };
        if (File.Exists(SettingsPath))
        {
            var saved = ReadSetting();
            foreach (var old in saved?.PreviousDirectories ?? [])
            {
                if (string.IsNullOrWhiteSpace(old)) continue;
                try
                {
                    roots.Add(Normalize(old));
                }
                catch (Exception error) when (error is ArgumentException or
                    NotSupportedException or PathTooLongException)
                {
                    // A malformed retired location must not hide otherwise
                    // verified inspection history on the currently chosen disk.
                    // Only the CURRENT destination is a write authority.
                }
            }
        }
        roots.Add(DefaultRoot);
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string ProductionDirectory(string root) =>
        Path.Combine(Normalize(root), "inspections");

    public static string EngineeringDirectory(string root) =>
        Path.Combine(Normalize(root), "engineering");

    public static string WaveEvidenceDirectory(string recordRoot) =>
        Path.Combine(Normalize(recordRoot), "wave-evidence");

    public static string DiagnosticsDirectory(string root) =>
        Path.Combine(Normalize(root), "logs");

    public static string ProductionRoot => ProductionDirectory(GetRoot());
    public static string EngineeringRoot => EngineeringDirectory(GetRoot());
    public static string DiagnosticsRoot => DiagnosticsDirectory(GetRoot());

    public static string Normalize(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException("请选择检测数据保存文件夹。", nameof(root));
        return Path.GetFullPath(Environment.ExpandEnvironmentVariables(root.Trim()));
    }

    /// <summary>Check destination BEFORE physical START. Never silently fall back
    /// to a different disk when the selected folder becomes unavailable.</summary>
    public static void EnsureWritable(string folder)
    {
        Directory.CreateDirectory(folder);
        var probe = Path.Combine(folder, ".autotest-write-" +
            Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(probe, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough))
            {
                output.WriteByte(1);
                output.Flush(flushToDisk: true);
            }
        }
        finally
        {
            if (File.Exists(probe)) File.Delete(probe);
        }
    }

    public static void SaveRoot(string newRoot)
    {
        var root = Normalize(newRoot);
        EnsureWritable(ProductionDirectory(root));
        EnsureWritable(EngineeringDirectory(root));
        EnsureWritable(DiagnosticsDirectory(root));

        // Every previously selected destination remains a history source.
        // Discarding older roots after an arbitrary number of folder changes
        // would make genuine inspection records disappear from the UI.
        // A user explicitly selecting a new folder must be able to repair a
        // damaged old settings file. Runtime GetRoot() still fails loudly;
        // only SaveRoot() may recover from the invalid preference document.
        IReadOnlyList<string> previousRoots;
        try { previousRoots = ReadKnownRoots(); }
        catch (Exception error) when (error is JsonException or
            InvalidDataException or ArgumentException or NotSupportedException or
            IOException or UnauthorizedAccessException)
        {
            previousRoots = [DefaultRoot];
        }
        var previous = previousRoots
            .Where(path => !string.Equals(path, root,
                StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(path, DefaultRoot,
                    StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var location = SettingsPath;
        Directory.CreateDirectory(Path.GetDirectoryName(location)!);
        var temp = location + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(
                new Setting(root) { PreviousDirectories = previous },
                new JsonSerializerOptions { WriteIndented = true });
            if (bytes.Length is < 1 or > MaxSettingsBytes)
                throw new InvalidDataException(
                    "检测数据位置历史过长，不能保存无法重新读取的目录设置。");
            // The previous path must remain intact until the new complete,
            // bounded JSON has reached the filesystem. No parallel history
            // file or alternate settings format is introduced.
            using (var output = new FileStream(temp, FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 16384,
                FileOptions.WriteThrough))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, location, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
