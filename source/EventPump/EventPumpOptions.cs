using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using metalTools.LoggerLite;

namespace EventPumpCore;

/// <summary>Configures the endpoints and diagnostics for one GlobalPumpClient.</summary>
public sealed class EventPumpOptions
{
    /// <summary>Skip unmatched broadcasts before envelope construction when only literal routes are active.</summary>
    public bool FilterUnmatchedBroadcasts { get; set; }
    /// <summary>Maximum pending publications outside the in-flight batch.</summary>
    public int PublishCapacity { get; set; } = 1024;
    /// <summary>Maximum adjacent buffered or streaming events per exchange, from 1 through 256.</summary>
    public int BatchSize { get; set; } = 64;
    /// <summary>Queue and exchange budget checked before send and receive.</summary>
    public TimeSpan PublishTimeout { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Sets the GlobalPump endpoint used to publish events and receive acknowledgments.</summary>
    public string PublishEndpoint { get; set; } = "tcp://127.0.0.1:51250";
    /// <summary>Sets the GlobalPump endpoint used to receive broadcasts.</summary>
    public string SubscribeEndpoint { get; set; } = "tcp://127.0.0.1:51251";
    /// <summary>Sets the GlobalPump endpoint used for registration and subscriber queries.</summary>
    public string ControlEndpoint { get; set; } = "tcp://127.0.0.1:51252";
    /// <summary>Configures global endpoint discovery and automatic local registry recovery.</summary>
    public EventPumpDiscoveryOptions Discovery { get; set; } = new();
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
    /// <summary>Routes diagnostics to a caller-owned LoggerLite logger without initializing a process-wide logger.</summary>
    [JsonIgnore]
    public ILoggerLite? Sink { get; set; }
}

/// <summary>Captures a published event and its optional JSON payload.</summary>
/// <param name="Id">Identifies this event envelope.</param>
/// <param name="Timestamp">Records the publisher's UTC event creation time.</param>
/// <param name="Name">Names the event for case-insensitive regex matching.</param>
/// <param name="PayloadJson">Contains the serialized JSON payload, or null when no payload was supplied.</param>
/// <param name="Publisher">Identifies the publishing process.</param>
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
/// <param name="Timestamp">Records the UTC time the failure was reported.</param>
/// <param name="Operation">Names the operation that failed.</param>
/// <param name="Message">Contains the exception message reported by the failed operation.</param>
public sealed record EventPumpError(DateTimeOffset Timestamp, string Operation, string Message);

/// <summary>Exposes mutable diagnostics settings for a LiveUi adapter.</summary>
public sealed class EventPumpDiagnostics
{
    private EventPumpLoggingOptions logging;
    private long published;
    private long received;
    private long errors;

    /// <summary>Creates diagnostic counters and logging controls using the supplied initial settings.</summary>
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

    /// <summary>Raises a formatted diagnostic entry for each logged event.</summary>
    public event Action<string>? Log;
    /// <summary>Reports transport, handler, and logging failures without interrupting delivery.</summary>
    public event Action<EventPumpError>? Error;

    internal void CountTypedDelivery()
    {
        Interlocked.Increment(ref published);
        Interlocked.Increment(ref received);
    }

    /// <summary>Increments the published counter and logs the event when logging is enabled.</summary>
    public void PublishedEvent(EventMessage message)
    {
        Interlocked.Increment(ref published);
        Write(message);
    }

    /// <summary>Increments the received counter and logs the event when logging is enabled.</summary>
    public void ReceivedEvent(EventMessage message)
    {
        Interlocked.Increment(ref received);
        Write(message);
    }

    /// <summary>Increments the error counter and reports the failed operation to error subscribers.</summary>
    public void Failed(string operation, Exception exception) => ReportError(operation, exception, true);

    internal void Status(string message)
    {
        var line = $"{DateTimeOffset.UtcNow:O} {message}";
        WriteSink(line, "EventPump.Status");
    }

    private void ReportError(string operation, Exception exception, bool writeSink)
    {
        Interlocked.Increment(ref errors);
        var error = new EventPumpError(DateTimeOffset.UtcNow, operation, exception.Message);
        if (writeSink)
            WriteSink($"{error.Timestamp:O} {error.Operation}: {error.Message}", "EventPump.Error");

        foreach (Action<EventPumpError> observer in Error?.GetInvocationList() ?? Array.Empty<Delegate>())
        {
            try { observer(error); }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // Observers are independent of delivery and of each other.
            }
        }
    }

    private void WriteSink(string line, string category)
    {
        try { Volatile.Read(ref logging).Sink?.Log(line, category); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            ReportError("LoggerLite", ex, false);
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

            WriteSink(line, "EventPump.Event");
            foreach (Action<string> observer in Log?.GetInvocationList() ?? Array.Empty<Delegate>())
            {
                try { observer(line); }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    Failed("Logging", ex);
                }
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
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
            IncludePayload = current.IncludePayload,
            Sink = current.Sink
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



