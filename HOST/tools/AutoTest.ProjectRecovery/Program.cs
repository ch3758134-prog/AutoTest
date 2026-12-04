using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AutoTest.Core;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;

// This tool NEVER writes to, renames or deletes the supplied project directory.
// It copies genuine resources to a separate sibling and only publishes a new
// manifest after actual file hashes, TEST documents and case IDs are verified.
return await Recovery.RunAsync(args);

internal static class Recovery
{
    private sealed record CaseFile(string FullPath, string RelativePath,
        string Name, string DocumentName, byte[] Bytes, string Sha);
    private sealed record Pin(Guid Id, int Revision, string Sha);

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0]) ||
            !string.Equals(Path.GetExtension(args[0]), ".autotest",
                StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("用法：dotnet run --project HOST\\tools\\AutoTest.ProjectRecovery -c Release -- \"完整工程路径\\HydEPB_绿通.autotest\"");
            return 2;
        }

        var original = Path.GetFullPath(args[0]);
        var root = Path.GetDirectoryName(original)!;
        var projectName = Path.GetFileNameWithoutExtension(original);
        Console.WriteLine("原工程：" + original);
        Console.WriteLine("本工具不修改原工程的任何文件。");
        ProjectDefinition? recovered = null;
        string? source = null;
        try
        {
            try
            {
                var exists = await ProjectRepository.OpenDefinitionAsync(original);
                Console.WriteLine("工程入口本身可以读取，未进行任何恢复：" + exists.Name);
                return 0;
            }
            catch (Exception error) when (error is ProjectDataException or
                JsonException or IOException or UnauthorizedAccessException)
            {
                Console.WriteLine("工程入口无法读取：" + error.Message);
            }

            foreach (var candidate in Candidates(root, original))
            {
                try
                {
                    var def = await ProjectRepository.OpenDefinitionAsync(candidate);
                    if (def.Name != projectName) continue;
                    await VerifyAsync(def, root);
                    recovered = def;
                    source = candidate;
                    break;
                }
                catch (Exception error) when (error is ProjectDataException or
                    JsonException or IOException or UnauthorizedAccessException or
                    FormatException or InvalidDataException or NotSupportedException)
                {
                    Console.WriteLine("忽略不可用的历史版本：" + Path.GetFileName(candidate));
                }
            }

            if (recovered is null)
            {
                Console.WriteLine("没有完整的历史工程清单，尝试使用实际 TEST/DBC/资源文件重建索引。");
                recovered = await RebuildAsync(root, original, projectName);
                source = "工程目录中的真实资源";
            }

            await VerifyAsync(recovered, root);
            var parent = Path.GetDirectoryName(root)!;
            var destBase = Path.Combine(parent, "AutoTest_工程恢复_" +
                DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..6]);
            var stage = Path.Combine(destBase, ".building");
            var outputRoot = Path.Combine(destBase, recovered.Name);
            var manifestName = ProjectStorageLayout.ProjectFileName(recovered.Name);
            Directory.CreateDirectory(stage);
            try
            {
                CopyOriginalTree(root, stage);
                await ProjectRepository.SaveDefinitionAsync(recovered,
                    Path.Combine(stage, manifestName));
                var test = await ProjectRepository.OpenDefinitionAsync(
                    Path.Combine(stage, manifestName));
                await VerifyAsync(test, stage);
                Directory.Move(stage, outputRoot);
                Console.WriteLine();
                Console.WriteLine("恢复工程已创建（原工程完全未改动）：");
                Console.WriteLine(Path.Combine(outputRoot, manifestName));
                Console.WriteLine("来源：" + source);
                Console.WriteLine("请在工程开发端打开上面的工程，检查 TEST/DBC/FLASH。");
                Console.WriteLine("通过真实设备验证前不要用于正式生产烧录。");
                Console.WriteLine("如果工程 ID 来自原工位登记，重新选择此工程会同步旧扫码对应关系。");
                return 0;
            }
            catch
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                throw;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("恢复未完成，原始数据未改动：" + error.Message);
            Console.Error.WriteLine("请保留整个原工程目录，不能用空 TEST 工程代替。");
            return 3;
        }
    }

    private static IEnumerable<string> Candidates(string root, string original)
    {
        var list = new List<FileInfo>();
        var history = Path.Combine(root, ".autotest-history");
        if (Directory.Exists(history))
            list.AddRange(Directory.EnumerateFiles(history, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path)));
        list.AddRange(Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
            .Where(path => !string.Equals(Path.GetFullPath(path), original,
                StringComparison.OrdinalIgnoreCase))
            .Where(path => path.EndsWith(".autotest", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            .Select(path => new FileInfo(path)));
        return list.OrderByDescending(x => x.LastWriteTimeUtc).Select(x => x.FullName);
    }

    private static async Task VerifyAsync(ProjectDefinition definition, string root)
    {
        definition.Validate();
        var ordered = definition.Assets.Where(a => a.Kind == "test-project").ToArray();
        if (ordered.Length != 1)
            throw new InvalidDataException("工程必须具有唯一的正式 TEST 顺序。");

        TestProjectDocument? sequence = null;
        var caseIds = new HashSet<Guid>();
        foreach (var asset in definition.Assets)
        {
            var path = ProjectPathPolicy.Normalize(root, asset.RelativePath);
            var bytes = await File.ReadAllBytesAsync(path);
            if (!asset.VerifyHash(bytes))
                throw new InvalidDataException("资源 SHA256 不一致：" + asset.RelativePath);
            if (asset.Kind == "test-project")
                sequence = TestProjectCodec.Decode(bytes);
            if (asset.Kind == "test-program")
            {
                _ = TestDocumentCodec.Deserialize(new UTF8Encoding(false, true).GetString(bytes));
                caseIds.Add(asset.Id.Value);
            }
        }
        if (sequence is null || sequence.Packages.Any(x => !caseIds.Contains(x.PackageAssetId)))
            throw new InvalidDataException("TEST 顺序引用的用例文件不存在，不能恢复。");
    }

    private static async Task<ProjectDefinition> RebuildAsync(
        string root, string original, string projectName)
    {
        var orderPath = Path.Combine(root, "TEST", "正式执行顺序.testproject.json");
        if (!File.Exists(orderPath))
            throw new InvalidDataException("缺少 TEST/正式执行顺序.testproject.json，不能凭空重建原 TEST。");
        var orderBytes = await File.ReadAllBytesAsync(orderPath);
        var order = TestProjectCodec.Decode(orderBytes);
        var casesDir = Path.Combine(root, "TEST", "用例");
        if (!Directory.Exists(casesDir))
            throw new InvalidDataException("原工程缺少 TEST/用例 文件夹。");
        var cases = new List<CaseFile>();
        foreach (var file in Directory.EnumerateFiles(casesDir, "*.test.json"))
        {
            var bytes = await File.ReadAllBytesAsync(file);
            var doc = TestDocumentCodec.Deserialize(new UTF8Encoding(false, true).GetString(bytes));
            cases.Add(new(file, Relative(root, file),
                Path.GetFileName(file)[..^".test.json".Length],
                doc.Name, bytes, Hash(bytes)));
        }

        var referencedCases = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        var ids = new Dictionary<Guid, string>();
        foreach (var entry in order.Packages)
        {
            var matches = cases.Where(c =>
                string.Equals(c.Name, entry.DisplayName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.DocumentName, entry.DisplayName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException("用例“" + entry.DisplayName +
                    "”无法唯一对应 TEST/用例 内的文件，不能猜测并改变测试顺序。");
            var selected = matches[0];
            if (ids.TryGetValue(entry.PackageAssetId, out var oldFile) &&
                !string.Equals(oldFile, selected.FullPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("同一个 TEST 资源 ID 对应多个文件：" + entry.DisplayName);
            ids[entry.PackageAssetId] = selected.FullPath;
            if (referencedCases.TryGetValue(selected.FullPath, out var oldId) &&
                oldId != entry.PackageAssetId)
                throw new InvalidDataException("一个用例文件被两个不同的资源 ID 引用。");
            referencedCases[selected.FullPath] = entry.PackageAssetId;
        }

        var assets = new List<AssetEntry>();
        assets.Add(NewAsset("test-project", order.Name, Relative(root, orderPath),
            orderBytes, AssetId.New(), 1));
        foreach (var item in cases)
            assets.Add(NewAsset("test-program", item.Name, item.RelativePath,
                item.Bytes, referencedCases.TryGetValue(item.FullPath, out var id)
                    ? AssetId.Create(id) : AssetId.New(), 1));

        // Collect the pinned ID/revision/SHA from actual TEST documents and
        // flow calls. Referenced files must match their bytes exactly.
        var pins = new List<Pin>();
        foreach (var file in cases)
            using (var document = JsonDocument.Parse(file.Bytes))
                ScanPins(document.RootElement, pins);

        var resources = new (string Folder, string Pattern, string Kind)[]
        {
            ("DBC", "*.dbc", "dbc"),
            ("FLOW", "*.flow.json", "public-flow"),
            (Path.Combine("WAVE", "采集"), "*.wave.json", "wave"),
            (Path.Combine("WAVE", "配置"), "*.settings.json", "wave-settings"),
            ("DEVICE", "*.settings.json", "controller")
        };
        var available = new List<(string Path, string Kind)>();
        foreach (var (folder, pattern, kind) in resources)
        {
            var dir = Path.Combine(root, folder);
            if (Directory.Exists(dir))
                available.AddRange(Directory.EnumerateFiles(dir, pattern)
                    .Select(file => (file, kind)));
        }
        if (available.Count(x => x.Kind == "dbc") > 1)
            throw new InvalidDataException("DBC 目录存在多份数据库，无法确定唯一 DBC。");

        // Nested public flows can themselves contain fixed resource pins.
        foreach (var (file, kind) in available.Where(x => x.Kind == "public-flow"))
        {
            using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(file));
            ScanPins(json.RootElement, pins);
        }

        var usedIds = new HashSet<Guid>(assets.Select(x => x.Id.Value));
        foreach (var (file, kind) in available)
        {
            var bytes = await File.ReadAllBytesAsync(file);
            var sha = Hash(bytes);
            var matching = pins.Where(pin =>
                string.Equals(pin.Sha, sha, StringComparison.OrdinalIgnoreCase)).ToArray();
            var identity = matching.Select(x => x.Id).Distinct().ToArray();
            var versions = matching.Select(x => x.Revision).Distinct().ToArray();
            if (identity.Length > 1 || versions.Length > 1)
                throw new InvalidDataException("资源身份冲突：" + Relative(root, file));
            var id = identity.Length == 1 ? AssetId.Create(identity[0]) : AssetId.New();
            if (!usedIds.Add(id.Value))
                throw new InvalidDataException("恢复时发现重复资源 ID：" + Relative(root, file));
            assets.Add(NewAsset(kind, FileNameNoKnownExtension(file),
                Relative(root, file), bytes, id,
                versions.Length == 1 ? versions[0] : 1));
        }

        var unresolved = pins.Where(pin => pin.Id != Guid.Empty &&
            !assets.Any(x => x.Id.Value == pin.Id &&
                string.Equals(x.Sha256, pin.Sha, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (unresolved.Length > 0)
            Console.WriteLine("提示：" + unresolved.Length +
                " 项 TEST/公共流程固定资源引用未在现存文件中找到，" +
                "工程可能可打开但不能执行；不得据此放行生产检测。");

        var projectId = ReadRegisteredProjectId(original) ?? ProjectId.New();
        var project = ProjectDefinition.Create(projectName) with
        {
            Id = projectId,
            Assets = assets.ToImmutableArray()
        };
        return project.Validate();
    }

    private static void ScanPins(JsonElement element, List<Pin> pins)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (TryProperty(element, "AssetId", out var assetId) &&
                TryProperty(element, "Sha256", out var sha) &&
                TryProperty(element, "Revision", out var revision))
                AddPin(assetId, sha, revision, pins);
            if (TryProperty(element, "flowAssetId", out var flowId) &&
                TryProperty(element, "flowSha", out var flowSha) &&
                TryProperty(element, "flowRevision", out var flowRevision))
                AddPin(flowId, flowSha, flowRevision, pins);
            foreach (var property in element.EnumerateObject()) ScanPins(property.Value, pins);
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) ScanPins(child, pins);
    }

    private static bool TryProperty(JsonElement element, string name, out JsonElement found)
    {
        foreach (var prop in element.EnumerateObject())
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                found = prop.Value;
                return true;
            }
        found = default;
        return false;
    }

    private static void AddPin(JsonElement guid, JsonElement sha, JsonElement revision,
        List<Pin> pins)
    {
        if (guid.ValueKind != JsonValueKind.String ||
            !Guid.TryParse(guid.GetString(), out var id) || id == Guid.Empty ||
            sha.ValueKind != JsonValueKind.String ||
            sha.GetString() is not { Length: 64 } hash ||
            !hash.All(Uri.IsHexDigit) || revision.ValueKind != JsonValueKind.Number ||
            !revision.TryGetInt32(out var version) || version < 1) return;
        pins.Add(new(id, version, hash));
    }

    private static ProjectId? ReadRegisteredProjectId(string original)
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoTest", "station-ecu-projects.json");
        if (!File.Exists(path)) return null;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            var candidates = new List<JsonElement>();
            var root = json.RootElement;
            if (root.TryGetProperty("Selected", out var selected) &&
                selected.ValueKind == JsonValueKind.Object) candidates.Add(selected);
            if (root.TryGetProperty("Routes", out var routes) &&
                routes.ValueKind == JsonValueKind.Array)
                foreach (var route in routes.EnumerateArray())
                    if (route.TryGetProperty("Project", out var project))
                        candidates.Add(project);
            var matches = candidates.Where(x =>
                x.TryGetProperty("ManifestPath", out var manifest) &&
                manifest.ValueKind == JsonValueKind.String &&
                string.Equals(Path.GetFullPath(manifest.GetString()!), original,
                    StringComparison.OrdinalIgnoreCase) &&
                x.TryGetProperty("ProjectId", out var id) &&
                id.ValueKind == JsonValueKind.String)
                .Select(x => x.GetProperty("ProjectId").GetString()).Distinct().ToArray();
            if (matches.Length == 1 && ProjectId.TryParse(matches[0], out var identity))
                return identity;
        }
        catch (Exception error) when (error is JsonException or IOException or
            UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    private static AssetEntry NewAsset(string kind, string name, string path,
        byte[] content, AssetId id, int revision) =>
        new(id, revision, kind, name, path, Hash(content)).Validate();

    private static string Relative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string FileNameNoKnownExtension(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var suffix in new[] { ".flow.json", ".wave.json",
            ".settings.json", ".dbc" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return name[..^suffix.Length];
        return Path.GetFileNameWithoutExtension(path);
    }

    private static void CopyOriginalTree(string originalRoot, string destination)
    {
        void Visit(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in new DirectoryInfo(from).EnumerateFiles())
            {
                if ((file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    file.Extension.Equals(".autotest", StringComparison.OrdinalIgnoreCase))
                    continue;
                file.CopyTo(Path.Combine(to, file.Name), overwrite: false);
            }
            foreach (var dir in new DirectoryInfo(from).EnumerateDirectories())
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    dir.Name == ".autotest-history" || dir.Name == ".git")
                    continue;
                Visit(dir.FullName, Path.Combine(to, dir.Name));
            }
        }
        Visit(originalRoot, destination);
    }
}
