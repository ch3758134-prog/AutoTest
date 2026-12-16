using System.IO;
using System.Security.Cryptography;
using System.Text;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Dbc.Editing;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// A file-based, searchable library of reusable DBC, TEST and FLOW definitions.
/// Its folders are ordinary user files, not a second project database. An ECU
/// project owns a separate, explicit copy when the engineer selects a resource.
/// </summary>
public sealed record LibraryResource(string Kind, string Name,
    string FullPath, string Folder, DateTime LastEditedUtc)
{
    public string KindLabel => Kind switch
    {
        ProjectWorkspaceService.DbcKind => "DBC",
        ProjectWorkspaceService.TestProgramKind => "TEST 用例",
        ProjectWorkspaceService.PublicFlowKind => "公共流程",
        LocalResourceLibrary.WaveStandardKind => "标准波形",
        _ => Kind
    };
}

public sealed class LocalResourceLibrary
{
    private const int MaxResourceBytes = 64 * 1024 * 1024;
    public const string WaveStandardKind = "wave-standard";
    private readonly string _root;

    public LocalResourceLibrary(string? root = null)
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        _root = Path.GetFullPath(root ??
            Path.Combine(documents, "AutoTest", "资源库"));
    }

    public string RootDirectory => _root;

    private static string FolderFor(string kind) => kind switch
    {
        ProjectWorkspaceService.DbcKind => "DBC",
        ProjectWorkspaceService.TestProgramKind => "TEST",
        ProjectWorkspaceService.PublicFlowKind => "FLOW",
        WaveStandardKind => "WAVE",
        _ => throw new ArgumentException("资源库不支持这种资源。", nameof(kind))
    };

    private static string ExtensionFor(string kind) => kind switch
    {
        ProjectWorkspaceService.DbcKind => ".dbc",
        ProjectWorkspaceService.TestProgramKind => ".test.json",
        ProjectWorkspaceService.PublicFlowKind => ".flow.json",
        WaveStandardKind => ".wave-standard.json",
        _ => throw new ArgumentException("资源库不支持这种资源。", nameof(kind))
    };

    public static bool CanStore(string kind) =>
        kind is ProjectWorkspaceService.DbcKind or
            ProjectWorkspaceService.TestProgramKind or
            ProjectWorkspaceService.PublicFlowKind;

    public static string KindForFile(string path)
    {
        if (path.EndsWith(".wave-standard.json", StringComparison.OrdinalIgnoreCase))
            return WaveStandardKind;
        if (path.EndsWith(".test.json", StringComparison.OrdinalIgnoreCase))
            return ProjectWorkspaceService.TestProgramKind;
        if (path.EndsWith(".flow.json", StringComparison.OrdinalIgnoreCase))
            return ProjectWorkspaceService.PublicFlowKind;
        if (path.EndsWith(".dbc", StringComparison.OrdinalIgnoreCase))
            return ProjectWorkspaceService.DbcKind;
        throw new InvalidDataException("请选择 DBC、TEST、公共流程或标准波形文件。");
    }

    public IReadOnlyList<LibraryResource> List(string? search = null)
    {
        var result = new List<LibraryResource>();
        foreach (var kind in new[] {
            ProjectWorkspaceService.DbcKind,
            ProjectWorkspaceService.TestProgramKind,
            ProjectWorkspaceService.PublicFlowKind,
            WaveStandardKind })
        {
            var folder = Path.Combine(_root, FolderFor(kind));
            if (!Directory.Exists(folder) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                continue;
            var extension = ExtensionFor(kind);
            // A directory junction is not a library subfolder. Do not walk
            // outside the selected resource root through a reparse point.
            foreach (var file in Directory.EnumerateFiles(folder, "*",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                }))
            {
                if (!file.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    continue;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    continue;
                var relative = Path.GetRelativePath(folder, file);
                var name = Path.GetFileName(file)[..^extension.Length];
                if (!string.IsNullOrWhiteSpace(search) &&
                    !name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !relative.Contains(search, StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(new(kind, name, file,
                    Path.GetDirectoryName(relative) is "." ? "" :
                        Path.GetDirectoryName(relative) ?? "",
                    File.GetLastWriteTimeUtc(file)));
            }
        }
        return result.OrderBy(x => x.KindLabel, StringComparer.CurrentCulture)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<LibraryResource> SaveWaveStandardAsync(
        OpenProjectContext project, WaveStandardGroup standard,
        CancellationToken ct = default)
    {
        var bytes = await PortableWaveStandardLibrary.ExportAsync(
            project, standard, ct);
        return await StoreAsync(WaveStandardKind, standard.Name, bytes, ct);
    }

    public async Task<WaveStandardGroup> AddWaveStandardToProjectAsync(
        OpenProjectContext project, LibraryResource resource,
        CancellationToken ct = default)
    {
        if (resource.Kind != WaveStandardKind)
            throw new InvalidDataException("请选择标准波形。");
        var verified = ValidateLibraryFile(resource);
        var bytes = await ReadBoundedResourceFileAsync(
            verified, resource.Kind, ct);
        return await PortableWaveStandardLibrary.ImportAsync(project, bytes, ct);
    }

    // A file picker may point at a multi-gigabyte unrelated file with a
    // familiar suffix. Enforce the SAME upper bound during disk streaming as
    // on save; never load all bytes before inspecting its size.
    private static int ResourceByteLimit(string kind) => kind switch
    {
        ProjectWorkspaceService.DbcKind => 4 * 1024 * 1024,
        ProjectWorkspaceService.TestProgramKind or
            ProjectWorkspaceService.PublicFlowKind => 8 * 1024 * 1024,
        WaveStandardKind => MaxResourceBytes,
        _ => throw new InvalidDataException("资源库不支持这种文件。")
    };

    private static Task<byte[]> ReadBoundedResourceFileAsync(
        string file, string kind, CancellationToken ct) =>
        BoundedProjectFileReader.ReadAsync(file, ResourceByteLimit(kind), ct);

    public async Task<LibraryResource> ImportFileAsync(string file,
        CancellationToken ct = default)
    {
        var kind = KindForFile(file);
        var name = Path.GetFileName(file)[..^ExtensionFor(kind).Length];
        return await StoreAsync(kind, name,
            await ReadBoundedResourceFileAsync(file, kind, ct), ct);
    }

    public async Task<LibraryResource> SaveProjectResourceAsync(
        OpenProjectContext project, AssetEntry resource, CancellationToken ct = default)
    {
        if (!CanStore(resource.Kind))
            throw new InvalidDataException("此资源不是可复用的 DBC、用例或公共流程。");
        // ReadPinnedAsync is the sole identity/hash authority, but its
        // byte[] allocation must not happen before bounding a corrupt or
        // externally replaced authored file.
        var authored = ProjectPathPolicy.Normalize(
            project.RootDirectory, resource.RelativePath);
        var length = new FileInfo(authored).Length;
        if (length is < 1 || length > ResourceByteLimit(resource.Kind))
            throw new InvalidDataException(
                "工程资源超出当前资源库允许的大小，不能复制：" + resource.Name);
        var bytes = await AutomaticTestResourceContract.ReadPinnedAsync(
            project, resource, ct);
        return await StoreAsync(resource.Kind, resource.Name, bytes, ct);
    }

    public async Task<LibraryResource> StoreAsync(string kind, string name,
        byte[] bytes, CancellationToken ct = default)
    {
        var extension = ExtensionFor(kind);
        ProjectStorageLayout.ValidateFileStem(name);
        if (bytes.Length is < 1 or > MaxResourceBytes ||
            (kind != WaveStandardKind && bytes.Length > 8 * 1024 * 1024))
            throw new InvalidDataException("资源文件为空或超过该类型的大小限制。");
        var utf8 = new UTF8Encoding(false, true);
        switch (kind)
        {
            case ProjectWorkspaceService.DbcKind:
                if (bytes.Length > 4 * 1024 * 1024)
                    throw new InvalidDataException("DBC 文件超过 4 MB。");
                _ = DbcWorkbenchDocument.Import(name, DbcSource.Load(bytes).Text);
                break;
            case ProjectWorkspaceService.TestProgramKind:
                _ = TestDocumentCodec.Deserialize(utf8.GetString(bytes));
                break;
            case ProjectWorkspaceService.PublicFlowKind:
                _ = PublicFlowCodec.Deserialize(utf8.GetString(bytes));
                break;
            case WaveStandardKind:
                _ = PortableWaveStandardLibrary.Read(bytes);
                break;
        }
        var dir = Path.Combine(_root, FolderFor(kind));
        Directory.CreateDirectory(dir);
        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException(
                "资源库类型目录不能是链接目录，禁止保存到外部位置。");
        var nameBase = name;
        for (var suffix = 1; suffix <= 10000; suffix++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = suffix == 1 ? nameBase : nameBase + " (" + suffix + ")";
            ProjectStorageLayout.ValidateFileStem(candidate);
            var path = Path.Combine(dir, candidate + extension);
            if (File.Exists(path))
            {
                // Do not compare through a linked resource file: a reparse
                // point could redirect reads outside the user library and
                // invalidate the meaning of this saved library identity.
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException(
                        "资源库中存在链接文件，请先移除该异常资源：" + candidate);
                // A damaged or oversized existing library entry must not
                // allocate its entire contents just to compare it against
                // one already validated candidate. Stream and compare only
                // equal-sized files; otherwise choose the next free name.
                await using var existing = new FileStream(path, FileMode.Open,
                    FileAccess.Read, FileShare.Read, 65536,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                if (existing.Length == bytes.LongLength)
                {
                    var same = true;
                    var offset = 0;
                    var buffer = new byte[65536];
                    int read;
                    while ((read = await existing.ReadAsync(buffer, ct)) != 0)
                    {
                        if (!bytes.AsSpan(offset, read).SequenceEqual(
                                buffer.AsSpan(0, read)))
                        {
                            same = false;
                            break;
                        }
                        offset += read;
                    }
                    if (same && offset == bytes.Length)
                        return new(kind, candidate, path, "",
                            File.GetLastWriteTimeUtc(path));
                }
                continue;
            }
            var temp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllBytesAsync(temp, bytes, ct);
                try { File.Move(temp, path, overwrite: false); }
                catch (IOException) when (File.Exists(path)) { continue; }
                // A "saved" reusable resource must be the exact bytes
                // validated above, not just a successfully moved filename.
                await using (var source = File.OpenRead(path))
                {
                    if (source.Length != bytes.LongLength)
                        throw new IOException(
                            "资源库写盘后大小校验失败：" + candidate);
                    // Await disk I/O before comparing spans; no stack-only
                    // Span may live across an async suspension point.
                    var actualSha = await SHA256.HashDataAsync(
                        source, CancellationToken.None);
                    var expectedSha = SHA256.HashData(bytes);
                    if (!expectedSha.AsSpan().SequenceEqual(actualSha))
                        throw new IOException(
                            "资源库写盘后内容校验失败，请核查存储介质：" + candidate);
                }
                return new(kind, candidate, path, "", File.GetLastWriteTimeUtc(path));
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        throw new IOException("同名资源过多，请先整理资源库文件夹。");
    }

    private string ValidateLibraryFile(LibraryResource resource)
    {
        var full = Path.GetFullPath(resource.FullPath);
        var folder = Path.GetFullPath(Path.Combine(_root, FolderFor(resource.Kind)))
            .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(folder, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(KindForFile(full), resource.Kind, StringComparison.Ordinal))
            throw new InvalidDataException("资源不属于当前资源库。");
        // The file itself and every descendant directory must be a real
        // library entry. A symlinked parent would pass a simple prefix check
        // while reading bytes from an arbitrary external location.
        if ((File.GetAttributes(folder.TrimEnd(Path.DirectorySeparatorChar)) &
             FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("资源类型目录不能是外部链接。");
        var relative = Path.GetRelativePath(folder, full);
        var current = folder.TrimEnd(Path.DirectorySeparatorChar);
        foreach (var part in Path.GetDirectoryName(relative)?
            .Split(Path.DirectorySeparatorChar,
                StringSplitOptions.RemoveEmptyEntries) ?? [])
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(
                    "资源所在目录是链接目录，请使用资源库内的真实文件。");
        }
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("不能从链接文件绑定工程资源。");
        // The UI displays a physical library snapshot. If the file changed
        // after selection, don't silently bind a different TEST/DBC revision.
        if (File.GetLastWriteTimeUtc(full) != resource.LastEditedUtc)
            throw new InvalidDataException(
                "资源库文件在选择后被修改，请刷新资源列表后重新选择。");
        var size = new FileInfo(full).Length;
        if (size is < 1 || size > ResourceByteLimit(resource.Kind))
            throw new InvalidDataException(
                "所选资源库文件已为空或超出该类型大小限制，请刷新资源列表。");
        return full;
    }

    public async Task<AssetEntry> AddToProjectAsync(
        ProjectWorkspaceService workspace, LibraryResource resource,
        CancellationToken ct = default)
    {
        if (workspace.Current is null)
            throw new InvalidOperationException("请先打开目标 ECU 工程。");
        var full = ValidateLibraryFile(resource);
        return resource.Kind switch
        {
            ProjectWorkspaceService.DbcKind => await workspace.ImportDbcAsync(full, ct),
            ProjectWorkspaceService.TestProgramKind =>
                await workspace.ImportAndAppendTestProgramAsync(full, ct),
            ProjectWorkspaceService.PublicFlowKind =>
                await workspace.ImportPublicFlowAsync(full, ct),
            _ => throw new InvalidDataException("不支持的资源类别。")
        };
    }
}

// Common import boundary for the engineering project and the reusable
// library. The limit applies to the bytes actually read, not only to a
// FileInfo length checked before a separate, unbounded ReadAllBytesAsync.
internal static class BoundedProjectFileReader
{
    // These are the same current editor and resource-library limits; a
    // physical TEST must never accept a larger version than its author can open.
    internal static int MaximumForKind(string kind) => kind switch
    {
        ProjectWorkspaceService.DbcKind => 4 * 1024 * 1024,
        ProjectWorkspaceService.TestProgramKind or
            ProjectWorkspaceService.TestProjectKind or
            ProjectWorkspaceService.PublicFlowKind or
            ProjectWorkspaceService.KeyActionsKind => 8 * 1024 * 1024,
        _ => 64 * 1024 * 1024
    };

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
