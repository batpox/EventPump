using System.Text.Json;
using System.Text.RegularExpressions;

namespace EventPumpCore;

/// <summary>Exposes the same event operations for local and global contexts.</summary>
public interface IEventPump : IDisposable
{
    /// <summary>Provides event counts, logging controls, and delivery errors for this context.</summary>
    EventPumpDiagnostics Diagnostics { get; }

    /// <summary>Publishes an event with an optional JSON-serialized payload and returns its envelope.</summary>
    EventMessage Publish(string name, object? payload = null);

    /// <summary>Adds a case-insensitive regex handler and returns a token that removes this registration.</summary>
    IDisposable Subscribe(string pattern, Action<EventMessage> handler);
}

/// <summary>Owns the subscriptions and diagnostics of one independent event context.</summary>
public abstract class EventPumpContext : IEventPump
{
    private protected readonly Pump pump;

    /// <summary>Creates an independent event context using the selected local or global transport.</summary>
    protected EventPumpContext(EventPumpOptions options, bool global)
    {
        ArgumentNullException.ThrowIfNull(options);
        pump = new Pump(options, global);
    }

    /// <summary>Provides event counts, logging controls, and delivery errors for this context.</summary>
    public EventPumpDiagnostics Diagnostics => pump.Diagnostics;

    /// <summary>Publishes locally on the calling thread or waits for global acceptance, then returns the envelope.</summary>
    public EventMessage Publish(string name, object? payload = null)
    {
        return pump.Publish(name, payload);
    }

    /// <summary>Adds a case-insensitive regex handler and returns a token that removes this registration.</summary>
    public IDisposable Subscribe(string pattern, Action<EventMessage> handler)
    {
        return pump.Subscribe(pattern, handler);
    }

    /// <summary>Matches an ordinal case-insensitive literal name without scanning other literal subscriptions.</summary>
    public IDisposable SubscribeExact(string name, Action<EventMessage> handler) => pump.SubscribeExact(name, handler);

    /// <summary>Queries the global service for registered clients and their heartbeat status.</summary>
    protected IReadOnlyList<SubscriberRegistration> GetRegisteredSubscribers()
    {
        return pump.GetSubscribers();
    }

    /// <summary>Registers a heartbeat-thread callback after subscriptions are restored for each detected server instance.</summary>
    protected IDisposable RegisterServerStart(Action<Guid> handler) => pump.OnServerStart(handler);

    /// <summary>Removes subscriptions and releases the context's transport resources.</summary>
    public void Dispose()
    {
        pump.Dispose();
    }
}

/// <summary>Delivers events synchronously to subscribers in this process only.</summary>
public sealed class LocalPump : EventPumpContext
{
    /// <summary>Resolves a typed local route once for reuse in tight loops. JSON subscribers are independent.</summary>
    public LocalTopic<T> Topic<T>(string name) => pump.Topic<T>(name);

    /// <summary>Creates an independent local pump with optional diagnostic logging settings.</summary>
    public LocalPump(EventPumpLoggingOptions? logging = null)
        : base(new EventPumpOptions { Logging = logging ?? new EventPumpLoggingOptions() }, false)
    {
    }
}

/// <summary>Connects this process to one GlobalPump service for shared events.</summary>
public sealed class GlobalPumpClient : EventPumpContext
{
    /// <summary>Awaits service acceptance. A streaming key cancels an older queued update with the same name and key.</summary>
    public Task<EventMessage> PublishAsync(string name, object? payload = null,
        DeliveryProfile profile = DeliveryProfile.Durable, string? coalesceKey = null) =>
        pump.PublishAsync(name, payload, profile, coalesceKey);

    /// <summary>Registers a heartbeat-thread callback on first connection and each new server instance, returning a removal token.</summary>
    public IDisposable OnServerStart(Action<Guid> handler) => RegisterServerStart(handler);

