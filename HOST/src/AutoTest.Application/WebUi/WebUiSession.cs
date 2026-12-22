using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;

namespace AutoTest.Application.WebUi;

// One instance per trusted page. The caller owns project authorization and
// creates a new session after navigation. No message accepts a filesystem path.
public sealed class WebUiSession(ProjectWorkspaceService workspace, string role, string buildId,
    Func<CancellationToken, Task<string?>>? chooseProject = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 64
    };
    private readonly string _id = Guid.NewGuid().ToString("N");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Entry> _documents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Fingerprint, object Result)> _operations = new(StringComparer.Ordinal);
    private bool _ready;
    private string? _grant;
    private sealed class Entry(TestEditorSession session)
    {
        public TestEditorSession Session = session;
        public StepEditTransaction Edit = new(session.Document);
        public long Revision = 1;
        public long Saved = 1;
    }
    public string SessionId => _id;
    public bool HasUnsavedChanges => _documents.Values.Any(e => e.Revision != e.Saved);

    // Only the native file picker or the isolated test controller may grant a
    // project. The returned token is scoped to this session and contains no path.
    public async Task<string> AuthorizeProjectAsync(string manifest, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await workspace.OpenAsync(manifest, ct);
            _documents.Clear();
            _operations.Clear();
            return _grant = Guid.NewGuid().ToString("N");
        }
        finally { _gate.Release(); }
    }

    private sealed record Message(int V, string Kind, string RequestId, string? SessionId,
        string Name, JsonElement? Scope, JsonElement? Payload, string? BaseRevision, string? OperationId);
    private sealed record Hello(string BuildId, string Entry);
    private sealed record Open(string Handle);
    private sealed record DocumentScope(string ProjectId, string AssetId, string? DocumentId);
    private sealed record WaitEdit(string Action, string StepId, int DurationMs);
    private sealed record InsertWait(string Action, string Phase, int Index, int DurationMs);
    private static T Parse<T>(JsonElement? element) where T : class =>
        element?.Deserialize<T>(Json) ?? throw new UiError("INVALID_MESSAGE", "请求缺少必要字段。");
    private sealed class UiError(string code, string message) : Exception(message)
    {
        public string Code => code;
    }
    private static void Require(bool condition, string code, string message)
    {
        if (!condition) throw new UiError(code, message);
    }
    private static string Id(Guid id) => id.ToString("D");
    private static object Project(OpenProjectContext current) => new
    {
        projectId = Id(current.Definition.Id.Value),
        name = current.Definition.Name,
        assets = current.Definition.Assets.Where(a => a.Kind == ProjectWorkspaceService.TestProgramKind)
            .Select(a => new { assetId = Id(a.Id.Value), name = a.Name, revision = a.Revision }).ToArray()
    };
    private static object Snapshot(Entry e)
    {
        static object Node(StepNode n) => new
        {
            id = Id(n.Id.Value), n.Type, n.Name, n.Properties,
            slots = n.Slots.ToDictionary(s => s.Key, s => s.Value.Select(Node).ToArray())
        };
        return new
        {
            documentId = Id(e.Edit.Current.Id.Value), name = e.Edit.Current.Name,
            revision = e.Revision.ToString(CultureInfo.InvariantCulture),
            dirty = e.Revision != e.Saved, canUndo = e.Edit.CanUndo, canRedo = e.Edit.CanRedo,
            phases = Enum.GetValues<TestPhase>().ToDictionary(
                p => p.ToString().ToLowerInvariant(), p => e.Edit.Current.Get(p).Select(Node).ToArray())
        };
    }

    public async Task<string> HandleAsync(string json, CancellationToken ct = default)
    {
        string? requestId = null;
        await _gate.WaitAsync(ct);
        try
        {
            Require(Encoding.UTF8.GetByteCount(json) <= 262144, "INVALID_MESSAGE", "消息超过大小限制。");
            var msg = JsonSerializer.Deserialize<Message>(json, Json)
                ?? throw new UiError("INVALID_MESSAGE", "消息为空。");
            requestId = msg.RequestId;
            Require(msg.V == 1 && msg.Kind == "request" && !string.IsNullOrWhiteSpace(requestId)
                && requestId.Length <= 128, "INVALID_MESSAGE", "消息版本或请求身份无效。");
            object result;
            if (msg.Name == "ui.hello")
            {
                var hello = Parse<Hello>(msg.Payload);
                Require(hello.BuildId == buildId && hello.Entry == role, "STALE_SESSION", "入口或构建版本不匹配。");
                _ready = true;
                result = new { sessionId = _id, role, buildId, capabilities = role == "desktop"
                    ? new[] { "workspace.choose", "document.read", "test.apply", "document.save", "document.close" }
                    : Array.Empty<string>() };
            }
            else
            {
                Require(_ready && msg.SessionId == _id, "STALE_SESSION", "页面会话已失效。");
                Require(role == "desktop", "NOT_ALLOWED", "此入口没有工程编辑权限。");
                if (msg.Name == "workspace.choose")
                {
                    Require(msg.Scope is null && msg.Payload is null && chooseProject is not null,
                        "NOT_ALLOWED", "工程选择入口不可用。");
                    Require(!HasUnsavedChanges, "STALE_REVISION", "当前用例尚未保存，请先保存后切换工程。");
                    var path = await chooseProject!(ct);
                    Require(path is not null, "NOT_FOUND", "已取消选择工程。");
                    await workspace.OpenAsync(path!, ct);
                    _documents.Clear();
                    _operations.Clear();
                    _grant = null;
                    result = Project(workspace.Current!);
                }
                else if (msg.Name == "workspace.open")
                {
                    var open = Parse<Open>(msg.Payload);
                    Require(_grant != null && open.Handle == _grant, "NOT_ALLOWED", "工程授权已失效。");
                    result = Project(workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。"));
                }
                else
                {
                    var scope = Parse<DocumentScope>(msg.Scope);
                    var current = workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。");
                    Require(scope.ProjectId == Id(current.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
                    Require(Guid.TryParseExact(scope.AssetId, "D", out var assetId) && assetId != Guid.Empty
                        && scope.AssetId == Id(assetId), "INVALID_MESSAGE", "资源身份无效。");
                    if (msg.Name == "document.read")
                    {
                        if (!_documents.TryGetValue(scope.AssetId, out var existing))
                        {
                            var session = await workspace.OpenTestEditorAsync(AssetId.Create(assetId), ct);
                            _documents.Add(scope.AssetId, existing = new Entry(session));
                        }
                        result = Snapshot(existing);
                    }
                    else
                    {
                        Require(_documents.TryGetValue(scope.AssetId, out var entry), "NOT_FOUND", "文档尚未打开。");
                        var e = entry!;
                        Require(scope.DocumentId == Id(e.Edit.Current.Id.Value), "STALE_REVISION", "文档身份已变化。");
                        Require(msg.Name is "test.apply" or "document.save" or "document.close",
                            "NOT_ALLOWED", "未知命令。");
                        Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
                            "INVALID_MESSAGE", "缺少操作身份。");
                        var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload, msg.BaseRevision }, Json);
                        if (_operations.TryGetValue(msg.OperationId!, out var previous))
                        {
                            Require(previous.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
                            result = previous.Result;
                        }
                        else
                        {
                            Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限，请重新打开页面。");
                            Require(msg.BaseRevision == e.Revision.ToString(CultureInfo.InvariantCulture),
                                "STALE_REVISION", "文档已变更，请重新读取。");
                            if (msg.Name == "test.apply")
                            {
                                var action = msg.Payload?.GetProperty("action").GetString();
                                switch (action)
                                {
                                    case "setWaitDuration":
                                        var wait = Parse<WaitEdit>(msg.Payload);
                                        Require(wait.DurationMs is >= 0 and <= 60000 &&
                                            Guid.TryParse(wait.StepId, out _), "INVALID_MESSAGE", "等待参数无效。");
                                        var node = e.Edit.Current.Walk().SingleOrDefault(n => Id(n.Id.Value) == wait.StepId);
                                        Require(node?.Type == "Wait", "NOT_FOUND", "等待步骤不存在。");
                                        e.Edit.ApplyProperties(node!.Id, node.Name, node.Properties.SetItem(
                                            "milliseconds", wait.DurationMs.ToString(CultureInfo.InvariantCulture)));
                                        break;
                                    case "insertWait":
                                        var insert = Parse<InsertWait>(msg.Payload);
                                        Require(Enum.TryParse<TestPhase>(insert.Phase, true, out var phase) &&
                                            Enum.IsDefined(phase) && insert.DurationMs is >= 0 and <= 60000,
                                            "INVALID_MESSAGE", "阶段或等待时间无效。");
                                        e.Edit.Insert(phase, null, null, insert.Index,
                                            StepNode.Create("Wait", "固定等待").WithProperty("milliseconds",
                                                insert.DurationMs.ToString(CultureInfo.InvariantCulture)));
                                        break;
                                    case "undo":
                                    case "redo":
                                        var fields = msg.Payload!.Value;
                                        Require(fields.EnumerateObject().Count() == 1, "INVALID_MESSAGE", "操作字段无效。");
                                        if (action == "undo") e.Edit.Undo(); else e.Edit.Redo();
                                        break;
                                    default: throw new UiError("NOT_ALLOWED", "不支持的编辑操作。");
                                }
                                e.Revision++;
                                result = Snapshot(e);
                            }
                            else if (msg.Name == "document.save")
                            {
                                Require(msg.Payload is null || msg.Payload.Value.ValueKind == JsonValueKind.Null,
                                    "INVALID_MESSAGE", "保存请求不能指定路径或参数。");
                                e.Session = await workspace.SaveTestEditorAsync(e.Session, e.Edit.Current, ct);
                                e.Saved = e.Revision;
                                result = Snapshot(e);
                            }
                            else
                            {
                                Require(e.Saved == e.Revision, "STALE_REVISION", "文档有未保存修改。");
                                _documents.Remove(scope.AssetId);
                                result = new { closed = true };
                            }
                            _operations.Add(msg.OperationId!, (fingerprint, result));
                        }
                    }
                }
            }
            return JsonSerializer.Serialize(new { v = 1, kind = "reply", sessionId = _id, requestId, ok = true, result }, Json);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var code = error switch
            {
                UiError ui => ui.Code,
                ProjectDataException data => data.Code.Contains("CONFLICT", StringComparison.Ordinal) ? "STALE_REVISION" : "STORAGE_ERROR",
                JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException => "INVALID_MESSAGE",
                IOException or UnauthorizedAccessException => "STORAGE_ERROR",
                _ => "OUTCOME_UNKNOWN"
            };
            return JsonSerializer.Serialize(new { v = 1, kind = "reply", sessionId = _id, requestId,
                ok = false, error = new { code, message = error.Message } }, Json);
        }
        finally { _gate.Release(); }
    }
}
