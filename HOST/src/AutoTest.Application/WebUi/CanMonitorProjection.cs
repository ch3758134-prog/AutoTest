using System.Collections.Immutable;
using AutoTest.Contracts;

namespace AutoTest.Application.WebUi;

// Read-only projection. It can observe an existing connection but cannot open
// one, acquire a transmit lease, or send a frame.
internal sealed class CanMonitorProjection(Func<ICanFrameHub?> getHub) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private readonly CanObservationWindow _window = new();
    private Task? _worker;
    private long _sequence;
    private bool _connected;
    private string? _fault;
    private string _query = "";
    private string _mode = "aggregate";
    private int _offset;
    public const int PageSize = 100;
    public string StreamId { get; } = Guid.NewGuid().ToString("D");
    public sealed record State(string StreamId, string Seq, bool Connected, string? Fault,
        CanObservationWindow.Row[] Rows, int Offset, int Total, int PageSize, string Query,
        string Evicted, string Mode);
    public event Action<State>? Changed;

    public State Snapshot()
    {
        lock (_sync)
        {
            var (rows, offset, total) = _window.Page(_mode, _query, _offset, PageSize);
            return new(StreamId, _sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _connected, _fault, rows, offset, total, PageSize, _query,
                _window.Evicted.ToString(System.Globalization.CultureInfo.InvariantCulture), _mode);
        }
    }

    public State SetPage(int offset, string query, string mode)
    {
        lock (_sync)
        {
            _offset = offset;
            _query = query;
            _mode = mode;
            _sequence++;
            return Snapshot();
        }
    }

    public void Start() => _worker ??= Task.Run(RunAsync);

    private async Task RunAsync()
    {
        var ct = _stop.Token;
        ICanFrameHub? current = null;
        CancellationTokenSource? readerStop = null;
        Task[] readers = [];
        long sent = -1;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                var hub = getHub();
                if (!ReferenceEquals(hub, current))
                {
                    if (readerStop is not null)
                    {
                        await readerStop.CancelAsync().ConfigureAwait(false);
                        try { await Task.WhenAll(readers).ConfigureAwait(false); }
                        catch (OperationCanceledException) { }
                        readerStop.Dispose();
                    }
                    current = hub;
                    lock (_sync) { _window.Clear(); _connected = hub is not null; _fault = null; _sequence++; }
                    if (hub is not null)
                    {
                        readerStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        readers = Enum.GetValues<BusRole>().Select(role => ReadAsync(hub, role, readerStop.Token)).ToArray();
                    }
                    else { readerStop = null; readers = []; }
                }
                State? snapshot = null;
                lock (_sync)
                {
                    if (sent != _sequence) { sent = _sequence; snapshot = Snapshot(); }
                }
                if (snapshot is not null) Changed?.Invoke(snapshot);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            if (readerStop is not null)
            {
                await readerStop.CancelAsync().ConfigureAwait(false);
                try { await Task.WhenAll(readers).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                readerStop.Dispose();
            }
        }
    }

    private async Task ReadAsync(ICanFrameHub hub, BusRole role, CancellationToken ct)
    {
        try
        {
            await foreach (var observation in hub.SubscribeAsync(new CanSubscriptionSpec(role,
                ImmutableArray<uint>.Empty, CanBackpressurePolicy.DropWithLossFact, 1024), ct)
                .ConfigureAwait(false))
            {
                lock (_sync)
                {
                    if (_window.Observe(observation)) _sequence++;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            lock (_sync) { _fault = error.Message; _sequence++; }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        if (_worker is not null) await _worker.ConfigureAwait(false);
        _stop.Dispose();
    }
}
