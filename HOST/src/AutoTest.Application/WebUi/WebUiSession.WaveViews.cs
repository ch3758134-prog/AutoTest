using System.Text.Json;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Project;
using AutoTest.Specialists.Wave;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed record WaveViewSave(string? Sha256, WaveViewStore.Document Document);
    private sealed record WaveViewBind(string AssetId);
    private sealed record WaveViewRender(WaveViewStore.View View, string[] AssetIds);

    private async Task<object> WaveViewsRequestAsync(Message msg, CancellationToken ct)
    {
        var scope = Parse<ProjectScope>(msg.Scope);
        var project = workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。");
        Require(scope.ProjectId == Id(project.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
        static WaveViewStore.SignalKey Key(WaveSeries series) => new(series.Signal.Role.ToString(),
            series.Signal.FrameId, series.Signal.SignalName, series.Signal.Unit);
        async Task<WaveSeries> Read(string id)
        {
            Require(Guid.TryParseExact(id, "D", out var asset) && id == Id(asset),
                "INVALID_MESSAGE", "波形资源身份无效。");
            var evidence = await ReadWaveEvidenceAsync(project, asset, ct);
            _ = await ProjectDbcSignalCompatibility.VerifyAsync(project, evidence.Actual.Signal, ct);
            return evidence.Actual;
        }
        if (msg.Name == "workspace.waveViewsOpen")
        {
            Require(msg.Payload is null, "INVALID_MESSAGE", "视图请求参数无效。");
            return await WaveViewStore.LoadAsync(project.RootDirectory, ct);
        }
        if (msg.Name == "workspace.waveViewsBind")
        {
            var request = Parse<WaveViewBind>(msg.Payload);
            var series = await Read(request.AssetId);
            return Key(series);
        }
        if (msg.Name == "workspace.waveViewsRender")
        {
            var request = Parse<WaveViewRender>(msg.Payload);
            WaveViewStore.Validate(new(1, [request.View]));
            Require(request.AssetIds is { Length: >= 1 and <= 12 } &&
                request.AssetIds.Distinct(StringComparer.Ordinal).Count() == request.AssetIds.Length,
                "INVALID_MESSAGE", "请选择不重复的 1～12 路已保存波形。");
            var sources = new List<(string Id, WaveSeries Series)>();
            foreach (var id in request.AssetIds) sources.Add((id, await Read(id)));
            Require(sources.Select(x => Key(x.Series)).Distinct().Count() == sources.Count,
                "INVALID_MESSAGE", "同一信号选择了多个来源，请明确选择其中一份。");
            var origin = sources.Min(x => x.Series.Origin.Utc);
            return new { originUtc = origin, channels = request.View.Channels.Select(channel =>
            {
                var source = sources.SingleOrDefault(x => Key(x.Series) == channel.Signal);
                if (source.Series is null)
                    return new { channel, assetId = (string?)null, quality = (WaveQualityDescription?)null,
                        points = Array.Empty<WaveChartPoint>() };
                var points = WaveChartAnalysis.FromSeries(source.Series);
                var offset = (source.Series.Origin.Utc - origin).TotalSeconds;
                var display = points.Length < 2 ? points : WaveChartAnalysis.InWindow(points,
                    points.Min(p => p.Seconds), points.Max(p => p.Seconds), 600);
                return new { channel, assetId = (string?)source.Id, quality = (WaveQualityDescription?)WaveTimeQuality.Describe(source.Series),
                    points = display.Select(p => new WaveChartPoint(p.Seconds + offset, p.Value)).ToArray() };
            }).ToArray() };
        }
        Require(msg.Name == "workspace.waveViewsSave" && !string.IsNullOrWhiteSpace(msg.OperationId) &&
            msg.OperationId.Length <= 128, "NOT_ALLOWED", "未知波形视图操作。");
        var fingerprint = JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload }, Json);
        if (_operations.TryGetValue(msg.OperationId!, out var prior))
        {
            Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
            return prior.Result;
        }
        Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
        var save = Parse<WaveViewSave>(msg.Payload);
        var result = await WaveViewStore.SaveAsync(project.RootDirectory, save.Document, save.Sha256, ct);
        RememberOperation(msg, fingerprint, result);
        return result;
    }
}
