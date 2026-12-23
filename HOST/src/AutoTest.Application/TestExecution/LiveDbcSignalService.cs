using System.Collections.Immutable;
using System.Diagnostics;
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

using AutoTest.Application.Production;
namespace AutoTest.Desktop.Hardware;

/// <summary>
/// One independent CAN-to-DBC interpretation context. Each consumer can own
/// its own bindings and subscriptions while observing the SAME physical CAN
/// receive feed. No decoder opens a USB session or changes MCU state.
/// </summary>
public sealed class LiveDbcSignalService : ITestSignalPort, ITestSignalObservationPort, IWaveSignalSource, IDisposable
{
    private sealed record Bound(TestTargetMapping Mapping, SignalRef Ref,
        DbcLiveSignalDecoder Decoder);
    private sealed class Sink
    {
        public required TestTargetMapping Mapping;
        public required Channel<TestSignalResult> Channel;
        public long Dropped;
        public bool HadLoss;
    }

    private readonly HardwareConnectionService _hardware;
    private readonly ProjectWorkspaceService _projects;
    private readonly object _gate = new();
    // Full typed pins distinguish same-name signals from different cases.
    private readonly Dictionary<TestTargetMapping, Bound> _bindings = new();
    private readonly Dictionary<TestTargetMapping, TestSignalResult> _latest = new();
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
            foreach (var sink in _sinks) sink.Channel.Writer.TryComplete();
            _sinks.Clear();
        }
    }

    private void OnProjectChanged(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            var current = _projects.Current;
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
                var bytes = await AutomaticTestResourceContract.ReadPinnedAsync(
                    project, asset, ct).ConfigureAwait(false);
                entry = (asset, DbcSource.Load(bytes).Parse(asset.Name));
                dbcs.Add(asset.Id, entry);
            }
            var message = ProjectDbcDefinition.Message(entry.Dbc, mapping);
            var signal = ProjectDbcDefinition.Signal(message, mapping);
            var reference = new SignalRef(asset.ToReference(), mapping.Role,
                message.ArbitrationId, signal.Name, signal.Unit);
            if (!next.TryAdd(mapping, new Bound(mapping, reference,
                    new DbcLiveSignalDecoder(asset, entry.Dbc))))
                throw new ProjectDataException("MAPPING_DUPLICATE", mapping.Name);
        }
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LiveDbcSignalService));
            // Loading pinned bytes is asynchronous. The same manifest can
            // acquire a different DBC revision while those bytes are read.
            // Do not install that old decoder after CurrentChanged has run.
            if (runProject is null &&
                EngineeringCanDecodeCatalog.Fingerprint(_projects.Current) !=
                EngineeringCanDecodeCatalog.Fingerprint(project))
                throw new ProjectDataException("PROJECT_CHANGED", "工程或 DBC 已变化，放弃信号绑定。");
            _bindings.Clear();
            foreach (var item in next) _bindings.Add(item.Key, item.Value);
            _boundProjectManifest = project.ManifestPath;
            _boundToIndependentRun = runProject is not null;
            _latest.Clear();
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
            }
            foreach (var item in _bindings)
            {
                var b = item.Value;
                // Standard and extended frames can share a numeric wire ID.
                // Traffic for the other format is unrelated to this signal;
                // it must not replace a valid sample with a decode error.
                if (b.Ref.Role != frame.Frame.Role || b.Ref.FrameId != frame.Frame.Id ||
                    b.Mapping.Extended != frame.Frame.ExtendedId) continue;
                var observation = b.Decoder.Decode(b.Ref, frame, b.Mapping.Extended);
                var state = frame.LostFrames > 0 ? TestSignalStatus.LostFrames :
                    observation.Value.HasValue && !observation.HasGap
                        ? TestSignalStatus.Valid : TestSignalStatus.DecodeError;
                var result = new TestSignalResult(state, observation, state.ToString());
                _latest[item.Key] = result;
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
                    if (!sink.Channel.Writer.TryWrite(result)) { sink.Dropped++; sink.HadLoss = true; }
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

    /// <summary>Register synchronously before returning the origin. This uses
    /// the same bounded decoder subscription as ordinary live reads.</summary>
    public ITestSignalObservation OpenObservation(TestTargetMapping target)
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(LiveDbcSignalService));
            var epoch = _hardware.CurrentStationEpoch;
            if (epoch <= 0 || !_hardware.IsConnected)
                throw new IOException("开始 CAN 观察需要当前真实连接。");
            if (!_bindings.TryGetValue(target, out var bound) || bound.Mapping != target)
                throw new InvalidOperationException("DBC 观察对象未绑定。");
            var sink = new Sink
            {
                Mapping = target,
                Channel = Channel.CreateBounded<TestSignalResult>(new BoundedChannelOptions(1024)
                    { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait })
            };
            var origin = DateTimeOffset.UtcNow;
            _sinks.Add(sink);
            return new Observation(this, sink, epoch, origin);
        }
    }

    private sealed class Observation(LiveDbcSignalService owner, Sink sink, long epoch,
        DateTimeOffset origin) : ITestSignalObservation
    {
        private readonly SemaphoreSlim _reader = new(1, 1);
        private readonly List<TestSignalResult> _received = [];
        private bool _ended;
        private int _disposed;
        public TestTargetMapping Target => sink.Mapping;

        private async ValueTask<TestSignalResult> AtAsync(int index, CancellationToken ct)
        {
            await _reader.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _disposed) != 0 || owner._hardware.CurrentStationEpoch != epoch)
                    return new(TestSignalStatus.Disconnected, null, "观察所属的 USB 会话已结束。");
                lock (owner._gate)
                {
                    if (!owner._sinks.Contains(sink))
                        return new(TestSignalStatus.Disconnected, null, "观察绑定已失效。");
                    if (sink.HadLoss)
                        return new(TestSignalStatus.LostFrames, null, "观察期间 CAN 队列溢出。");
                }
                if (index < _received.Count) return _received[index];
                if (_ended || _received.Count >= 1024)
                    return new(TestSignalStatus.LostFrames, null, "本次观察缓冲达到上限。");
                while (true)
                {
                    TestSignalResult sample;
                    try { sample = await sink.Channel.Reader.ReadAsync(ct).ConfigureAwait(false); }
                    catch (ChannelClosedException)
                    { return new(TestSignalStatus.Disconnected, null, "观察来源已关闭。"); }
                    if (owner._hardware.CurrentStationEpoch != epoch)
                        return new(TestSignalStatus.Disconnected, null, "观察所属的 USB 会话已改变。");
                    lock (owner._gate)
                    {
                        if (!owner._sinks.Contains(sink))
                            return new(TestSignalStatus.Disconnected, null, "观察绑定已失效。");
                        if (sink.HadLoss)
                            return new(TestSignalStatus.LostFrames, null, "观察期间 CAN 队列溢出。");
                    }
                    if (sample.Observation is { } observation && observation.Time.Utc < origin)
                        continue;
                    _received.Add(sample);
                    _ended = sample.Status is TestSignalStatus.LostFrames or TestSignalStatus.Disconnected;
                    return sample;
                }
            }
            finally { _reader.Release(); }
        }

        public async IAsyncEnumerable<TestSignalResult> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            for (var index = 0; ; index++)
            {
                var sample = await AtAsync(index, ct).ConfigureAwait(false);
                yield return sample;
                if (sample.Status is TestSignalStatus.LostFrames or TestSignalStatus.Disconnected)
                    yield break;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (owner._gate)
            {
                owner._sinks.Remove(sink);
                sink.Channel.Writer.TryComplete();
            }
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

    public async IAsyncEnumerable<TestSignalResult> ObserveAsync(TestTargetMapping target,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var sink = new Sink
        {
            Mapping = target,
            Channel = Channel.CreateBounded<TestSignalResult>(new BoundedChannelOptions(1024)
                { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait })
        };
        lock (_gate)
        {
            if (!_bindings.TryGetValue(target, out var b) || b.Mapping != target)
                throw new InvalidOperationException("DBC mapping unavailable or stale.");
            if (_disposed) throw new ObjectDisposedException(nameof(LiveDbcSignalService));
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
            foreach (var sink in _sinks) sink.Channel.Writer.TryComplete();
            _sinks.Clear();
        }
        _hardware.FrameObserved -= OnFrame;
        _hardware.ConnectionChanged -= OnConnectionChanged;
        _projects.CurrentChanged -= OnProjectChanged;
    }
}
