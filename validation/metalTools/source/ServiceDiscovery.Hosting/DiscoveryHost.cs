using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using metalTools.ServiceDiscovery;

namespace metalTools.ServiceDiscovery.Hosting;

/// <summary>Hosts the metalBlender TCP discovery table and expiration worker.</summary>
public sealed class DiscoveryHost : IAsyncDisposable, IDisposable
{
    private readonly TcpListener listener;
    private readonly RegistrationTable table;
    private readonly TimeSpan cleanup;
    private readonly CancellationTokenSource stop = new();
    private readonly ConcurrentDictionary<long, Task> clients = new();
    private Task? accepting;
    private Task? expiring;
    private long nextClient;
    private readonly ILogger<DiscoveryHost> logger;
    private readonly object lifecycleGate = new();
    private Task? stopping;
    private Task? disposal;
    private Task? completion;

    /// <summary>Observes listener and expiry task failures so a supervising host can stop the application.</summary>
    public Task Completion => completion ?? throw new InvalidOperationException("Host has not started.");

    private DiscoveryHost(IPAddress address, int port, RegistrationTable table, TimeSpan cleanup, ILogger<DiscoveryHost>? logger)
    {
        listener = new TcpListener(address, port);
        this.table = table;
        this.cleanup = cleanup;
        this.logger = logger ?? NullLogger<DiscoveryHost>.Instance;
    }

    /// <summary>Actual bound address and port, available after startup.</summary>
    public IPEndPoint Endpoint => (IPEndPoint)listener.LocalEndpoint;

    /// <summary>Creates a host using --Discovery:Address, Port, TablePath, LifetimeSeconds and CleanupSeconds.</summary>
    public static DiscoveryHost Create(string[] args)
    {
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length || !args[i].StartsWith("--Discovery:", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Use --Discovery:Key value configuration pairs.", nameof(args));
            settings[args[i][2..]] = args[i + 1];
        }
        string Get(string key, string fallback) => settings.GetValueOrDefault("Discovery:" + key, fallback);
        return Create(new DiscoveryHostOptions
        {
            Address = Get("Address", "0.0.0.0"),
            Port = int.Parse(Get("Port", DiscoveryService.DefaultPort.ToString())),
            TablePath = Get("TablePath", "discovery-services.json"),
            LifetimeSeconds = double.Parse(Get("LifetimeSeconds", "60"), System.Globalization.CultureInfo.InvariantCulture),
            CleanupSeconds = double.Parse(Get("CleanupSeconds", "10"), System.Globalization.CultureInfo.InvariantCulture)
        });
    }

    /// <summary>Creates a discovery listener from typed settings and an optional standard logger.</summary>
    public static DiscoveryHost Create(DiscoveryHostOptions settings, ILogger<DiscoveryHost>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(settings.Port));
        if (!double.IsFinite(settings.CleanupSeconds) || settings.CleanupSeconds <= 0 ||
            !double.IsFinite(settings.LifetimeSeconds) || settings.LifetimeSeconds <= 0)
            throw new ArgumentException("Discovery lifetime and cleanup interval must be positive finite seconds.");
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.TablePath);
        return new DiscoveryHost(IPAddress.Parse(settings.Address), settings.Port,
            RegistrationTable.Open(settings.TablePath).WithLifetime(TimeSpan.FromSeconds(settings.LifetimeSeconds)).RemoveExpired(),
            TimeSpan.FromSeconds(settings.CleanupSeconds), logger);
    }

    /// <summary>Starts listening and cleaning expired registrations.</summary>
    public Task StartAsync()
    {
        if (stopping is not null || disposal is not null) throw new ObjectDisposedException(nameof(DiscoveryHost));
        if (accepting is not null) throw new InvalidOperationException("Host already started.");
        listener.Start();
        accepting = AcceptAsync();
        expiring = ExpireAsync();
        completion = MonitorAsync();
        logger.LogInformation("Discovery listening on tcp://{Endpoint}", Endpoint);
        return Task.CompletedTask;
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var socket = await listener.AcceptTcpClientAsync(stop.Token);
                long id = Interlocked.Increment(ref nextClient);
                var task = HandleAsync(socket);
                clients[id] = task;
                _ = task.ContinueWith(_ => { clients.TryRemove(id, out var ignored); }, TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (SocketException) when (stop.IsCancellationRequested) { }
    }

    private async Task HandleAsync(TcpClient socket)
    {
        using (socket)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            using var stream = socket.GetStream();
            try
            {
                DiscoveryResponse response;
                try
                {
                    var request = await DiscoveryProtocol.ReadAsync<DiscoveryRequest>(stream, timeout.Token);
                    switch (request.Operation?.ToUpperInvariant())
                    {
                        case "REGISTER":
                        case "HEARTBEAT":
                            if (request.Service is null) throw new ArgumentException("A service description is required.");
                            table.Register(request.Service, out var registered);
                            response = new() { Service = registered };
                            break;
                        case "QUERY":
                            response = new() { Services = table.Find(request.ServiceType, request.ServiceName).ToArray() };
                            break;
                        case "UNREGISTER":
                            if (request.RegistrationId == Guid.Empty) throw new ArgumentException("A registration ID is required.");
                            table.Remove(request.RegistrationId);
                            response = new();
                            break;
                        default: throw new ArgumentException("Unknown discovery operation.");
                    }
                }
                catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidDataException)
                { response = new() { Error = ex.Message }; }
                catch (EndOfStreamException) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogError(ex, "Could not persist discovery registrations");
                    response = new() { Error = "Could not persist the discovery table." };
                }
                await DiscoveryProtocol.WriteAsync(stream, response, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
        }
    }

    private async Task ExpireAsync()
    {
        using var timer = new PeriodicTimer(cleanup);
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                try { table.RemoveExpired(); }
                catch (EndOfStreamException) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogError(ex, "Could not persist discovery registrations"); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task MonitorAsync()
    {
        try
        {
            var finished = await Task.WhenAny(accepting!, expiring!);
            await finished;
            if (!stop.IsCancellationRequested)
                throw new InvalidOperationException("A discovery worker stopped unexpectedly.");
        }
        catch (Exception error) when (!stop.IsCancellationRequested)
        {
            logger.LogCritical(error, "Discovery worker terminated unexpectedly");
            await stop.CancelAsync().ConfigureAwait(false);
            listener.Stop();
            throw;
        }
    }

    /// <summary>Stops listening and waits for active requests to finish; repeated calls share the same shutdown.</summary>
    public Task StopAsync()
    {
        lock (lifecycleGate) return stopping ??= StopCoreAsync();
    }

    private async Task StopCoreAsync()
    {
        await stop.CancelAsync().ConfigureAwait(false);
        listener.Stop();
        try
        {
            await Task.WhenAll(new[] { accepting, expiring, completion }.OfType<Task>()).ConfigureAwait(false);
        }
        finally
        {
            await Task.WhenAll(clients.Values).ConfigureAwait(false);
        }
    }

    /// <summary>Stops the host and releases cancellation resources asynchronously.</summary>
    public ValueTask DisposeAsync()
    {
        lock (lifecycleGate) return new ValueTask(disposal ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        try { await StopAsync().ConfigureAwait(false); }
        finally { stop.Dispose(); }
    }

    /// <summary>Stops and releases the listener when a host is disposed synchronously.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}

