using System.Text.Json;
using AutoTest.Contracts;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Wave;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed record WaveWindow(double Start, double End, int Points);
    private sealed record WavePromotion(string Name, double? Start, double? End, string[]? AssetIds = null);
    private sealed record StandardSelection(string StandardId);
    private sealed record WavePreviewComparison(string StandardId, WaveComparisonConfig Config);
    private sealed record WaveInterval(double Start, double End, double MaximumGapSeconds);

    private object WaveStandardsRequest(Message msg)
    {
        var scope = Parse<ProjectScope>(msg.Scope);
        var current = workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。");
        Require(scope.ProjectId == Id(current.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
        var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(current.RootDirectory));
        var groups = catalog.ListStandards();
        if (msg.Name == "workspace.waveStandards")
        {
            Require(msg.Payload is null, "INVALID_MESSAGE", "标准查询参数无效。");
            return groups.Select(g => new { standardId = WaveReferenceCatalog.Identity(g), g.Name,
                channels = g.Channels.Select(c => new { signal = c.Signal.SignalName,
                    canId = "0x" + c.Signal.FrameId.ToString("X"), c.Signal.Unit }).ToArray() }).ToArray();
        }
        var selection = Parse<StandardSelection>(msg.Payload);
        Require(Guid.TryParseExact(selection.StandardId, "D", out var id), "INVALID_MESSAGE", "标准身份无效。");
        var group = groups.SingleOrDefault(g => WaveReferenceCatalog.Identity(g) == id)
            ?? throw new UiError("NOT_FOUND", "标准不存在。");
        var references = group.Channels.Select(c => (Entry: c, Series: catalog.Load(c.Reference).Series)).ToArray();
        var origin = references.Min(c => c.Series.Origin.Utc);
        return new { standardId = id, group.Name, channels = references.Select(c =>
        {
            var series = c.Series;
            var points = WaveChartAnalysis.FromSeries(series);
            var display = points.Length < 2 ? points : WaveChartAnalysis.InWindow(points,
                points.Min(p => p.Seconds), points.Max(p => p.Seconds), 1200);
            var offset = (series.Origin.Utc - origin).TotalSeconds;
            return new { signal = c.Entry.Signal.SignalName, canId = "0x" + c.Entry.Signal.FrameId.ToString("X"),
                c.Entry.Signal.Unit, quality = WaveTimeQuality.Describe(series),
                points = display.Select(p => new WaveChartPoint(p.Seconds + offset, p.Value)) };
        }).ToArray() };
    }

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
        var evidence = await ReadWaveEvidenceAsync(current, assetId, ct);
        var series = evidence.Actual;
        if (msg.Name == "wave.interval")
        {
            var range = Parse<WaveInterval>(msg.Payload);
            return WaveIntervalAnalysis.Calculate(series, range.Start, range.End, range.MaximumGapSeconds);
        }
        if (msg.Name == "wave.comparePreview")
        {
            Require(evidence.Kind == "Capture", "NOT_ALLOWED", "只能比较已记录的采集证据。");
            var request = Parse<WavePreviewComparison>(msg.Payload);
            Require(Guid.TryParseExact(request.StandardId, "D", out var id) && request.Config is not null,
                "INVALID_MESSAGE", "比较参数无效。");
            var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(current.RootDirectory));
            var group = catalog.ListStandards().SingleOrDefault(g => WaveReferenceCatalog.Identity(g) == id)
                ?? throw new UiError("NOT_FOUND", "标准不存在。");
            var channel = group.Channels.SingleOrDefault(c => c.Signal == series.Signal)
                ?? throw new UiError("NOT_ALLOWED", "标准中没有相同 DBC 修订和信号。");
            var reference = catalog.Load(channel.Reference).Series;
            var config = request.Config ?? throw new UiError("INVALID_MESSAGE", "比较参数无效。");
            Require(config.FixedTimeOffsetSeconds is not null &&
                config.MaximumSampleGapSeconds is > 0 &&
                config.InterpolationMode == WaveInterpolationMode.Linear &&
                config.MinimumPassRatio == 1 && config.MaximumOutOfToleranceSeconds == 0,
                "INVALID_MESSAGE", "固定时间轴比较必须明确采样间隔，所有有效原始点均须满足容差。");
            var comparison = WaveComparator.Compare(series, reference, config);
            return new { group.Name, verdict = comparison.Verdict.ToString(), comparison.Code,
                comparison.Reason, comparison.Coverage, comparison.PassRatio, comparison.ShiftSeconds,
                comparison.Rmse, comparison.MaximumAbsoluteError, comparison.OutsideToleranceSeconds };
        }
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
            var ids = promotion.AssetIds ?? [scope.AssetId];
            Require(ids.Length is >= 1 and <= 12 && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length
                && ids.Contains(scope.AssetId, StringComparer.Ordinal), "INVALID_MESSAGE", "请选择包含当前证据的 1～12 路波形。");
            var captures = new List<WaveSeries>();
            foreach (var item in ids)
            {
                Require(Guid.TryParseExact(item, "D", out var id) && item == Id(id),
                    "INVALID_MESSAGE", "波形身份无效。");
                var capture = id == assetId ? evidence : await ReadWaveEvidenceAsync(current, id, ct);
                Require(capture.Kind == "Capture", "NOT_ALLOWED", "只能使用已完成的采集证据。");
                _ = await ProjectDbcSignalCompatibility.VerifyAsync(current, capture.Actual.Signal, ct);
                captures.Add(capture.Actual);
            }
            if (captures.Count > 1)
            {
                Require(promotion.Start is null && promotion.End is null, "INVALID_MESSAGE",
                    "多路标准使用共同观测区间，请勿传入单路边界。");
                Require(captures.All(s => s.Samples.Length >= 2), "NOT_ALLOWED", "波形样本不足。");
                var origin = captures.Min(s => s.Origin.Utc);
                var begin = captures.Max(s => s.Samples[0].Sample.Time.Utc);
                var finish = captures.Min(s => s.Samples[^1].Sample.Time.Utc);
                Require(finish > begin, "NOT_ALLOWED", "所选波形没有共同观测区间。");
                captures = WaveCropAnalysis.ForStandard(captures, (begin - origin).TotalSeconds,
                    (finish - origin).TotalSeconds).ToList();
            }
            else if (promotion.Start is { } start && promotion.End is { } end)
                captures[0] = WaveCropAnalysis.ForStandard(captures, start, end)[0];
            var catalog = new WaveReferenceCatalog(ProjectWavePaths.References(current.RootDirectory));
            var standard = catalog.SaveStandard(promotion.Name, captures);
            var result = new { name = standard.Name, channels = standard.Channels.Count };
            RememberOperation(msg, fingerprint, result);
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

    private static async Task<WaveEvidenceDocument> ReadWaveEvidenceAsync(OpenProjectContext current,
        Guid assetId, CancellationToken ct)
    {
        var asset = current.Definition.Assets.SingleOrDefault(a =>
            a.Id.Value == assetId && a.Kind == ProjectWorkspaceService.WaveKind)
            ?? throw new UiError("NOT_FOUND", "波形证据不存在。");
        var path = ProjectPathPolicy.Normalize(current.RootDirectory, asset.RelativePath);
        var bytes = await ProjectPathPolicy.ReadBoundedAsync(path, WaveEvidenceCodec.MaxEvidenceBytes, ct);
        Require(asset.VerifyHash(bytes), "STALE_REVISION", "波形文件与工程登记的 SHA 不一致。");
        var evidence = WaveEvidenceCodec.Read(bytes);
        Require(WaveEvidenceCodec.Verify(evidence), "STORAGE_ERROR", "波形证据校验失败。");
        return evidence;
    }
}
