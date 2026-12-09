using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Channels;
using AutoTest.Contracts;
using AutoTest.Core;
using AutoTest.Desktop.Projects;
using AutoTest.Projects.Dbc;
using AutoTest.Projects.Project;
using AutoTest.Projects.Resources;
using AutoTest.Testing.Authoring;
using AutoTest.Testing.Runtime;
using AutoTest.Specialists.Wave;

namespace AutoTest.Desktop.Hardware;

/// <summary>
/// One independent CAN-to-DBC interpretation context. Each consumer can own
/// its own bindings and subscriptions while observing the SAME physical CAN
/// receive feed. No decoder opens a USB session or changes MCU state.
/// </summary>
public sealed class LiveDbcSignalService : ITestCausalSignalPort, IWaveSignalSource, IDisposable
{
    private sealed record Bound(TestTargetMapping Mapping, SignalRef Ref,
        DbcLiveSignalDecoder Decoder, string Definition);
    private sealed class Sink
    {
        public required TestTargetMapping Mapping;
        public required Channel<TestSignalResult> Channel;
        public long Dropped;
    }

    private readonly HardwareConnectionService _hardware;
    private readonly ProjectWorkspaceService _projects;
    private readonly object _gate = new();
    // Full typed pins distinguish same-name signals from different cases.
    private readonly Dictionary<TestTargetMapping, Bound> _bindings = new();
    private readonly Dictionary<TestTargetMapping, TestSignalResult> _latest = new();
    // Real observations from the same USB session and bound DBC, retained
    // briefly to include responses occurring while a real Write executes.
    private readonly Dictionary<TestTargetMapping, Queue<TestSignalResult>> _recent = new();
    private static readonly TimeSpan HistorySpan = TimeSpan.FromSeconds(8);
    private const int HistoryCapacityPerSignal = 1024;
    private readonly HashSet<Sink> _sinks = new();
    private bool _disposed;
    private long _generation;
    private string? _boundProjectManifest;
    private bool _boundToIndependentRun;
    public event Action<string, TestSignalResult>? SignalReceived;

    public LiveDbcSignalService(HardwareConnectionService hardware,
        ProjectWorkspaceService projects)
    {
        _hardware = hardware;
        _projects = projects;
        _hardware.FrameObserved += OnFrame;
        _hardware.ConnectionChanged += OnConnectionChanged;
        _projects.CurrentChanged += OnProjectChanged;
    }

