using System.IO;
using System.Text.Json;
using AutoTest.Application.Production;
using AutoTest.Projects.Project;

namespace AutoTest.Desktop.Projects;

/// <summary>
/// Station responsibilities are intentionally small: remember which saved
/// ECU engineering project belongs to each scanner marker, and the last
/// project the operator selected. A DUT never selects a firmware hash,
/// published package, TEST recipe or second production configuration.
/// </summary>
public sealed record StationEcuProject(Guid ProjectId, string ProjectName,
    string ManifestPath);

public sealed record StationEcuRoute(string Marker, StationEcuProject Project);

public sealed record StationEcuMatch(bool Accepted, string Code, string Message,
    string FullBarcode, string Marker, StationEcuProject? Project);

public sealed class StationEcuProjectRegistry
{
    private sealed record Document(int Schema, StationEcuProject? Selected,
        IReadOnlyList<StationEcuRoute> Routes)
    {
        public static Document Empty => new(1, null, []);
    }

    private readonly string _file;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly JsonSerializerOptions _json = new() { WriteIndented = true };

    public StationEcuProjectRegistry(string? filePath = null)
    {
        _file = filePath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AutoTest", "station-ecu-projects.json");
    }

    /// <summary>
    /// Resolve the current saved engineering project at its actual file
    /// location, independent of ProjectWorkspaceService.Current (the editor).
    /// Does not infer "ready for production" or create a publishing object.
    /// </summary>
    public static async Task<StationEcuProject> OpenProjectAsync(string manifest,
        CancellationToken ct = default)
    {
        var full = Path.GetFullPath(manifest);
        if (!string.Equals(Path.GetExtension(full), ProjectStorageLayout.ProjectExtension,
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "请选择工程根目录里的 *.autotest 文件，不能用配置文件、DBC 或其他资源代替 ECU 工程。");
        if (!File.Exists(full))
            throw new FileNotFoundException("ECU 工程文件不存在，请重新选择工程。", full);
        try
        {
            var definition = await ProjectRepository.OpenDefinitionAsync(full, ct);
            return new StationEcuProject(definition.Id.Value, definition.Name, full);
        }
        catch (ProjectDataException error)
        {
            throw new InvalidDataException(
                "无法读取 ECU 工程“" + Path.GetFileName(full) + "”：" +
                error.Message, error);
        }
    }

    /// <summary>External .atpkg is an optional file-transfer format only,
    /// never a mandatory production publishing step or scanner route key.</summary>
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

    public async Task<StationEcuProject?> GetSelectedAsync(CancellationToken ct = default)
    {
        var value = (await ReadAsync(ct)).Selected;
        return value is null ? null : await OpenSameProjectAsync(value, ct);
    }

    /// <summary>
    /// Re-selecting an engineering project updates the saved path/name for
    /// any barcode marker linked to that SAME stable ProjectId. It can never
    /// reassign an unrelated model because somebody opened another project.
    /// </summary>
    public async Task SelectAsync(StationEcuProject project,
        CancellationToken ct = default)
    {
        project = await OpenSameProjectAsync(project, ct);
        await MutateAsync(d =>
        {
            // A normal barcode scan often selects the same model hundreds of
            // times. It must not rewrite a station file merely for reading.
            if (d.Selected == project &&
                d.Routes.Where(x => x.Project.ProjectId == project.ProjectId)
                    .All(x => x.Project == project))
                return d;
            return d with
            {
                Selected = project,
                Routes = d.Routes.Select(route =>
                    route.Project.ProjectId == project.ProjectId
                        ? route with { Project = project } : route).ToArray()
            };
        }, ct);
    }

    /// <summary>
    /// A project rename changes its physical directory/entry file but does
    /// not change its ECU identity. Update only existing station references
    /// matching the old exact path; NEVER create a barcode binding.
    /// The engineering application invokes this after a verified rename.
    /// </summary>
    public async Task RefreshProjectLocationAsync(
        Guid projectId, string oldManifestPath, string newManifestPath,
        CancellationToken ct = default)
    {
        var replacement = await OpenProjectAsync(newManifestPath, ct);
        if (replacement.ProjectId != projectId)
            throw new InvalidDataException("工位工程重新定位的 ProjectId 不一致。");
        var old = Path.GetFullPath(oldManifestPath);
        await MutateAsync(d =>
        {
            bool Matches(StationEcuProject? project) =>
                project is not null && project.ProjectId == projectId &&
                string.Equals(Path.GetFullPath(project.ManifestPath), old,
                    StringComparison.OrdinalIgnoreCase);
            var updateSelected = Matches(d.Selected);
            if (!updateSelected && !d.Routes.Any(x => Matches(x.Project)))
                return d;
            return d with
            {
                Selected = updateSelected ? replacement : d.Selected,
                Routes = d.Routes.Select(route => Matches(route.Project)
                    ? route with { Project = replacement } : route).ToArray()
            };
        }, ct);
    }

    public async Task<IReadOnlyList<StationEcuRoute>> ListAsync(
        CancellationToken ct = default) => (await ReadAsync(ct)).Routes;

    /// <summary>
    /// A marker can be assigned once to a stable ECU project. Reassigning
    /// an existing marker to a different project is a distinct, explicit
    /// station-maintenance action, never part of ordinary production scanning.
    /// </summary>
    public async Task BindAsync(string marker, StationEcuProject project,
        CancellationToken ct = default)
    {
        marker = FixedMarkerBarcode.NormalizeMarker(marker);
        project = await OpenSameProjectAsync(project, ct);
        await MutateAsync(d =>
        {
            var old = d.Routes.FirstOrDefault(x => x.Marker == marker);
            if (old is not null && old.Project.ProjectId != project.ProjectId)
                throw new InvalidDataException("识别标记 " + marker +
                    " 已对应其他 ECU 工程；生产扫码不能覆盖原有型号关系。");
            // A short marker included in another model's marker would make
            // some physical barcodes match TWO projects. Reject at setup time
            // instead of discovering the conflict after a production scan.
            var overlap = d.Routes.FirstOrDefault(x =>
                x.Project.ProjectId != project.ProjectId &&
                (x.Marker.Contains(marker, StringComparison.Ordinal) ||
                 marker.Contains(x.Marker, StringComparison.Ordinal)));
            if (overlap is not null)
                throw new InvalidDataException("型号标记 " + marker +
                    " 与 " + overlap.Marker + " 重叠，且属于不同 ECU 工程。" +
                    "请使用能唯一识别型号的完整标记。");
            return d with
            {
                Selected = project,
                Routes = d.Routes.Where(x => x.Marker != marker)
                    .Append(new StationEcuRoute(marker, project))
                    .OrderBy(x => x.Marker, StringComparer.Ordinal).ToArray()
            };
        }, ct);
    }

    /// <summary>
    /// 工位直接修改真实 ECU 工程名称：复用工程编辑器的目录及入口文件重命名，
    /// 不复制工程、不改 ProjectId，也不更改 DBC、TEST、FLASH 资源。
    /// 完成后同步工位上的原有扫码关系，标记本身保持不变。
    /// </summary>
    public async Task<StationEcuProject> RenameProjectAsync(
        StationEcuProject original, string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        name = ProjectStorageLayout.ValidateFileStem(name.Trim());
        var current = await OpenSameProjectAsync(original, ct);
        if (string.Equals(current.ProjectName, name, StringComparison.Ordinal))
            return current;

        // 使用既有工程重命名事务，不能仅修改 station JSON 里的显示文字，
        // 否则工程重新加载后又会恢复旧名称。
        var workspace = new ProjectWorkspaceService();
        await workspace.OpenAsync(current.ManifestPath, ct);
        await workspace.RenameProjectAsync(name, ct);
        var manifest = workspace.Current?.ManifestPath ??
            throw new InvalidDataException("工程重命名后未得到有效的新路径。");
        try
        {
            var renamed = await OpenProjectAsync(manifest, ct);
            await RefreshProjectLocationAsync(current.ProjectId, current.ManifestPath,
                manifest, ct);
            return renamed;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // 工程已经被移动，若工位关系更新失败必须将工程移回原位置。
            // 否则下次扫码会沿旧路径查找，导致 ECU 工程突然失效。
            try
            {
                await workspace.RenameProjectAsync(current.ProjectName,
                    CancellationToken.None);
            }
            catch (Exception rollbackError) when (rollbackError is not OutOfMemoryException)
            {
                throw new IOException("工程已重命名，但工位关系未能同步且回退失败；" +
                    "请保留工程数据并检查当前位置：" + manifest,
                    new AggregateException(error, rollbackError));
            }
            throw;
        }
    }

    /// <summary>
    /// Edit a model marker without ever deleting its current relationship
    /// before the new one has passed collision checks. One atomic station
    /// write preserves the old route if this operation fails.
    /// </summary>
    public async Task RenameMarkerAsync(string oldMarker, string newMarker,
        CancellationToken ct = default)
    {
        oldMarker = FixedMarkerBarcode.NormalizeMarker(oldMarker);
        newMarker = FixedMarkerBarcode.NormalizeMarker(newMarker);
        if (oldMarker == newMarker) return;
        await MutateAsync(d =>
        {
            var selected = d.Routes.SingleOrDefault(x => x.Marker == oldMarker)
                ?? throw new InvalidDataException("原有 ECU 型号关系不存在，请刷新工程列表。");
            var conflict = d.Routes.FirstOrDefault(x =>
                x.Marker != oldMarker &&
                (x.Marker == newMarker ||
                 x.Project.ProjectId != selected.Project.ProjectId &&
                 (x.Marker.Contains(newMarker, StringComparison.Ordinal) ||
                  newMarker.Contains(x.Marker, StringComparison.Ordinal))));
            if (conflict is not null)
                throw new InvalidDataException("新型号标记与已有工程 " +
                    conflict.Project.ProjectName + " 的标记 " + conflict.Marker +
                    " 冲突，请填写能明确区分产品的标记。");
            return d with
            {
                Routes = d.Routes.Select(route => route.Marker == oldMarker
                    ? route with { Marker = newMarker } : route)
                    .OrderBy(x => x.Marker, StringComparer.Ordinal).ToArray()
            };
        }, ct);
    }

    public async Task UnbindAsync(string marker, CancellationToken ct = default)
    {
        marker = FixedMarkerBarcode.NormalizeMarker(marker);
        await MutateAsync(d =>
        {
            var removed = d.Routes.FirstOrDefault(x => x.Marker == marker);
            if (removed is null) return d;
            var remaining = d.Routes.Where(x => x.Marker != marker).ToArray();
            var selectedRemoved = d.Selected?.ProjectId == removed.Project.ProjectId &&
                !remaining.Any(x => x.Project.ProjectId == removed.Project.ProjectId);
            return d with
            {
                Routes = remaining,
                Selected = selectedRemoved ? null : d.Selected
            };
        }, ct);
    }

    public async Task<StationEcuMatch> ResolveAsync(string raw,
        CancellationToken ct = default)
    {
        StationEcuMatch Reject(string code, string why, string marker = "") =>
            new(false, code, why, raw, marker, null);
        if (!FixedMarkerBarcode.TryParse(raw, out var parsed, out var reason) ||
            parsed is null)
            return Reject("BARCODE_INVALID", reason);
        // Use the marker explicitly assigned at this station, anywhere in
        // the scanned text. The real barcode never needs a '-' separator.
        var document = await ReadAsync(ct);
        var candidates = document.Routes
            .Where(x => parsed.FullBarcode.Contains(
                x.Marker, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (candidates.Length == 0)
            return Reject("MARKER_UNBOUND",
                "扫码编号未匹配已关联的型号标记。请在“型号与工程对应关系”中设置条码里固定出现的识别标记。",
                parsed.Marker);
        // The same rule is applied again at formal TEST admission.
        var validCandidates = candidates
            .Where(x => FixedMarkerBarcode.MatchesConfiguredMarker(
                parsed.FullBarcode, x.Marker))
            .ToArray();
        if (validCandidates.Length == 0)
            return Reject("BARCODE_INVALID",
                "扫码编号只有型号标记，没有可用于区分单台 ECU 的编号。",
                candidates[0].Marker);
        if (validCandidates.Select(x => x.Project.ProjectId).Distinct().Count() > 1)
            return Reject("MARKER_AMBIGUOUS",
                "扫码编号同时匹配多个 ECU 工程的识别标记；请修改对应关系，防止烧录错型号。");
        var linked = validCandidates.OrderByDescending(x => x.Marker.Length).First();
        StationEcuProject current;
        try { current = await OpenSameProjectAsync(linked.Project, ct); }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return Reject("PROJECT_UNAVAILABLE",
                "型号 " + linked.Marker + " 的 ECU 工程无法读取：" +
                error.Message + "。请重新定位工程。", linked.Marker);
        }
        return new(true, "MATCHED", "已匹配 ECU 工程。",
            parsed.FullBarcode, linked.Marker, current);
    }

    private static async Task<StationEcuProject> OpenSameProjectAsync(
        StationEcuProject original, CancellationToken ct)
    {
        var current = await OpenProjectAsync(original.ManifestPath, ct);
        if (original.ProjectId != current.ProjectId)
            throw new InvalidDataException(
                "工程路径已指向另一款 ECU 工程，请重新定位原工程。");
        return current;
    }

    private async Task<Document> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_file)) return Document.Empty;
        var content = await File.ReadAllBytesAsync(_file, ct);
        if (content.Length is < 2 or > 1_000_000)
            throw new InvalidDataException("工位 ECU 对应关系文件长度无效。");
        var doc = JsonSerializer.Deserialize<Document>(content)
            ?? throw new InvalidDataException("工位 ECU 对应关系为空。");
        if (doc.Schema != 1 || doc.Routes is null ||
            doc.Routes.Any(x => x.Project is null ||
                FixedMarkerBarcode.NormalizeMarker(x.Marker) != x.Marker) ||
            doc.Routes.Select(x => x.Marker).Distinct(StringComparer.Ordinal)
                .Count() != doc.Routes.Count)
            throw new InvalidDataException(
                "工位 ECU 对应关系内容不合法；请检查当前文件。");
        return doc;
    }

    private async Task MutateAsync(Func<Document, Document> change,
        CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct);
        try
        {
            var current = await ReadAsync(ct);
            var next = change(current);
            if (ReferenceEquals(next, current)) return; // No normal-scan write.
            var dir = Path.GetDirectoryName(_file)!;
            Directory.CreateDirectory(dir);
            var tmp = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(tmp,
                    JsonSerializer.SerializeToUtf8Bytes(next, _json), ct);
                File.Move(tmp, _file, overwrite: true);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        finally { _writeGate.Release(); }
    }
}
