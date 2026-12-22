using System.Collections.Immutable;
using AutoTest.Contracts;

namespace AutoTest.Application.WebUi;

// Read-only projection. It can observe an existing connection but cannot open
// one, acquire a transmit lease, or send a frame.
internal sealed class CanMonitorProjection(Func<ICanFrameHub?> getHub) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _sync = new();
    private readonly Dictionary<(BusRole Role, bool Extended, uint Id), FrameRow> _rows = [];
    private Task? _worker;
    private long _sequence;
    private bool _connected;
    private string? _fault;
    private string _query = "";
    private int _offset;
    private long _evicted;
    public const int PageSize = 100;
    public string StreamId { get; } = Guid.NewGuid().ToString("D");
    public sealed record FrameRow(string Role, bool Extended, string Id, string Data, string Time,
        string Count, string Quality, string Lost);
    public sealed record State(string StreamId, string Seq, bool Connected, string? Fault,
        FrameRow[] Rows, int Offset, int Total, int PageSize, string Query, string Evicted);
    public event Action<State>? Changed;

    public State Snapshot()
    {
        lock (_sync)
        {
            var matches = _rows.Where(p => p.Value.Id.Contains(_query, StringComparison.OrdinalIgnoreCase) ||
                    p.Value.Role.Contains(_query, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Key.Role).ThenBy(p => p.Key.Extended).ThenBy(p => p.Key.Id)
                .Select(p => p.Value).ToArray();
            var offset = matches.Length == 0 ? 0 : Math.Min(_offset, (matches.Length - 1) / PageSize * PageSize);
            return new(StreamId, _sequence.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _connected, _fault, matches.Skip(offset).Take(PageSize).ToArray(), offset, matches.Length,
                PageSize, _query, _evicted.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    public State SetPage(int offset, string query)
    {
        lock (_sync)
        {
            _offset = offset;
            _query = query;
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
                    lock (_sync) { _rows.Clear(); _evicted = 0; _connected = hub is not null; _fault = null; _sequence++; }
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
                var f = observation.Frame;
                lock (_sync)
                {
                    var key = (f.Role, f.ExtendedId, f.Id);
                    if (!_rows.ContainsKey(key) && _rows.Count >= 4096)
                    {
                        var oldest = _rows.MinBy(p => p.Value.Time, StringComparer.Ordinal).Key;
                        _rows.Remove(oldest);
                        _evicted++;
                    }
                    var count = _rows.TryGetValue(key, out var prior) &&
                        long.TryParse(prior.Count, out var n) ? n + 1 : 1;
                    _rows[key] = new(f.Role.ToString(), f.ExtendedId, "0x" + f.Id.ToString("X"),
                        Convert.ToHexString(f.Data.AsSpan(0, Math.Min((int)f.Dlc, f.Data.Length))),
                        observation.Time.Utc.ToString("O"), count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        observation.EvidenceQuality.ToString(), observation.LostFrames.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    _sequence++;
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
