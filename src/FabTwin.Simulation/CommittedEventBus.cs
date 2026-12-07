using System.Collections.Immutable;
using FabTwin.Contracts;

namespace FabTwin.Simulation;

internal sealed class CommittedEventBus(Action<Exception>? reportObserverError) : IEventBus
{
    private readonly object _subscriptions = new();
    private ImmutableArray<Subscription> _observers = [];
    private TransitionDraft? _draft;
    private int _writerThread;
    private bool _notifying;

    public void Publish(FactDraft fact)
    {
        if (_draft is null || _writerThread != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Facts can only be published inside an active command on the simulation writer.");

        _draft.Publish(fact);
    }

    public IDisposable Subscribe(Action<FactBatch> observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var subscription = new Subscription(this, observer);
        lock (_subscriptions)
            _observers = _observers.Add(subscription);
        return subscription;
    }

    public void Begin(TransitionDraft draft)
    {
        _writerThread = Environment.CurrentManagedThreadId;
        _draft = draft;
    }

    public void End() => _draft = null;

    public void Notify(FactBatch batch)
    {
        if (_notifying)
            throw new InvalidOperationException("EventBus notifications cannot be reentered.");

        _notifying = true;
        try
        {
            ImmutableArray<Subscription> observers;
            lock (_subscriptions)
                observers = _observers;

            foreach (var observer in observers)
            {
                try
                {
                    observer.OnFact(batch);
                }
                catch (Exception error)
                {
                    try { reportObserverError?.Invoke(error); }
                    catch (Exception) { /* Diagnostics cannot change a committed simulation. */ }
                }
            }
        }
        finally
        {
            _notifying = false;
        }
    }

    private void Unsubscribe(Subscription subscription)
    {
        lock (_subscriptions)
            _observers = _observers.Remove(subscription);
    }

    private sealed class Subscription(CommittedEventBus owner, Action<FactBatch> observer) : IDisposable
    {
        public void OnFact(FactBatch batch) => observer(batch);
        public void Dispose() => owner.Unsubscribe(this);
    }
}