    /// <summary>
    /// Create an independent decoder context for another business owner.
    /// TEST, waveform capture and specialist monitoring must never clear one
    /// another's bindings. All forks share the same raw hardware receive feed.
    /// Dispose the fork when its owning tool closes.
    /// </summary>
    public LiveDbcSignalService Fork()
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LiveDbcSignalService));
        }
        return new LiveDbcSignalService(_hardware, _projects);
    }

    private void OnConnectionChanged(long epoch)
    {
        lock (_gate)
        {
            _generation = epoch;
            _latest.Clear();
            _recent.Clear();
            foreach (var sink in _sinks) sink.Channel.Writer.TryComplete();
            _sinks.Clear();
        }
    }

    private void OnProjectChanged(object? sender, EventArgs e)
    {
        var current = _projects.Current;
        lock (_gate)
        {
            // A real station run has an immutable, independently selected ECU
            // project. Editing an unrelated document cannot invalidate its
            // active CAN observations or disturb its physical test scope.
            if (_boundToIndependentRun) return;
            // Autosaving an unrelated TEST, configuration or project file must
            // not tear down the shared, live CAN/DBC subscriptions.
            if (current is not null && _bindings.Count > 0 &&
                string.Equals(current.ManifestPath, _boundProjectManifest,
                    StringComparison.OrdinalIgnoreCase) &&
                _bindings.Values.All(bound => current.Definition.Assets.Any(asset =>
                    asset.Kind == ProjectWorkspaceService.DbcKind &&
                    asset.Id == bound.Ref.DbcAsset.Id &&
                    asset.Revision == bound.Ref.DbcAsset.Revision.Value &&
                    string.Equals(asset.Sha256, bound.Ref.DbcAsset.Fingerprint.Sha256,
                        StringComparison.OrdinalIgnoreCase))))
                return;
            _boundProjectManifest = null;
            _bindings.Clear();
            _latest.Clear();
            _recent.Clear();
            foreach (var sink in _sinks) sink.Channel.Writer.TryComplete();
            _sinks.Clear();
        }
    }

    public async Task BindAsync(IEnumerable<TestTargetMapping> mappings,
        CancellationToken ct = default, OpenProjectContext? runProject = null)
    {
        var project = runProject ?? _projects.Current ??
            throw new InvalidOperationException("请先加载工程。");
        var next = new Dictionary<TestTargetMapping, Bound>();
        var dbcs = new Dictionary<AssetId, (AssetEntry Asset, DbcDatabase Dbc)>();
        foreach (var mapping in mappings)
        {
            ct.ThrowIfCancellationRequested();
            if (mapping.Kind != TestTargetKind.Signal) continue;
            mapping.Validate();
            var asset = ProjectDbcDefinition.CurrentAsset(project);
            if (!dbcs.TryGetValue(asset.Id, out var entry))
            {
                var file = ProjectPathPolicy.Normalize(project.RootDirectory, asset.RelativePath);
                var bytes = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
                if (!asset.VerifyHash(bytes))
                    throw new ProjectDataException("MAPPING_DBC_CHANGED", asset.Name);
                entry = (asset, DbcSource.Load(bytes).Parse(asset.Name));
                dbcs.Add(asset.Id, entry);
            }
            var message = ProjectDbcDefinition.Message(entry.Dbc, mapping);
            var signal = ProjectDbcDefinition.Signal(message, mapping);
            var reference = new SignalRef(asset.ToReference(), mapping.Role,
                message.ArbitrationId, signal.Name, signal.Unit);
            var definition = signal.StartBit + "|" + signal.BitLength + "@" +
                (signal.Intel ? "1" : "0") + (signal.Signed ? "-" : "+") +
                " (" + signal.Factor.ToString("R", CultureInfo.InvariantCulture) +
                "," + signal.Offset.ToString("R", CultureInfo.InvariantCulture) + ")";
            if (!next.TryAdd(mapping, new Bound(mapping, reference,
                    new DbcLiveSignalDecoder(asset, entry.Dbc), definition)))
                throw new ProjectDataException("MAPPING_DUPLICATE", mapping.Name);
        }
        if (runProject is null &&
            _projects.Current?.ManifestPath != project.ManifestPath)
            throw new ProjectDataException("PROJECT_CHANGED", "工程已切换，放弃信号绑定。");
        lock (_gate)
        {
            _bindings.Clear();
            foreach (var item in next) _bindings.Add(item.Key, item.Value);
            _boundProjectManifest = project.ManifestPath;
            _boundToIndependentRun = runProject is not null;
            _latest.Clear();
            _recent.Clear();
            foreach (var sink in _sinks) sink.Channel.Writer.TryComplete();
            _sinks.Clear();
            _generation = 0;
        }
    }

    /// <summary>
    /// Release the production run's DBC observation lease at its real project
    /// boundary. Never leave a stale ECU-A decoder visible to a later engineer
    /// session editing ECU-B or a new DUT. The hardware CAN connection remains
    /// shared; only these run-scoped signal subscriptions are retired.
    /// </summary>
    public void ReleaseIndependentRun(OpenProjectContext project)
    {
        lock (_gate)
        {
            if (!_boundToIndependentRun ||
                !string.Equals(_boundProjectManifest, project.ManifestPath,
                    StringComparison.OrdinalIgnoreCase))
                return;
            _boundToIndependentRun = false;
            _boundProjectManifest = null;
            _bindings.Clear();
            _latest.Clear();
            _recent.Clear();
            foreach (var sink in _sinks) sink.Channel.Writer.TryComplete();
            _sinks.Clear();
        }
    }

    public SignalRef ResolveSignal(TestTargetMapping mapping)
    {
        lock (_gate)
        {
            if (!_bindings.TryGetValue(mapping, out var bound) ||
                bound.Mapping != mapping)
                throw new InvalidOperationException("DBC mapping is not bound to the active project.");
            return bound.Ref;
        }
    }

    private void OnFrame(CanObservation frame)
    {
        List<(string Name, TestSignalResult Value)> ready = [];
        lock (_gate)
        {
            if (_disposed) return;
            var epoch = _hardware.CurrentStationEpoch;
            if (epoch == 0) return;
            if (_generation != epoch)
            {
                _generation = epoch;
                _latest.Clear();
                _recent.Clear();
            }
            foreach (var item in _bindings)
            {
                var b = item.Value;
                if (b.Ref.Role != frame.Frame.Role || b.Ref.FrameId != frame.Frame.Id) continue;
                var observation = b.Decoder.Decode(b.Ref, frame);
                var state = frame.LostFrames > 0 ? TestSignalStatus.LostFrames :
                    observation.Value.HasValue && !observation.HasGap
                        ? TestSignalStatus.Valid : TestSignalStatus.DecodeError;
                var result = new TestSignalResult(state, observation, state.ToString())
                {
                    SourceFrame = frame.Frame,
                    DecoderDefinition = b.Definition
                };
                _latest[item.Key] = result;
                if (!_recent.TryGetValue(item.Key, out var previous))
                    _recent[item.Key] = previous = new Queue<TestSignalResult>();
                previous.Enqueue(result);
                var cutoff = frame.Time.Utc - HistorySpan;
                while (previous.Count > HistoryCapacityPerSignal ||
                    previous.Count > 0 && previous.Peek().Observation is { } oldest &&
                    oldest.Time.Utc < cutoff)
                    previous.Dequeue();
                ready.Add((b.Mapping.Name, result));
                foreach (var sink in _sinks)
                {
                    if (sink.Mapping != item.Key) continue;
                    if (sink.Dropped != 0)
                    {
                        var loss = new TestSignalResult(TestSignalStatus.LostFrames,
                            observation with { HasGap = true }, "Signal subscriber overflow");
                        if (sink.Channel.Writer.TryWrite(loss)) sink.Dropped = 0;
                    }
                    if (!sink.Channel.Writer.TryWrite(result)) sink.Dropped++;
                }
            }
        }
        foreach (var item in ready)
            try { SignalReceived?.Invoke(item.Name, item.Value); }
            catch { /* Monitoring UI must not interrupt the receive bridge. */ }
    }

    public TestSignalResult Latest(TestTargetMapping target, TimeSpan maxAge)
    {
        if (!_hardware.IsConnected)
            return new(TestSignalStatus.Disconnected, null, "Main controller disconnected");
        lock (_gate)
        {
            if (_generation != _hardware.CurrentStationEpoch)
                return new(TestSignalStatus.NoFrame, null, "No frame from the current physical connection");
            if (!_bindings.TryGetValue(target, out var b) || b.Mapping != target)
                return new(TestSignalStatus.DecodeError, null, "Unbound or changed DBC mapping");
            if (!_latest.TryGetValue(target, out var found))
                return new(TestSignalStatus.NoFrame, null, "No target frame observed");
            if (found.Observation is { } signal && DateTimeOffset.UtcNow - signal.Time.Utc > maxAge)
                return new(TestSignalStatus.Stale, signal, "CAN signal has not been refreshed");
            return found;
        }
    }

    public async Task<TestSignalResult> ReadAsync(TestTargetMapping target, TestReadMode mode,
        TimeSpan timeout, TimeSpan maxAge, CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero || maxAge < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        if (mode == TestReadMode.Latest) return Latest(target, maxAge);
        if (!_hardware.IsConnected)
            return new(TestSignalStatus.Disconnected, null, "Main controller disconnected");
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(timeout);
        try
        {
            await foreach (var sample in ObserveAsync(target, wait.Token).WithCancellation(wait.Token).ConfigureAwait(false))
                return sample;
            return new(TestSignalStatus.Disconnected, null, "Signal stream ended");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return !_hardware.IsConnected
                ? new(TestSignalStatus.Disconnected, null, "Main controller disconnected")
                : new(TestSignalStatus.Timeout, null, "No next signal frame within timeout");
        }
        throw new InvalidOperationException("Unreachable observation state");
    }

    public IAsyncEnumerable<TestSignalResult> ObserveAsync(
        TestTargetMapping target, CancellationToken ct) =>
        ObserveCoreAsync(target, null, ct);

    public IAsyncEnumerable<TestSignalResult> ObserveAfterAsync(
        TestTargetMapping target, DateTimeOffset actionStartedUtc, CancellationToken ct) =>
        ObserveCoreAsync(target, actionStartedUtc, ct);

    private async IAsyncEnumerable<TestSignalResult> ObserveCoreAsync(
        TestTargetMapping target, DateTimeOffset? fromUtc,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var sink = new Sink
        {
            Mapping = target,
            Channel = Channel.CreateBounded<TestSignalResult>(new BoundedChannelOptions(2048)
                { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait })
        };
        lock (_gate)
        {
            if (!_bindings.ContainsKey(target))
                throw new InvalidOperationException("DBC mapping unavailable or stale.");
            if (_disposed) throw new ObjectDisposedException(nameof(LiveDbcSignalService));
            // Atomically replay past real frames and subscribe to future frames.
            // There is no unobserved transition between these two operations.
            if (fromUtc is { } start && _recent.TryGetValue(target, out var previous))
            {
                var cutoff = DateTimeOffset.UtcNow - HistorySpan;
                foreach (var sample in previous)
                {
                    if (sample.Observation is { } observation &&
                        observation.Time.Utc >= start &&
                        observation.Time.Utc >= cutoff)
                        sink.Channel.Writer.TryWrite(sample);
                }
            }
            _sinks.Add(sink);
        }
        try
        {
            await foreach (var sample in sink.Channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return sample;
        }
        finally
        {
            lock (_gate) { _sinks.Remove(sink); sink.Channel.Writer.TryComplete(); }
        }
    }

    public ValueTask<WaveSignalSubscription> OpenAsync(SignalRef signal, CancellationToken ct)
    {
        TestTargetMapping mapping;
        lock (_gate)
        {
            mapping = _bindings.Values.FirstOrDefault(b => b.Ref == signal)?.Mapping
                ?? throw new WaveCaptureException("SIGNAL_SOURCE_UNAVAILABLE", "Signal not bound to a TEST mapping.");
        }
        var epoch = _hardware.CurrentStationEpoch;
        if (epoch == 0) throw new WaveCaptureException("DISCONNECTED", "Station is not connected.");
        var origin = TimePoint.FromHostArrival(DateTimeOffset.UtcNow, Stopwatch.GetTimestamp());
        return ValueTask.FromResult(new WaveSignalSubscription(origin, StreamWave(mapping, epoch, ct)));
    }

    private async IAsyncEnumerable<SignalObservation> StreamWave(TestTargetMapping mapping, long epoch,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var sample in ObserveAsync(mapping, ct).WithCancellation(ct).ConfigureAwait(false))
        {
            if (_hardware.CurrentStationEpoch != epoch)
                throw new WaveCaptureException("SESSION_CHANGED", "USB/CAN session changed during capture.");
            if (sample.Observation is { } observation) yield return observation;
        }
        if (_hardware.CurrentStationEpoch != epoch)
            throw new WaveCaptureException("SESSION_CHANGED", "USB/CAN session changed during capture.");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _recent.Clear();
            foreach (var sink in _sinks) sink.Channel.Writer.TryComplete();
            _sinks.Clear();
        }
        _hardware.FrameObserved -= OnFrame;
        _hardware.ConnectionChanged -= OnConnectionChanged;
        _projects.CurrentChanged -= OnProjectChanged;
    }
}
