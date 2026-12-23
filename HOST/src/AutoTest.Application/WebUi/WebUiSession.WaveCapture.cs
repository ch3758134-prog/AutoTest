using AutoTest.Contracts;
using AutoTest.Desktop.Hardware;
using AutoTest.Desktop.Projects;
using AutoTest.Specialists.Wave;
using AutoTest.Testing.Authoring;

namespace AutoTest.Application.WebUi;

public sealed partial class WebUiSession
{
    private sealed record CaptureStart(string[] ChoiceIds, int DurationMs, int MaxSamples);
    private sealed class ToolCapture(LiveDbcSignalService signals, WaveCaptureService service, string root)
    {
        public LiveDbcSignalService Signals { get; } = signals;
        public WaveCaptureService Service { get; } = service;
        public string Root { get; } = root;
        public List<(WaveCaptureId Id, string Name)> Active { get; } = [];
        public List<Guid> Evidence { get; } = [];
        public List<string> Errors { get; } = [];
        public HashSet<Guid> Imported { get; } = [];
        public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;
        public int DurationMs { get; init; }
        public bool Stopped { get; set; }
    }
    private ToolCapture? _waveCapture;
    public bool HasActiveToolCapture => _waveCapture is { Stopped: false };
    public async Task PrepareToolCaptureForCloseAsync()
    {
        await _gate.WaitAsync();
        try { await FinishWaveCaptureAsync(); }
        finally { _gate.Release(); }
    }

