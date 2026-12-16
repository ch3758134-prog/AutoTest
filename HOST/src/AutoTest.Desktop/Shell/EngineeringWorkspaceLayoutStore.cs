using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AutoTest.Projects.Project;

namespace AutoTest.Desktop.Shell;

/// <summary>UI-only operator layout, never an ECU project or TEST setting.</summary>
public sealed record EngineeringWorkspaceLayout(
    double TreeWidth, double CanWidth, bool CanVisible)
{
    public EngineeringWorkspaceLayout Normalize() => new(
        double.IsFinite(TreeWidth) ? Math.Clamp(TreeWidth, 210, 310) : 238,
        double.IsFinite(CanWidth) ? Math.Clamp(CanWidth, 300, 600) : 400,
        CanVisible);
}

public static class EngineeringWorkspaceLayoutStore
{
    private static string LayoutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AutoTest", "engineering-layout.json");

    public static EngineeringWorkspaceLayout? Load()
    {
        try
        {
            if (!File.Exists(LayoutPath)) return null;
            return JsonSerializer.Deserialize<EngineeringWorkspaceLayout>(
                ProjectPathPolicy.ReadBoundedText(LayoutPath, 64 * 1024))?.Normalize();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or JsonException or ArgumentException or InvalidDataException)
        {
            Trace.TraceWarning("Engineering dock layout restore skipped: " + error);
            return null;
        }
    }

    public static void Save(EngineeringWorkspaceLayout layout)
    {
        try
        {
            var path = LayoutPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(layout.Normalize()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException)
        {
            Trace.TraceWarning("Engineering dock layout save skipped: " + error);
        }
    }
}
