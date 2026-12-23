using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using AutoTest.Core;
using AutoTest.Contracts;
using AutoTest.Desktop.Projects;
using AutoTest.Desktop.Testing;
using AutoTest.Desktop.Hardware;
using AutoTest.Application.TestAuthoring;
using AutoTest.Projects.Project;
using AutoTest.Testing.Authoring;

namespace AutoTest.Application.WebUi;

// One instance per trusted page. The caller owns project authorization and
// creates a new session after navigation. No message accepts a filesystem path.
public sealed partial class WebUiSession(ProjectWorkspaceService workspace, string role, string buildId,
    Func<CancellationToken, Task<string?>>? chooseProject = null, Func<ICanFrameHub?>? canHub = null,
    Func<CancellationToken, Task<string?>>? chooseFolder = null,
    Func<CancellationToken, Task<string?>>? chooseDbc = null,
    Func<CancellationToken, Task<string?>>? chooseWave = null,
    Func<CancellationToken, Task<string?>>? chooseFirmware = null,
    Func<CancellationToken, Task<string?>>? chooseRecords = null,
    Func<CancellationToken, Task<string?>>? chooseArchive = null,
    Func<CancellationToken, Task<string?>>? chooseExport = null,
    Func<ProductionUiSnapshot>? productionSnapshot = null,
    Func<CancellationToken, Task<string?>>? chooseUds = null,
    Func<CancellationToken, Task<string?>>? saveUds = null,
    Func<LiveDbcSignalService>? createWaveSignals = null,
    RealTestWorkbenchService? realTest = null) : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 64
    };
    private string _id = Guid.NewGuid().ToString("N");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Entry> _documents = new(StringComparer.Ordinal);
    private sealed record StepDraft(string StepId, string Name, Dictionary<string, string> Properties);
    private readonly Dictionary<(string Asset, string Revision, string Step), StepDraft> _drafts = new();
    private string? _lastDocumentAsset;
    private void ClearProjectEditors()
    {
        _documents.Clear(); _drafts.Clear(); _lastDocumentAsset = null; _stepClipboard = null;
        _dbcDocuments.Clear(); _flash = null; _flashToken = null; _flashDirty = false;
        _keys = null; _keysToken = null; _keysDirty = false;
        if (_udsProject is not null)
        {
            _udsProject = null; _uds = _udsOriginal = null;
            _udsPath = _udsSha = _udsToken = null; _udsDirty = false;
        }
        _manualCan = null; _manualCanToken = null; _manualCanSha = null; _manualCanProject = null; _manualCanDirty = false;
        _viewDrafts.Clear(); _choices.Clear(); _choiceProjectHash = null;
    }

    // Retain domain edits and operation outcomes across a renderer replacement.
    // No action is replayed. The previous page loses its session identity.
    public async Task ReplacePageAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _ready = false;
            _id = Guid.NewGuid().ToString("N");
            _transfers.Clear();
            if (_monitor is { } monitor)
            {
                _monitor = null;
                monitor.Changed -= PublishCan;
                await monitor.DisposeAsync();
            }
        }
        finally { _gate.Release(); }
    }
    private sealed record StepClipboard(string ProjectId, ImmutableArray<StepNode> Trees,
        ImmutableArray<TestTargetMapping> Mappings);
    private StepClipboard? _stepClipboard;
    private readonly Dictionary<string, (string Fingerprint, object Result)> _operations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement?> _operationScopes = new(StringComparer.Ordinal);
    private const int SegmentBytes = 64 * 1024;
    private const int MaxTransferBytes = 8 * 1024 * 1024;
    private sealed record Transfer(byte[] Bytes, string Sha256, DateTimeOffset Created);
    private readonly Dictionary<string, Transfer> _transfers = new(StringComparer.Ordinal);
    private sealed record SegmentRead(string Token, string Sha256, int Offset);
    private sealed record OperationLookup(string OperationId);
    private void RememberOperation(Message msg, string fingerprint, object result)
    {
        _operations.Add(msg.OperationId!, (fingerprint, result));
        _operationScopes.Add(msg.OperationId!, msg.Scope?.Clone());
    }
    private void ClearOperations()
    {
        _operations.Clear();
        _operationScopes.Clear();
    }
    private readonly StepDescriptorCatalog _catalog = StepDescriptorCatalog.Builtins();
    private readonly TestAuthoringUseCases _authoring = new();
    private Dictionary<string, MappingChoice> _choices = new(StringComparer.Ordinal);
    private string? _choiceProjectHash;
    private bool _ready;
    private string? _grant;
    private CanMonitorProjection? _monitor;
    public event Action<string>? EventPublished;
    private void PublishCan(CanMonitorProjection.State snapshot)
    {
        var json = JsonSerializer.Serialize(new { v = 1, kind = "event", sessionId = _id,
            streamId = snapshot.StreamId, seq = snapshot.Seq, name = "can.snapshot",
            scope = new { topic = "can" }, payload = snapshot }, Json);
        EventPublished?.Invoke(json);
    }
    public async ValueTask DisposeAsync()
    {
        await StopAndWaitForRealTestAsync();
        await FinishWaveCaptureAsync();
        _transfers.Clear();
        if (_monitor is { } monitor)
        {
            _monitor = null;
            monitor.Changed -= PublishCan;
            await monitor.DisposeAsync();
        }
    }
    private sealed class Entry
    {
        public TestEditorSession? Session;
        public PublicFlowEditorSession? Flow;
        public StepEditTransaction Edit;
        public long Revision = 1;
        public long Saved = 1;
        public long RowIndexRevision;
        public Dictionary<StepId, StepNode>? RowIndex;
        public Entry(TestEditorSession session)
        {
            Session = session;
            Edit = new(session.Document);
        }
        public Entry(PublicFlowEditorSession flow)
        {
            Flow = flow;
            var projection = TestDocument.Create(flow.Document.Name);
            projection = projection with { Id = TestDocumentId.Create(flow.Document.FlowId),
                Phases = projection.Phases.SetItem(TestPhase.Test, flow.Document.Body),
                Mappings = flow.Document.Mappings };
            Edit = new(projection);
        }
    }
    public string SessionId => _id;
    public bool IsReady => _ready;
    public bool HasPendingOperation => _gate.CurrentCount == 0;
    public bool HasUnsavedChanges => HasActiveRealTest || _waveCapture is not null || _drafts.Count > 0 || _viewDrafts.Keys.Any(k => k.Kind == "dbc") || _documents.Values.Any(e => e.Revision != e.Saved) || _dbcDocuments.Values.Any(e => e.Session.Document.IsDirty) || _flashDirty || _udsDirty || _keysDirty || _manualCanDirty;

    // Only the native file picker or the isolated test controller may grant a
    // project. The returned token is scoped to this session and contains no path.
    public async Task<string> AuthorizeProjectAsync(string manifest, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Require(!HasUnsavedChanges, "STALE_REVISION", "请先保存或结束当前工作区操作。");
            await workspace.OpenAsync(manifest, ct);
            ClearProjectEditors();
            ClearOperations();
            return _grant = Guid.NewGuid().ToString("N");
        }
        finally { _gate.Release(); }
    }

    private sealed record Message(int V, string Kind, string RequestId, string? SessionId,
        string Name, JsonElement? Scope, JsonElement? Payload, string? BaseRevision, string? OperationId);
    private sealed record Hello(string BuildId, string Entry);
    private sealed record Open(string Handle);
    private sealed record NewProject(string Name);
    private sealed record ProjectScope(string ProjectId);
    private sealed record NewResource(string Name);
    private sealed record ImportDbc(bool Replace);
    private sealed record ViewTopic(string Topic);
    private sealed record ViewUnsubscribe(string StreamId);
    private sealed record CanPage(string StreamId, int Offset, string Query, string Mode = "aggregate");
    private sealed record DocumentScope(string ProjectId, string AssetId, string? DocumentId);
    private sealed record WaitEdit(string Action, string StepId, int DurationMs);
    private sealed record InsertWait(string Action, string Phase, int Index, int DurationMs);
    private sealed record InsertStep(string Action, string Key, string Phase, string? ParentId, string? Slot, int Index);
    private sealed record StepProperties(string Action, string StepId, string Name, Dictionary<string, string> Properties);
    private sealed record StepDelete(string Action, string StepId);
    private sealed record StepPlacement(string Action, string StepId, string Phase, string? ParentId, string? Slot, int Index);
    private sealed record StepRelative(string Action, string StepId, string TargetId, bool After);
    private sealed record StepSelection(string Action, string[] StepIds);
    private sealed record StepSelectionRelative(string Action, string[] StepIds, string TargetId, bool After);
    private sealed record StepSelectionMove(string Action, string[] StepIds, int Direction);
    private sealed record ClipboardPlace(string Action, string Phase, string? ParentId, string? Slot, int Index);
    private sealed record DocumentRows(string[] StepIds);
    private sealed record PlanSelection(string StepId);
    private sealed record MappingQuery(string Query, int Offset);
    private sealed record BindMapping(string Action, string StepId, string ChoiceId);
    private sealed record BindFlow(string Action, string StepId, string AssetId,
        Dictionary<string, string>? Inputs, Dictionary<string, string>? Outputs);
    private sealed record FlowParameterEdit(string Name, string Type, string Direction, bool Required, string? DefaultValue);
    private sealed record FlowParametersEdit(FlowParameterEdit[] Parameters);
    private static object ParameterView(PublicFlowParameter p) => new { p.Name, p.Type, p.Required,
        p.DefaultValue, direction = p.Direction.ToString() };
    private async Task<object> MappingListAsync(MappingQuery query, CancellationToken ct)
    {
        Require(query.Offset >= 0 && query.Query is not null && query.Query.Length <= 200,
            "INVALID_MESSAGE", "对象查询无效。");
        var current = workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。");
        var stamp = current.ManifestPath + "|" + current.ManifestSha256;
        if (_choiceProjectHash != stamp)
        {
            var loaded = await TestTargetCatalog.LoadAsync(workspace, ct);
            _choices = loaded.Where(c => c.Mapping.Name.Length <= 128)
                .ToDictionary(_ => Guid.NewGuid().ToString("D"), c => c, StringComparer.Ordinal);
            _choiceProjectHash = stamp;
        }
        var matches = _choices.Where(x => x.Value.Label.Contains(query.Query!.Trim(),
            StringComparison.OrdinalIgnoreCase)).ToArray();
        return new { total = matches.Length, items = matches.Skip(query.Offset).Take(100)
            .Select(x => new { choiceId = x.Key, x.Value.Label, kind = x.Value.Mapping.Kind.ToString() }).ToArray() };
    }
    private object Catalog() => new
    {
        actions = _catalog.EditingActions.Select(a => new { a.Key, a.StepType, a.Category, a.Title,
            a.Description, a.ContextualOnly, a.HiddenFromPalette }).ToArray(),
        types = _catalog.Enumerate().Select(d => new { d.Type, slots = d.RequiredSlots,
            parameters = d.Parameters.Select(p => new { p.Key, p.Label, kind = p.Kind.ToString(),
                p.DefaultValue, p.Required, p.Minimum, p.Maximum,
                choices = p.Choices.IsDefault ? Array.Empty<string>() : p.Choices.ToArray() }).ToArray() }).ToArray()
    };
    private static StepId StepIdentity(string value)
    {
        Require(StepId.TryParse(value, out var id) && id.Value != Guid.Empty, "INVALID_MESSAGE", "步骤身份无效。");
        return id;
    }
    private static StepId[] StepSelectionIdentities(string[]? values)
    {
        Require(values is { Length: > 0 and <= 200 } && values.Distinct().Count() == values.Length,
            "INVALID_MESSAGE", "请选择 1 至 200 个不同的步骤。");
        return values!.Select(StepIdentity).ToArray();
    }
    private static TestPhase Phase(string value)
    {
        Require(Enum.TryParse<TestPhase>(value, true, out var phase) && Enum.IsDefined(phase),
            "INVALID_MESSAGE", "步骤阶段无效。");
        return phase;
    }
    private static (StepId? Parent, string? Slot) Destination(Entry e, TestPhase phase,
        string? parentId, string? slot, string type)
    {
        Require(e.Flow is null || phase == TestPhase.Test, "NOT_ALLOWED", "公共流程只有一个步骤体。");
        if (parentId is null)
        {
            Require(slot is null && type != "Case", "INVALID_MESSAGE", "CASE 只能放在 SWITCH 内。");
            return (null, null);
        }
        var id = StepIdentity(parentId);
        var parent = TestDocument.WalkNodes(e.Edit.Current.Get(phase)).SingleOrDefault(n => n.Id == id);
        Require(parent is not null && slot is not null && parent.Slots.ContainsKey(slot),
            "INVALID_MESSAGE", "目标步骤分支不存在。");
        Require(parent!.Type == "Switch" && slot == "cases" ? type == "Case" : type != "Case",
            "INVALID_MESSAGE", "CASE 只能插入 SWITCH 的 cases 分支。");
        return (id, slot);
    }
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
    private static void RejectDuplicateFields(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in element.EnumerateObject())
            {
                Require(names.Add(field.Name), "INVALID_MESSAGE", "消息包含重复字段。");
                RejectDuplicateFields(field.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicateFields(item);
    }
    private object Segment(string token, Transfer transfer, int offset)
    {
        var count = Math.Min(SegmentBytes, transfer.Bytes.Length - offset);
        return new { transfer = new { token, sha256 = transfer.Sha256, total = transfer.Bytes.Length, offset,
            data = Convert.ToBase64String(transfer.Bytes, offset, count) } };
    }
    private string Reply(string requestId, object result)
    {
        string Serialize(object value) => JsonSerializer.Serialize(
            new { v = 1, kind = "reply", sessionId = _id, requestId, ok = true, result = value }, Json);
        var direct = Serialize(result);
        if (Encoding.UTF8.GetByteCount(direct) <= 262144) return direct;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result, Json);
        Require(bytes.Length <= MaxTransferBytes, "BUSY", "结果超过离线传输上限，请缩小查询范围。");
        foreach (var key in _transfers.Where(p => DateTimeOffset.UtcNow - p.Value.Created > TimeSpan.FromMinutes(2))
            .Select(p => p.Key).ToArray()) _transfers.Remove(key);
        Require(_transfers.Count < 4, "BUSY", "分段读取数量已达上限，请稍后重试。");
        var token = Guid.NewGuid().ToString("N");
        var transfer = new Transfer(bytes, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), DateTimeOffset.UtcNow);
        _transfers.Add(token, transfer);
        return Serialize(Segment(token, transfer, 0));
    }
    private static string Id(Guid id) => id.ToString("D");
    private static object Project(OpenProjectContext current) => new
    {
        projectId = Id(current.Definition.Id.Value),
        name = current.Definition.Name,
        assets = current.Definition.Assets.Where(a => a.Kind == ProjectWorkspaceService.TestProgramKind)
            .Select(a => new { assetId = Id(a.Id.Value), name = a.Name, revision = a.Revision }).ToArray(),
        resources = current.Definition.Assets.Select(a => new { assetId = Id(a.Id.Value),
            name = a.Name, revision = a.Revision, kind = a.Kind }).ToArray()
    };
    private static object Snapshot(Entry e)
    {
        // Large documents carry the structural index. Visible rows are read at
        // this revision separately, so scrolling and edits do not resend every property.
        var indexed = e.Edit.Current.Walk().Take(201).Count() > 200;
        object Node(StepNode n) => new
        {
            id = Id(n.Id.Value), n.Type, n.Name,
            properties = indexed ? ImmutableDictionary<string, string>.Empty : n.Properties,
            slots = n.Slots.ToDictionary(s => s.Key, s => s.Value.Select(Node).ToArray())
        };
        return new
        {
            documentId = Id(e.Edit.Current.Id.Value), name = e.Edit.Current.Name,
            kind = e.Flow is null ? "test" : "flow",
            parameters = e.Flow?.Document.Parameters.Select(ParameterView).ToArray() ?? [],
            revision = e.Revision.ToString(CultureInfo.InvariantCulture),
            dirty = e.Revision != e.Saved, canUndo = e.Edit.CanUndo, canRedo = e.Edit.CanRedo, indexed,
            phases = Enum.GetValues<TestPhase>().ToDictionary(
                p => p.ToString().ToLowerInvariant(), p => e.Edit.Current.Get(p).Select(Node).ToArray())
        };
    }

    public async Task<string> HandleAsync(string json, CancellationToken ct = default)
    {
        // STOP has its own short path. It must never wait behind a save,
        // import, large read, or another ordinary editor operation.
        if (TryHandlePriorityStop(json, out var stopReply)) return stopReply!;
        string? requestId = null;
        await _gate.WaitAsync(ct);
        try
        {
            Require(Encoding.UTF8.GetByteCount(json) <= 262144, "INVALID_MESSAGE", "消息超过大小限制。");
            using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
            RejectDuplicateFields(parsed.RootElement);
            var msg = parsed.RootElement.Deserialize<Message>(Json)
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
                result = new { sessionId = _id, role, buildId, catalog = role == "desktop" ? Catalog() : null, capabilities = role == "desktop"
                    ? new[] { "workspace.choose", "document.read", "test.apply", "document.save", "document.close" }
                    : role == "production" ? new[] { "production.describe", "records.read" } : Array.Empty<string>() };
            }
            else
            {
                Require(_ready && msg.SessionId == _id, "STALE_SESSION", "页面会话已失效。");
                Require(role == "desktop" || role == "production" &&
                    (msg.Name.StartsWith("records.", StringComparison.Ordinal) ||
                        msg.Name is "production.describe" or "operation.get" or "response.read"),
                    "NOT_ALLOWED", "此入口没有工程编辑权限。");
                if (msg.Name == "response.read")
                {
                    var segment = Parse<SegmentRead>(msg.Payload);
                    Require(msg.Scope is null && _transfers.TryGetValue(segment.Token, out var transfer) &&
                        transfer.Sha256 == segment.Sha256 && segment.Offset >= SegmentBytes &&
                        segment.Offset % SegmentBytes == 0 && segment.Offset < transfer.Bytes.Length &&
                        DateTimeOffset.UtcNow - transfer.Created <= TimeSpan.FromMinutes(2),
                        "STALE_REVISION", "分段结果已失效或偏移无效。");
                    var found = _transfers[segment.Token];
                    result = Segment(segment.Token, found, segment.Offset);
                    if (segment.Offset + SegmentBytes >= found.Bytes.Length) _transfers.Remove(segment.Token);
                }
                else if (msg.Name == "operation.get")
                {
                    var lookup = Parse<OperationLookup>(msg.Payload);
                    Require(!string.IsNullOrWhiteSpace(lookup.OperationId) && lookup.OperationId.Length <= 128,
                        "INVALID_MESSAGE", "操作身份无效。");
                    if (_operations.TryGetValue(lookup.OperationId, out var operation))
                    {
                        var original = _operationScopes[lookup.OperationId];
                        Require(original.HasValue == msg.Scope.HasValue &&
                            (!original.HasValue || JsonElement.DeepEquals(original.Value, msg.Scope!.Value)),
                            "NOT_ALLOWED", "操作作用域不匹配。");
                        if (original is { } scope)
                            Require(scope.TryGetProperty("projectId", out var projectId) &&
                                workspace.Current is { } current && projectId.GetString() == Id(current.Definition.Id.Value),
                                "STALE_REVISION", "操作所属工程已切换。");
                        result = new { status = "completed", result = operation.Result };
                    }
                    else result = new { status = "unknown" };
                }
                else if (msg.Name == "production.describe")
                {
                    Require(role == "production" && msg.Scope is null && msg.Payload is null &&
                        productionSnapshot is not null, "NOT_ALLOWED", "生产工位状态不可用。");
                    result = productionSnapshot!();
                }
                else if (msg.Name.StartsWith("records.", StringComparison.Ordinal))
                    result = await RecordsRequestAsync(msg, ct);
                else if (msg.Name == "workspace.describe")
                {
                    Require(msg.Scope is null && msg.Payload is null, "INVALID_MESSAGE", "工程请求无效。");
                    result = Project(workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。"));
                }
                else if (msg.Name == "workspace.resume")
                {
                    Require(msg.Scope is null && msg.Payload is null, "INVALID_MESSAGE", "恢复请求无效。");
                    result = new { project = workspace.Current is { } current ? Project(current) : null,
                        assetId = _lastDocumentAsset is { } last && _documents.ContainsKey(last) ? last : null };
                }
                else if (msg.Name is "workspace.create" or "workspace.createTest" or
                    "workspace.createFlow" or "workspace.importDbc" or "workspace.importWave")
                {
                    Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
                        "INVALID_MESSAGE", "缺少操作身份。");
                    var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload }, Json);
                    if (_operations.TryGetValue(msg.OperationId!, out var prior))
                    {
                        Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
                        return Reply(requestId, prior.Result);
                    }
                    Require(!HasUnsavedChanges, "STALE_REVISION", "请先保存当前用例。");
                    Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
                    if (msg.Name == "workspace.create")
                    {
                        Require(msg.Scope is null && chooseFolder is not null, "NOT_ALLOWED", "目录选择不可用。");
                        var create = Parse<NewProject>(msg.Payload);
                        var folder = await chooseFolder!(ct);
                        Require(folder is not null, "NOT_FOUND", "已取消选择目录。");
                        await workspace.CreateAsync(create.Name, folder!, ct);
                    ClearProjectEditors();
                    }
                    else
                    {
                        var scope = Parse<ProjectScope>(msg.Scope);
                        var current = workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。");
                        Require(scope.ProjectId == Id(current.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
                        if (msg.Name == "workspace.createTest")
                        {
                            var name = Parse<NewResource>(msg.Payload).Name;
                            var plan = current.Definition.Assets.Single(a => a.Kind == ProjectWorkspaceService.TestProjectKind);
                            await workspace.CreateAndAppendTestProgramAsync(plan.Id, plan.Revision, name, ct);
                        }
                        else if (msg.Name == "workspace.createFlow")
                            await workspace.CreatePublicFlowAsync(Parse<NewResource>(msg.Payload).Name, ct);
                        else if (msg.Name == "workspace.importWave")
                        {
                            Require(msg.Payload is null && chooseWave is not null, "NOT_ALLOWED", "波形文件选择不可用。");
                            var file = await chooseWave!(ct);
                            Require(file is not null, "NOT_FOUND", "已取消选择波形证据。");
                            await workspace.ImportWaveEvidenceAsync(file!, ct);
                        }
                        else
                        {
                            var replace = Parse<ImportDbc>(msg.Payload).Replace;
                            Require(chooseDbc is not null, "NOT_ALLOWED", "DBC 选择不可用。");
                            Require(replace || !current.Definition.Assets.Any(a => a.Kind == ProjectWorkspaceService.DbcKind),
                                "STALE_REVISION", "工程已有 DBC，请明确确认替换。");
                            var file = await chooseDbc!(ct);
                            Require(file is not null, "NOT_FOUND", "已取消选择 DBC。");
                            await workspace.ImportDbcAsync(file!, ct);
                        }
                        _choices.Clear(); _choiceProjectHash = null;
                    }
                    result = Project(workspace.Current!);
                    RememberOperation(msg, fingerprint, result);
                }
                else if (msg.Name == "workspace.choose")
                {
                    Require(msg.Scope is null && msg.Payload is null && chooseProject is not null,
                        "NOT_ALLOWED", "工程选择入口不可用。");
                    Require(!HasUnsavedChanges, "STALE_REVISION", "当前用例尚未保存，请先保存后切换工程。");
                    var path = await chooseProject!(ct);
                    Require(path is not null, "NOT_FOUND", "已取消选择工程。");
                    await workspace.OpenAsync(path!, ct);
                    ClearProjectEditors();
                    ClearOperations();
                    _grant = null;
                    result = Project(workspace.Current!);
                }
                else if (msg.Name.StartsWith("workspace.flash", StringComparison.Ordinal))
                    result = await FlashRequestAsync(msg, ct);
                else if (msg.Name.StartsWith("workspace.uds", StringComparison.Ordinal))
                    result = await ProjectUdsRequestAsync(msg, ct);
                else if (msg.Name.StartsWith("uds.", StringComparison.Ordinal))
                    result = await UdsRequestAsync(msg, ct);
                else if (msg.Name.StartsWith("workspace.waveCapture", StringComparison.Ordinal))
                    result = await WaveCaptureRequestAsync(msg, ct);
                else if (msg.Name.StartsWith("workspace.waveViews", StringComparison.Ordinal))
                    result = await WaveViewsRequestAsync(msg, ct);
                else if (msg.Name is "workspace.waveStandards" or "workspace.waveStandard")
                    result = WaveStandardsRequest(msg);
                else if (msg.Name.StartsWith("workspace.keys", StringComparison.Ordinal))
                    result = await KeyActionsRequestAsync(msg, ct);
                else if (msg.Name.StartsWith("workspace.manualCan", StringComparison.Ordinal))
                    result = await ManualCanRequestAsync(msg, ct);
                else if (msg.Name is "view.draftRead" or "view.draftWrite" or "view.draftClear")
                    result = HandleViewDraft(msg);
                else if (msg.Name == "view.subscribe")
                {
                    var topic = Parse<ViewTopic>(msg.Payload);
                    Require(msg.Scope is null && topic.Topic == "can", "NOT_ALLOWED", "不允许订阅此主题。");
                    if (_monitor is null)
                    {
                        _monitor = new CanMonitorProjection(canHub ?? (() => null));
                        _monitor.Changed += PublishCan;
                        _monitor.Start();
                    }
                    result = _monitor.Snapshot();
                }
                else if (msg.Name == "view.unsubscribe")
                {
                    var subscription = Parse<ViewUnsubscribe>(msg.Payload);
                    Require(msg.Scope is null && _monitor is not null && subscription.StreamId == _monitor.StreamId,
                        "STALE_SESSION", "订阅已失效。");
                    var monitor = _monitor!;
                    _monitor = null;
                    monitor.Changed -= PublishCan;
                    await monitor.DisposeAsync();
                    result = new { unsubscribed = true };
                }
                else if (msg.Name == "view.canPage")
                {
                    var page = Parse<CanPage>(msg.Payload);
                    Require(msg.Scope is null && _monitor is not null && page.StreamId == _monitor.StreamId,
                        "STALE_SESSION", "CAN 监视订阅已失效。");
                    Require(page.Offset >= 0 && page.Offset < 4096 &&
                        page.Offset % CanMonitorProjection.PageSize == 0 &&
                        page.Query is not null && page.Query.Length <= 64 && page.Mode is "aggregate" or "frames",
                        "INVALID_MESSAGE", "CAN 监视分页参数无效。");
                    result = _monitor!.SetPage(page.Offset, page.Query ?? throw new UiError("INVALID_MESSAGE", "筛选条件不能为空。"), page.Mode);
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
                    if (msg.Name.StartsWith("wave.", StringComparison.Ordinal))
                        result = await WaveRequestAsync(msg, scope, assetId, ct);
                    else if (msg.Name.StartsWith("dbc.", StringComparison.Ordinal))
                    {
                        result = await DbcRequestAsync(msg, scope, assetId, ct);
                    }
                    else if (msg.Name == "flow.describe")
                    {
                        var asset = current.Definition.Assets.SingleOrDefault(a =>
                            a.Id.Value == assetId && a.Kind == ProjectWorkspaceService.PublicFlowKind)
                            ?? throw new UiError("NOT_FOUND", "公共流程不存在。");
                        var flow = await workspace.OpenPublicFlowEditorAsync(asset.Id, ct);
                        result = new { name = flow.AssetName, revision = flow.AssetRevision,
                            parameters = flow.Document.Parameters.Select(ParameterView).ToArray() };
                    }
                    else if (msg.Name == "document.read")
                    {
                        if (!_documents.TryGetValue(scope.AssetId, out var existing))
                        {
                            var asset = current.Definition.Assets.SingleOrDefault(a => a.Id.Value == assetId)
                                ?? throw new UiError("NOT_FOUND", "资源不存在。");
                            if (asset.Kind == ProjectWorkspaceService.PublicFlowKind)
                                existing = new Entry(await workspace.OpenPublicFlowEditorAsync(asset.Id, ct));
                            else if (asset.Kind == ProjectWorkspaceService.TestProgramKind)
                                existing = new Entry(await workspace.OpenTestEditorAsync(asset.Id, ct));
                            else throw new UiError("NOT_ALLOWED", "此资源不支持步骤编辑。");
                            _documents.Add(scope.AssetId, existing);
                        }
                        _lastDocumentAsset = scope.AssetId;
                        result = Snapshot(existing);
                    }
                    else if (msg.Name is "draft.read" or "draft.write" or "draft.clear")
                    {
                        Require(_documents.TryGetValue(scope.AssetId, out var draftEntry) &&
                            scope.DocumentId == Id(draftEntry.Edit.Current.Id.Value) &&
                            msg.BaseRevision == draftEntry.Revision.ToString(CultureInfo.InvariantCulture),
                            "STALE_REVISION", "草稿所属文档或修订已变化。");
                        var stepId = msg.Name == "draft.write" ? Parse<StepDraft>(msg.Payload).StepId
                            : Parse<PlanSelection>(msg.Payload).StepId;
                        Require(Guid.TryParseExact(stepId, "D", out _) &&
                            draftEntry!.Edit.Current.Walk().Any(n => Id(n.Id.Value) == stepId),
                            "NOT_FOUND", "草稿步骤不存在。");
                        var key = (scope.AssetId, msg.BaseRevision!, stepId);
                        if (msg.Name == "draft.write")
                        {
                            var draft = Parse<StepDraft>(msg.Payload);
                            Require(draft.Name is not null && draft.Name.Length <= 200 && draft.Properties is not null &&
                                draft.Properties.Count <= 64 && draft.Properties.All(p => p.Key.Length <= 128 && p.Value is not null && p.Value.Length <= 4096),
                                "INVALID_MESSAGE", "草稿内容无效。");
                            Require(_drafts.ContainsKey(key) || _drafts.Count < 200, "BUSY", "临时草稿数量已达上限。");
                            _drafts[key] = draft;
                        }
                        else if (msg.Name == "draft.clear") _drafts.Remove(key);
                        result = new { draft = _drafts.GetValueOrDefault(key) };
                    }
                    else if (msg.Name == "mapping.list")
                    {
                        Require(_documents.ContainsKey(scope.AssetId), "NOT_FOUND", "文档尚未打开。");
                        result = await MappingListAsync(Parse<MappingQuery>(msg.Payload), ct);
                    }
                    else if (msg.Name == "document.rows")
                    {
                        Require(_documents.TryGetValue(scope.AssetId, out var rowEntry) &&
                            scope.DocumentId == Id(rowEntry.Edit.Current.Id.Value) &&
                            msg.BaseRevision == rowEntry.Revision.ToString(CultureInfo.InvariantCulture),
                            "STALE_REVISION", "文档行所属的修订已变化。");
                        var ids = StepSelectionIdentities(Parse<DocumentRows>(msg.Payload).StepIds).ToHashSet();
                        if (rowEntry!.RowIndexRevision != rowEntry.Revision)
                        {
                            rowEntry.RowIndex = rowEntry.Edit.Current.Walk().ToDictionary(n => n.Id);
                            rowEntry.RowIndexRevision = rowEntry.Revision;
                        }
                        Require(ids.All(rowEntry.RowIndex!.ContainsKey), "NOT_FOUND", "请求的步骤已不存在。");
                        var nodes = ids.Select(id => rowEntry.RowIndex![id]).ToArray();
                        result = new { revision = rowEntry.Revision.ToString(CultureInfo.InvariantCulture),
                            rows = nodes.Select(n => new { id = Id(n.Id.Value), properties = n.Properties }).ToArray() };
                    }
                    else if (msg.Name == "test.clipboardCopy")
                    {
                        Require(_documents.TryGetValue(scope.AssetId, out var sourceEntry) &&
                            scope.DocumentId == Id(sourceEntry.Edit.Current.Id.Value) &&
                            msg.BaseRevision == sourceEntry.Revision.ToString(CultureInfo.InvariantCulture),
                            "STALE_REVISION", "来源文档或修订已变化。");
                        var ids = StepSelectionIdentities(Parse<StepSelection>(msg.Payload).StepIds).ToHashSet();
                        var source = sourceEntry!.Edit.Current;
                        Require(source.Walk().Count(n => ids.Contains(n.Id)) == ids.Count,
                            "NOT_FOUND", "选中步骤不存在。");
                        IEnumerable<StepNode> SelectedRoots(IEnumerable<StepNode> nodes)
                        {
                            foreach (var node in nodes)
                            {
                                if (ids.Contains(node.Id)) { yield return node; continue; }
                                foreach (var child in SelectedRoots(node.Slots.Values.SelectMany(x => x))) yield return child;
                            }
                        }
                        var roots = Enum.GetValues<TestPhase>().SelectMany(p => SelectedRoots(source.Get(p))).ToImmutableArray();
                        var names = roots.SelectMany(n => TestDocument.WalkNodes([n]))
                            .SelectMany(n => new[] { n.Properties.GetValueOrDefault("target", ""), n.Properties.GetValueOrDefault("profile", "") })
                            .Where(n => !string.IsNullOrWhiteSpace(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        _stepClipboard = new(scope.ProjectId, roots, source.Mappings.Where(m => names.Contains(m.Name)).ToImmutableArray());
                        result = new { count = roots.Length };
                    }
                    else if (msg.Name is "test.runStart" or "test.runStatus" or "test.runCurrent")
                    {
                        var runFingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload, msg.BaseRevision }, Json);
                        if (msg.Name == "test.runStart")
                        {
                            Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
                                "INVALID_MESSAGE", "运行需要独立操作身份。");
                            if (_operations.TryGetValue(msg.OperationId!, out var prior))
                            {
                                Require(prior.Fingerprint == runFingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
                                return Reply(requestId, prior.Result);
                            }
                        }
                        result = await RealTestRequestAsync(msg, scope, ct);
                        if (msg.Name == "test.runStart") RememberOperation(msg, runFingerprint, result);
                    }
                    else if (msg.Name is "test.plan" or "debug.capabilities")
                    {
                        _documents.TryGetValue(scope.AssetId, out var planEntry);
                        Require((msg.Payload is null || msg.Name == "test.plan") && planEntry is not null &&
                            planEntry.Flow is null && scope.DocumentId == Id(planEntry.Edit.Current.Id.Value) &&
                            msg.BaseRevision == planEntry.Revision.ToString(CultureInfo.InvariantCulture),
                            "STALE_REVISION", "TEST 文档或修订已变化。");
                        var source = planEntry!.Edit.Current;
                        if (msg.Payload is not null)
                            source = TestRunStepScope.ForSingleStep(source, StepIdentity(Parse<PlanSelection>(msg.Payload).StepId));
                        // Use the same pinned-flow expansion and compiler as the real runner.
                        // This is a read-only preflight, with no station or device lease.
                        var expanded = PublicFlowRuntimeExpander.Expand(current, source);
                        var plan = _authoring.PrepareForExecution(expanded);
                        result = new { revision = planEntry.Revision.ToString(CultureInfo.InvariantCulture),
                            dirty = planEntry.Saved != planEntry.Revision,
                            fingerprint = plan.Diagnostics.IsEmpty ? plan.Fingerprint : null,
                            diagnostics = plan.Diagnostics.Take(200).ToArray(),
                            diagnosticCount = plan.Diagnostics.Length,
                            requiresPhysicalWrite = TestRunStepScope.RequiresPhysicalWrite(expanded),
                            canExecute = realTest?.IsHardwareConnected == true && plan.Diagnostics.IsEmpty &&
                                planEntry.Saved == planEntry.Revision && !HasActiveRealTest && msg.Payload is null,
                            reason = realTest is null ? "离线审查不授予设备或运行权限。" :
                                !realTest.IsHardwareConnected ? "请先明确连接真实工位。" :
                                planEntry.Saved != planEntry.Revision ? "请先保存 TEST。" : "运行需要输入本次计划授权文本。" };
                    }
                    else
                    {
                        // A completed close can be retried after its document
                        // has been removed. Check the original operation first.
                        var incomingFingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload, msg.BaseRevision }, Json);
                        if (msg.OperationId is not null && _operations.TryGetValue(msg.OperationId, out var completed))
                        {
                            Require(completed.Fingerprint == incomingFingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
                            return Reply(requestId, completed.Result);
                        }
                        Require(_documents.TryGetValue(scope.AssetId, out var entry), "NOT_FOUND", "文档尚未打开。");
                        var e = entry!;
                        Require(scope.DocumentId == Id(e.Edit.Current.Id.Value), "STALE_REVISION", "文档身份已变化。");
                        Require(msg.Name is "test.apply" or "document.save" or "document.close" or "document.discard" or "document.saveFlowParameters",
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
                                        Require(e.Flow is null || phase == TestPhase.Test,
                                            "NOT_ALLOWED", "公共流程只有一个步骤体。");
                                        e.Edit.Insert(phase, null, null, insert.Index,
                                            StepNode.Create("Wait", "固定等待").WithProperty("milliseconds",
                                                insert.DurationMs.ToString(CultureInfo.InvariantCulture)));
                                        break;
                                    case "insert":
                                        var add = Parse<InsertStep>(msg.Payload);
                                        var addPhase = Phase(add.Phase);
                                        var actionDefinition = _catalog.FindAction(add.Key);
                                        Require(actionDefinition is not null && !actionDefinition.HiddenFromPalette &&
                                            (!actionDefinition.ContextualOnly || actionDefinition.StepType == "Case"),
                                            "NOT_ALLOWED", "此操作不能从步骤面板创建。");
                                        var draft = _catalog.CreateNodeForAction(add.Key);
                                        var destination = Destination(e, addPhase, add.ParentId, add.Slot, draft.Type);
                                        e.Edit.Insert(addPhase, destination.Parent, destination.Slot, add.Index, draft);
                                        break;
                                    case "properties":
                                        var props = Parse<StepProperties>(msg.Payload);
                                        var propertyId = StepIdentity(props.StepId);
                                        var original = e.Edit.Current.Walk().SingleOrDefault(n => n.Id == propertyId);
                                        Require(original is not null && !string.IsNullOrWhiteSpace(props.Name) &&
                                            props.Name.Length <= 200 && props.Properties.Count <= 64 &&
                                            props.Properties.All(p => p.Value is not null && p.Value.Length <= 4096),
                                            "INVALID_MESSAGE", "步骤属性无效。");
                                        var descriptor = _catalog.Lookup(original!.Type);
                                        Require(descriptor is not null && props.Properties.Keys.All(k =>
                                            descriptor.Parameters.Any(p => p.Key == k)), "INVALID_MESSAGE", "未知步骤参数。");
                                        Require(original.Type != "CallPublicFlow" ||
                                            !props.Properties.Keys.Any(k => k is "flowAssetId" or "flowRevision" or "flowSha" or "flowInputs" or "flowOutputs"),
                                            "NOT_ALLOWED", "请通过公共流程选择器固定引用。");
                                        Require(descriptor!.Parameters.Where(p => p.Kind == StepParameterKind.Mapping)
                                            .All(p => !props.Properties.TryGetValue(p.Key, out var value) ||
                                                value == original.Properties.GetValueOrDefault(p.Key, "")),
                                            "NOT_ALLOWED", "请通过对象选择器更改资源绑定。");
                                        var updated = original with { Name = props.Name,
                                            Properties = original.Properties.SetItems(props.Properties) };
                                        var problems = _catalog.ValidateParameters(updated, updated.Name, allowIncompleteSteps: true);
                                        Require(problems.Length == 0, "INVALID_MESSAGE", string.Join("；", problems));
                                        e.Edit.ApplyProperties(propertyId, updated.Name, updated.Properties);
                                        break;
                                    case "bindFlow":
                                        var flowBind = Parse<BindFlow>(msg.Payload);
                                        var callId = StepIdentity(flowBind.StepId);
                                        var call = e.Edit.Current.Walk().SingleOrDefault(n => n.Id == callId);
                                        Require(call?.Type == "CallPublicFlow" &&
                                            Guid.TryParseExact(flowBind.AssetId, "D", out var flowId) &&
                                            flowId != Guid.Empty, "INVALID_MESSAGE", "公共流程调用无效。");
                                        var flowAsset = current.Definition.Assets.SingleOrDefault(a =>
                                            Id(a.Id.Value) == flowBind.AssetId && a.Kind == ProjectWorkspaceService.PublicFlowKind);
                                        Require(flowAsset is not null && (e.Flow is null || flowAsset.Id != e.Flow.AssetId),
                                            "NOT_ALLOWED", "公共流程不存在或引用自身。");
                                        var flowSession = await workspace.OpenPublicFlowEditorAsync(flowAsset!.Id, ct);
                                        var inputs = new Dictionary<string, string>(flowBind.Inputs ?? [], StringComparer.OrdinalIgnoreCase);
                                        var outputs = new Dictionary<string, string>(flowBind.Outputs ?? [], StringComparer.OrdinalIgnoreCase);
                                        PublicFlowParameters.ValidateCall(flowSession.Document, inputs, outputs);
                                        var callProperties = call!.Properties.SetItem("flowAssetId", flowBind.AssetId)
                                            .SetItem("flowRevision", flowSession.AssetRevision.ToString(CultureInfo.InvariantCulture))
                                            .SetItem("flowSha", flowSession.FileHash)
                                            .SetItem("flowInputs", JsonSerializer.Serialize(inputs))
                                            .SetItem("flowOutputs", JsonSerializer.Serialize(outputs));
                                        e.Edit.ReplaceWithMapping(callId, call with { Properties = callProperties }, null);
                                        break;
                                    case "bindMapping":
                                        var bind = Parse<BindMapping>(msg.Payload);
                                        var bindId = StepIdentity(bind.StepId);
                                        var bindNode = e.Edit.Current.Walk().SingleOrDefault(n => n.Id == bindId);
                                        Require(bindNode is not null && _choiceProjectHash ==
                                            current.ManifestPath + "|" + current.ManifestSha256 &&
                                            _choices.TryGetValue(bind.ChoiceId, out _), "STALE_REVISION", "对象选择已失效，请重新选择。");
                                        var choice = _choices[bind.ChoiceId].Mapping.ForCurrentProjectDbc();
                                        var parameter = _catalog.Lookup(bindNode!.Type)?.Parameters.FirstOrDefault(
                                            p => p.Kind == StepParameterKind.Mapping);
                                        Require(parameter is not null, "NOT_ALLOWED", "此步骤不支持对象绑定。");
                                        var compatible = bindNode.Type switch
                                        {
                                            "UdsRequest" => choice.Kind == TestTargetKind.UdsPreset,
                                            "Read" or "WaitUntil" or "AssertSignal" or "WaveStart" or "CanObserveStart" => choice.Kind == TestTargetKind.Signal,
                                            "WaveAnalyze" or "WaveCompare" or "WaveCheck" => choice.Kind == TestTargetKind.WaveProfile,
                                            "Write" => choice.Kind is TestTargetKind.CanMessage or TestTargetKind.Button or TestTargetKind.Ignition,
                                            "If" => choice.Kind == TestTargetKind.Signal,
                                            _ => false
                                        };
                                        Require(compatible, "INVALID_MESSAGE", "对象类型与步骤不匹配。");
                                        var boundProperties = bindNode.Properties.SetItem(parameter!.Key, choice.Name);
                                        if (bindNode.Type == "If") boundProperties = boundProperties.SetItem("sourceKind", "Signal");
                                        e.Edit.ReplaceWithMapping(bindId, bindNode with { Properties = boundProperties }, choice);
                                        break;
                                    case "delete":
                                        var remove = Parse<StepDelete>(msg.Payload);
                                        e.Edit.Delete(StepIdentity(remove.StepId));
                                        break;
                                    case "deleteSelection":
                                        e.Edit.DeleteMany(StepSelectionIdentities(Parse<StepSelection>(msg.Payload).StepIds));
                                        break;
                                    case "toggleBreakpoint":
                                        var breakId = StepIdentity(Parse<StepDelete>(msg.Payload).StepId);
                                        var breakNode = TestDocument.WalkNodes(e.Edit.Current.Get(TestPhase.Test))
                                            .SingleOrDefault(n => n.Id == breakId);
                                        Require(e.Flow is null && breakNode is not null, "NOT_ALLOWED", "断点只能设置在测试阶段的步骤上。");
                                        e.Edit.SetProperty(breakId, "editor.breakpoint",
                                            breakNode!.Properties.GetValueOrDefault("editor.breakpoint", "false") == "true" ? "false" : "true");
                                        break;
                                    case "copySelection":
                                        e.Edit.CopySelection(StepSelectionIdentities(Parse<StepSelection>(msg.Payload).StepIds));
                                        break;
                                    case "moveSelection":
                                        var moveSelection = Parse<StepSelectionMove>(msg.Payload);
                                        e.Edit.MoveSelection(StepSelectionIdentities(moveSelection.StepIds), moveSelection.Direction);
                                        break;
                                    case "moveSelectionRelative":
                                        var relativeSelection = Parse<StepSelectionRelative>(msg.Payload);
                                        e.Edit.MoveSelectionRelative(StepSelectionIdentities(relativeSelection.StepIds),
                                            StepIdentity(relativeSelection.TargetId), relativeSelection.After);
                                        break;
                                    case "pasteClipboard":
                                        var paste = Parse<ClipboardPlace>(msg.Payload);
                                        var clipboard = _stepClipboard;
                                        Require(clipboard is not null && clipboard.ProjectId == scope.ProjectId,
                                            "NOT_ALLOWED", "编辑会话没有当前工程的步骤副本。");
                                        var pastePhase = Phase(paste.Phase);
                                        foreach (var root in clipboard!.Trees)
                                            Destination(e, pastePhase, paste.ParentId, paste.Slot, root.Type);
                                        var pasteTarget = Destination(e, pastePhase, paste.ParentId, paste.Slot, clipboard.Trees[0].Type);
                                        e.Edit.PasteSnapshots(pastePhase, pasteTarget.Parent, pasteTarget.Slot, paste.Index,
                                            clipboard.Trees, clipboard.Mappings);
                                        break;
                                    case "copy":
                                    case "move":
                                        var place = Parse<StepPlacement>(msg.Payload);
                                        var placedId = StepIdentity(place.StepId);
                                        var placed = e.Edit.Current.Walk().SingleOrDefault(n => n.Id == placedId);
                                        Require(placed is not null, "NOT_FOUND", "步骤不存在。");
                                        var placePhase = Phase(place.Phase);
                                        var target = Destination(e, placePhase, place.ParentId, place.Slot, placed!.Type);
                                        if (action == "copy") e.Edit.Copy(placedId, placePhase, target.Parent, target.Slot, place.Index);
                                        else e.Edit.Move(placedId, placePhase, target.Parent, target.Slot, place.Index);
                                        break;
                                    case "moveRelative":
                                        var relative = Parse<StepRelative>(msg.Payload);
                                        e.Edit.MoveSelectionRelative([StepIdentity(relative.StepId)],
                                            StepIdentity(relative.TargetId), relative.After);
                                        break;
                                    case "undo":
                                    case "redo":
                                        var fields = msg.Payload!.Value;
                                        Require(fields.EnumerateObject().Count() == 1, "INVALID_MESSAGE", "操作字段无效。");
                                        if (action == "undo") e.Edit.Undo(); else e.Edit.Redo();
                                        break;
                                    default: throw new UiError("NOT_ALLOWED", "不支持的编辑操作。");
                                }
                                foreach (var key in _drafts.Keys.Where(k => k.Asset == scope.AssetId && k.Revision == msg.BaseRevision).ToArray()) _drafts.Remove(key);
                                e.Revision++;
                                result = Snapshot(e);
                            }
                            else if (msg.Name == "document.saveFlowParameters")
                            {
                                Require(e.Flow is not null && e.Saved == e.Revision, "STALE_REVISION",
                                    "请先保存公共流程步骤，再修改参数声明。");
                                var edit = Parse<FlowParametersEdit>(msg.Payload);
                                Require(edit.Parameters.Length <= 128, "INVALID_MESSAGE", "参数数量超出限制。");
                                var parameters = edit.Parameters.Select(p =>
                                {
                                    Require(Enum.TryParse<PublicFlowParameterDirection>(p.Direction, false, out var direction) &&
                                        Enum.IsDefined(direction), "INVALID_MESSAGE", "参数方向无效。");
                                    return new PublicFlowParameter(p.Name, p.Type, p.Required, p.DefaultValue, direction);
                                }).ToImmutableArray();
                                e.Flow = await workspace.SavePublicFlowEditorAsync(e.Flow!,
                                    e.Flow!.Document with { Parameters = parameters }, ct);
                                e.Revision++;
                                e.Saved = e.Revision;
                                result = Snapshot(e);
                            }
                            else if (msg.Name == "document.save")
                            {
                                Require(msg.Payload is null || msg.Payload.Value.ValueKind == JsonValueKind.Null,
                                    "INVALID_MESSAGE", "保存请求不能指定路径或参数。");
                                if (e.Flow is { } flow)
                                {
                                    var references = e.Edit.Current.Walk().Where(n => n.Type == "CallPublicFlow")
                                        .Select(n => new PublicFlowReference(
                                            Guid.Parse(n.Properties["flowAssetId"]),
                                            int.Parse(n.Properties["flowRevision"], CultureInfo.InvariantCulture),
                                            n.Properties["flowSha"]))
                                        .Distinct().ToImmutableArray();
                                    e.Flow = await workspace.SavePublicFlowEditorAsync(flow, flow.Document with
                                    {
                                        Body = e.Edit.Current.Get(TestPhase.Test), Mappings = e.Edit.Current.Mappings,
                                        References = references
                                    }, ct);
                                }
                                else e.Session = await workspace.SaveTestEditorAsync(e.Session!, e.Edit.Current, ct);
                                e.Saved = e.Revision;
                                result = Snapshot(e);
                            }
                            else
                            {
                                // Discard is a separate explicit operation. It only removes the
                                // in-memory editor and its drafts; it never writes the project.
                                Require(msg.Name == "document.discard" || e.Saved == e.Revision,
                                    "STALE_REVISION", "文档有未保存修改。");
                                _documents.Remove(scope.AssetId);
                                foreach (var key in _drafts.Keys.Where(k => k.Asset == scope.AssetId).ToArray()) _drafts.Remove(key);
                                if (_lastDocumentAsset == scope.AssetId) _lastDocumentAsset = null;
                                result = new { closed = true };
                            }
                            RememberOperation(msg, fingerprint, result);
                        }
                    }
                }
            }
            return Reply(requestId, result);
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