    // The tool owns only its subscriptions. Ending a page never stops a TEST
    // capture, a CAN task, or the station. Host shutdown preserves partial evidence.
    private async Task FinishWaveCaptureAsync()
    {
        if (_waveCapture is not { Stopped: false } capture) return;
        capture.Stopped = true;
        foreach (var (id, name) in capture.Active)
        {
            try
            {
                var status = capture.Service.Status(id);
                if (status.Error is not null) capture.Errors.Add(name + "：" + status.Error);
                capture.Evidence.Add((await capture.Service.StopToolCaptureAsync(id, CancellationToken.None)).Evidence.Value);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            { capture.Errors.Add(name + "：" + e.Message); }
        }
        capture.Active.Clear();
        capture.Signals.Dispose();
    }
    private object WaveCaptureState()
    {
        if (_waveCapture is not { } c) return new { state = "idle", channels = Array.Empty<object>(), errors = Array.Empty<string>() };
        return new { state = c.Stopped ? "stopped" : "capturing", c.Started, c.DurationMs,
            limitReached = DateTimeOffset.UtcNow - c.Started >= TimeSpan.FromMilliseconds(c.DurationMs),
            channels = c.Active.Select(x =>
            {
                var status = c.Service.Status(x.Id);
                return new { name = x.Name, samples = status.Samples, status.Overflow, status.Gap, status.Ended, status.Error };
            }).ToArray(),
            evidence = c.Evidence, errors = c.Errors };
    }
    private async Task<object> WaveCaptureRequestAsync(Message msg, CancellationToken ct)
    {
        var scope = Parse<ProjectScope>(msg.Scope);
        var project = workspace.Current ?? throw new UiError("NOT_FOUND", "工程未打开。");
        Require(scope.ProjectId == Id(project.Definition.Id.Value), "STALE_REVISION", "工程已切换。");
        if (msg.Name == "workspace.waveCaptureState")
        {
            Require(msg.Payload is null, "INVALID_MESSAGE", "采集查询参数无效。");
            return WaveCaptureState();
        }
        if (msg.Name == "workspace.waveCaptureSignals")
        {
            var query = Parse<MappingQuery>(msg.Payload);
            _ = await MappingListAsync(query, ct);
            var matches = _choices.Where(x => x.Value.Mapping.Kind == TestTargetKind.Signal &&
                x.Value.Label.Contains(query.Query.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            return new { total = matches.Length, items = matches.Skip(query.Offset).Take(100)
                .Select(x => new { choiceId = x.Key, x.Value.Label }).ToArray() };
        }
        Require(!string.IsNullOrWhiteSpace(msg.OperationId) && msg.OperationId.Length <= 128,
            "INVALID_MESSAGE", "缺少采集操作身份。");
        var fingerprint = System.Text.Json.JsonSerializer.Serialize(new { msg.Name, msg.Scope, msg.Payload }, Json);
        if (_operations.TryGetValue(msg.OperationId!, out var prior))
        {
            Require(prior.Fingerprint == fingerprint, "STALE_REVISION", "操作身份已用于另一请求。");
            return prior.Result;
        }
        Require(_operations.Count < 10000, "BUSY", "会话操作数量已达上限。");
        if (msg.Name == "workspace.waveCaptureStart")
        {
            var request = Parse<CaptureStart>(msg.Payload);
            Require(_waveCapture is null && createWaveSignals is not null &&
                request.ChoiceIds is { Length: >= 1 and <= 12 } && request.ChoiceIds.Distinct().Count() == request.ChoiceIds.Length &&
                request.DurationMs is >= 1000 and <= 3600000 && request.MaxSamples is >= 2 and <= 200000 &&
                _choiceProjectHash == project.ManifestPath + "|" + project.ManifestSha256,
                "NOT_ALLOWED", "采集未配置、已有采集或工程已变化。");
            var mappings = request.ChoiceIds.Select(id =>
            {
                Require(_choices.TryGetValue(id, out var choice) && choice.Mapping.Kind == TestTargetKind.Signal,
                    "STALE_REVISION", "信号选择已失效。");
                return choice!.Mapping.ForCurrentProjectDbc();
            }).ToArray();
            var signals = createWaveSignals!();
            try { await signals.BindAsync(mappings, ct); }
            catch { signals.Dispose(); throw; }
            var root = ProjectWavePaths.Root(project.RootDirectory);
            var service = new WaveCaptureService(signals, new WaveEvidenceStore(ProjectWavePaths.Evidence(project.RootDirectory)),
                new WaveReferenceRepository(Path.Combine(ProjectWavePaths.References(project.RootDirectory), "assets")));
            var capture = new ToolCapture(signals, service, root) { DurationMs = request.DurationMs };
            _waveCapture = capture;
            try
            {
                foreach (var mapping in mappings)
                {
                    var signal = signals.ResolveSignal(mapping);
                    var id = await service.StartAsync(signal, new WaveCaptureConfig(TimeSpan.FromMilliseconds(request.DurationMs),
                        request.MaxSamples), CancellationToken.None);
                    capture.Active.Add((id, mapping.Name));
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                capture.Errors.Add("启动失败：" + e.Message);
                await FinishWaveCaptureAsync();
                if (capture.Evidence.Count == 0) _waveCapture = null;
                throw;
            }
        }
        else if (msg.Name == "workspace.waveCaptureStop")
        {
            Require(msg.Payload is null && _waveCapture is not null, "NOT_FOUND", "没有当前采集。");
            await FinishWaveCaptureAsync();
        }
        else if (msg.Name == "workspace.waveCaptureSave")
        {
            Require(msg.Payload is null && _waveCapture is { Stopped: true }, "NOT_ALLOWED", "请先结束采集。");
            var c = _waveCapture!;
            foreach (var id in c.Evidence.Where(id => !c.Imported.Contains(id)))
            {
                var file = Path.Combine(c.Root, "evidence", id.ToString("N") + ".wave.json");
                await workspace.ImportWaveEvidenceAsync(file, ct);
                c.Imported.Add(id);
            }
            _waveCapture = null;
        }
        else if (msg.Name == "workspace.waveCaptureDismiss")
        {
            Require(msg.Payload is null && _waveCapture is { Stopped: true }, "NOT_ALLOWED", "请先结束采集。");
            _waveCapture = null; // Immutable evidence remains in the project evidence directory.
        }
        else throw new UiError("NOT_ALLOWED", "未知波形采集操作。");
        var result = WaveCaptureState();
        RememberOperation(msg, fingerprint, result);
        return result;
    }
}
