using System.Text.Json;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.KeyActions;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private KeyActionCatalogSession? _keys;
    private string? _keysToken;
    private bool _keysDirty;
    private sealed record KeyToken(string Token);
    private sealed record KeySave(string Token, KeyActionCatalog Catalog);

    private object KeysView() => new { exists = _keys is not null, token = _keysToken,
        catalog = _keys?.Document, dirty = _keysDirty, revision = _keys?.AssetRevision,
        project = Project(workspace.Current!) };

    private async Task<object> KeyActionsRequestAsync(Message msg, CancellationToken ct)
    {
        var scope = Parse<ProjectScope>(msg.Scope);
        var current = workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。");
        Require(scope.ProjectId == Id(current.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
        if (msg.Name == "workspace.keysOpen")
        {
            if (msg.Payload is null && _keysDirty && _keys is not null) return KeysView();
            Require(msg.Payload is null && !_keysDirty, "STALE_REVISION", "请先保存或放弃按键配置。");
            _keys = current.Definition.Assets.Any(a => a.Kind == ProjectWorkspaceService.KeyActionsKind)
                ? await workspace.OpenKeyActionsAsync(ct) : null;
            _keysToken = _keys is null ? null : Guid.NewGuid().ToString("N");
            return KeysView();
        }
        if (msg.Name is "workspace.keysDirty" or "workspace.keysDiscard")
        {
            var token = Parse<KeyToken>(msg.Payload);
            Require(_keys is not null && token.Token == _keysToken, "STALE_REVISION", "按键配置已重新载入。");
            _keysDirty = msg.Name == "workspace.keysDirty";
            return KeysView();
        }
        Require(msg.Name is "workspace.keysCreate" or "workspace.keysSave" &&
            !string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
            "NOT_ALLOWED", "未知按键配置操作。");
        var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload }, Json);
        if (_operations.TryGetValue(msg.OperationId!, out var prior))
        {
            Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
            return prior.Result;
        }
        Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
        if (msg.Name == "workspace.keysCreate")
        {
            Require(msg.Payload is null && !_keysDirty &&
                !current.Definition.Assets.Any(a => a.Kind == ProjectWorkspaceService.KeyActionsKind),
                "STALE_REVISION", "工程已有按键动作库，请重新打开。");
            _keys = await workspace.CreateKeyActionsAsync(ct);
        }
        else
        {
            var edit = Parse<KeySave>(msg.Payload);
            Require(_keys is not null && edit.Token == _keysToken &&
                edit.Catalog.CatalogId == _keys.Document.CatalogId &&
                edit.Catalog.SchemaVersion == _keys.Document.SchemaVersion &&
                edit.Catalog.Controller == _keys.Document.Controller,
                "STALE_REVISION", "按键配置身份或控制器引用已变化。");
            _keys = await workspace.SaveKeyActionsAsync(_keys!, edit.Catalog, ct);
        }
        _keysToken = Guid.NewGuid().ToString("N"); _keysDirty = false;
        var result = KeysView();
        RememberOperation(msg, fingerprint, result);
        return result;
    }
}
