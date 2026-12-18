using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AutoTest.Projects.Project;
using AutoTest.Application.Production;

namespace AutoTest.Desktop.Projects;

/// <summary>生产工位保存工程 ID 与位置，不保存第二套型号、客户或测试资源。</summary>
public sealed record StationEcuProject(Guid ProjectId, string ProjectName, string ManifestPath);

/// <summary>工程型号与客户从实际 .autotest 读取，不能从显示名称猜测。</summary>
public sealed record StationEcuProjectDetails(StationEcuProject Project,
    string ModelCode, string CustomerCode, ProjectDefinition Definition);

public sealed record StationEcuMatch(bool Accepted, string Code, string Message,
    string FullBarcode, string MatchKey, StationEcuProject? Project);

/// <summary>
/// 工位工程目录：每个工程保存自己的型号和客户，扫码只解析工程识别信息。
/// 完整编号属于被测 ECU，本类不强制日期、分隔符或流水号长度。
/// </summary>
public sealed class StationEcuProjectRegistry
{
    private sealed record Document(int Schema, StationEcuProject? Selected,
        IReadOnlyList<StationEcuProject> Projects)
    {
        public static Document Empty => new(2, null, []);
        [System.Text.Json.Serialization.JsonIgnore]
        public bool WasLegacy { get; init; }
    }

    // 仅用于无提示读入本机已经保存的工位工程路径；不保留旧标记匹配。
    private sealed record PreviousRoute(string Marker, StationEcuProject Project);
    private sealed record PreviousDocument(int Schema, StationEcuProject? Selected,
        IReadOnlyList<PreviousRoute> Routes);

