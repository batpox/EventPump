namespace EventPumpCore;

/// <summary>Delivers borrowed typed values synchronously within one LocalPump, independently of JSON subscriptions.</summary>
public sealed class LocalTopic<T>
{
    private readonly Pump owner;
    private readonly object gate = new();
    private Registration[] handlers = [];

    internal LocalTopic(Pump owner, string name) => (this.owner, Name) = (owner, name);

    /// <summary>Gets the registered local name.</summary>
    public string Name { get; }

    /// <summary>Appends a handler and returns a token that removes it from future snapshots.</summary>
    public IDisposable Subscribe(Action<T> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
        {
            owner.CheckOpen();
            var registration = new Registration(this, handler);
            Volatile.Write(ref handlers, [.. handlers, registration]);
            return registration;
        }
    }

    /// <summary>Calls the current handler snapshot without an envelope, timestamp, ID or serialization.</summary>
    public void Publish(T payload)
    {
        owner.CheckOpen();
        owner.Diagnostics.CountTypedDelivery();
        foreach (var item in Volatile.Read(ref handlers))
        {
            try { item.Handler(payload); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                owner.Diagnostics.Failed("TypedHandler", ex);
            }
        }
    }

    internal void Clear()
    {
        lock (gate) Volatile.Write(ref handlers, []);
    }

    private sealed class Registration(LocalTopic<T> topic, Action<T> handler) : IDisposable
    {
        internal readonly Action<T> Handler = handler;

        public void Dispose()
        {
            lock (topic.gate)
            {
                if (Array.IndexOf(topic.handlers, this) >= 0)
                    Volatile.Write(ref topic.handlers, Array.FindAll(topic.handlers, item => item != this));
            }
        }
    }
}
