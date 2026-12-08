using metalTools.PortDiscovery;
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
    /// <summary>Allocates the three TCP listeners from the shared port pool when enabled.</summary>
    public bool UsePortPool { get; set; }
    /// <summary>Sets the first port of an optional inclusive pool.</summary>
    public int? FirstPort { get; set; }
    /// <summary>Sets the last port of an optional inclusive pool.</summary>
    public int? LastPort { get; set; }
    /// <summary>Sets the file used to record accepted events before acknowledgment.</summary>
    public string JournalPath { get; set; } = "eventpump-journal.jsonl";
    /// <summary>Sets the standalone service's LoggerLite diagnostics directory, or null for console diagnostics only.</summary>
    public string? DiagnosticsDirectory { get; set; } = "logs";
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
        if (settings.Logging.Sink is null)
        {
            diagnostics.Log += Console.WriteLine;
            diagnostics.Error += error =>
                Console.Error.WriteLine($"{error.Timestamp:O} {error.Operation}: {error.Message}");
        }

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
            TcpPortRange? range = GetPortRange();
            intake = OpenEndpoint(settings.PublishEndpoint, range, OpenResponse, out string publishEndpoint);
            control = OpenEndpoint(settings.ControlEndpoint, range, OpenResponse, out string controlEndpoint);
            outbound = OpenEndpoint(settings.SubscribeEndpoint, range, OpenPublisher, out string subscribeEndpoint);
            var endpoints = new PumpEndpoints(publishEndpoint, subscribeEndpoint, controlEndpoint);
            if (settings.Discovery.Enabled)
                advertisements = new PumpAdvertisements(settings.Discovery, endpoints, ServerInstanceId, diagnostics);

            var startup = $"GlobalPump {ServerInstanceId} listening on {publishEndpoint}, {subscribeEndpoint}, {controlEndpoint}.";
            Console.WriteLine($"{DateTimeOffset.UtcNow:O} {startup}");
            diagnostics.Status(startup);

            while (!stop.IsCancellationRequested)
            {
                if (TryReceive(ref control, controlEndpoint, TimeSpan.Zero, out var registrationJson))
                {
                    var reply = HandleRegistration(registrationJson!);
                    SendReply(ref control, controlEndpoint, reply);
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

                if (!TryReceive(ref intake, publishEndpoint, TimeSpan.FromMilliseconds(100), out var json))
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
                    SendReply(ref intake, publishEndpoint, "ERROR: " + ex.Message);
                    continue;
                }

                // Journal failures are critical: never acknowledge data we failed to persist.
                writer.WriteLine(json);
                journal.Flush(flushToDisk: true);
                SendReply(ref intake, publishEndpoint, message.Id.ToString("D"));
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
                    outbound = OpenPublisher(subscribeEndpoint);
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
            try { advertisements?.Dispose(); }
            finally
            {
                intake?.Dispose();
                control?.Dispose();
                outbound?.Dispose();
            }
        }
    }

    private TcpPortRange? GetPortRange()
    {
        if (!settings.UsePortPool) return null;
        if (!settings.Discovery.Enabled)
            throw new InvalidOperationException("Pooled endpoints require registry discovery.");
        if (settings.FirstPort is int first && settings.LastPort is int last)
            return new TcpPortRange(first, last);
        if (settings.FirstPort.HasValue || settings.LastPort.HasValue)
            throw new ArgumentException("Set both FirstPort and LastPort for an explicit pool.");
        return null;
    }

    private T OpenEndpoint<T>(string configuredEndpoint, TcpPortRange? range, Func<string, T> open,
        out string boundEndpoint) where T : NetMQSocket
    {
        if (!settings.UsePortPool)
        {
            boundEndpoint = configuredEndpoint;
            return open(boundEndpoint);
        }

        string endpoint = configuredEndpoint.StartsWith("tcp://*:", StringComparison.Ordinal)
            ? configuredEndpoint.Replace("tcp://*:", "tcp://0.0.0.0:", StringComparison.Ordinal)
            : configuredEndpoint;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "tcp" || uri.Port < 1)
            throw new ArgumentException("Pooled binding requires a TCP endpoint with a port.", nameof(configuredEndpoint));

        string selectedEndpoint = "";
        T? socket = null;
        bool TryBind(int port)
        {
            string candidate = TcpPortRange.BuildAddress(uri.Host, port);
            try
            {
                socket = open(candidate);
                selectedEndpoint = candidate;
                return true;
            }
            catch (AddressAlreadyInUseException)
            {
                return false;
            }
        }

        if (range is not null)
            PortBinder.Bind(range, TryBind, uri.Port);
        else
        {
            // Compatibility with the released PortDiscovery package until it includes the default overload.
            PortBinder.Bind(new TcpPortRange(1024, 65535), port => !DefaultExcludedPorts.Contains(port) && TryBind(port));
        }
        boundEndpoint = selectedEndpoint;
        return socket!;
    }

    private static readonly HashSet<int> DefaultExcludedPorts =
    [
        1433, 1521, 1883, 2049, 2375, 2376, 3000, 3306, 3389, 5000, 5001,
        5432, 5672, 5900, 6379, 8000, 8080, 8443, 8883, 9000, 9090, 9200, 27017
    ];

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

    private static PublisherSocket OpenPublisher(string endpoint)
    {
        var socket = new PublisherSocket();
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



