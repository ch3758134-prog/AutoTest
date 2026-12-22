using System.Text.Json;
using AutoTest.Specialists.Uds.Workbench;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private UdsToolDocument? _uds, _udsOriginal;
    private string? _udsPath, _udsSha, _udsToken;
    private bool _udsDirty;
    private sealed record UdsToken(string Token);
    private sealed record UdsSave(string Token, UdsToolDocument Document, bool SaveAs);

    // Security access material must never be projected into the web renderer.
    // The native tool remains available for documents containing those services.
    private static void CheckWebUds(UdsToolDocument document)
    {
        var services = document?.Services ?? throw new UiError("INVALID_MESSAGE", "UDS 序列无效。");
        Require(services.Count <= 200, "INVALID_MESSAGE", "UDS 序列无效。");
        foreach (var service in services)
        {
            if (service is null) throw new UiError("INVALID_MESSAGE", "UDS 请求无效。");
            byte[] request, expected;
            try
            {
                request = UdsHex.Parse(service.RequestHex);
                expected = string.IsNullOrWhiteSpace(service.ExpectedHex) ? [] : UdsHex.Parse(service.ExpectedHex);
            }
            catch (FormatException) { throw new UiError("INVALID_MESSAGE", "UDS 请求或期望值必须是有效 HEX。"); }
            Require(request[0] != 0x27 && (expected.Length == 0 || expected[0] != 0x67),
                "NOT_ALLOWED", "包含安全访问材料的序列只能在原生工具中处理。");
        }
    }

    private object UdsView() => new { exists = _uds is not null, token = _udsToken,
        document = _uds, name = _udsPath is null ? null : Path.GetFileName(_udsPath),
        saved = _udsSha is not null, dirty = _udsDirty };

    private async Task<object> UdsRequestAsync(Message msg, CancellationToken ct)
    {
        Require(msg.Scope is null, "INVALID_MESSAGE", "UDS 请求范围无效。");
        if (msg.Name == "uds.describe")
        {
            Require(msg.Payload is null, "INVALID_MESSAGE", "UDS 请求参数无效。");
            return UdsView();
        }
        if (msg.Name is "uds.open" or "uds.new")
        {
            Require(msg.Payload is null && !_udsDirty, "STALE_REVISION", "请先保存或放弃当前 UDS 修改。");
            if (msg.Name == "uds.open")
            {
                Require(chooseUds is not null, "NOT_ALLOWED", "UDS 文件选择不可用。");
                var path = await chooseUds!(ct);
                Require(path is not null, "NOT_FOUND", "已取消选择 UDS 文件。");
                UdsToolDocumentSnapshot loaded;
                try { loaded = await UdsToolDocumentStore.LoadSnapshotAsync(path!, ct); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { throw new UiError("STORAGE_ERROR", "UDS 文件无法读取。"); }
                CheckWebUds(loaded.Document);
                _uds = _udsOriginal = loaded.Document; _udsPath = path; _udsSha = loaded.Sha256;
                _udsDirty = false;
            }
            else
            {
                _uds = new(1, new UdsToolProfile("新建诊断序列", "待填写", 0x7E0, 0x7E8, 1000, 5000),
                    [new UdsServiceDefinition("读取 VIN", "22 F1 90", "")]);
                _udsOriginal = null; _udsPath = _udsSha = null; _udsDirty = true;
            }
            _udsToken = Guid.NewGuid().ToString("N");
            return UdsView();
        }
        if (msg.Name == "uds.dirty" || msg.Name == "uds.discard")
        {
            var token = Parse<UdsToken>(msg.Payload);
            Require(_uds is not null && token.Token == _udsToken, "STALE_REVISION", "UDS 序列已重新载入。");
            if (msg.Name == "uds.dirty") _udsDirty = true;
            else
            {
                _uds = _udsOriginal; _udsDirty = false;
                _udsToken = _uds is null ? null : Guid.NewGuid().ToString("N");
            }
            return UdsView();
        }
        Require(msg.Name == "uds.save" && !string.IsNullOrWhiteSpace(msg.OperationId) &&
            msg.OperationId.Length <= 128, "NOT_ALLOWED", "未知 UDS 操作。");
        var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Payload }, Json);
        if (_operations.TryGetValue(msg.OperationId!, out var prior))
        {
            Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
            return prior.Result;
        }
        Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
        var edit = Parse<UdsSave>(msg.Payload);
        Require(_uds is not null && edit.Token == _udsToken, "STALE_REVISION", "UDS 序列已重新载入。");
        CheckWebUds(edit.Document);
        UdsToolDocumentStore.Validate(edit.Document);
        var creating = edit.SaveAs || _udsPath is null;
        var destination = _udsPath;
        if (creating)
        {
            Require(saveUds is not null, "NOT_ALLOWED", "UDS 保存位置选择不可用。");
            destination = await saveUds!(ct);
            Require(destination is not null, "NOT_FOUND", "已取消保存 UDS 文件。");
        }
        try
        {
            await UdsToolDocumentStore.SaveAsync(destination!, edit.Document, ct,
                creating ? null : _udsSha, requireNew: creating);
            var loaded = await UdsToolDocumentStore.LoadSnapshotAsync(destination!, ct);
            _uds = _udsOriginal = loaded.Document; _udsSha = loaded.Sha256; _udsPath = destination;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw new UiError("STORAGE_ERROR", "UDS 保存失败，目标可能已存在或被外部修改。请重新打开确认。"); }
        _udsDirty = false; _udsToken = Guid.NewGuid().ToString("N");
        var result = UdsView();
        _operations.Add(msg.OperationId!, (fingerprint, result));
        return result;
    }
}
