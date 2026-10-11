using NetMQ;
using NetMQ.Sockets;
using System.Text.Json;

namespace EventPumpCore;

/// <summary>Configures the GlobalPump service endpoints, journal, and diagnostics.</summary>
public sealed class GlobalPumpSettings
{
    /// <summary>Sets the endpoint where the service accepts publish requests.</summary>
    public string PublishEndpoint { get; set; } = "tcp://127.0.0.1:51250";
    /// <summary>Sets the endpoint where the service broadcasts accepted events.</summary>
    public string SubscribeEndpoint { get; set; } = "tcp://127.0.0.1:51251";
    /// <summary>Sets the endpoint for subscriber registration and queries.</summary>
    public string ControlEndpoint { get; set; } = "tcp://127.0.0.1:51252";
    /// <summary>Sets the file used to record accepted events before acknowledgment.</summary>
    public string JournalPath { get; set; } = "eventpump-journal.jsonl";
    /// <summary>Reserves the option to enable LiveUi hosting in a future integration.</summary>
    public bool LiveUiEnabled { get; set; }
    /// <summary>Configures global endpoint advertisement and automatic local registry recovery.</summary>
    public EventPumpDiscoveryOptions Discovery { get; set; } = new();
    /// <summary>Configures diagnostic event logging for the service.</summary>
    public EventPumpLoggingOptions Logging { get; set; } = new();
}

/// <summary>Records accepted events and distributes them to connected clients.</summary>
public sealed class GlobalPump : IDisposable
{
    private readonly GlobalPumpSettings settings;

    private readonly EventPumpDiagnostics diagnostics;
    private readonly CancellationTokenSource stop = new();
    private readonly FileStream journal;
    private readonly StreamWriter writer;
    private int hasRun;
    private int disposed;

    /// <summary>Identifies this server instance for client restart detection.</summary>
    public Guid ServerInstanceId { get; } = Guid.NewGuid();

    /// <summary>Exposes the service endpoint, journal, and logging settings.</summary>
    public GlobalPumpSettings Settings => settings;
    /// <summary>Exposes event counts, logging controls, and service errors.</summary>
    public EventPumpDiagnostics Diagnostics => diagnostics;
    /// <summary>Exposes registered clients, subscription patterns, and heartbeat status.</summary>
    public SubscriberRegistry Subscribers { get; } = new();

    /// <summary>Runs optional host integrations once per service polling cycle.</summary>
    public event Action? Tick;

