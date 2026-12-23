using System.Globalization;
using AutoTest.Contracts;
using AutoTest.Core;

namespace AutoTest.Application.WebUi;

/// <summary>A bounded presentation window over actual received observations. It never
/// controls the connection or the independent evidence capture.</summary>
public sealed class CanObservationWindow
{
    public const int Capacity = 4096;
    public sealed record Row(string Role, bool Extended, string Id, string Data,
        string Time, string Count, string Quality, string Lost, string Sequence,
        double? ObservedPeriodMs, string Evidence);
    private readonly Dictionary<(BusRole, bool, uint), Row> _latest = [];
    private readonly LinkedList<(BusRole, bool, uint)> _recentKeys = new();
    private readonly Dictionary<(BusRole, bool, uint), LinkedListNode<(BusRole, bool, uint)>> _nodes = [];
    private readonly Queue<Row> _frames = new();
    private readonly Dictionary<(BusRole, bool, uint), TimePoint> _times = [];
    private long? _generation;
    private long _sequence;
    private long _frameEvicted;
    private long _keyEvicted;
    public long Evicted => _frameEvicted + _keyEvicted;

    public void Clear()
    {
        _latest.Clear(); _recentKeys.Clear(); _nodes.Clear(); _frames.Clear(); _times.Clear();
        _generation = null; _sequence = 0; _frameEvicted = 0; _keyEvicted = 0;
    }

    // Callers serialize access. A late observation from an earlier connection
    // must never replace data from the current connection.
    public bool Observe(CanObservation observation)
    {
        if (_generation is { } generation && observation.SessionGeneration < generation)
            return false;
        if (_generation != observation.SessionGeneration)
        {
            Clear();
            _generation = observation.SessionGeneration;
        }
        var f = observation.Frame;
        var key = (f.Role, f.ExtendedId, f.Id);
        double? period = null;
        var count = 1L;
        if (_latest.TryGetValue(key, out var previous))
        {
            count = long.Parse(previous.Count, CultureInfo.InvariantCulture) + 1;
            if (_times.TryGetValue(key, out var time) &&
                time.Source == observation.Time.Source && time.Quality == observation.Time.Quality &&
                observation.Time.Utc > time.Utc)
                period = (observation.Time.Utc - time.Utc).TotalMilliseconds;
        }
        var row = new Row(f.Role.ToString(), f.ExtendedId, "0x" + f.Id.ToString("X"),
            Convert.ToHexString(f.Data.AsSpan(0, Math.Min((int)f.Dlc, f.Data.Length))),
            observation.Time.Utc.ToString("O"), count.ToString(CultureInfo.InvariantCulture),
            observation.EvidenceQuality.ToString(), observation.LostFrames.ToString(CultureInfo.InvariantCulture),
            (++_sequence).ToString(CultureInfo.InvariantCulture), period, observation.Evidence.ToString());
        if (_nodes.Remove(key, out var node)) _recentKeys.Remove(node);
        else if (_latest.Count >= Capacity)
        {
            var oldest = _recentKeys.First!;
            _latest.Remove(oldest.Value); _times.Remove(oldest.Value); _nodes.Remove(oldest.Value); _recentKeys.RemoveFirst();
            _keyEvicted++;
        }
        _nodes[key] = _recentKeys.AddLast(key);
        _latest[key] = row;
        _times[key] = observation.Time;
        if (_frames.Count == Capacity) { _frames.Dequeue(); _frameEvicted++; }
        _frames.Enqueue(row with { Count = "1" });
        return true;
    }

    public (Row[] Rows, int Offset, int Total) Page(string mode, string query, int offset, int size)
    {
        bool Matches(Row row) => row.Id.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            row.Role.Contains(query, StringComparison.OrdinalIgnoreCase);
        var rows = mode == "frames"
            ? _frames.Reverse().Where(Matches).ToArray()
            : _latest.Values.Where(Matches).OrderBy(r => r.Role, StringComparer.Ordinal)
                .ThenBy(r => r.Extended).ThenBy(r => r.Id, StringComparer.Ordinal).ToArray();
        var start = rows.Length == 0 ? 0 : Math.Min(Math.Max(0, offset), (rows.Length - 1) / size * size);
        return (rows.Skip(start).Take(size).ToArray(), start, rows.Length);
    }
}
