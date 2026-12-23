using System.IO;

namespace AutoTest.Projects.Project;

/// <summary>
/// A saved ECU project is a portable, human-readable directory.
/// Internal AssetId/Revision/SHA references stay inside the .autotest file,
/// but never become filenames exposed to the engineering user.
/// All paths are relative to one project root. No second production layout.
/// </summary>
public static class ProjectStorageLayout
{
    public const string ProjectExtension = ".autotest";
    // Internal recovery metadata never becomes a second editable project.
    public const string InternalHistoryRoot = ".autotest-history";
    public static string ManifestRecoveryPath(string root, string projectFileName) =>
        Path.Combine(root, InternalHistoryRoot, "manifest", projectFileName + ".bak");
    public const string OrderedTestPath = "TEST/正式执行顺序.testproject.json";
    public const string WaveRoot = "WAVE";
    public const string WaveReferenceRoot = "WAVE/标准波形/references";

    public static string ProjectFileName(string projectName) =>
        ValidateFileStem(projectName) + ProjectExtension;

    public static string ManifestPath(string root, string projectName) =>
        Path.Combine(root, ProjectFileName(projectName));

    public static string TestCasePath(string name) =>
        NamedFile("TEST/用例", name, ".test.json");

    public static string PublicFlowPath(string name) =>
        NamedFile("FLOW", name, ".flow.json");

    public static string DbcPath(string name) =>
        NamedFile("DBC", name, ".dbc");

    public static string NamedFile(string folder, string name, string extension)
    {
        var stem = ValidateFileStem(name);
        if (string.IsNullOrEmpty(folder) || Path.IsPathRooted(folder) ||
            folder.Contains('\\') || folder.Split('/').Any(x => x is "" or "." or ".." || x.Contains(':')) ||
            string.IsNullOrEmpty(extension) || !extension.StartsWith('.') ||
            extension.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            extension.Contains('/') || extension.Contains('\\'))
            throw new ArgumentException("工程资源路径不合法。");
        return folder + "/" + stem + extension;
    }

    public static string ValidateFileStem(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 ||
            name != name.Trim() || name is "." or ".." || name.EndsWith('.') ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Contains('/') || name.Contains('\\') || name.Contains(':'))
            throw new ArgumentException("文件名称不能包含路径字符、前后空格或非法结尾。", nameof(name));
        var leading = name.Split('.')[0].ToUpperInvariant();
        if (leading is "CON" or "PRN" or "AUX" or "NUL" or
            "CONIN$" or "CONOUT$" ||
            leading.Length == 4 && (leading.StartsWith("COM", StringComparison.Ordinal) ||
                leading.StartsWith("LPT", StringComparison.Ordinal)) && leading[3] is >= '1' and <= '9')
            throw new ArgumentException("Windows 保留设备名不能作为工程文件名。", nameof(name));
        return name;
    }

    public static string ResourcePath(string kind, string name, string extension) => kind switch
    {
        "test-project" => OrderedTestPath,
        "test-program" => TestCasePath(name),
        "public-flow" => PublicFlowPath(name),
        "dbc" => DbcPath(name),
        "uds" => NamedFile("UDS", name, extension),
        "firmware" => NamedFile("FLASH/固件", name, extension),
        "wave" => NamedFile("WAVE/采集", name, extension),
        "controller" => NamedFile("DEVICE", name, extension),
        "bench-key-actions" => NamedFile("DEVICE/按键动作", name, extension),
        "wave-settings" => NamedFile("WAVE/配置", name, extension),
        "flash-settings" => NamedFile("FLASH/配置", name, extension),
        "inspection-station" => NamedFile("DEVICE", name, extension),
        _ => throw new ArgumentException("工程不支持该资源类别：" + kind, nameof(kind))
    };

    public static string ExtensionFor(string kind, string currentPath)
    {
        if (kind == "test-program") return ".test.json";
        if (kind == "public-flow") return ".flow.json";
        if (kind == "test-project") return ".testproject.json";
        if (kind == "dbc") return ".dbc";
        if (kind == "uds") return ".uds.json";
        return Path.GetExtension(currentPath);
    }
}