    /// <summary>Creates the service and opens its append-only journal using the supplied settings.</summary>
    public GlobalPump(GlobalPumpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
        diagnostics = new(settings.Logging);
        diagnostics.Log += Console.WriteLine;
        diagnostics.Error += error =>
            Console.Error.WriteLine($"{error.Timestamp:O} {error.Operation}: {error.Message}");

        var parent = Path.GetDirectoryName(Path.GetFullPath(settings.JournalPath))!;
        Directory.CreateDirectory(parent);

        journal = new FileStream(settings.JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        writer = new StreamWriter(journal) { AutoFlush = true };
    }

    /// <summary>Binds the endpoints and processes registrations and journaled publications until stopped.</summary>
    public void Run()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (Interlocked.Exchange(ref hasRun, 1) != 0)
        {
            throw new InvalidOperationException("Create a new GlobalPump instance for each server run.");
        }

        ResponseSocket? intake = null;
        ResponseSocket? control = null;
        PublisherSocket? outbound = null;
        PumpAdvertisements? advertisements = null;
        try
        {
            intake = OpenResponse(settings.PublishEndpoint);
            control = OpenResponse(settings.ControlEndpoint);
            outbound = OpenPublisher();
            if (settings.Discovery.Enabled) advertisements = new PumpAdvertisements(settings, ServerInstanceId, diagnostics);

            while (!stop.IsCancellationRequested)
            {
                if (TryReceive(ref control, settings.ControlEndpoint, TimeSpan.Zero, out var registrationJson))
                {
                    var reply = HandleRegistration(registrationJson!);
                    SendReply(ref control, settings.ControlEndpoint, reply);
                }

                foreach (Action observer in Tick?.GetInvocationList() ?? Array.Empty<Delegate>())
                {
                    try
                    {
                        observer();
                    }
                    catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                    {
                        diagnostics.Failed("Monitoring", ex);
                    }
                }

                if (!TryReceive(ref intake, settings.PublishEndpoint, TimeSpan.FromMilliseconds(100), out var json))
                {
                    continue;
                }

                EventMessage message;
                try
                {
                    message = JsonSerializer.Deserialize<EventMessage>(json!)
                        ?? throw new InvalidDataException("Null event.");
                    if (message.Id == Guid.Empty || string.IsNullOrWhiteSpace(message.Name))
                    {
                        throw new InvalidDataException("Invalid event.");
                    }
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    diagnostics.Failed("PublishValidation", ex);
                    SendReply(ref intake, settings.PublishEndpoint, "ERROR: " + ex.Message);
                    continue;
                }

                // Journal failures are critical: never acknowledge data we failed to persist.
                writer.WriteLine(json);
                journal.Flush(flushToDisk: true);
                SendReply(ref intake, settings.PublishEndpoint, message.Id.ToString("D"));
                diagnostics.PublishedEvent(message);
                try
                {
                    outbound.SendFrame(json!);
                }
                catch (NetMQException ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    // Acceptance was already acknowledged; do not attempt a second REP reply.
                    diagnostics.Failed("Broadcast", ex);
                    outbound.Dispose();
                    outbound = null;
                    outbound = OpenPublisher();
                }
            }
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            diagnostics.Failed("ServerFatal", ex);
            throw;
        }
        finally
        {
            advertisements?.Dispose();
            intake?.Dispose();
            control?.Dispose();
            outbound?.Dispose();
        }
    }

    private static ResponseSocket OpenResponse(string endpoint)
    {
        var socket = new ResponseSocket();
        try
        {
            socket.Options.Linger = TimeSpan.Zero;
            socket.Bind(endpoint);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private PublisherSocket OpenPublisher()
    {
        var socket = new PublisherSocket();
        try
        {
            socket.Options.Linger = TimeSpan.Zero;
            socket.Bind(settings.SubscribeEndpoint);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private bool TryReceive(ref ResponseSocket? socket, string endpoint, TimeSpan timeout, out string? json)
    {
        try
        {
            return socket!.TryReceiveFrameString(timeout, out json);
        }
        catch (NetMQException ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            diagnostics.Failed("Receive", ex);
            ResetResponse(ref socket, endpoint);
            json = null;
            return false;
        }
    }

    private void SendReply(ref ResponseSocket? socket, string endpoint, string reply)
    {
        try
        {
            socket!.SendFrame(reply);
        }
        catch (NetMQException ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            diagnostics.Failed("Reply", ex);
            ResetResponse(ref socket, endpoint);
        }
    }

    private static void ResetResponse(ref ResponseSocket? socket, string endpoint)
    {
        socket?.Dispose();
        socket = null;
        socket = OpenResponse(endpoint);
    }

    private string HandleRegistration(string json)
    {
        try
        {
            var request = JsonSerializer.Deserialize<SubscriberControlRequest>(json)
                ?? throw new InvalidDataException("Null registration.");

            if (request.List)
            {
                return JsonSerializer.Serialize(Subscribers.GetRegistrations());
            }

            if (request.Unregister)
            {
                Subscribers.Unregister(request.ClientId);
            }
            else
            {
                Subscribers.Register(request);
            }

            return request.IncludeServerInstance
                ? JsonSerializer.Serialize(new SubscriberControlReply(request.ClientId, ServerInstanceId))
                : request.ClientId.ToString("D");
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            diagnostics.Failed("Registration", ex);
            return "ERROR: " + ex.Message;
        }
    }

    /// <summary>Requests that the service polling loop stop.</summary>
    public void Stop()
    {
        stop.Cancel();
    }

    /// <summary>Requests shutdown and releases the journal and cancellation resources.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }
        stop.Cancel();
        writer.Dispose();
        journal.Dispose();
        stop.Dispose();
    }
}



