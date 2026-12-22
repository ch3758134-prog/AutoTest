using System.Security.Cryptography;
using System.Text.Json;
using System.Globalization;
using AutoTest.Core;
using AutoTest.Desktop.Shell;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private ManualBenchCanDraftStore.Document? _manualCan;
    private string? _manualCanToken, _manualCanSha, _manualCanProject;
    private bool _manualCanDirty;
    private sealed record CanDraftToken(string Token);
    private sealed record CanDraftSave(string Token, ManualBenchCanDraftStore.Document Document);
    private sealed record CanMessageSearch(string Query, int Offset);
    private sealed record CanDraftPreview(ManualBenchCanDraftStore.DbcPin Pin, string Hex, string? Signal, double? Value);

    private static async Task<string?> CanDraftHashAsync(string root, CancellationToken ct)
    {
        var path = ProjectPathPolicy.Normalize(root, ".autotest/manual-can-rows.v1.json");
        if (!File.Exists(path)) return null;
        var bytes = await ProjectPathPolicy.ReadBoundedAsync(path, 262144, ct);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private object CanDraftView() => new { token = _manualCanToken, document = _manualCan,
        dirty = _manualCanDirty };

    private async Task<object> ManualCanRequestAsync(Message msg, CancellationToken ct)
    {
        var scope = Parse<ProjectScope>(msg.Scope);
        var current = workspace.Current ?? throw new UiError("NOT_FOUND", "请先打开工程。");
        Require(scope.ProjectId == Id(current.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
        if (msg.Name == "workspace.manualCanOpen")
        {
            if (msg.Payload is null && _manualCanDirty && _manualCan is not null && _manualCanProject == scope.ProjectId)
                return CanDraftView();
            Require(msg.Payload is null && !_manualCanDirty, "STALE_REVISION", "请先保存或放弃 CAN 配置。");
            var before = await CanDraftHashAsync(current.RootDirectory, ct);
            var doc = await ManualBenchCanDraftStore.LoadAsync(current.RootDirectory, ct) ?? new(1, []);
            var after = await CanDraftHashAsync(current.RootDirectory, ct);
            Require(before == after, "STALE_REVISION", "CAN 配置在读取时被外部修改。");
            _manualCan = doc; _manualCanSha = after; _manualCanProject = scope.ProjectId;
            _manualCanToken = Guid.NewGuid().ToString("N");
            return CanDraftView();
        }
        if (msg.Name == "workspace.manualCanMessages")
        {
            var query = Parse<CanMessageSearch>(msg.Payload);
            Require(query.Query is not null && query.Query.Length <= 200 && query.Offset >= 0,
                "INVALID_MESSAGE", "DBC 查询无效。");
            var asset = current.Definition.Assets.SingleOrDefault(a => a.Kind == ProjectWorkspaceService.DbcKind)
                ?? throw new UiError("NOT_FOUND", "工程没有 DBC。");
            var dbc = await workspace.OpenDbcEditorAsync(asset.Id, ct);
            var matches = dbc.Document.Model.Messages.Where(m =>
                m.Name.Contains(query.Query!, StringComparison.OrdinalIgnoreCase) ||
                m.ArbitrationId.ToString("X").Contains(query.Query!.Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                    StringComparison.OrdinalIgnoreCase)).ToArray();
            return new { total = matches.Length, items = matches.Skip(query.Offset).Take(100).Select(m => new {
                m.Name, hex = "0x" + m.ArbitrationId.ToString("X"), m.IsExtended, m.Dlc,
                pin = new ManualBenchCanDraftStore.DbcPin(asset.Id.Value, asset.Revision, dbc.FileReceipt.Sha256, m.Id)
            }).ToArray() };
        }
        if (msg.Name == "workspace.manualCanPreview")
        {
            var edit = Parse<CanDraftPreview>(msg.Payload);
            var asset = current.Definition.Assets.SingleOrDefault(a => a.Id.Value == edit.Pin.AssetId &&
                a.Kind == ProjectWorkspaceService.DbcKind && a.Revision == edit.Pin.Revision &&
                string.Equals(a.Sha256, edit.Pin.Sha256, StringComparison.OrdinalIgnoreCase))
                ?? throw new UiError("STALE_REVISION", "DBC 引用已失效，请重新选择。");
            var dbc = await workspace.OpenDbcEditorAsync(asset.Id, ct);
            var message = dbc.Document.Model.FindMessage(edit.Pin.MessageId);
            Require(edit.Hex is not null && edit.Hex.Length <= 64, "INVALID_MESSAGE", "CAN DATA 无效。");
            var bytes = DbcCanMessageEncoder.Encode(message, "HEX:" + edit.Hex);
            var editable = message.Signals.All(s => string.IsNullOrEmpty(s.Multiplexer));
            if (edit.Signal is not null)
            {
                Require(editable && edit.Value is double value && double.IsFinite(value),
                    "INVALID_MESSAGE", "信号不可编辑。");
                var signal = dbc.Document.Model.FindSignal(message.Id, edit.Signal);
                Require(edit.Value!.Value >= signal.Minimum && edit.Value.Value <= signal.Maximum,
                    "INVALID_MESSAGE", "物理值超出范围。");
                DbcSignalCodec.EncodePhysical(signal, edit.Value.Value, bytes);
            }
            return new { hex = Convert.ToHexString(bytes), editable,
                signals = editable ? message.Signals.Select(s => new { s.Name, s.Unit, s.Minimum, s.Maximum,
                    value = DbcSignalCodec.DecodePhysical(s, bytes) }).ToArray() : [] };
        }
        Require(_manualCan is not null && _manualCanProject == scope.ProjectId,
            "STALE_REVISION", "CAN 配置尚未打开或工程已切换。");
        if (msg.Name is "workspace.manualCanDirty" or "workspace.manualCanDiscard")
        {
            var token = Parse<CanDraftToken>(msg.Payload);
            Require(token.Token == _manualCanToken, "STALE_REVISION", "CAN 配置已重新载入。");
            _manualCanDirty = msg.Name == "workspace.manualCanDirty";
            if (!_manualCanDirty)
            {
                var before = await CanDraftHashAsync(current.RootDirectory, ct);
                var doc = await ManualBenchCanDraftStore.LoadAsync(current.RootDirectory, ct) ?? new(1, []);
                Require(before == await CanDraftHashAsync(current.RootDirectory, ct), "STALE_REVISION", "CAN 配置已变化。");
                _manualCan = doc; _manualCanSha = before; _manualCanToken = Guid.NewGuid().ToString("N");
            }
            return CanDraftView();
        }
        Require(msg.Name == "workspace.manualCanSave" && !string.IsNullOrWhiteSpace(msg.OperationId) &&
            msg.OperationId.Length <= 128, "NOT_ALLOWED", "未知 CAN 配置操作。");
        var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload }, Json);
        if (_operations.TryGetValue(msg.OperationId!, out var prior))
        {
            Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
            return prior.Result;
        }
        Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
        var save = Parse<CanDraftSave>(msg.Payload);
        var document = save.Document ?? throw new UiError("INVALID_MESSAGE", "CAN 配置为空。");
        Require(save.Token == _manualCanToken && await CanDraftHashAsync(current.RootDirectory, ct) == _manualCanSha,
            "STALE_REVISION", "CAN 配置已被外部修改，请重新打开。");
        ManualBenchCanDraftStore.Validate(document);
        var dbcDocuments = new Dictionary<Guid, DbcEditorSession>();
        foreach (var row in document.Rows.Where(r => r.Dbc is not null))
        {
            var pin = row.Dbc!;
            var asset = current.Definition.Assets.SingleOrDefault(a => a.Id.Value == pin.AssetId &&
                a.Kind == ProjectWorkspaceService.DbcKind && a.Revision == pin.Revision &&
                string.Equals(a.Sha256, pin.Sha256, StringComparison.OrdinalIgnoreCase))
                ?? throw new UiError("STALE_REVISION", "CAN 配置中的 DBC 引用已失效。");
            if (!dbcDocuments.TryGetValue(pin.AssetId, out var dbc))
                dbcDocuments.Add(pin.AssetId, dbc = await workspace.OpenDbcEditorAsync(asset.Id, ct));
            var message = dbc.Document.Model.FindMessage(pin.MessageId);
            var hex = row.IdHex.Trim();
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
            Require(uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id) &&
                id == message.ArbitrationId && row.Extended == message.IsExtended,
                "STALE_REVISION", "CAN 配置与固定 DBC 报文身份不一致。");
        }
        await ManualBenchCanDraftStore.SaveCheckedAsync(current.RootDirectory, document, _manualCanSha, ct);
        var expectedBytes = JsonSerializer.SerializeToUtf8Bytes(document,
            new JsonSerializerOptions { WriteIndented = true });
        var expectedSha = Convert.ToHexString(SHA256.HashData(expectedBytes));
        var actualSha = await CanDraftHashAsync(current.RootDirectory, ct);
        Require(string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase),
            "STALE_REVISION", "CAN 配置在保存后被外部修改，请重新打开确认。");
        _manualCan = await ManualBenchCanDraftStore.LoadAsync(current.RootDirectory, ct);
        _manualCanSha = actualSha;
        _manualCanDirty = false; _manualCanToken = Guid.NewGuid().ToString("N");
        var result = CanDraftView();
        RememberOperation(msg, fingerprint, result);
        return result;
    }
}
