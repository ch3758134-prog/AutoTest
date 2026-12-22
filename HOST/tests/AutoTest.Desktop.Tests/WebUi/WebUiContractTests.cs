using System.Text.Json;
using AutoTest.Application.WebUi;
using AutoTest.Desktop.Projects;
using AutoTest.Devices.Can;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Testing.Authoring;
using System.Collections.Immutable;
using Xunit;

namespace AutoTest.Desktop.Tests.WebUi;

public sealed class WebUiContractTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed class Fixture : IAsyncDisposable
    {
        public string Root { get; }
        public required string Manifest { get; init; }
        public required WebUiSession Session { get; init; }
        public required string SessionId { get; init; }
        public required string ProjectId { get; init; }
        public required string AssetId { get; init; }
        public required string DocumentId { get; init; }
        public string Revision { get; set; } = "1";
        public object Scope => new { projectId = ProjectId, assetId = AssetId, documentId = DocumentId };

        public static async Task<Fixture> CreateAsync(bool large = false)
        {
            var root = Directory.CreateTempSubdirectory("AutoTest-WebContract-").FullName;
            try
            {
                var workspace = new ProjectWorkspaceService();
                var project = await workspace.CreateAsync("合同工程", root);
                await workspace.CreateTestProgramAsync("用例");
                if (large)
                {
                    var asset = workspace.Current!.Definition.Assets.First(a => a.Kind == ProjectWorkspaceService.TestProgramKind);
                    var editor = await workspace.OpenTestEditorAsync(asset.Id);
                    var nodes = Enumerable.Range(0, 201).Select(i => StepNode.Create("Wait", "等待 " + i)
                        .WithProperty("milliseconds", (3000 + i).ToString())).ToImmutableArray();
                    await workspace.SaveTestEditorAsync(editor, editor.Document with
                    { Phases = editor.Document.Phases.SetItem(TestPhase.Test, nodes) });
                }
                var session = new WebUiSession(workspace, "desktop", "contract-build",
                    _ => Task.FromResult<string?>(project.ManifestPath));
                async Task<JsonElement> Send(object message)
                {
                    using var reply = JsonDocument.Parse(await session.HandleAsync(JsonSerializer.Serialize(message, Json)));
                    Assert.True(reply.RootElement.GetProperty("ok").GetBoolean(), reply.RootElement.ToString());
                    return reply.RootElement.GetProperty("result").Clone();
                }
                var hello = await Send(new { v = 1, kind = "request", requestId = "1", name = "ui.hello",
                    payload = new { buildId = "contract-build", entry = "desktop" } });
                var sid = hello.GetProperty("sessionId").GetString()!;
                var opened = await Send(new { v = 1, kind = "request", requestId = "2", sessionId = sid, name = "workspace.choose" });
                var pid = opened.GetProperty("projectId").GetString()!;
                var aid = opened.GetProperty("assets")[0].GetProperty("assetId").GetString()!;
                var document = await Send(new { v = 1, kind = "request", requestId = "3", sessionId = sid,
                    name = "document.read", scope = new { projectId = pid, assetId = aid } });
                return new Fixture(root) { Manifest = project.ManifestPath, Session = session, SessionId = sid,
                    ProjectId = pid, AssetId = aid, DocumentId = document.GetProperty("documentId").GetString()! };
            }
            catch { Directory.Delete(root, true); throw; }
        }
        private Fixture(string root) { Root = root; }
        public async Task<JsonElement> Send(string name, object? payload = null, object? scope = null,
            string? revision = null, string? operation = null, string? session = null)
        {
            using var reply = JsonDocument.Parse(await Session.HandleAsync(JsonSerializer.Serialize(new
            {
                v = 1, kind = "request", requestId = Guid.NewGuid().ToString(), sessionId = session ?? SessionId,
                name, payload, scope, baseRevision = revision, operationId = operation
            }, Json)));
            return reply.RootElement.Clone();
        }
        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            Directory.Delete(Root, true);
        }
    }
    private static string Error(JsonElement reply) => reply.GetProperty("error").GetProperty("code").GetString()!;
    private static JsonElement Result(JsonElement reply)
    {
        Assert.True(reply.GetProperty("ok").GetBoolean(), reply.ToString());
        return reply.GetProperty("result");
    }

    [Fact]
    public async Task PageReplacementRetainsDraftAndOperationButRevokesOldPage()
    {
        await using var f = await Fixture.CreateAsync();
        var inserted = Result(await f.Send("test.apply", new { action = "insert", key = "wait", phase = "test",
            parentId = (string?)null, slot = (string?)null, index = 0 }, f.Scope, "1", "insert"));
        var step = inserted.GetProperty("phases").GetProperty("test")[0].GetProperty("id").GetString()!;
        Result(await f.Send("draft.write", new { stepId = step, name = "未应用", properties = new { milliseconds = "4321" } }, f.Scope, "2"));
        Assert.Equal("STALE_REVISION", Error(await f.Send("draft.read", new { stepId = step }, f.Scope, "1")));
        await f.Session.ReplacePageAsync();
        Assert.Equal("STALE_SESSION", Error(await f.Send("draft.read", new { stepId = step }, f.Scope, "2")));
        using var hello = JsonDocument.Parse(await f.Session.HandleAsync(JsonSerializer.Serialize(new {
            v = 1, kind = "request", requestId = "new", name = "ui.hello", payload = new { buildId = "contract-build", entry = "desktop" }
        }, Json)));
        var sid = Result(hello.RootElement).GetProperty("sessionId").GetString()!;
        Assert.NotEqual(f.SessionId, sid);
        var resumed = Result(await f.Send("workspace.resume", session: sid));
        Assert.Equal(f.AssetId, resumed.GetProperty("assetId").GetString());
        var draft = Result(await f.Send("draft.read", new { stepId = step }, f.Scope, "2", session: sid));
        Assert.Equal("4321", draft.GetProperty("draft").GetProperty("properties").GetProperty("milliseconds").GetString());
        var outcome = Result(await f.Send("operation.get", new { operationId = "insert" }, f.Scope, session: sid));
        Assert.Equal("completed", outcome.GetProperty("status").GetString());
        Result(await f.Send("draft.clear", new { stepId = step }, f.Scope, "2", session: sid));
        Assert.Equal(JsonValueKind.Null, Result(await f.Send("draft.read", new { stepId = step }, f.Scope, "2", session: sid)).GetProperty("draft").ValueKind);
    }

    [Fact]
    public async Task LargeDocumentIndexesPropertiesAndRejectsStaleRowReads()
    {
        await using var f = await Fixture.CreateAsync(large: true);
        var doc = Result(await f.Send("document.read", scope: new { projectId = f.ProjectId, assetId = f.AssetId }));
        Assert.True(doc.GetProperty("indexed").GetBoolean());
        var first = doc.GetProperty("phases").GetProperty("test")[0];
        Assert.Empty(first.GetProperty("properties").EnumerateObject());
        var id = first.GetProperty("id").GetString();
        var rows = Result(await f.Send("document.rows", new { stepIds = new[] { id } }, f.Scope, "1"));
        Assert.Equal("3000", rows.GetProperty("rows")[0].GetProperty("properties").GetProperty("milliseconds").GetString());
        Assert.Equal("STALE_REVISION", Error(await f.Send("document.rows", new { stepIds = new[] { id } }, f.Scope, "2")));
        Assert.Equal("NOT_FOUND", Error(await f.Send("document.rows", new { stepIds = new[] { Guid.NewGuid().ToString("D") } }, f.Scope, "1")));
    }

    [Fact]
    public async Task RejectsStaleSessionInvalidDestinationAndDuplicateFields()
    {
        await using var f = await Fixture.CreateAsync();
        Assert.Equal("STALE_SESSION", Error(await f.Send("document.read", session: "old")));
        var duplicate = await f.Session.HandleAsync("{\"v\":1,\"v\":1,\"kind\":\"request\",\"requestId\":\"x\",\"name\":\"ui.hello\"}");
        using var parsed = JsonDocument.Parse(duplicate);
        Assert.Equal("INVALID_MESSAGE", Error(parsed.RootElement));
        var bad = await f.Send("test.apply", new { action = "insert", key = "case", phase = "test",
            parentId = (string?)null, slot = (string?)null, index = 0 }, f.Scope, "1", "invalid-case");
        Assert.Equal("INVALID_MESSAGE", Error(bad));
    }

    [Fact]
    public async Task OperationReplayIsIdempotentAndConflictingReuseIsRejected()
    {
        await using var f = await Fixture.CreateAsync();
        var insert = new { action = "insert", key = "wait", phase = "test", parentId = (string?)null, slot = (string?)null, index = 0 };
        var first = Result(await f.Send("test.apply", insert, f.Scope, "1", "one"));
        var repeat = Result(await f.Send("test.apply", insert, f.Scope, "1", "one"));
        Assert.Equal(first.ToString(), repeat.ToString());
        Assert.Single(first.GetProperty("phases").GetProperty("test").EnumerateArray());
        Assert.Equal("STALE_REVISION", Error(await f.Send("test.apply", new { action = "undo" }, f.Scope, "1", "one")));
        Assert.Equal("STALE_REVISION", Error(await f.Send("test.apply", new { action = "undo" }, f.Scope, "1", "two")));
        Assert.Equal("STALE_REVISION", Error(await f.Send("workspace.choose")));
    }

    [Fact]
    public async Task ExternalFileChangeDoesNotGetOverwritten()
    {
        await using var f = await Fixture.CreateAsync();
        var updated = Result(await f.Send("test.apply", new { action = "insert", key = "wait", phase = "test",
            parentId = (string?)null, slot = (string?)null, index = 0 }, f.Scope, "1", "insert"));
        var workspace = new ProjectWorkspaceService();
        var project = await workspace.OpenAsync(f.Manifest);
        var asset = project.Definition.Assets.Single(a => a.Id.Value.ToString("D") == f.AssetId);
        var path = Path.Combine(project.RootDirectory, asset.RelativePath);
        await File.AppendAllTextAsync(path, "\n");
        var before = await File.ReadAllBytesAsync(path);
        var save = await f.Send("document.save", scope: f.Scope, revision: updated.GetProperty("revision").GetString(), operation: "save");
        Assert.False(save.GetProperty("ok").GetBoolean());
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task ReadOnlyCanSubscriptionIsReleasedAndProductionCannotSubscribe()
    {
        using var hub = new CanFrameHub();
        await using var session = new WebUiSession(new ProjectWorkspaceService(), "desktop", "build", canHub: () => hub);
        async Task<JsonElement> Send(WebUiSession target, string name, object payload, string? id = null)
        {
            using var reply = JsonDocument.Parse(await target.HandleAsync(JsonSerializer.Serialize(new {
                v = 1, kind = "request", requestId = Guid.NewGuid().ToString(), name, payload, sessionId = id }, Json)));
            return reply.RootElement.Clone();
        }
        Result(await Send(session, "ui.hello", new { buildId = "build", entry = "desktop" }));
        var state = Result(await Send(session, "view.subscribe", new { topic = "can" }, session.SessionId));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (hub.SubscriberCount != 2) await Task.Delay(20, deadline.Token);
        Result(await Send(session, "view.unsubscribe", new { streamId = state.GetProperty("streamId").GetString() }, session.SessionId));
        Assert.Equal(0, hub.SubscriberCount);

        await using var production = new WebUiSession(new ProjectWorkspaceService(), "production", "build", canHub: () => hub);
        Result(await Send(production, "ui.hello", new { buildId = "build", entry = "production" }));
        Assert.Equal("NOT_ALLOWED", Error(await Send(production, "view.subscribe", new { topic = "can" }, production.SessionId)));
        Assert.Equal(0, hub.SubscriberCount);
    }

    [Fact]
    public async Task CanProjectionPagesAndFiltersDerivedReplayWithoutExposingAnUnboundedSnapshot()
    {
        using var hub = new CanFrameHub();
        await using var session = new WebUiSession(new ProjectWorkspaceService(), "desktop", "build", canHub: () => hub);
        async Task<JsonElement> Send(string name, object payload)
        {
            using var reply = JsonDocument.Parse(await session.HandleAsync(JsonSerializer.Serialize(new {
                v = 1, kind = "request", requestId = Guid.NewGuid().ToString(), name, payload,
                sessionId = name == "ui.hello" ? null : session.SessionId }, Json)));
            return reply.RootElement.Clone();
        }
        Result(await Send("ui.hello", new { buildId = "build", entry = "desktop" }));
        var initial = Result(await Send("view.subscribe", new { topic = "can" }));
        var streamId = initial.GetProperty("streamId").GetString();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (hub.SubscriberCount != 2) await Task.Delay(20, deadline.Token);
        // Derived replay observations exercise the projection only. No device or transmit port is used.
        for (uint id = 1; id <= 220; id++)
            hub.Publish(new CanObservation(CanFrame.Create(BusRole.DutCan, false, id, new byte[] { 1 }),
                TimePoint.FromReplay(DateTimeOffset.UtcNow, id), EvidenceQuality.Derived, 1, 0, EvidenceRef.New()));
        JsonElement page;
        do
        {
            await Task.Delay(20, deadline.Token);
            page = Result(await Send("view.canPage", new { streamId, offset = 100, query = "" }));
        } while (page.GetProperty("total").GetInt32() < 220);
        Assert.Equal(100, page.GetProperty("rows").GetArrayLength());
        Assert.Equal(100, page.GetProperty("offset").GetInt32());
        var filtered = Result(await Send("view.canPage", new { streamId, offset = 0, query = "0xDC" }));
        Assert.Equal(1, filtered.GetProperty("total").GetInt32());
        Assert.Equal("0xDC", filtered.GetProperty("rows")[0].GetProperty("id").GetString());
        Assert.Equal("INVALID_MESSAGE", Error(await Send("view.canPage", new { streamId, offset = 1, query = "" })));
        Result(await Send("view.unsubscribe", new { streamId }));
    }
}
