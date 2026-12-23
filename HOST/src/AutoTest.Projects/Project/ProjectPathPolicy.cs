namespace AutoTest.Projects.Project;

public static class ProjectPathPolicy
{
    // The same persisted resource limits apply while writing, loading and
    // packaging the immutable production evidence ZIP.
    public static int MaximumResourceBytes(string kind) =>
        BoundedProjectFileReader.MaximumForKind(kind);

    // Shared bounded reads for the engineering WPF host. A preference or
    // draft file is never trusted based on a preliminary FileInfo.Length.
    public static byte[] ReadBounded(string path, int maximumBytes) =>
        BoundedProjectFileReader.Read(path, maximumBytes);

    public static Task<byte[]> ReadBoundedAsync(
        string path, int maximumBytes, CancellationToken ct = default) =>
        BoundedProjectFileReader.ReadAsync(path, maximumBytes, ct);

    public static string ReadBoundedText(string path, int maximumBytes)
    {
        var text = new System.Text.UTF8Encoding(false, true)
            .GetString(ReadBounded(path, maximumBytes));
        return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
    }

    public static string Normalize(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new ProjectDataException("PATH_OUTSIDE_ROOT", "A relative path within the project is required.");
        if (relative.Split('/', '\\').Any(IsInvalidWindowsSegment))
            throw new ProjectDataException("PATH_OUTSIDE_ROOT",
                "工程资源路径包含非法文件名、设备名或备用数据流。");
        var fullRoot = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(fullRoot, relative));
        ValidateInsideRoot(fullRoot, full);
        // Reject pre-existing reparse points (directory junctions/symlinks), including the final target.
        var current = fullRoot;
        foreach (var segment in Path.GetRelativePath(fullRoot, full).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ProjectDataException("PATH_LINK", "Resource path may not traverse symbolic links or junctions.");
        }
        return full;
    }
    // Windows resolves names such as CON, AUX and file:stream differently
    // from ordinary project files. No resource may use a DOS device alias,
    // alternate data stream, or trailing space/dot normalisation to bypass
    // the project's exact path and SHA-based identity.
    public static bool IsInvalidWindowsSegment(string segment)
    {
        if (segment is "" or "." or ".." ||
            segment.EndsWith(' ') || segment.EndsWith('.') ||
            segment.Any(ch => ch < ' ' || ch is ':' or '"' or '<' or '>' or
                '|' or '?' or '*') ||
            segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return true;
        var stem = segment.Split('.')[0].ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
                stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            stem[3] is >= '1' and <= '9';
    }

    public static void ValidateInsideRoot(string root, string fullPath)
    {
        var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var canonical = Path.GetFullPath(fullPath);
        if (!canonical.StartsWith(canonicalRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ProjectDataException("PATH_OUTSIDE_ROOT", "Resource path escapes the project directory.");
    }
}

// Shared disk input boundary for the project's authored and imported assets.
// Keep this in the Projects assembly; UI, DBC and the physical TEST freezer
// must enforce the same limits without duplicating file-reading logic.
internal static class BoundedProjectFileReader
{
    internal static int MaximumForKind(string kind) => kind switch
    {
        "dbc" => 4 * 1024 * 1024,
        // ProjectConfigurationCodec.Decode/Encode permits at most 2 MiB
        // for each configuration kind, including controller. An imported
        // project resource must never exceed the decoder's actual limit.
        "controller" or "wave-settings" or "flash-settings" or
            "inspection-station" or "bench-key-actions" or
            "test-project" => 2 * 1024 * 1024,
        "uds" => 1024 * 1024,
        "manifest" => 16 * 1024 * 1024,
        "test-program" or "public-flow" => 8 * 1024 * 1024,
        _ => 64 * 1024 * 1024
    };

    internal static void RequireStorable(string kind, long bytes)
    {
        if (bytes < 1 || bytes > MaximumForKind(kind))
            throw new InvalidDataException(
                "工程资源为空或超过当前类型允许的大小，不能保存。");
    }

    /// <summary>
    /// Verify large project-owned binary resources without creating an
    /// equally large managed byte[] during engineering workspace opening.
    /// The same size ceiling applies if the source grows while being read.
    /// </summary>
    internal static async Task<string> HashAsync(
        string path, int maximumBytes, CancellationToken ct)
    {
        await using var source = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (source.Length is < 1 || source.Length > maximumBytes)
            throw new InvalidDataException("工程资源为空或超过该类型允许的大小。");
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)
            .ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maximumBytes)
                throw new InvalidDataException("读取期间资源文件超过允许大小。");
            hash.AppendData(buffer, 0, read);
        }
        if (total == 0)
            throw new InvalidDataException("工程资源为空。");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static byte[] Read(string path, int maximumBytes)
    {
        using var input = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.SequentialScan);
        if (input.Length is < 1 || input.Length > maximumBytes)
            throw new InvalidDataException("工程资源为空或超过该类型允许的大小。");
        using var memory = new MemoryStream((int)input.Length);
        var buffer = new byte[65536];
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
        {
            if (memory.Length + read > maximumBytes)
                throw new InvalidDataException("读取期间工程文件超过允许大小。");
            memory.Write(buffer, 0, read);
        }
        return memory.ToArray();
    }

    internal static async Task<byte[]> ReadAsync(
        string path, int maximumBytes, CancellationToken ct)
    {
        await using var input = new FileStream(path, FileMode.Open,
            FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is < 1 || input.Length > maximumBytes)
            throw new InvalidDataException("所选资源文件为空或超过该类型允许的大小。");
        using var memory = new MemoryStream((int)input.Length);
        var buffer = new byte[65536];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) != 0)
        {
            if (memory.Length + read > maximumBytes)
                throw new InvalidDataException("导入期间资源文件超过允许大小。");
            await memory.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return memory.ToArray();
    }
}
