using System.IO;
using System.Text;
using System.Text.Json;
using AutoTest.Projects.Project;

namespace AutoTest.Desktop.Projects;

/// <summary>Per-Windows-user recent project preference. Never stored in the source repository.</summary>
public sealed class RecentProjectStore
{
    private sealed record Settings(int Version, string? LastProjectManifest, string? LastBrowseDirectory = null);
    private readonly string _settingsFile;

    public RecentProjectStore() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "desktop-settings.json")) { }

    public RecentProjectStore(string settingsFile) =>
        _settingsFile = Path.GetFullPath(settingsFile);

    // Recent-project settings are user preferences, never an authority for
    // opening a project. Invalid paths in a syntactically valid JSON file
    // cannot prevent Desktop startup or the Browse dialog from opening.
    private static string? SafeAbsolutePath(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored)) return null;
        try
        {
            return Path.IsPathFullyQualified(stored)
                ? Path.GetFullPath(stored) : null;
        }
        catch (Exception error) when (error is ArgumentException or
            NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public string? GetLastProjectManifest()
    {
        var state = LoadSettings();
        return state?.Version == 1
            ? SafeAbsolutePath(state.LastProjectManifest) : null;
    }

    public string? GetLastBrowseDirectory()
    {
        var state = LoadSettings();
        if (state?.Version != 1) return null;
        var directory = SafeAbsolutePath(state.LastBrowseDirectory);
        if (directory is null)
        {
            var manifest = SafeAbsolutePath(state.LastProjectManifest);
            directory = manifest is null ? null : Path.GetDirectoryName(manifest);
        }
        return directory is not null && Directory.Exists(directory)
            ? directory : null;
    }

    public void RememberDirectory(string directory)
    {
        var path = Path.GetFullPath(directory);
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) return;
        var old = LoadSettings();
        SaveSettings(new Settings(1, old?.LastProjectManifest, path));
    }

    public void Remember(string manifest)
    {
        var path = Path.GetFullPath(manifest);
        if (!Path.IsPathFullyQualified(path)) throw new ArgumentException("工程清单必须为绝对路径。");
        var old = LoadSettings();
        if (old?.LastProjectManifest == path && old.LastBrowseDirectory == Path.GetDirectoryName(path)) return;
        SaveSettings(new Settings(1, path, Path.GetDirectoryName(path)));
    }

    private Settings? LoadSettings()
    {
        try
        {
            return File.Exists(_settingsFile)
                ? JsonSerializer.Deserialize<Settings>(
                    BoundedProjectFileReader.Read(_settingsFile, 64 * 1024))
                : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void SaveSettings(Settings value)
    {
        var parent = Path.GetDirectoryName(_settingsFile)!;
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, ".recent-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value,
                new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            File.Move(temp, _settingsFile, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
