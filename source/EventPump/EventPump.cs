using System.Text.Json;
using System.Text.RegularExpressions;

namespace EventPumpCore;

/// <summary>Provides a process-wide entry point to local or clearinghouse event delivery.</summary>
public static class EventPump
{
    private static readonly object Sync = new();
    private static Pump? instance;
    private static EventPumpOptions? configuration;

    public static EventPumpDiagnostics Diagnostics => Get().Diagnostics;

    public static void Configure(EventPumpOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (Sync)
        {
            if (instance is not null || configuration is not null)
            {
                throw new InvalidOperationException("Configure EventPump once before first use.");
            }

            configuration = options;
        }
    }

    public static EventMessage Publish(string name, object? payload = null)
    {
        return Get().Publish(name, payload);
    }

    public static IDisposable Subscribe(string pattern, Action<EventMessage> handler)
    {
        return Get().Subscribe(pattern, handler);
    }

    public static void Shutdown()
    {
        lock (Sync)
        {
            instance?.Dispose();
            instance = null;
            configuration = null;
        }
    }

    private static Pump Get()
    {
        lock (Sync)
        {
            return instance ??= new Pump(configuration ?? new EventPumpOptions());
        }
    }
}

/// <summary>Owns subscriptions and chooses in-process or remote delivery.</summary>
internal sealed class Pump : IDisposable
{
    private readonly object gate = new();
    private readonly List<Subscription> subscriptions = new();
    private readonly RemotePump? remote;
    private bool isDisposed;

    public EventPumpDiagnostics Diagnostics { get; }

    public Pump(EventPumpOptions options)
    {
        Diagnostics = new(options.Logging);

        if (options.Mode.Equals("Service", StringComparison.OrdinalIgnoreCase))
        {
            remote = new RemotePump(options, Dispatch, Diagnostics);
        }
        else if (!options.Mode.Equals("Local", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Mode must be Local or Service.");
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
                throw new ObjectDisposedException(nameof(EventPump));
            }
        }

        if (remote is null)
        {
            Diagnostics.PublishedEvent(message);
            Dispatch(message);
        }
        else
        {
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
                throw new ObjectDisposedException(nameof(EventPump));
            }

            subscriptions.Add(subscription);
        }

        return subscription;
    }

    private void Remove(Subscription subscription)
    {
        lock (gate)
        {
            subscriptions.Remove(subscription);
        }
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
