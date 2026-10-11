using metalTools.PortDiscovery;

namespace metalTools.ConnectionManagement.NetMq;

/// <summary>The application session's lifecycle state.</summary>
public enum ConnectionState
{
    /// <summary>No verified session is available; discovery will be retried.</summary>
    Waiting,
    /// <summary>An endpoint scan or handshake is in progress.</summary>
    Searching,
    /// <summary>A verified session is being renewed.</summary>
    Connected,
    /// <summary>The supervisor has been disposed.</summary>
    Stopped
}

/// <summary>A rejected application handshake or expired session.</summary>
public sealed class SessionRejectedException : Exception
{
    /// <summary>Create a rejection with a diagnostic message and optional underlying error.</summary>
    public SessionRejectedException(string message, Exception? innerException = null) : base(message, innerException) { }
}

/// <summary>Discover verified sessions; TCP connectivity alone is never a successful probe.</summary>
public static class NetMqSessionDiscovery
{
    /// <summary>Scan a bounded range, retaining one verified session and disposing all other probes.</summary>
    public static async Task<NetMqClientSession?> FindAsync(string host, TcpPortRange range,
        INetMqSessionProtocol protocol, SessionHello hello, int concurrency = 8, CancellationToken cancellationToken = default)
    {
        var result = await EndpointDiscovery.FindAsync(host, range, async (address, token) =>
        {
            try { return await NetMqClientSession.ConnectAsync(address, protocol, hello, token).ConfigureAwait(false); }
            catch (TimeoutException) { return null; }
            catch (SessionRejectedException) { return null; }
        }, concurrency, cancellationToken).ConfigureAwait(false);
        return result?.Connection;
    }
}

/// <summary>Retry discovery and renew a session, driven by the host's update loop or RunAsync. Commands are never replayed.</summary>
public sealed class NetMqConnectionSupervisor : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task<NetMqClientSession?>> connect;
    private readonly TimeProvider clock;
    private readonly TimeSpan retryInterval;
    private readonly TimeSpan heartbeatInterval;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private long lastAttempt;
    private long lastHeartbeat;
    private bool attempted;
    private int disposed;
    private NetMqClientSession? current;
    private volatile ConnectionState state = ConnectionState.Waiting;
    /// <summary>The current verified session; callers must not dispose it.</summary>
    public NetMqClientSession? CurrentSession => Volatile.Read(ref current);
    /// <summary>The current lifecycle state.</summary>
    public ConnectionState State => state;
    /// <summary>The last discovery or heartbeat failure, cleared on a successful handshake.</summary>
    public Exception? LastError { get; private set; }
    /// <summary>Create a supervisor with bounded retry and heartbeat intervals and an optional monotonic clock.</summary>
    public NetMqConnectionSupervisor(Func<CancellationToken, Task<NetMqClientSession?>> connectAsync,
        TimeSpan? retryInterval = null, TimeSpan? heartbeatInterval = null, TimeProvider? timeProvider = null)
    {
        connect = connectAsync ?? throw new ArgumentNullException(nameof(connectAsync));
        this.retryInterval = retryInterval ?? TimeSpan.FromSeconds(5);
        this.heartbeatInterval = heartbeatInterval ?? TimeSpan.FromSeconds(5);
        if (this.retryInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(retryInterval));
        if (this.heartbeatInterval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(heartbeatInterval));
        clock = timeProvider ?? TimeProvider.System;
    }
    /// <summary>Perform a due discovery or heartbeat. Concurrent updates are serialized; cancellation propagates.</summary>
    public async Task UpdateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown.Token);
        await gate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            if (current is not null)
            {
                var interval = TimeSpan.FromTicks(Math.Max(1, Math.Min(heartbeatInterval.Ticks, current.Lease.LeaseDuration.Ticks / 3)));
                if (clock.GetElapsedTime(lastHeartbeat) < interval) return;
                try
                {
                    await current.HeartbeatAsync(linked.Token).ConfigureAwait(false);
                    lastHeartbeat = clock.GetTimestamp();
                }
                catch (OperationCanceledException) when (linked.IsCancellationRequested) { throw; }
                catch (Exception ex) { LastError = ex; await DisconnectCoreAsync().ConfigureAwait(false); }
                return;
            }
            if (attempted && clock.GetElapsedTime(lastAttempt) < retryInterval) return;
            state = ConnectionState.Searching;
            attempted = true;
            try
            {
                current = await connect(linked.Token).ConfigureAwait(false);
                if (current is not null) { LastError = null; lastHeartbeat = clock.GetTimestamp(); }
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { throw; }
            catch (Exception ex) { LastError = ex; }
            finally { lastAttempt = clock.GetTimestamp(); state = current is null ? ConnectionState.Waiting : ConnectionState.Connected; }
        }
        finally { gate.Release(); }
    }
    /// <summary>Run periodic updates until canceled. The host may instead call UpdateAsync from its own loop.</summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown.Token);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100), clock);
        do { await UpdateAsync(linked.Token).ConfigureAwait(false); }
        while (await timer.WaitForNextTickAsync(linked.Token).ConfigureAwait(false));
    }
    /// <summary>Invalidate a failed session and wait until the retry interval before reconnecting.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await DisconnectCoreAsync().ConfigureAwait(false); }
        finally { gate.Release(); }
    }
    private async Task DisconnectCoreAsync()
    {
        var old = current;
        current = null;
        state = ConnectionState.Waiting;
        attempted = true;
        lastAttempt = clock.GetTimestamp();
        if (old is not null) await old.DisposeAsync().ConfigureAwait(false);
    }
    /// <summary>Make the next update attempt discovery immediately.</summary>
    public async Task RetryAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { attempted = false; }
        finally { gate.Release(); }
        await UpdateAsync(cancellationToken).ConfigureAwait(false);
    }
    /// <summary>Cancel pending discovery, release the active session and await channel cleanup.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) shutdown.Cancel();
        await gate.WaitAsync().ConfigureAwait(false);
        try { await DisconnectCoreAsync().ConfigureAwait(false); state = ConnectionState.Stopped; }
        finally { gate.Release(); }
    }
}

