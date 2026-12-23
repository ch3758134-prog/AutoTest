using System.Globalization;
using System.Text;
using System.Text.Json;
using AutoTest.Desktop.Testing;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed record RunStart(string Fingerprint, string Confirmation, string DutIdentity);
    private sealed record RunLookup(string RunId);
    private sealed class WebRun(string project, string asset, string document, string revision)
    {
        public readonly string Id = Guid.NewGuid().ToString("N");
        public readonly string Project = project, Asset = asset, Document = document, Revision = revision;
        public readonly CancellationTokenSource Cancellation = new();
        public readonly List<object> Steps = [];
        public string State = "starting";
        public string? Verdict, Error, Evidence, RecordFailure;
        public bool Truncated;
        public Task Completion = Task.CompletedTask;
    }
    private readonly object _runLock = new();
    private WebRun? _webRun;
    public bool HasActiveRealTest
    {
        get { lock (_runLock) return _webRun is { State: "starting" or "running" or "stopping" }; }
    }
    private object RunSnapshot(WebRun run)
    {
        lock (_runLock)
            return new { runId = run.Id, state = run.State, verdict = run.Verdict, error = run.Error,
                evidence = run.Evidence, recordFailure = run.RecordFailure, steps = run.Steps.ToArray(),
                truncated = run.Truncated };
    }
    // Native stop remains available even when the renderer has failed. It stops
    // only this workspace's explicitly started run and never starts an action.
    public void RequestRealTestStop()
    {
        lock (_runLock)
        {
            if (_webRun is not { State: "starting" or "running" } run) return;
            run.State = "stopping";
            run.Cancellation.Cancel();
            // ExecuteAsync links this token to this run's coordinator. Do not
            // stop a different owner if the station changed during preflight.
        }
    }
    public async Task StopAndWaitForRealTestAsync()
    {
        Task completion;
        lock (_runLock) completion = _webRun?.Completion ?? Task.CompletedTask;
        RequestRealTestStop();
        await completion;
    }
    private async Task ExecuteWebRunAsync(WebRun run, TestDocument document, RunStart start)
    {
        try
        {
            lock (_runLock) if (run.State == "starting") run.State = "running";
            var result = await realTest!.ExecuteAsync(document, start.Confirmation, start.DutIdentity,
                run.Cancellation.Token, onStep: fact =>
                {
                    lock (_runLock)
                    {
                        if (run.Steps.Count >= 1000) { run.Truncated = true; return; }
                        run.Steps.Add(new { stepId = Id(fact.Step.Value), fact.Type,
                            status = fact.Status.ToString(), fact.Expected, fact.Actual, fact.Detail,
                            fact.ExecutionPath, fact.At });
                    }
                });
            lock (_runLock)
            {
                run.Verdict = result.Verdict.ToString();
                run.Evidence = result.EvidencePath;
                run.RecordFailure = result.RecordFailureReason;
                run.State = "completed";
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lock (_runLock)
            {
                run.Error = error.Message;
                run.State = error is OperationCanceledException ? "cancelled" : "failed";
            }
        }
        finally { run.Cancellation.Dispose(); }
    }
    private Task<object> RealTestRequestAsync(Message msg, DocumentScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Require(role == "desktop", "NOT_ALLOWED", "此入口不能运行工程 TEST。");
        if (msg.Name == "test.runCurrent")
        {
            Require(msg.Payload is null, "INVALID_MESSAGE", "当前运行查询不能指定参数。");
            lock (_runLock)
            {
                var r = _webRun;
                return Task.FromResult<object>(new { run = r is not null && r.Project == scope.ProjectId &&
                    r.Asset == scope.AssetId && r.Document == scope.DocumentId ? RunSnapshot(r) : null });
            }
        }
        if (msg.Name == "test.runStatus")
        {
            var lookup = Parse<RunLookup>(msg.Payload);
            lock (_runLock)
            {
                Require(_webRun is { } r && r.Id == lookup.RunId && r.Project == scope.ProjectId &&
                    r.Asset == scope.AssetId && r.Document == scope.DocumentId,
                    "NOT_FOUND", "运行记录不属于当前文档。");
                return Task.FromResult(RunSnapshot(_webRun!));
            }
        }
        Require(realTest is not null && realTest.IsHardwareConnected, "NOT_ALLOWED", "请先明确连接真实工位。");
        Require(_documents.TryGetValue(scope.AssetId, out var entry) && entry.Flow is null &&
            scope.DocumentId == Id(entry.Edit.Current.Id.Value) &&
            msg.BaseRevision == entry.Revision.ToString(CultureInfo.InvariantCulture) &&
            entry.Saved == entry.Revision, "STALE_REVISION", "请先保存当前 TEST 修订。");
        var start = Parse<RunStart>(msg.Payload);
        var plan = realTest!.Prepare(entry!.Edit.Current);
        Require(start.DutIdentity is not null && plan.Diagnostics.IsEmpty && start.Fingerprint == plan.Fingerprint &&
            start.Confirmation == RealTestWorkbenchService.ExpectedApproval(plan),
            "NOT_ALLOWED", "计划或本次运行授权不匹配。");
        Require(!realTest.IsRunning, "NOT_ALLOWED", "工位已有测试正在运行。");
        lock (_runLock)
        {
            Require(!HasActiveRealTest, "NOT_ALLOWED", "已有 TEST 正在运行。");
            var run = new WebRun(scope.ProjectId, scope.AssetId, scope.DocumentId!, msg.BaseRevision!);
            _webRun = run;
            run.Completion = ExecuteWebRunAsync(run, entry.Edit.Current, start);
            return Task.FromResult(RunSnapshot(run));
        }
    }
    private bool TryHandlePriorityStop(string json, out string? reply)
    {
        reply = null;
        if (Encoding.UTF8.GetByteCount(json) > 262144) return false;
        Message? msg;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("name", out var name) ||
                name.ValueKind != JsonValueKind.String || name.GetString() != "test.runStop") return false;
            RejectDuplicateFields(doc.RootElement);
            msg = doc.RootElement.Deserialize<Message>(Json);
        }
        catch (Exception error) when (error is JsonException or UiError) { return false; }
        try
        {
            Require(msg is not null && msg.V == 1 && msg.Kind == "request" &&
                !string.IsNullOrWhiteSpace(msg.RequestId) && msg.RequestId.Length <= 128 &&
                _ready && msg.SessionId == _id && role == "desktop",
                "NOT_ALLOWED", "停止请求的会话无效。");
            var scope = Parse<DocumentScope>(msg!.Scope);
            var lookup = Parse<RunLookup>(msg.Payload);
            lock (_runLock)
            {
                Require(_webRun is { } r && r.Id == lookup.RunId && r.Project == scope.ProjectId &&
                    r.Asset == scope.AssetId && r.Document == scope.DocumentId,
                    "NOT_FOUND", "运行记录不属于当前文档。");
                RequestRealTestStop();
                reply = JsonSerializer.Serialize(new { v = 1, kind = "reply", sessionId = _id,
                    requestId = msg.RequestId, ok = true, result = new {
                        runId = _webRun!.Id, state = _webRun.State } }, Json);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            reply = JsonSerializer.Serialize(new { v = 1, kind = "reply", sessionId = _id,
                requestId = msg?.RequestId, ok = false, error = new {
                    code = error is UiError ui ? ui.Code : "INVALID_MESSAGE", message = error.Message } }, Json);
        }
        return true;
    }
}
