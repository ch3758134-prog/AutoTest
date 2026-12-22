using System.Text.Json;
using AutoTest.Contracts;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Wave;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed record WaveWindow(double Start, double End, int Points);
    private sealed record WavePromotion(string Name, double? Start, double? End);

    private async Task<object> WaveRequestAsync(Message msg, DocumentScope scope,
        Guid assetId, CancellationToken ct)
    {
        Require(scope.DocumentId is null, "INVALID_MESSAGE", "波形请求身份无效。");
        var current = workspace.Current!;
        var asset = current.Definition.Assets.SingleOrDefault(a =>
            a.Id.Value == assetId && a.Kind == ProjectWorkspaceService.WaveKind)
            ?? throw new UiError("NOT_FOUND", "波形证据不存在。");
        // Read the pinned original for every operation. A chart projection is
        // never used as a reference or as evidence for a verdict.
        var path = ProjectPathPolicy.Normalize(current.RootDirectory, asset.RelativePath);
        var bytes = await ProjectPathPolicy.ReadBoundedAsync(path, WaveEvidenceCodec.MaxEvidenceBytes, ct);
        Require(asset.VerifyHash(bytes), "STALE_REVISION", "波形文件与工程登记的 SHA 不一致。");
        var evidence = WaveEvidenceCodec.Read(bytes);
        Require(WaveEvidenceCodec.Verify(evidence), "STORAGE_ERROR", "波形证据校验失败。");
        var series = evidence.Actual;
        if (msg.Name == "wave.promote")
        {
            Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
                "INVALID_MESSAGE", "缺少操作身份。");
            var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload }, Json);
            if (_operations.TryGetValue(msg.OperationId!, out var prior))
            {
                Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
                return prior.Result;
            }
            Require(_operations.Count < 10000 && evidence.Kind == "Capture",
                "NOT_ALLOWED", "只能从已完成的采集证据建立标准。");
            var promotion = Parse<WavePromotion>(msg.Payload);
            Require(promotion.Start.HasValue == promotion.End.HasValue,
                "INVALID_MESSAGE", "请同时指定两个截取边界。");
            _ = await ProjectDbcSignalCompatibility.VerifyAsync(current, series.Signal, ct);
            if (promotion.Start is { } start && promotion.End is { } end)
                series = WaveCropAnalysis.ForStandard([series], start, end)[0];
            var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(current.RootDirectory));
            var standard = catalog.SaveStandard(promotion.Name, [series]);
            var result = new { name = standard.Name, channels = standard.Channels.Count };
            _operations.Add(msg.OperationId!, (fingerprint, result));
            return result;
        }
        Require(msg.Name == "wave.read", "NOT_ALLOWED", "未知波形请求。");
        var quality = WaveTimeQuality.Describe(series);
        var points = WaveChartAnalysis.FromSeries(series);
        var min = points.Length == 0 ? 0 : points.Min(p => p.Seconds);
        var max = points.Length == 0 ? 0 : points.Max(p => p.Seconds);
        var window = msg.Payload is null ? null : Parse<WaveWindow>(msg.Payload);
        var startTime = window?.Start ?? min;
        var endTime = window?.End ?? max;
        var limit = window?.Points ?? 1200;
        Require(limit is >= 8 and <= 4000 && double.IsFinite(startTime) && double.IsFinite(endTime)
            && (endTime > startTime || points.Length < 2), "INVALID_MESSAGE", "波形视口无效。");
        var display = points.Length < 2 ? points :
            WaveChartAnalysis.InWindow(points, startTime, endTime, limit);
        return new
        {
            name = asset.Name, revision = asset.Revision, kind = evidence.Kind,
            signal = series.Signal.SignalName, unit = series.Signal.Unit,
            canId = "0x" + series.Signal.FrameId.ToString("X"), source = series.Origin.Source.ToString(),
            quality, total = points.Length, start = min, end = max, points = display,
            suggestion = WaveCropAnalysis.Suggest([series], [])
        };
    }
}
