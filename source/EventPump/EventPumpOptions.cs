using System.Text.RegularExpressions;

namespace EventPumpCore;

/// <summary>Configures the endpoints and diagnostics for one GlobalPumpClient.</summary>
public sealed class EventPumpOptions
{
    public string PublishEndpoint { get; set; } = "tcp://127.0.0.1:51250";
    public string SubscribeEndpoint { get; set; } = "tcp://127.0.0.1:51251";
    public string ControlEndpoint { get; set; } = "tcp://127.0.0.1:51252";
    public EventPumpLoggingOptions Logging { get; set; } = new();
}

/// <summary>Controls diagnostic event logging independently of journal persistence.</summary>
public sealed class EventPumpLoggingOptions
{
    public bool Enabled { get; set; }
    public string EventPattern { get; set; } = ".*";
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

    public long Published => Interlocked.Read(ref published);
    public long Received => Interlocked.Read(ref received);
    public long Errors => Interlocked.Read(ref errors);

    public bool LoggingEnabled
    {
        get => Volatile.Read(ref logging).Enabled;
        set => Update(options => options.Enabled = value);
    }

    public string EventPattern
    {
        get => Volatile.Read(ref logging).EventPattern;
        set => Update(options => options.EventPattern = value);
    }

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
