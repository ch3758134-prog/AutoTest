using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoTest.Testing.Authoring;

// Only the authored order and definition identity are persisted.
// The editor always uses the current saved definition; execution captures
// its immutable content at the moment a real run is admitted.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TestProjectEntry(Guid ItemId, Guid PackageAssetId, string DisplayName,
    Guid? FolderId = null, int Position = 0);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TestProjectFolder(Guid FolderId, Guid? ParentFolderId,
    string Name, int Position);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TestProjectDocument(int SchemaVersion, Guid Id, string Name,
    List<TestProjectEntry> Packages)
{
    public const int CurrentSchema = 6;
    // Folders and invocations are one authored hierarchy. A folder has no TEST
    // program and is never an execution instance. Package entries keep their
    // stable invocation ID, independently from the underlying TEST asset.
    public List<TestProjectFolder> Folders { get; init; } = [];

    public static TestProjectDocument Create(string name) =>
        new(CurrentSchema, Guid.NewGuid(), name, []);

    public IReadOnlyList<TestProjectEntry> OrderedExecutionEntries()
    {
        var ordered = new List<TestProjectEntry>(Packages.Count);
        void Visit(Guid? parent)
        {
            var siblingFolders = Folders.Select((f, index) => (f, index))
                .Where(x => x.f.ParentFolderId == parent)
                .Select(x => (position: x.f.Position, kind: 0, index: x.index,
                    folder: (TestProjectFolder?)x.f, item: (TestProjectEntry?)null));
            var siblingCases = Packages.Select((entry, index) => (entry, index))
                .Where(x => x.entry.FolderId == parent)
                .Select(x => (position: x.entry.Position, kind: 1, index: x.index,
                    folder: (TestProjectFolder?)null, item: (TestProjectEntry?)x.entry));
            foreach (var node in siblingFolders.Concat(siblingCases)
                .OrderBy(x => x.position).ThenBy(x => x.kind).ThenBy(x => x.index))
            {
                if (node.folder is { } folder) Visit(folder.FolderId);
                else if (node.item is { } item) ordered.Add(item);
            }
        }
        Visit(null);
        return ordered;
    }

    // Inclusion in the one saved TEST tree IS participation in formal
    // production. A separate persisted Enabled bit can never silently omit a
    // visible case. Debug selection lives only in temporary editor state.
    public IReadOnlyList<TestProjectEntry> AutomaticRunEntries() =>
        OrderedExecutionEntries();

    public void Validate()
    {
        if (SchemaVersion != CurrentSchema)
            throw new InvalidDataException($"不支持的 TEST 顺序结构：{SchemaVersion}；当前版本要求 {CurrentSchema}。");
        if (Id == Guid.Empty ||
            string.IsNullOrWhiteSpace(Name) || Name.Length > 120 ||
            Packages is null || Packages.Count > 1000 ||
            Folders is null || Folders.Count > 250)
            throw new InvalidDataException("TEST 项目格式、名称或用例数量无效。");
        var ids = new HashSet<Guid>();
        foreach (var entry in Packages)
        {
            if (entry is null || entry.ItemId == Guid.Empty ||
                entry.PackageAssetId == Guid.Empty || !ids.Add(entry.ItemId) ||
                string.IsNullOrWhiteSpace(entry.DisplayName) || entry.DisplayName.Length > 120 ||
                entry.Position is < 0 or > 100000)
                throw new InvalidDataException("TEST 项目包含无效或重复的用例调用。");
        }
        var folderById = new Dictionary<Guid, TestProjectFolder>();
        foreach (var folder in Folders)
        {
            if (folder is null || folder.FolderId == Guid.Empty ||
                ids.Contains(folder.FolderId) ||
                !folderById.TryAdd(folder.FolderId, folder) ||
                string.IsNullOrWhiteSpace(folder.Name) || folder.Name.Length > 120 ||
                folder.Position is < 0 or > 100000)
                throw new InvalidDataException("TEST 分类目录 ID、名称或顺序无效。");
        }
        foreach (var entry in Packages)
            if (entry.FolderId is { } parent && !folderById.ContainsKey(parent))
                throw new InvalidDataException("TEST 用例引用了不存在的分类目录。");
        // A malformed graph (or an orphan folder) must never be interpreted
        // as fewer production steps, since silently skipping TEST is unsafe.
        var visited = new HashSet<Guid>();
        void ValidateFolder(TestProjectFolder folder, int depth)
        {
            if (depth > 12 || !visited.Add(folder.FolderId))
                throw new InvalidDataException("TEST 分类目录存在循环引用或层级过深。");
            foreach (var child in Folders.Where(x =>
                x.ParentFolderId == folder.FolderId))
                ValidateFolder(child, depth + 1);
        }
        foreach (var root in Folders.Where(x => x.ParentFolderId is null))
            ValidateFolder(root, 1);
        if (visited.Count != Folders.Count)
            throw new InvalidDataException("TEST 分类目录存在断开的父目录或循环引用。");
        if (OrderedExecutionEntries().Count != Packages.Count)
            throw new InvalidDataException("TEST 分类目录不能导致任何测试用例遗漏。");
    }
}

public static class TestProjectCodec
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static byte[] Encode(TestProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        project.Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(project, Options);
        if (bytes.Length > 2 * 1024 * 1024)
            throw new InvalidDataException("TEST 项目超过 2MB 大小限制。");
        return bytes;
    }

    public static TestProjectDocument Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is <= 0 or > 2 * 1024 * 1024)
            throw new InvalidDataException("TEST 项目数据大小无效。");
        try
        {
            var doc = JsonSerializer.Deserialize<TestProjectDocument>(bytes, Options)
                ?? throw new InvalidDataException("TEST 项目内容为空。");
            doc.Validate();
            return doc;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("TEST 顺序文件的 JSON 结构无效：" + error.Message, error);
        }
    }
}
