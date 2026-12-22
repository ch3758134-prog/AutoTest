using System.Text.Json;
using AutoTest.Specialists.Flash;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private NativeFlashProfileDocument? _flash;
    private string? _flashSha;
    private string? _flashToken;
    private bool _flashDirty;
    private sealed record FlashCreate(string Model);
    private sealed record FlashFields(string Token, string Model, uint AppRequest, uint AppResponse,
        uint BootRequest, uint BootResponse, int Kbps, uint Start, uint End, int BlockLength,
        string? BinBaseAddress);
    private sealed record FlashImport(string Token);

    private object FlashView()
    {
        if (_flash is null) return new { exists = false, token = (string?)null, profile = (object?)null };
        return new { exists = true, token = _flashToken, profile = (object)new {
            model = _flash.EcuModelCode, appRequest = _flash.AppRequestCanId,
            appResponse = _flash.AppResponseCanId, bootRequest = _flash.BootRequestCanId,
            bootResponse = _flash.BootResponseCanId, kbps = _flash.EcuCanKbps,
            start = _flash.FlashStart, end = _flash.FlashEndInclusive, blockLength = _flash.BlockLength,
            binBaseAddress = _flash.BinBaseAddress, revision = _flash.Revision,
            firmware = _flash.GetFirmwareDisplayLabel(), firmwareSha = _flash.FirmwareSha256,
            saved = _flashSha is not null } };
    }

    private async Task<object> FlashRequestAsync(Message msg, CancellationToken ct)
    {
        var scope = Parse<ProjectScope>(msg.Scope);
        var current = workspace.Current ?? throw new UiError("NOT_FOUND", "请先打开工程。");
        Require(scope.ProjectId == Id(current.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
        if (msg.Name is "workspace.flashOpen" or "workspace.flashDiscard")
        {
            Require(msg.Payload is null, "INVALID_MESSAGE", "烧录配置请求无效。");
            Require(msg.Name == "workspace.flashDiscard" || !_flashDirty, "STALE_REVISION", "请先保存或放弃烧录配置。");
            var loaded = await NativeFlashProfileStore.LoadAsync(current.RootDirectory, ct);
            _flash = loaded?.Profile; _flashSha = loaded?.ProfileSha256;
            _flashToken = loaded is null ? null : Guid.NewGuid().ToString("N");
            _flashDirty = false;
            return FlashView();
        }
        if (msg.Name == "workspace.flashDirty")
        {
            var edit = Parse<FlashImport>(msg.Payload);
            Require(_flash is not null && edit.Token == _flashToken, "STALE_REVISION", "烧录配置已重新载入。");
            _flashDirty = true;
            return new { dirty = true };
        }
        Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
            "INVALID_MESSAGE", "缺少操作身份。");
        var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload }, Json);
        if (_operations.TryGetValue(msg.OperationId!, out var prior))
        {
            Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
            return prior.Result;
        }
        Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
        if (msg.Name == "workspace.flashCreate")
        {
            var model = Parse<FlashCreate>(msg.Payload).Model.Trim().ToUpperInvariant();
            Require(await NativeFlashProfileStore.LoadAsync(current.RootDirectory, ct) is null,
                "STALE_REVISION", "工程已有烧录配置，请重新打开。");
            var draft = NativeFlashProfileDocument.CreateDraft(model);
            draft.ValidateDraft();
            _flash = draft; _flashSha = null; _flashToken = Guid.NewGuid().ToString("N");
            _flashDirty = true;
        }
        else if (msg.Name == "workspace.flashSave")
        {
            var edit = Parse<FlashFields>(msg.Payload);
            Require(_flash is not null && edit.Token == _flashToken, "STALE_REVISION", "烧录配置已重新载入。");
            var draft = _flash! with { EcuModelCode = edit.Model, AppRequestCanId = edit.AppRequest,
                AppResponseCanId = edit.AppResponse, BootRequestCanId = edit.BootRequest,
                BootResponseCanId = edit.BootResponse, EcuCanKbps = edit.Kbps, FlashStart = edit.Start,
                FlashEndInclusive = edit.End, BlockLength = edit.BlockLength, BinBaseAddress = edit.BinBaseAddress };
            var saved = await NativeFlashProfileStore.SaveDraftAsync(current.RootDirectory, draft, _flashSha, ct);
            _flash = saved.Profile; _flashSha = saved.ProfileSha256; _flashToken = Guid.NewGuid().ToString("N");
            _flashDirty = false;
        }
        else if (msg.Name == "workspace.flashFirmware")
        {
            var edit = Parse<FlashImport>(msg.Payload);
            Require(_flash is not null && _flashSha is not null && edit.Token == _flashToken && chooseFirmware is not null,
                "STALE_REVISION", "请先保存并重新确认烧录配置。");
            var loaded = await NativeFlashProfileStore.LoadAsync(current.RootDirectory, ct);
            Require(loaded?.ProfileSha256 == _flashSha, "STALE_REVISION", "烧录配置已被外部修改。");
            var file = await chooseFirmware!(ct);
            Require(file is not null, "NOT_FOUND", "已取消选择固件。");
            var imported = await NativeFlashProfileStore.ImportFirmwareAsync(current.RootDirectory, file!, _flash!.BinBaseAddress, ct);
            var draft = _flash with { FirmwareRelativePath = imported.RelativePath,
                FirmwareSha256 = imported.Sha256, FirmwareDisplayName = Path.GetFileName(file) };
            var saved = await NativeFlashProfileStore.SaveDraftAsync(current.RootDirectory, draft, _flashSha, ct);
            _flash = saved.Profile; _flashSha = saved.ProfileSha256; _flashToken = Guid.NewGuid().ToString("N");
        }
        else throw new UiError("NOT_ALLOWED", "未知烧录配置请求。");
        var result = FlashView();
        _operations.Add(msg.OperationId!, (fingerprint, result));
        return result;
    }
}
