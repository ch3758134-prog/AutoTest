using System.Collections.Immutable;
using System.Threading.Channels;
using AutoTest.Contracts;
using AutoTest.Core;
namespace AutoTest.Devices.Can;
// Each listener owns a bounded channel. Producers never await slow UI/UDS/Wave consumers.
public sealed class CanFrameHub : ICanFrameHub, IDisposable
{
    private sealed class Subscriber
    {
        public required CanSubscriptionSpec Spec;
        public required Channel<CanObservation> Queue;
        public long Dropped;
    }
    private readonly object _sync=new();
    private readonly HashSet<Subscriber> _subscribers=new();
    private readonly Func<CanTxRequest,LeaseToken,CancellationToken,ValueTask<OperationResult<CanTxReceipt>>>? _transmit;
    private bool _disposed;
    public CanFrameHub(Func<CanTxRequest,LeaseToken,CancellationToken,ValueTask<OperationResult<CanTxReceipt>>>? transmit=null) => _transmit=transmit;
    public int SubscriberCount { get { lock(_sync) return _subscribers.Count; } }
    public long TotalDropped {get;private set;}
    private long _evidenceDropped;
    public long EvidenceDropped
    {
        get { lock (_sync) return _evidenceDropped; }
    }
    public void Publish(CanObservation observation)
    {
        lock(_sync)
        {
            if(_disposed) return;
            foreach(var listener in _subscribers)
            {
                if(listener.Spec.Role!=observation.Frame.Role ||
                   (!listener.Spec.AllowedIds.IsDefaultOrEmpty && !listener.Spec.AllowedIds.Contains(observation.Frame.Id))) continue;
                // Explicitly account for overflow before a replacement (no silent DropOldest).
                // A loss fact belongs to the NEXT successfully queued frame,
                // not every frame for the rest of this USB connection.
                if(listener.Queue.Writer.TryWrite(observation with { LostFrames=observation.LostFrames+listener.Dropped }))
                    listener.Dropped=0;
                else
                {
                    listener.Dropped++;
                    TotalDropped++;
                    if (listener.Spec.EvidenceCritical)
                        _evidenceDropped++;
                }
            }
        }
    }
    // Registration is synchronous so a diagnostic owner can establish its
    // own RX path before transmitting. Another listener's count cannot
    // establish readiness of this subscription.
    public sealed class Subscription : IAsyncDisposable
    {
        private readonly CanFrameHub _owner;
        private readonly Subscriber _listener;
        private int _closed;
        internal Subscription(CanFrameHub owner, CanSubscriptionSpec spec)
        {
            _owner = owner;
            if (spec.Capacity <= 0) throw new ArgumentOutOfRangeException(nameof(spec));
            if (spec.Backpressure != CanBackpressurePolicy.DropWithLossFact)
                throw new NotSupportedException("BlockProducer is unsafe on the shared receive path.");
            _listener = new Subscriber { Spec = spec, Queue = Channel.CreateBounded<CanObservation>(
                new BoundedChannelOptions(spec.Capacity)
                { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait }) };
            lock (owner._sync)
            {
                if (owner._disposed) throw new ObjectDisposedException(nameof(CanFrameHub));
                owner._subscribers.Add(_listener);
            }
        }
        public IAsyncEnumerable<CanObservation> ReadAllAsync(CancellationToken ct = default) =>
            _listener.Queue.Reader.ReadAllAsync(ct);
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
                lock (_owner._sync)
                {
                    _owner._subscribers.Remove(_listener);
                    _listener.Queue.Writer.TryComplete();
                }
            return ValueTask.CompletedTask;
        }
    }
    public Subscription OpenSubscription(CanSubscriptionSpec spec) => new(this, spec);

    public async IAsyncEnumerable<CanObservation> SubscribeAsync(CanSubscriptionSpec spec,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct=default)
    {
        await using var subscription = OpenSubscription(spec);
        await foreach (var item in subscription.ReadAllAsync(ct).ConfigureAwait(false)) yield return item;
    }
    public ValueTask<OperationResult<CanTxReceipt>> TransmitAsync(CanTxRequest request,LeaseToken lease,CancellationToken ct)
    {
        if(_transmit is null) return ValueTask.FromResult(OperationResult<CanTxReceipt>.Rejected("NO_TRANSMITTER","No physical transmitter is configured."));
        return _transmit(request,lease,ct);
    }
    public void Disconnect()
    {
        lock(_sync) { foreach(var s in _subscribers) s.Queue.Writer.TryComplete(); _subscribers.Clear(); }
    }
    public void Dispose() { lock(_sync) _disposed=true; Disconnect(); }
}
