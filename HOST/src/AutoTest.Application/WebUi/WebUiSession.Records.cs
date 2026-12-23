using System.Text.Json;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Records.Exports;
using AutoTest.Records.Operations;
using AutoTest.Records.Operator;
using AutoTest.Records.Queries;
using AutoTest.Records.Storage;
using Microsoft.Data.Sqlite;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed record RecordSource(string Label, RecordHistoryToolSource? Database,
        RecordDatabase? Store, IReadOnlyList<ProductionInspectionArchive.InspectionHistoryEntry>? Inspections,
        ArtifactRepository? Artifacts = null);
    private readonly Dictionary<string, RecordSource> _recordSources = new(StringComparer.Ordinal);
    private sealed record RecordSearch(string Source, string? Dut, string? Mode);
    private sealed record RecordSelection(string Source, string Id);
    private sealed record RecordExport(string Source, string Id, bool Html);
    private sealed record RecordArtifact(string Source, string Id, string ArtifactId);

    private static async Task<RecordSource> OpenRecordDatabaseAsync(string file, CancellationToken ct)
    {
        var path = Path.GetFullPath(file);
        // Validate before constructing any reader that could migrate a database.
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            await connection.OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            Require(Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == RecordDatabase.CurrentSchemaVersion,
                "STORAGE_ERROR", "记录库版本不受支持。");
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('run_headers','run_facts','run_step_facts','artifact_links');";
            Require(Convert.ToInt32(await command.ExecuteScalarAsync(ct)) == 4,
                "STORAGE_ERROR", "记录库缺少必要的数据表。");
        }
        var db = new RecordDatabase(path, readOnly: true);
        var source = new RecordHistoryToolSource(new RunHistoryQuery(db), new ProductionStatistics(db),
            new RunReportExporter(db, new ArtifactRepository(Path.Combine(Path.GetDirectoryName(path)!, "artifacts"))));
        return new RecordSource(Path.GetFileName(path), source, db, null,
            new ArtifactRepository(Path.Combine(Path.GetDirectoryName(path)!, "artifacts")));
    }

    private async Task<object> RecordsRequestAsync(Message msg, CancellationToken ct)
    {
        Require(msg.Scope is null, "INVALID_MESSAGE", "记录查询身份无效。");
        if (msg.Name == "records.sources")
            return _recordSources.Select(p => new { id = p.Key, label = p.Value.Label,
                kind = p.Value.Database is null ? "production" : "runs" }).ToArray();
        if (msg.Name is "records.openDatabase" or "records.openArchive" or "records.export")
        {
            Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
                "INVALID_MESSAGE", "缺少操作身份。");
            var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Payload }, Json);
            if (_operations.TryGetValue(msg.OperationId!, out var prior))
            {
                Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
                return prior.Result;
            }
            Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
            object result;
            if (msg.Name == "records.export")
            {
                var selection = Parse<RecordExport>(msg.Payload);
                Require(_recordSources.TryGetValue(selection.Source, out var source) && source.Database is not null &&
                    chooseExport is not null, "NOT_ALLOWED", "此来源不能导出报告。");
                Require(Guid.TryParse(selection.Id, out var runId) && runId != Guid.Empty,
                    "INVALID_MESSAGE", "记录身份无效。");
                var folder = await chooseExport!(ct);
                Require(folder is not null, "NOT_FOUND", "已取消导出。");
                var destination = Path.Combine(folder!, runId.ToString("N") + (selection.Html ? ".html" : ".json"));
                await source!.Database!.ExportReportAsync(selection.Id, destination, selection.Html, ct);
                result = new { exported = true };
            }
            else
            {
                Require(msg.Payload is null && _recordSources.Count < 16, "INVALID_MESSAGE", "记录来源数量已达上限。");
                var picker = msg.Name == "records.openDatabase" ? chooseRecords : chooseArchive;
                Require(picker is not null, "NOT_ALLOWED", "记录来源选择不可用。");
                var file = await picker!(ct);
                Require(file is not null, "NOT_FOUND", "已取消选择记录来源。");
                RecordSource source;
                if (msg.Name == "records.openDatabase") source = await OpenRecordDatabaseAsync(file!, ct);
                else
                {
                    var root = Path.GetFullPath(file!);
                    Require(Directory.Exists(root), "NOT_FOUND", "生产档案目录不存在。");
                    var entries = await Task.Run(() => ProductionInspectionArchive.ReadHistory(maxResults: 5000,
                        archiveRoot: root), ct);
                    source = new RecordSource(Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar)),
                        null, null, entries);
                }
                var id = Guid.NewGuid().ToString("D");
                _recordSources.Add(id, source);
                result = new { id, label = source.Label, kind = source.Database is null ? "production" : "runs" };
            }
            RememberOperation(msg, fingerprint, result);
            return result;
        }
        if (msg.Name == "records.query")
        {
            var query = Parse<RecordSearch>(msg.Payload);
            Require(query.Dut?.Length <= 256 || query.Dut is null, "INVALID_MESSAGE", "查询条件过长。");
            Require(query.Mode is null or "All" or "Production" or "Development" or "Diagnostic",
                "INVALID_MESSAGE", "记录类型无效。");
            Require(_recordSources.TryGetValue(query.Source, out var source), "NOT_FOUND", "记录来源不存在。");
            if (source!.Database is { } db)
            {
                var rows = await db.QueryAsync(query.Dut, query.Mode, 500, ct);
                return rows.Select(r => new { id = r.RunId, dut = r.DutId, mode = r.Mode,
                    started = r.StartedUtc, state = r.PersistenceState, verdict = r.Verdict,
                    count = r.StepFactCount, reason = r.FailureReason }).ToArray();
            }
            if (query.Mode is "Development" or "Diagnostic") return Array.Empty<object>();
            return source.Inspections!.Where(r => string.IsNullOrWhiteSpace(query.Dut) ||
                r.DutSerial.Contains(query.Dut.Trim(), StringComparison.OrdinalIgnoreCase))
                .Take(500).Select(r => new { id = r.InspectionId.ToString("D"), dut = r.DutSerial,
                    mode = "Production", started = r.StartedUtc, state = r.Result, verdict = r.Result,
                    count = (long)r.Cases.Count, reason = r.ErrorLabel }).ToArray();
        }
        if (msg.Name == "records.artifact")
        {
            var selection = Parse<RecordArtifact>(msg.Payload);
            Require(_recordSources.TryGetValue(selection.Source, out var source) && source.Store is not null &&
                source.Artifacts is not null && Guid.TryParse(selection.Id, out var runId) && runId != Guid.Empty &&
                Guid.TryParse(selection.ArtifactId, out var artifactId) && artifactId != Guid.Empty,
                "NOT_FOUND", "历史附件身份无效。");
            var run = RunId.Create(Guid.Parse(selection.Id));
            var artifacts = await source!.Store!.ReadArtifactsAsync(run, ct);
            var artifact = artifacts.SingleOrDefault(a => a.ArtifactId == Guid.Parse(selection.ArtifactId))
                ?? throw new UiError("NOT_FOUND", "附件不属于此记录。");
            Require(artifact.MediaType.Contains("json", StringComparison.OrdinalIgnoreCase) &&
                artifact.ByteLength <= 2 * 1024 * 1024, "NOT_ALLOWED", "附件格式或大小不支持内嵌查看，请导出原报告。");
            await using var stream = await source.Artifacts!.OpenReadAsync(artifact, ct);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return new { id = artifact.ArtifactId, artifact.Kind, artifact.Sha256, content = json.RootElement.Clone() };
        }
        if (msg.Name == "records.detail")
        {
            var selection = Parse<RecordSelection>(msg.Payload);
            Require(_recordSources.TryGetValue(selection.Source, out var source) &&
                Guid.TryParse(selection.Id, out var id) && id != Guid.Empty, "NOT_FOUND", "记录身份无效。");
            if (source!.Store is { } store)
            {
                var run = RunId.Create(Guid.Parse(selection.Id));
                var header = await new RunHistoryQuery(store).FindByRunAsync(run, ct)
                    ?? throw new UiError("NOT_FOUND", "记录不存在。");
                var steps = await store.ReadStepFactsAsync(run, 1000, ct: ct);
                var artifacts = await store.ReadArtifactsAsync(run, ct);
                using var frozen = JsonDocument.Parse(header.SnapshotJson);
                // Only link a current definition when the same project and immutable asset identity exist.
                // The stored snapshot remains the source of historical facts.
                var current = workspace.Current;
                var links = new List<object>();
                if (current is not null && frozen.RootElement.TryGetProperty("ProjectId", out var projectId) &&
                    projectId.GetString() == current.Definition.Id.ToString() &&
                    frozen.RootElement.TryGetProperty("ProjectAssets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in assets.EnumerateArray())
                    {
                        if (!item.TryGetProperty("Id", out var idValue) || !Guid.TryParse(idValue.GetString(), out var assetId)) continue;
                        var asset = current.Definition.Assets.SingleOrDefault(a => a.Id.Value == assetId);
                        if (asset is null) continue;
                        links.Add(new { assetId = Id(assetId), asset.Name, kind = asset.Kind,
                            historicalRevision = item.GetProperty("Revision").GetInt32(), currentRevision = asset.Revision });
                    }
                }
                return new { id = selection.Id, snapshotSha = header.SnapshotSha256,
                    snapshot = frozen.RootElement.Clone(), currentDefinitions = links,
                    artifacts = artifacts.Select(a => new { id = a.ArtifactId, a.Kind, a.Sha256, a.ByteLength,
                        previewable = a.MediaType.Contains("json", StringComparison.OrdinalIgnoreCase) && a.ByteLength <= 2 * 1024 * 1024 }).ToArray(),
                    truncated = header.StepFactCount > steps.Length,
                    steps = steps.Select(s => new { id = s.Step.ToString(), state = s.Disposition,
                        time = s.Time.Utc, quality = s.Quality.ToString(), phase = s.Phase,
                        path = s.ExecutionPath, signal = s.SignalProvenance?.SignalName,
                        failure = s.FailureCode }).ToArray() };
            }
            var inspection = source.Inspections!.SingleOrDefault(r => r.InspectionId == Guid.Parse(selection.Id))
                ?? throw new UiError("NOT_FOUND", "检测记录不存在。");
            return new { id = selection.Id, snapshotSha = (string?)null, snapshot = (object?)null,
                currentDefinitions = Array.Empty<object>(), artifacts = Array.Empty<object>(), truncated = false,
                steps = inspection.Cases.Select(c => new { id = c.RunId, state = c.Verdict,
                    time = (DateTimeOffset?)null, quality = "", phase = "", path = c.Name,
                    signal = (string?)null, failure = (string?)null }).ToArray() };
        }
        throw new UiError("NOT_ALLOWED", "未知记录查询。");
    }
}
