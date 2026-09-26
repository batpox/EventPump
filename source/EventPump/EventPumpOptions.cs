using System.Text.RegularExpressions;

namespace EventPumpCore;

/// <summary>Configures the endpoints and diagnostics for one GlobalPumpClient.</summary>
public sealed class EventPumpOptions
{
    /// <summary>Sets the GlobalPump endpoint used to publish events and receive acknowledgments.</summary>
    public string PublishEndpoint { get; set; } = "tcp://127.0.0.1:51250";
    /// <summary>Sets the GlobalPump endpoint used to receive broadcasts.</summary>
    public string SubscribeEndpoint { get; set; } = "tcp://127.0.0.1:51251";
    /// <summary>Sets the GlobalPump endpoint used for registration and subscriber queries.</summary>
    public string ControlEndpoint { get; set; } = "tcp://127.0.0.1:51252";
    /// <summary>Configures diagnostic event logging for this client.</summary>
    public EventPumpLoggingOptions Logging { get; set; } = new();
}

/// <summary>Controls diagnostic event logging independently of journal persistence.</summary>
public sealed class EventPumpLoggingOptions
{
    /// <summary>Enables diagnostic logging of matching events.</summary>
    public bool Enabled { get; set; }
    /// <summary>Selects event names to log using a case-insensitive regular expression.</summary>
    public string EventPattern { get; set; } = ".*";
    /// <summary>Includes JSON payloads in diagnostic log entries.</summary>
    public bool IncludePayload { get; set; }
}

/// <summary>Captures a published event and its optional JSON payload.</summary>
public sealed record EventMessage(
    Guid Id,
    DateTimeOffset Timestamp,
    string Name,
    string? PayloadJson,
    string Publisher)
{
    /// <summary>Deserializes the payload as the requested detail or identifier type.</summary>
    public T? GetPayload<T>()
    {
        return PayloadJson is null ? default : System.Text.Json.JsonSerializer.Deserialize<T>(PayloadJson);
    }
}

/// <summary>Reports an asynchronous delivery or transport error to the host.</summary>
public sealed record EventPumpError(DateTimeOffset Timestamp, string Operation, string Message);

/// <summary>Exposes mutable diagnostics settings for a LiveUi adapter.</summary>
public sealed class EventPumpDiagnostics
{
    private EventPumpLoggingOptions logging;
    private long published;
    private long received;
    private long errors;

    public EventPumpDiagnostics(EventPumpLoggingOptions initial)
    {
        logging = initial;
    }

    /// <summary>Counts events this context has published or the service has accepted.</summary>
    public long Published => Interlocked.Read(ref published);
    /// <summary>Counts events dispatched to this context's subscribers.</summary>
    public long Received => Interlocked.Read(ref received);
    /// <summary>Counts transport, handler, and diagnostic failures.</summary>
    public long Errors => Interlocked.Read(ref errors);

    /// <summary>Enables or disables diagnostic event logging at runtime.</summary>
    public bool LoggingEnabled
    {
        get => Volatile.Read(ref logging).Enabled;
        set => Update(options => options.Enabled = value);
    }

    /// <summary>Selects event names to log using a case-insensitive regular expression.</summary>
    public string EventPattern
    {
        get => Volatile.Read(ref logging).EventPattern;
        set => Update(options => options.EventPattern = value);
    }

    /// <summary>Includes JSON payloads in diagnostic log entries.</summary>
    public bool IncludePayload
    {
        get => Volatile.Read(ref logging).IncludePayload;
        set => Update(options => options.IncludePayload = value);
    }

    public event Action<string>? Log;
    public event Action<EventPumpError>? Error;

    public void PublishedEvent(EventMessage message)
    {
        Interlocked.Increment(ref published);
        Write(message);
    }

    public void ReceivedEvent(EventMessage message)
    {
        Interlocked.Increment(ref received);
        Write(message);
    }

    public void Failed(string operation, Exception exception)
    {
        Interlocked.Increment(ref errors);

        try
        {
            Error?.Invoke(new EventPumpError(
                DateTimeOffset.UtcNow,
                operation,
                exception.Message));
        }
        catch
        {
            // Diagnostics must not stop delivery.
        }
    }

    private void Write(EventMessage message)
    {
        var snapshot = Volatile.Read(ref logging);

        if (!snapshot.Enabled)
        {
            return;
        }

        try
        {
            if (!Regex.IsMatch(
                message.Name,
                snapshot.EventPattern,
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(100)))
            {
                return;
            }

            var line = $"{message.Timestamp:O} {message.Id} {message.Name}";
            if (snapshot.IncludePayload)
            {
                line += $" {message.PayloadJson}";
            }

            Log?.Invoke(line);
        }
        catch (Exception ex)
        {
            Failed("Logging", ex);
        }
    }

    private void Update(Action<EventPumpLoggingOptions> change)
    {
        var current = Volatile.Read(ref logging);
        var next = new EventPumpLoggingOptions
        {
            Enabled = current.Enabled,
            EventPattern = current.EventPattern,
            IncludePayload = current.IncludePayload
        };

        change(next);

        if (next.EventPattern is null)
        {
            throw new ArgumentNullException(nameof(next.EventPattern));
        }

        _ = new Regex(
            next.EventPattern,
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));

        Volatile.Write(ref logging, next);
    }
}
