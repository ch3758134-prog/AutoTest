using System.Globalization;
using System.Text.Json;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Dbc;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed class DbcEntry(DbcEditorSession session)
    {
        public DbcEditorSession Session = session;
        public long Revision = 1;
    }
    private readonly Dictionary<string, DbcEntry> _dbcDocuments = new(StringComparer.Ordinal);
    private sealed record DbcSearch(string Query, int Offset);
    private sealed record DbcMessageRequest(uint Id);
    private sealed record DbcPreview(uint Id, string Hex, string? Signal, double? Value);
    private sealed record DbcSignalEdit(uint Id, string Name, double Factor, double Offset, string? Alias, int StartBit, int BitLength, bool Intel, bool Signed, double Minimum, double Maximum, string Unit, string Receiver);
    private sealed record DbcMessageEdit(uint Id, string Name, int Dlc, string Transmitter, string? Alias);
    private sealed record DbcClose(bool Discard);

    private static object DbcSnapshot(DbcEntry e) => new
    {
        documentId = Id(e.Session.AssetId.Value), name = e.Session.AssetName,
        revision = e.Revision.ToString(CultureInfo.InvariantCulture),
        assetRevision = e.Session.AssetRevision, dirty = e.Session.Document.IsDirty,
        canEdit = e.Session.Document.CanEdit, canSave = e.Session.Document.CanSave,
        unsupported = e.Session.Document.UnsupportedDirectives
    };

    private async Task<object> DbcRequestAsync(Message msg, DocumentScope scope, Guid assetId, CancellationToken ct)
    {
        if (msg.Name == "dbc.open")
        {
            Require(msg.Payload is null && scope.DocumentId is null, "INVALID_MESSAGE", "DBC 打开请求无效。");
            if (!_dbcDocuments.TryGetValue(scope.AssetId, out var opened))
            {
                var current = workspace.Current!;
                var asset = current.Definition.Assets.SingleOrDefault(a => a.Id.Value == assetId &&
                    a.Kind == ProjectWorkspaceService.DbcKind) ?? throw new UiError("NOT_FOUND", "DBC 不存在。");
                opened = new DbcEntry(await workspace.OpenDbcEditorAsync(asset.Id, ct));
                _dbcDocuments.Add(scope.AssetId, opened);
            }
            return DbcSnapshot(opened);
        }
        var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload, msg.BaseRevision }, Json);
        if (msg.OperationId is not null && _operations.TryGetValue(msg.OperationId, out var completed))
        {
            Require(completed.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
            return completed.Result;
        }
        Require(_dbcDocuments.TryGetValue(scope.AssetId, out var found) &&
            scope.DocumentId == scope.AssetId, "NOT_FOUND", "DBC 文档尚未打开。");
        var e = found!;
        var doc = e.Session.Document;
        void ClearFormDraft() => _viewDrafts.Remove(("dbc", scope.AssetId + ":" + e.Revision.ToString(CultureInfo.InvariantCulture)));
        if (msg.Name == "dbc.search")
        {
            var search = Parse<DbcSearch>(msg.Payload);
            Require(search.Query is not null && search.Query.Length <= 200 && search.Offset >= 0,
                "INVALID_MESSAGE", "DBC 查询无效。");
            var q = search.Query!.Trim();
            var matches = doc.Model.Messages.Where(m => m.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                doc.DisplayNames.MessageAlias(m.Id).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                m.ArbitrationId.ToString("X", CultureInfo.InvariantCulture).Contains(q.Replace("0x", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase) ||
                m.Signals.Any(s => s.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    doc.DisplayNames.SignalAlias(m.Id, s.Name).Contains(q, StringComparison.OrdinalIgnoreCase))).ToArray();
            return new { total = matches.Length, items = matches.Skip(search.Offset).Take(100).Select(m => new
            { id = m.Id, name = m.Name, alias = doc.DisplayNames.MessageAlias(m.Id), hex = "0x" + m.ArbitrationId.ToString("X"),
                extended = m.IsExtended, dlc = m.Dlc, signalCount = m.Signals.Length }).ToArray() };
        }
        if (msg.Name == "dbc.message")
        {
            var id = Parse<DbcMessageRequest>(msg.Payload).Id;
            var m = doc.Model.FindMessage(id);
            return new { id = m.Id, name = m.Name, alias = doc.DisplayNames.ExplicitMessageAlias(m.Id),
                hex = "0x" + m.ArbitrationId.ToString("X"), extended = m.IsExtended, dlc = m.Dlc,
                transmitter = m.Transmitter, signals = m.Signals.Select(s => new
                { s.Name, s.StartBit, s.BitLength, s.Intel, s.Signed, s.Factor, s.Offset, s.Minimum, s.Maximum,
                    s.Unit, s.Receiver, s.Multiplexer, alias = doc.DisplayNames.ExplicitSignalAlias(m.Id, s.Name), displayName = doc.DisplayNames.SignalLabel(m, s) }).ToArray() };
        }
        if (msg.Name == "dbc.preview")
        {
            var preview = Parse<DbcPreview>(msg.Payload);
            var message = doc.Model.FindMessage(preview.Id);
            Require(preview.Hex is not null && preview.Hex.Length <= 64, "INVALID_MESSAGE", "CAN 数据长度无效。");
            var bytes = DbcCanMessageEncoder.Encode(message, "HEX:" + preview.Hex);
            var canEditSignals = message.Signals.All(s => string.IsNullOrEmpty(s.Multiplexer));
            if (preview.Signal is not null)
            {
                Require(canEditSignals && preview.Value is double value && double.IsFinite(value),
                    "INVALID_MESSAGE", "复用报文或信号值不支持此操作。");
                var signal = doc.Model.FindSignal(message.Id, preview.Signal);
                Require(preview.Value!.Value >= signal.Minimum && preview.Value.Value <= signal.Maximum,
                    "INVALID_MESSAGE", "物理值超出 DBC 范围。");
                DbcSignalCodec.EncodePhysical(signal, preview.Value.Value, bytes);
            }
            return new { hex = Convert.ToHexString(bytes), canEditSignals,
                signals = canEditSignals ? message.Signals.Select(s => new { name = s.Name,
                    value = DbcSignalCodec.DecodePhysical(s, bytes), s.Unit, s.Minimum, s.Maximum }).ToArray() : [] };
        }
        Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
            "INVALID_MESSAGE", "缺少操作身份。");
        Require(_operations.Count < 10000 && msg.BaseRevision == e.Revision.ToString(CultureInfo.InvariantCulture),
            "STALE_REVISION", "DBC 文档已变更，请重新读取。");
        switch (msg.Name)
        {
            case "dbc.updateSignal":
                var signal = Parse<DbcSignalEdit>(msg.Payload);
                Require(signal.Name is not null && signal.Name.Length <= 128 && (signal.Alias?.Length ?? 0) <= 200,
                    "INVALID_MESSAGE", "信号参数无效。");
                var signalName = signal.Name ?? throw new UiError("INVALID_MESSAGE", "信号名称无效。");
                var original = doc.Model.FindSignal(signal.Id, signalName);
                if (signal.Unit is null || signal.Unit.Length > 80 || signal.Unit.Any(c => char.IsControl(c) || c == '"') ||
                    signal.Receiver is null || signal.Receiver.Length > 256 ||
                    !System.Text.RegularExpressions.Regex.IsMatch(signal.Receiver, @"^\w+(?:\s*,\s*\w+)*$"))
                    throw new UiError("INVALID_MESSAGE", "信号单位或接收节点无效。");
                var updated = original with { Factor = signal.Factor, Offset = signal.Offset,
                    StartBit = signal.StartBit, BitLength = signal.BitLength, Intel = signal.Intel,
                    Signed = signal.Signed, Minimum = signal.Minimum, Maximum = signal.Maximum,
                    Unit = signal.Unit, Receiver = signal.Receiver };
                if (updated != original) doc.UpdateSignal(signal.Id, signalName, updated);
                doc.SetSignalAlias(signal.Id, signalName, signal.Alias);
                ClearFormDraft(); e.Revision++;
                break;
            case "dbc.updateMessage":
                var message = Parse<DbcMessageEdit>(msg.Payload);
                Require((message.Alias?.Length ?? 0) <= 200, "INVALID_MESSAGE", "别名过长。");
                var oldMessage = doc.Model.FindMessage(message.Id);
                if (message.Name is null || message.Transmitter is null ||
                    !System.Text.RegularExpressions.Regex.IsMatch(message.Name, @"^\w{1,128}$") ||
                    !System.Text.RegularExpressions.Regex.IsMatch(message.Transmitter, @"^\w{1,128}$"))
                    throw new UiError("INVALID_MESSAGE", "报文名称或发送节点无效。");
                var newMessage = oldMessage with { Name = message.Name, Dlc = message.Dlc, Transmitter = message.Transmitter };
                if (newMessage != oldMessage) doc.UpdateMessage(message.Id, newMessage);
                doc.SetMessageAlias(message.Id, message.Alias);
                ClearFormDraft(); e.Revision++;
                break;
            case "dbc.save":
                Require(msg.Payload is null, "INVALID_MESSAGE", "保存请求无效。");
                e.Session = await workspace.SaveDbcEditorAsync(e.Session, ct);
                ClearFormDraft(); e.Revision++;
                break;
            case "dbc.close":
                var close = Parse<DbcClose>(msg.Payload);
                Require(!doc.IsDirty || close.Discard, "STALE_REVISION", "DBC 有未保存修改。");
                ClearFormDraft(); _dbcDocuments.Remove(scope.AssetId);
                var closed = new { closed = true };
                RememberOperation(msg, fingerprint, closed);
                return closed;
            default: throw new UiError("NOT_ALLOWED", "未知 DBC 操作。");
        }
        var result = DbcSnapshot(e);
        RememberOperation(msg, fingerprint, result);
        return result;
    }
}