    private readonly string _file;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    // Both Windows EXEs may edit the same station registry. A named mutex
    // survives competing processes and detects abandoned ownership if one
    // crashes during a write. Keep acquisition and release on one worker
    // thread, as Windows mutex ownership is thread-affine.
    private string CrossProcessGateName => "Local\\AutoTest.StationCatalog." +
        Convert.ToHexString(SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(
                Path.GetFullPath(_file).ToUpperInvariant())));
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public StationEcuProjectRegistry(string? filePath = null)
    {
        _file = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoTest", "station-ecu-projects.json");
    }

    /// <summary>
    /// One immutable manifest read supplies the model identity, display name
    /// and pinned fingerprint. No separate name read can disagree with the
    /// TEST plan activated for the same barcode.
    /// </summary>
    public static async Task<(StationEcuProject Project, OpenProjectContext Context)>
        OpenProjectContextAsync(string manifest, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(manifest);
        if (!string.Equals(Path.GetExtension(full), ProjectStorageLayout.ProjectExtension,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择 ECU 工程根目录中的 .autotest 文件。");
        if (!File.Exists(full))
            throw new FileNotFoundException("ECU 工程文件不存在，请重新定位。", full);
        try
        {
            var (definition, manifestSha256) =
                await ProjectRepository.OpenWithFingerprintAsync(full, ct);
            var selected = new StationEcuProject(definition.Id.Value, definition.Name, full);
            return (selected, new OpenProjectContext(definition, full, manifestSha256));
        }
        catch (ProjectDataException error)
        {
            throw new InvalidDataException("无法读取 ECU 工程“" +
                Path.GetFileName(full) + "”：" + error.Message, error);
        }
    }

    public static async Task<StationEcuProject> OpenProjectAsync(string manifest,
        CancellationToken ct = default) =>
        (await OpenProjectContextAsync(manifest, ct)).Project;

    public async Task<StationEcuProject> ImportFileAsync(string selectedPath,
        CancellationToken ct = default)
    {
        if (!string.Equals(Path.GetExtension(selectedPath), ".atpkg",
                StringComparison.OrdinalIgnoreCase))
            return await OpenProjectAsync(selectedPath, ct);
        var destination = Path.Combine(Path.GetDirectoryName(_file)!,
            "imported-ecu-projects");
        var imported = await ProductionProjectPackageService.InstallAsync(
            selectedPath, destination, ct);
        return await OpenProjectAsync(imported.ManifestPath, ct);
    }

    private static async Task<StationEcuProject> OpenSameProjectAsync(
        StationEcuProject original, CancellationToken ct)
    {
        var current = await OpenProjectAsync(original.ManifestPath, ct);
        if (current.ProjectId != original.ProjectId)
            throw new InvalidDataException("工程路径已指向其他 ECU 工程，不能替换原工程身份。");
        return current;
    }

    public async Task<StationEcuProjectDetails> GetDetailsAsync(
        StationEcuProject project, CancellationToken ct = default)
    {
        var (exact, context) = await OpenProjectContextAsync(project.ManifestPath, ct);
        if (exact.ProjectId != project.ProjectId)
            throw new InvalidDataException("工程路径已指向其他 ECU 工程，不能替换原工程身份。");
        var definition = context.Definition;
        return new StationEcuProjectDetails(exact, definition.EcuModelCode ?? "",
            definition.CustomerCode ?? "", definition);
    }

    /// <summary>
    /// START checks the identity of the existing barcode-to-project route
    /// without resolving a second barcode or selecting a different project.
    /// The pinned TEST/FLASH bytes are checked separately by the existing
    /// production freezer. A removed or relocated route invalidates the scan.
    /// </summary>
    public async Task RequireUnchangedBindingAsync(
        Guid projectId, string expectedManifestPath, CancellationToken ct = default)
    {
        if (projectId == Guid.Empty ||
            string.IsNullOrWhiteSpace(expectedManifestPath))
            throw new InvalidDataException("扫码冻结的工程身份无效，请重新扫码。");
        var saved = await ReadAsync(ct);
        var registered = saved.Projects.SingleOrDefault(x =>
            x.ProjectId == projectId);
        if (registered is null ||
            !string.Equals(Path.GetFullPath(registered.ManifestPath),
                Path.GetFullPath(expectedManifestPath),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "扫码后工位工程绑定已被移除或重新定位；当前 START 已取消，请重新扫码。");
    }

    /// <summary>生产界面只显示一行一个 ProjectId，缺失工程保留原路径供重新定位。</summary>
    public async Task<IReadOnlyList<StationEcuProject>> ListAsync(
        CancellationToken ct = default)
    {
        var saved = (await ReadAsync(ct)).Projects;
        var result = new List<StationEcuProject>(saved.Count);
        foreach (var project in saved)
        {
            try { result.Add(await OpenSameProjectAsync(project, ct)); }
            catch (Exception error) when (error is IOException or InvalidDataException or
                                          UnauthorizedAccessException or ArgumentException)
            {
                result.Add(project);
            }
        }
        return result;
    }

    public async Task<StationEcuProject?> GetSelectedAsync(CancellationToken ct = default)
    {
        var saved = await ReadAsync(ct);
        if (saved.Selected is not { } selected) return null;
        // Selection identifies a registered ProjectId, not an independent
        // manifest route. An older saved selection may point to a location
        // superseded by Add/Relocate; always open the catalog's one path.
        var registered = saved.Projects.SingleOrDefault(
            project => project.ProjectId == selected.ProjectId);
        if (registered is null)
            throw new InvalidDataException(
                "上次选中的 ECU 工程不在工位工程列表中，请重新选择。");
        return await OpenSameProjectAsync(registered, ct);
    }

    private static bool SameKey(string modelA, string customerA,
        string modelB, string customerB) =>
        string.Equals(modelA, modelB, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(customerA, customerB, StringComparison.OrdinalIgnoreCase);

    /// <summary>新增工程只关联 ProjectId 和位置，不创建扫码标记、配方或发布对象。</summary>
    public async Task AddAsync(StationEcuProject project, CancellationToken ct = default)
    {
        project = await OpenSameProjectAsync(project, ct);
        var details = await GetDetailsAsync(project, ct);
        if (details.ModelCode.Length != 0 && details.CustomerCode.Length != 0)
            await EnsureUniquePairAsync(project.ProjectId,
                details.ModelCode, details.CustomerCode, ct);
        await MutateAsync(d =>
        {
            var projects = d.Projects.Where(p => p.ProjectId != project.ProjectId)
                .Append(project).OrderBy(p => p.ProjectName, StringComparer.Ordinal)
                .ToArray();
            // Re-registering the same ECU project at a new manifest path
            // must also update the saved selection. Otherwise production
            // startup reopens the stale location while the catalog displays
            // the correct replacement path.
            var selected = d.Selected?.ProjectId == project.ProjectId
                ? project : d.Selected;
            if (d.Projects.SequenceEqual(projects) && d.Selected == selected)
                return d;
            return d with { Projects = projects, Selected = selected };
        }, ct);
    }

    /// <summary>记录工位最近选中的工程；普通扫码不改工艺和资源。</summary>
    public async Task SelectAsync(StationEcuProject project, CancellationToken ct = default)
    {
        project = await OpenSameProjectAsync(project, ct);
        var details = await GetDetailsAsync(project, ct);
        if (details.ModelCode.Length != 0 && details.CustomerCode.Length != 0)
            await EnsureUniquePairAsync(project.ProjectId,
                details.ModelCode, details.CustomerCode, ct);
        // A selected ECU and its registry entry form one station transaction.
        // Two independent writes could leave a half-updated model on disk.
        await MutateAsync(d =>
        {
            var projects = d.Projects.Where(p => p.ProjectId != project.ProjectId)
                .Append(project).OrderBy(p => p.ProjectName, StringComparer.Ordinal)
                .ToArray();
            if (d.Selected == project && d.Projects.SequenceEqual(projects))
                return d;
            return d with { Projects = projects, Selected = project };
        }, ct);
    }

    private async Task EnsureUniquePairAsync(Guid excludeId,
        string model, string customer, CancellationToken ct)
    {
        var registered = await ListAsync(ct);
        foreach (var other in registered.Where(p => p.ProjectId != excludeId))
        {
            StationEcuProjectDetails detail;
            try { detail = await GetDetailsAsync(other, ct); }
            catch (Exception error) when (error is IOException or
                UnauthorizedAccessException or InvalidDataException or
                ArgumentException or ProjectDataException)
            {
                // Same rule as ResolveAsync: another missing/broken project
                // remains visible for relinking, but must not prevent the
                // uniquely matching, fully readable ECU project from being
                // activated. If it becomes readable with the SAME model,
                // ResolveAsync detects the ambiguity and refuses START.
                continue;
            }
            if (SameKey(model, customer, detail.ModelCode, detail.CustomerCode))
                throw new InvalidDataException("型号 " + model + "、客户 " +
                    customer + " 已经关联工程“" + other.ProjectName + "”。");
        }
    }

    /// <summary>型号与客户是工程自己的属性；修改不写另一份工位配置。</summary>
    public async Task<StationEcuProject> SetIdentityAsync(Guid projectId,
        string modelCode, string customerCode, CancellationToken ct = default)
    {
        var target = (await ListAsync(ct)).SingleOrDefault(p => p.ProjectId == projectId)
            ?? throw new InvalidDataException("请先添加 ECU 工程。");
        modelCode = modelCode.Trim();
        customerCode = customerCode.Trim();
        var detail = await GetDetailsAsync(target, ct);
        _ = (detail.Definition with
        {
            EcuModelCode = modelCode,
            CustomerCode = customerCode
        }).Validate();
        await EnsureUniquePairAsync(projectId, modelCode, customerCode, ct);
        var workspace = new ProjectWorkspaceService();
        await workspace.OpenAsync(target.ManifestPath, ct);
        await workspace.SaveEcuIdentityAsync(modelCode, customerCode, ct);
        return await OpenSameProjectAsync(target, ct);
    }

    /// <summary>
    /// 工程管理界面的一次保存：名称+型号+客户整体提交。
    /// 型号/客户必须完整、在本机唯一；工程资源和文件路径均不变化。
    /// </summary>
    public async Task<StationEcuProject> UpdateProjectAsync(Guid projectId,
        string name, string modelCode, string customerCode, CancellationToken ct = default)
    {
        var target = (await ListAsync(ct)).SingleOrDefault(p => p.ProjectId == projectId)
            ?? throw new InvalidDataException("请先添加 ECU 工程。");
        name = name?.Trim() ?? "";
        modelCode = modelCode?.Trim() ?? "";
        customerCode = customerCode?.Trim() ?? "";
        if (string.IsNullOrEmpty(modelCode) || string.IsNullOrEmpty(customerCode))
            throw new InvalidDataException("请填写产品型号和客户代码，生产扫码依靠这两个字段唯一匹配。");
        var detail = await GetDetailsAsync(target, ct);
        _ = (detail.Definition with
        {
            Name = name,
            EcuModelCode = modelCode,
            CustomerCode = customerCode
        }).Validate();
        await EnsureUniquePairAsync(projectId, modelCode, customerCode, ct);
        var workspace = new ProjectWorkspaceService();
        await workspace.OpenAsync(target.ManifestPath, ct);
        await workspace.SaveProjectInfoAsync(name, modelCode, customerCode, ct);
        return await OpenSameProjectAsync(target, ct);
    }

    /// <summary>真实工程只更新 Name 字段；原位置、资源及扫码匹配不变。</summary>
    public async Task<StationEcuProject> RenameProjectAsync(
        StationEcuProject original, string name, CancellationToken ct = default)
    {
        var current = await OpenSameProjectAsync(original, ct);
        var workspace = new ProjectWorkspaceService();
        await workspace.OpenAsync(current.ManifestPath, ct);
        await workspace.RenameProjectAsync(name, ct);
        return await OpenSameProjectAsync(current, ct);
    }

    /// <summary>移动工程后的重新定位必须验证同一个 ProjectId。</summary>
    public async Task RelocateAsync(Guid projectId, string manifest,
        CancellationToken ct = default)
    {
        var destination = await OpenProjectAsync(manifest, ct);
        if (destination.ProjectId != projectId)
            throw new InvalidDataException("所选文件不是原来的 ECU 工程，不能重新定位。");
        var detail = await GetDetailsAsync(destination, ct);
        if (detail.ModelCode.Length != 0 && detail.CustomerCode.Length != 0)
            await EnsureUniquePairAsync(projectId, detail.ModelCode, detail.CustomerCode, ct);
        await MutateAsync(d =>
        {
            if (!d.Projects.Any(p => p.ProjectId == projectId))
                throw new InvalidDataException("工位中没有这份 ECU 工程。");
            return d with
            {
                Projects = d.Projects.Select(p => p.ProjectId == projectId
                    ? destination : p).ToArray(),
                Selected = d.Selected?.ProjectId == projectId
                    ? destination : d.Selected
            };
        }, ct);
    }

    public async Task RefreshProjectLocationAsync(Guid projectId,
        string oldManifestPath, string newManifestPath, CancellationToken ct = default)
    {
        var current = (await ReadAsync(ct)).Projects.SingleOrDefault(
            p => p.ProjectId == projectId);
        if (current is null ||
            !string.Equals(Path.GetFullPath(current.ManifestPath),
                Path.GetFullPath(oldManifestPath), StringComparison.OrdinalIgnoreCase))
            return;
        await RelocateAsync(projectId, newManifestPath, ct);
    }

    public async Task RemoveAsync(Guid projectId, CancellationToken ct = default)
    {
        await MutateAsync(d =>
        {
            if (!d.Projects.Any(p => p.ProjectId == projectId)) return d;
            return d with
            {
                Projects = d.Projects.Where(p => p.ProjectId != projectId).ToArray(),
                Selected = d.Selected?.ProjectId == projectId ? null : d.Selected
            };
        }, ct);
    }

    /// <summary>
    /// Receive a full barcode, then find exactly one ECU project from its
    /// configured model and customer. An unreadable unrelated project must
    /// not prevent the scanner from identifying a valid installed project.
    /// </summary>
    public async Task<StationEcuMatch> ResolveAsync(string raw,
        CancellationToken ct = default)
    {
        StationEcuMatch Reject(string code, string message, string key = "") =>
            new(false, code, message, raw, key, null);

        if (!EcuProjectBarcodeMatch.ValidRaw(raw))
            return Reject("BARCODE_INVALID", "收到编号，但内容为空、过长或包含无效字符。");

        var saved = await ReadAsync(ct);
        var matches = new List<(StationEcuProject Project, string Key)>();
        var unreadable = new List<string>();
        foreach (var registered in saved.Projects)
        {
            StationEcuProjectDetails current;
            try { current = await GetDetailsAsync(registered, ct); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                          InvalidDataException or ArgumentException)
            {
                unreadable.Add(registered.ProjectName);
                continue;
            }
            if (EcuProjectBarcodeMatch.Matches(raw, current.Definition))
                matches.Add((current.Project,
                    current.ModelCode + "-" + current.CustomerCode));
        }
        if (matches.Count == 0)
        {
            if (unreadable.Count > 0)
                return Reject("PROJECT_UNAVAILABLE",
                    "已收到编号，但工位有 " + unreadable.Count +
                    " 个工程文件无法读取；请先核对工程文件位置或重新定位。");
            return Reject("PROJECT_UNBOUND",
                "已收到编号，但没有型号和客户对应的 ECU 工程。");
        }
        if (matches.Count != 1)
            return Reject("PROJECT_AMBIGUOUS",
                "编号对应多份 ECU 工程，请在工程管理中消除匹配冲突。");
        var matched = matches[0];
        return new StationEcuMatch(true, "MATCHED", "已匹配 ECU 工程。",
            raw, matched.Key, matched.Project);
    }

    private async Task<Document> ReadAsync(CancellationToken ct) =>
        (await ReadWithFingerprintAsync(ct)).Document;

    private async Task<(Document Document, string? Fingerprint)>
        ReadWithFingerprintAsync(CancellationToken ct)
    {
        if (!File.Exists(_file)) return (Document.Empty, null);
        await using var input = new FileStream(_file, FileMode.Open,
            FileAccess.Read, FileShare.Read | FileShare.Delete, 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is < 2 or > 1_000_000)
            throw new InvalidDataException("工位工程列表文件长度无效。");
        using var output = new MemoryStream((int)input.Length);
        var chunk = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(chunk, ct)) != 0)
        {
            if (output.Length + read > 1_000_000)
                throw new InvalidDataException(
                    "工位工程列表在读取期间超过允许大小；原始文件保持不变。");
            await output.WriteAsync(chunk.AsMemory(0, read), ct);
        }
        var bytes = output.ToArray();
        var fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
        try
        {
            using var json = JsonDocument.Parse(bytes);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("Schema", out var version) ||
                version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var schema))
                throw new InvalidDataException(
                    "工位工程列表缺少有效的格式版本；原始文件未修改。");
            if (schema == 1)
            {
                // 只保留已经关联的实际工程路径；旧关键词不影响新的生产匹配。
                var previous = JsonSerializer.Deserialize<PreviousDocument>(bytes)
                    ?? throw new InvalidDataException("工位工程列表为空。");
                // A schema-1 migration only drops the obsolete scan marker.
                // Broken/null route records must never crash the production
                // operator or be silently converted to a different ECU.
                if (previous.Routes is null ||
                    previous.Routes.Any(route => route is null ||
                        route.Project is null ||
                        route.Project.ProjectId == Guid.Empty ||
                        string.IsNullOrWhiteSpace(route.Project.ManifestPath)) ||
                    previous.Selected is { } legacySelected &&
                        (legacySelected.ProjectId == Guid.Empty ||
                         string.IsNullOrWhiteSpace(legacySelected.ManifestPath)))
                    throw new InvalidDataException(
                        "旧工位工程目录存在损坏的工程引用；原始文件保留供核查。");
                var projects = previous.Routes
                    .Select(x => x.Project)
                    .Concat(previous.Selected is null
                        ? Enumerable.Empty<StationEcuProject>()
                        : new[] { previous.Selected })
                    .GroupBy(x => x.ProjectId)
                    .Select(g => g.First())
                    .OrderBy(p => p.ProjectName, StringComparer.Ordinal).ToArray();
                return (new Document(2, previous.Selected, projects) { WasLegacy = true },
                    fingerprint);
            }
            if (schema != 2)
                throw new InvalidDataException("工位工程列表格式无效。");
            var document = JsonSerializer.Deserialize<Document>(bytes)
                ?? throw new InvalidDataException("工位工程列表为空。");
            if (document.Projects is null ||
                document.Selected is { } selected &&
                    (selected.ProjectId == Guid.Empty ||
                     string.IsNullOrWhiteSpace(selected.ManifestPath)) ||
                document.Projects.Any(p => p is null || p.ProjectId == Guid.Empty ||
                    string.IsNullOrWhiteSpace(p.ManifestPath)) ||
                document.Projects.Select(p => p.ProjectId).Distinct().Count() !=
                    document.Projects.Count)
                throw new InvalidDataException("工位工程列表存在重复或无效条目。");
            return (document, fingerprint);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("工位工程列表内容无法读取，原始文件未修改。", error);
        }
    }

    private async Task MutateAsync(Func<Document, Document> change, CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            // Windows mutex ReleaseMutex must run on the acquiring thread.
            // One dedicated worker owns the entire bounded disk transaction.
            // A crashed writer abandons its mutex (rather than permanently
            // consuming a semaphore count); the next writer then validates
            // the actual saved registry bytes before making any changes.
            await Task.Run(() =>
            {
                using var processGate = new Mutex(false, CrossProcessGateName);
                var acquired = false;
                try
                {
                    try
                    {
                        var winner = WaitHandle.WaitAny([processGate, ct.WaitHandle]);
                        if (winner != 0)
                            throw new OperationCanceledException(ct);
                        acquired = true;
                    }
                    catch (AbandonedMutexException error) when (error.MutexIndex == 0)
                    {
                        acquired = true;
                    }
                    ct.ThrowIfCancellationRequested();
                    MutateOwnedAsync(change, ct).GetAwaiter().GetResult();
                }
                finally
                {
                    if (acquired) processGate.ReleaseMutex();
                }
            });
        }
        finally { _writeGate.Release(); }
    }

    private async Task MutateOwnedAsync(
        Func<Document, Document> change, CancellationToken ct)
    {
            var (current, observedSha) = await ReadWithFingerprintAsync(ct);
            var next = change(current);
            if (ReferenceEquals(current, next) && !current.WasLegacy) return;
            next = next with { WasLegacy = false };
            var dir = Path.GetDirectoryName(_file)!;
            Directory.CreateDirectory(dir);
            var temp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(next, Json);
                if (bytes.Length is < 2 or > 1_000_000)
                    throw new InvalidDataException(
                        "工位工程列表已超出可打开的文件大小，拒绝保存。");
                // The station barcode routing list is not an ephemeral UI
                // preference. Persist the complete bounded candidate before
                // replacing the prior selected ECU and its project routes.
                await using (var output = new FileStream(temp, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 16384,
                    FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await output.WriteAsync(bytes, ct);
                    output.Flush(flushToDisk: true);
                }
                ct.ThrowIfCancellationRequested();
                if (observedSha is null)
                {
                    // First registration is an exclusive creation, never a
                    // blind overwrite of another station operator's entry.
                    File.Move(temp, _file);
                }
                else
                {
                    // The in-memory routes were derived from a specific
                    // bounded file image. Refuse to overwrite another
                    // editor's newer barcode-to-project selection.
                    var (_, currentSha) = await ReadWithFingerprintAsync(ct);
                    if (!string.Equals(observedSha, currentSha,
                            StringComparison.OrdinalIgnoreCase))
                        throw new IOException(
                            "工位工程列表被其他窗口修改，请刷新后重试。");
                    ct.ThrowIfCancellationRequested();
                    // Atomically publish the complete new routing table and
                    // its previous-file backup. A failed write never leaves
                    // a backup that claims a selection not yet published.
                    File.Replace(temp, _file, _file + ".bak");
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