    /// <summary>Lists service-reported clients and their last heartbeat; not a delivery receipt.</summary>
    public IReadOnlyList<SubscriberRegistration> GetSubscribers()
    {
        return GetRegisteredSubscribers();
    }

    /// <summary>Connects to a global service using registry discovery by default or explicitly configured endpoints when discovery is disabled.</summary>
    public GlobalPumpClient(EventPumpOptions? options = null)
        : base(options ?? new EventPumpOptions(), true)
    {
    }
}

/// <summary>Manages delivery and subscriptions for a single local or global client context.</summary>
internal sealed class Pump : IDisposable
{
    private readonly object gate = new();
    private readonly List<Subscription> subscriptions = new();
    private readonly RemotePump? remote;
    private volatile bool isDisposed;
    private readonly Dictionary<(string, Type), object> topics = new();
    private readonly List<Action> clearTopics = [];
    private Routes routes = new([], new(StringComparer.OrdinalIgnoreCase));

    internal void CheckOpen() => ObjectDisposedException.ThrowIf(isDisposed, this);

    internal LocalTopic<T> Topic<T>(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        lock (gate)
        {
            CheckOpen();
            var key = (name.ToUpperInvariant(), typeof(T));
            if (topics.TryGetValue(key, out var found)) return (LocalTopic<T>)found;
            var topic = new LocalTopic<T>(this, name);
            topics.Add(key, topic);
            clearTopics.Add(topic.Clear);
            return topic;
        }
    }

    private sealed record Routes(Subscription[] Patterns, Dictionary<string, Subscription[]> Literals);

    // Never mutate a published snapshot. Preserve registration order for mixed handlers.
    private void Rebuild()
    {
        var patterns = subscriptions.Where(s => s.Pattern != null).ToArray();
        var literals = subscriptions.Where(s => s.Exact != null)
            .GroupBy(s => s.Exact!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        Volatile.Write(ref routes, new Routes(patterns, literals));
    }

    private long order;

    /// <summary>Provides event counts, logging controls, and delivery errors for this pump.</summary>
    public EventPumpDiagnostics Diagnostics { get; }

    /// <summary>Registers a recovery callback with the global transport.</summary>
    public IDisposable OnServerStart(Action<Guid> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(isDisposed, this);
        }

        return (remote ?? throw new InvalidOperationException("Local pumps have no server lifecycle."))
            .OnServerStart(handler);
    }

    /// <summary>Queries the global service for registered clients and their heartbeat status.</summary>
    public IReadOnlyList<SubscriberRegistration> GetSubscribers()
    {
        if (remote is null)
        {
            throw new InvalidOperationException("Local pumps have no global subscriber list.");
        }

        return remote.GetSubscribers();
    }

    /// <summary>Creates subscription storage and diagnostics with an optional global transport.</summary>
    public Pump(EventPumpOptions options, bool global)
    {
        Diagnostics = new EventPumpDiagnostics(options.Logging);

        if (global)
        {
            remote = new RemotePump(options, Dispatch, Diagnostics, options.FilterUnmatchedBroadcasts ? AcceptFrame : null);
        }
    }

    /// <summary>Publishes locally on the calling thread or waits for global acceptance, then returns the envelope.</summary>
    public EventMessage Publish(string name, object? payload)
    {
        var message = CreateMessage(name, payload);
        remote?.Send(message, DeliveryProfile.Durable, null).GetAwaiter().GetResult();
        Diagnostics.PublishedEvent(message);
        if (remote is null) Dispatch(message);
        return message;
    }

    internal async Task<EventMessage> PublishAsync(string name, object? payload, DeliveryProfile profile, string? key)
    {
        var message = CreateMessage(name, payload);
        await remote!.Send(message, profile, key).ConfigureAwait(false);
        Diagnostics.PublishedEvent(message);
        return message;
    }

