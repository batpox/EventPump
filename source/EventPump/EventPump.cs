using System.Text.Json;
using System.Text.RegularExpressions;

namespace EventPumpCore;

/// <summary>Exposes the same event operations for local and global contexts.</summary>
public interface IEventPump : IDisposable
{
    /// <summary>Provides event counts, logging controls, and delivery errors for this context.</summary>
    EventPumpDiagnostics Diagnostics { get; }

    EventMessage Publish(string name, object? payload = null);

    IDisposable Subscribe(string pattern, Action<EventMessage> handler);
}

/// <summary>Owns the subscriptions and diagnostics of one independent event context.</summary>
public abstract class EventPumpContext : IEventPump
{
    private readonly Pump pump;

    protected EventPumpContext(EventPumpOptions options, bool global)
    {
        ArgumentNullException.ThrowIfNull(options);
        pump = new Pump(options, global);
    }

    /// <summary>Provides event counts, logging controls, and delivery errors for this context.</summary>
    public EventPumpDiagnostics Diagnostics => pump.Diagnostics;

    public EventMessage Publish(string name, object? payload = null)
    {
        return pump.Publish(name, payload);
    }

    public IDisposable Subscribe(string pattern, Action<EventMessage> handler)
    {
        return pump.Subscribe(pattern, handler);
    }

    protected IReadOnlyList<SubscriberRegistration> GetRegisteredSubscribers()
    {
        return pump.GetSubscribers();
    }

    public void Dispose()
    {
        pump.Dispose();
    }
}

/// <summary>Delivers events synchronously to subscribers in this process only.</summary>
public sealed class LocalPump : EventPumpContext
{
    public LocalPump(EventPumpLoggingOptions? logging = null)
        : base(new EventPumpOptions { Logging = logging ?? new EventPumpLoggingOptions() }, false)
    {
    }
}

/// <summary>Connects this process to one GlobalPump service for shared events.</summary>
public sealed class GlobalPumpClient : EventPumpContext
{
    /// <summary>Lists service-reported clients and their last heartbeat; not a delivery receipt.</summary>
    public IReadOnlyList<SubscriberRegistration> GetSubscribers()
    {
        return GetRegisteredSubscribers();
    }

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
    private bool isDisposed;

    /// <summary>Provides event counts, logging controls, and delivery errors for this pump.</summary>
    public EventPumpDiagnostics Diagnostics { get; }

    public IReadOnlyList<SubscriberRegistration> GetSubscribers()
    {
        if (remote is null)
        {
            throw new InvalidOperationException("Local pumps have no global subscriber list.");
        }

        return remote.GetSubscribers();
    }

    public Pump(EventPumpOptions options, bool global)
    {
        Diagnostics = new EventPumpDiagnostics(options.Logging);

        if (global)
        {
            remote = new RemotePump(options, Dispatch, Diagnostics);
        }
    }

    public EventMessage Publish(string name, object? payload)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Event name is required.", nameof(name));
        }

        var message = new EventMessage(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            name,
            payload is null ? null : JsonSerializer.Serialize(payload),
            Environment.ProcessPath ?? "unknown");

        lock (gate)
        {
            if (isDisposed)
            {
                throw new ObjectDisposedException(nameof(EventPumpContext));
            }
        }

        if (remote is null)
        {
            Diagnostics.PublishedEvent(message);
            Dispatch(message);
        }
        else
        {
            // Global subscribers, including those in this process, receive via the service.
            remote.Publish(message);
            Diagnostics.PublishedEvent(message);
        }

        return message;
    }

    public IDisposable Subscribe(string pattern, Action<EventMessage> handler)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(handler);

        var regex = new Regex(
            pattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
            TimeSpan.FromMilliseconds(100));

        var subscription = new Subscription(regex, handler, Remove);

        lock (gate)
        {
            if (isDisposed)
            {
                throw new ObjectDisposedException(nameof(EventPumpContext));
            }

            subscriptions.Add(subscription);
        }

        remote?.UpdateSubscriptions(GetSubscriptionPatterns());
        return subscription;
    }

    private string[] GetSubscriptionPatterns()
    {
        lock (gate)
        {
            return subscriptions.Select(subscription => subscription.Pattern.ToString()).ToArray();
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (gate)
        {
            subscriptions.Remove(subscription);
        }

        remote?.UpdateSubscriptions(GetSubscriptionPatterns());
    }

    private void Dispatch(EventMessage message)
    {
        Diagnostics.ReceivedEvent(message);

        Subscription[] snapshot;
        lock (gate)
        {
            snapshot = subscriptions.ToArray();
        }

        foreach (var subscription in snapshot)
        {
            try
            {
                if (subscription.Pattern.IsMatch(message.Name))
                {
                    subscription.Handler(message);
                }
            }
            catch (Exception ex)
            {
                Diagnostics.Failed("Handler", ex);
            }
        }
    }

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
        }

        remote?.Dispose();
    }

    private sealed class Subscription(
        Regex pattern,
        Action<EventMessage> handler,
        Action<Subscription> remove) : IDisposable
    {
        private int disposed;

        public Regex Pattern { get; } = pattern;
        public Action<EventMessage> Handler { get; } = handler;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                remove(this);
            }
        }
    }
}
