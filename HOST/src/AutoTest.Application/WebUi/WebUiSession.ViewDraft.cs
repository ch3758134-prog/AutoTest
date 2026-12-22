using System.Text;
using System.Text.Json;
using AutoTest.Specialists.Uds.Workbench;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed record ViewDraftRequest(string Kind, string Token, JsonElement? Value);
    private sealed record UdsViewDraft(UdsToolDocument Document, string Tx, string Rx);
    private readonly Dictionary<(string Kind, string Token), JsonElement> _viewDrafts = new();

    // These values are presentation drafts only. They cannot save a resource,
    // authorize a device operation or modify the underlying domain document.
    private object HandleViewDraft(Message msg)
    {
        var request = Parse<ViewDraftRequest>(msg.Payload);
        var token = request.Kind switch
        {
            "uds" => _udsToken, "flash" => _flashToken, "keys" => _keysToken,
            "manual" => _manualCanToken, "dbc" => request.Token, _ => null
        };
        Require(token is not null && token == request.Token, "STALE_REVISION", "临时草稿所属版本已变化。");
        if (request.Kind == "uds") Require(msg.Scope is null, "NOT_ALLOWED", "UDS 草稿范围无效。");
        else if (request.Kind == "dbc")
        {
            var scope = Parse<DocumentScope>(msg.Scope);
            Require(workspace.Current is { } current && scope.ProjectId == Id(current.Definition.Id.Value) &&
                _dbcDocuments.TryGetValue(scope.AssetId, out var entry) && scope.DocumentId == scope.AssetId &&
                msg.BaseRevision == entry.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
                request.Token == scope.AssetId + ":" + msg.BaseRevision,
                "STALE_REVISION", "DBC 临时草稿所属修订已变化。");
        }
        else
        {
            var scope = Parse<ProjectScope>(msg.Scope);
            Require(workspace.Current is { } current && scope.ProjectId == Id(current.Definition.Id.Value),
                "STALE_REVISION", "临时草稿所属工程已切换。");
        }
        var key = (request.Kind, request.Token);
        if (msg.Name == "view.draftWrite")
        {
            Require(request.Value is { ValueKind: JsonValueKind.Object } value &&
                Encoding.UTF8.GetByteCount(value.GetRawText()) <= 131072, "INVALID_MESSAGE", "临时草稿过大或无效。");
            if (request.Kind == "uds")
            {
                var draft = request.Value!.Value.Deserialize<UdsViewDraft>(Json);
                Require(draft?.Document is not null && IsCanIdText(draft.Tx) && IsCanIdText(draft.Rx),
                    "INVALID_MESSAGE", "UDS 草稿无效。");
                CheckWebUds(draft!.Document); // Never retain security-access material in the web projection.
            }
            foreach (var old in _viewDrafts.Keys.Where(k => k.Kind == request.Kind && k.Token != request.Token).ToArray())
                _viewDrafts.Remove(old);
            _viewDrafts[key] = request.Value!.Value.Clone();
        }
        else
        {
            Require(request.Value is null, "INVALID_MESSAGE", "临时草稿请求参数无效。");
            if (msg.Name == "view.draftClear") _viewDrafts.Remove(key);
        }
        return new { value = _viewDrafts.TryGetValue(key, out var found) ? (JsonElement?)found : null };
    }

    private static bool IsCanIdText(string? value)
    {
        if (value is not { Length: > 0 and <= 10 }) return false;
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
        return hex.Length is > 0 and <= 8 && hex.All(Uri.IsHexDigit) && Convert.ToUInt32(hex, 16) <= 0x1fffffff;
    }
}