    private EventMessage CreateMessage(string name, object? payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        CheckOpen();
        return new EventMessage(Guid.NewGuid(), DateTimeOffset.UtcNow, name,
            payload is null ? null : JsonSerializer.Serialize(payload), Environment.ProcessPath ?? "unknown");
    }

    /// <summary>Adds a case-insensitive regex handler and returns a token that removes this registration.</summary>
    public IDisposable Subscribe(string pattern, Action<EventMessage> handler)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(handler);

        var regex = new Regex(
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
            TimeSpan.FromMilliseconds(100));

        return Add(regex, null, handler);
    }

    internal IDisposable SubscribeExact(string name, Action<EventMessage> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(handler);
        return Add(null, name, handler);
    }

    private IDisposable Add(Regex? regex, string? exact, Action<EventMessage> handler)
    {
        Subscription subscription;

        lock (gate)
        {
            if (isDisposed)
            {
                throw new ObjectDisposedException(nameof(EventPumpContext));
            }

            subscription = new Subscription(regex, exact, ++order, handler, Remove);
            subscriptions.Add(subscription);
            Rebuild();
        }

        remote?.UpdateSubscriptions(GetSubscriptionPatterns());
        return subscription;
    }

    private string[] GetSubscriptionPatterns()
    {
        lock (gate)
        {
            return subscriptions.Select(subscription => subscription.Pattern?.ToString() ?? @"\A" + Regex.Escape(subscription.Exact!) + @"\z").ToArray();
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (gate)
        {
            if (!subscriptions.Remove(subscription)) return;
            Rebuild();
        }

        remote?.UpdateSubscriptions(GetSubscriptionPatterns());
    }

    private bool AcceptFrame(byte[] frame)
    {
        var snapshot = Volatile.Read(ref routes);
        if (snapshot.Patterns.Length != 0) return true;
        if (snapshot.Literals.Count == 0) return false;
        var reader = new Utf8JsonReader(frame);
        while (reader.Read())
        {
            if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName &&
                reader.ValueTextEquals("Name"u8) && reader.Read())
                return reader.GetString() is string name && snapshot.Literals.ContainsKey(name);
        }
        return false;
    }

    private void Dispatch(EventMessage message)
    {
        Diagnostics.ReceivedEvent(message);

        var snapshot = Volatile.Read(ref routes);
        var patterns = snapshot.Patterns;
        if (!snapshot.Literals.TryGetValue(message.Name, out var exact)) exact = [];
        int i = 0, j = 0;
        while (i < patterns.Length || j < exact.Length)
        {
            var subscription = j == exact.Length || i < patterns.Length && patterns[i].Order < exact[j].Order
                ? patterns[i++] : exact[j++];
            try
            {
                if (subscription.Pattern is null || subscription.Pattern.IsMatch(message.Name))
                {
                    subscription.Handler(message);
                }
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                Diagnostics.Failed("Handler", ex);
            }
        }
    }

    /// <summary>Removes subscriptions and releases the context's transport resources.</summary>
    public void Dispose()
    {
        lock (gate)
        {
            if (isDisposed)
            {
                return;
            }

            isDisposed = true;
            subscriptions.Clear();
            Rebuild();
            foreach (var clear in clearTopics) clear();
            clearTopics.Clear();
            topics.Clear();
        }

        remote?.Dispose();
    }

    private sealed class Subscription(
        Regex? pattern, string? exact, long order,
        Action<EventMessage> handler,
        Action<Subscription> remove) : IDisposable
    {
        private int disposed;

        /// <summary>Gets the case-insensitive expression used to match event names.</summary>
        internal Regex? Pattern { get; } = pattern;
        internal string? Exact { get; } = exact;
        internal long Order { get; } = order;
        /// <summary>Gets the callback invoked for each matching event.</summary>
        public Action<EventMessage> Handler { get; } = handler;

        /// <summary>Removes this subscription once, even when disposed repeatedly.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                remove(this);
            }
        }
    }
}



