using System.Net.Sockets;

namespace metalTools.ServiceDiscovery;

/// <summary>Provides the static entry point for metalBlender discovery clients and server descriptions.</summary>
public static class DiscoveryService
{
    /// <summary>Default fixed port of the metalBlender discovery host.</summary>
    public const int DefaultPort = 51220;
    /// <summary>Creates a fluent description of an application server.</summary>
    public static ServiceInfo Server() => new();
    /// <summary>Creates a client for a discovery machine; TCP and port 51220 are the defaults.</summary>
    public static DiscoveryClient At(string machineName, int port = DefaultPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(machineName);
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        return At(new UriBuilder("tcp", machineName, port).Uri);
    }
    /// <summary>Creates a client using an explicit discovery TCP origin.</summary>
    public static DiscoveryClient At(Uri address) => new(address);
}

/// <summary>Registers servers and queries the remote JSON-backed discovery table.</summary>
public sealed partial class DiscoveryClient : IDisposable
{
    private readonly string host;
    private readonly int port;
    private int disposed;
    private DiscoveryLaunchOptions? automaticStartup;

    /// <summary>Enables bounded local host startup and recovery for queries and registrations.</summary>
    public DiscoveryClient WithAutomaticStartup(DiscoveryLaunchOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        options ??= new DiscoveryLaunchOptions();
        automaticStartup = new DiscoveryLaunchOptions
        {
            Enabled = options.Enabled, HostPath = options.HostPath, TablePath = options.TablePath,
            StartupTimeout = options.StartupTimeout
        };
        return this;
    }
    internal DiscoveryClient(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri || address.Scheme != "tcp" || address.Port is < 1 or > 65535)
            throw new ArgumentException("An absolute tcp://host:port address is required.", nameof(address));
        if (address.AbsolutePath != "/" && address.AbsolutePath != "" ||
            !string.IsNullOrEmpty(address.Query) || !string.IsNullOrEmpty(address.Fragment) ||
            !string.IsNullOrEmpty(address.UserInfo))
            throw new ArgumentException("Use the discovery origin without a path, credentials, query or fragment.", nameof(address));
        host = address.IdnHost.Trim('[', ']');
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) host = "127.0.0.1";
        port = address.Port;
    }

    private async Task<DiscoveryResponse> SendAsync(DiscoveryRequest request, CancellationToken token)
    {
        try { return await SendCoreAsync(request, token).ConfigureAwait(false); }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (error is SocketException || error is IOException { InnerException: SocketException } || error is OperationCanceledException) &&
            request.Operation != "UNREGISTER" && automaticStartup is { Enabled: true } && IsLocalOrigin)
        {
            // Registration IDs make a retried REGISTER idempotent. Never relaunch during shutdown.
            await EnsureRunningAsync(automaticStartup, token).ConfigureAwait(false);
            return await SendCoreAsync(request, token).ConfigureAwait(false);
        }
    }

    private async Task<DiscoveryResponse> SendCoreAsync(DiscoveryRequest request, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var socket = new TcpClient();
        await socket.ConnectAsync(host, port, timeout.Token);
        using var stream = socket.GetStream();
        await DiscoveryProtocol.WriteAsync(stream, request, timeout.Token);
        var response = await DiscoveryProtocol.ReadAsync<DiscoveryResponse>(stream, timeout.Token);
        if (response.Error is not null) throw new InvalidDataException(response.Error);
        return response;
    }

    /// <summary>Registers once; repeated calls with the same ID renew the server's alive timestamp.</summary>
    public async Task<ServiceInfo> RegisterAsync(ServiceInfo service, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        service.Validate();
        var response = await SendAsync(new DiscoveryRequest { Operation = "REGISTER", Service = service }, cancellationToken);
        return response.Service ?? throw new InvalidDataException("The discovery host returned no registration.");
    }

    /// <summary>Registers now and renews periodically until the returned lease is disposed.</summary>
    public async Task<DiscoveryRegistration> KeepAliveAsync(
        ServiceInfo service, TimeSpan? interval = null, CancellationToken cancellationToken = default)
    {
        var period = interval ?? TimeSpan.FromSeconds(15);
        if (period <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        var registered = await RegisterAsync(service, cancellationToken);
        return new DiscoveryRegistration(this, registered, period, cancellationToken);
    }

    /// <summary>Returns live servers, optionally filtered by case-insensitive service type and name.</summary>
    public async Task<IReadOnlyList<ServiceInfo>> FindAsync(
        string? serviceType = null, string? serviceName = null, CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(new DiscoveryRequest {
            Operation = "QUERY", ServiceType = serviceType, ServiceName = serviceName
        }, cancellationToken);
        return response.Services ?? throw new InvalidDataException("The discovery host returned no service table.");
    }

    /// <summary>Removes one registration immediately instead of waiting for expiry.</summary>
    public async Task UnregisterAsync(Guid registrationId, CancellationToken cancellationToken = default)
    {
        await SendAsync(new DiscoveryRequest { Operation = "UNREGISTER", RegistrationId = registrationId }, cancellationToken);
    }

    /// <summary>Prevents further requests after all keep-alive leases have been disposed.</summary>
    public void Dispose() => Interlocked.Exchange(ref disposed, 1);

}

/// <summary>Maintains one registration's heartbeat and unregisters it on graceful shutdown.</summary>
public sealed class DiscoveryRegistration : IAsyncDisposable
{
    private readonly DiscoveryClient client;
    private readonly CancellationTokenSource stop;
    private readonly Task renewal;
    private int disposed;
    private Exception? lastError;

    internal DiscoveryRegistration(DiscoveryClient client, ServiceInfo service, TimeSpan interval, CancellationToken token)
    {
        this.client = client;
        Service = service;
        stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        renewal = RenewAsync(interval);
    }

    /// <summary>Describes the registered endpoint; the server refreshes its table timestamp on every renewal.</summary>
    public ServiceInfo Service { get; }
    /// <summary>Reports the latest heartbeat or shutdown error; a successful renewal clears it.</summary>
    public Exception? LastError => Volatile.Read(ref lastError);

    private async Task RenewAsync(TimeSpan interval)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stop.Token))
            {
                try
                {
                    await client.RegisterAsync(Service, stop.Token);
                    Volatile.Write(ref lastError, null);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                catch (Exception ex) { Volatile.Write(ref lastError, ex); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    /// <summary>Stops renewal and attempts immediate removal; expiry handles an unreachable registry.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stop.CancelAsync();
        await renewal;
        try { await client.UnregisterAsync(Service.RegistrationId); }
        catch (Exception ex) { Volatile.Write(ref lastError, ex); }
        stop.Dispose();
    }
}


