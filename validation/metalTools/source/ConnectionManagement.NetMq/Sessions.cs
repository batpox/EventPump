namespace metalTools.ConnectionManagement.NetMq;

/// <summary>A client registration identity; its ID should remain stable across reconnection.</summary>
/// <param name="ClientId">Stable client identity, unique among concurrently running clients.</param>
/// <param name="ClientName">Human-readable client name.</param>
/// <param name="Protocol">Application protocol/version checked by the server adapter.</param>
public sealed record SessionHello(string ClientId, string ClientName, string Protocol);
/// <summary>A server-issued session token, server instance identity and renewal duration.</summary>
/// <param name="ClientId">Registered client identity.</param>
/// <param name="SessionId">Opaque token unique to this registration.</param>
/// <param name="ServerInstanceId">Identity unique to this server registry instance.</param>
/// <param name="LeaseDuration">Maximum duration between successful renewals.</param>
public sealed record SessionLease(string ClientId, string SessionId, string ServerInstanceId, TimeSpan LeaseDuration);
/// <summary>The token required to renew or release a session.</summary>
/// <param name="ClientId">Registered client identity.</param>
/// <param name="SessionId">Server-issued registration token.</param>
/// <param name="ServerInstanceId">Server instance that issued the token.</param>
public sealed record SessionRenewal(string ClientId, string SessionId, string ServerInstanceId);
/// <summary>A health snapshot of an active client registration.</summary>
/// <param name="Lease">Current client lease.</param>
/// <param name="ClientName">Registered client display name.</param>
/// <param name="LastHeartbeatUtc">Informational UTC time of the last successful renewal.</param>
public sealed record SessionSnapshot(SessionLease Lease, string ClientName, DateTimeOffset LastHeartbeatUtc);

/// <summary>A thread-safe server-side lease registry. Expiration is measured with a monotonic clock.</summary>
public sealed class SessionRegistry
{
    private readonly object gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly TimeProvider clock;
    private readonly TimeSpan duration;
    private readonly int maximumClients;
    /// <summary>Unique identity of this server process instance.</summary>
    public string ServerInstanceId { get; } = Guid.NewGuid().ToString("N");
    /// <summary>Create a registry with a positive lease duration and optional test clock and a default limit of 1024 clients.</summary>
    public SessionRegistry(TimeSpan? leaseDuration = null, TimeProvider? timeProvider = null, int maximumClients = 1024)
    {
        duration = leaseDuration ?? TimeSpan.FromSeconds(20);
        if (duration <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        if (maximumClients < 1) throw new ArgumentOutOfRangeException(nameof(maximumClients));
        this.maximumClients = maximumClients;
        clock = timeProvider ?? TimeProvider.System;
    }
    /// <summary>Register or replace a client session; a previous token for this client becomes invalid.</summary>
    public SessionLease Register(SessionHello hello)
    {
        ArgumentNullException.ThrowIfNull(hello);
        ArgumentException.ThrowIfNullOrWhiteSpace(hello.ClientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(hello.ClientName);
        var lease = new SessionLease(hello.ClientId, Guid.NewGuid().ToString("N"), ServerInstanceId, duration);
        lock (gate)
        {
            if (!entries.ContainsKey(hello.ClientId) && entries.Count >= maximumClients)
                throw new InvalidOperationException("The client registration limit has been reached.");
            entries[hello.ClientId] = new Entry(lease, hello.ClientName, clock.GetUtcNow(), clock.GetTimestamp());
        }
        return lease;
    }
    /// <summary>Renew an unexpired matching session; return false for stale, replaced or foreign tokens.</summary>
    public bool Renew(SessionRenewal renewal)
    {
        ArgumentNullException.ThrowIfNull(renewal);
        lock (gate)
        {
            if (!entries.TryGetValue(renewal.ClientId, out var entry) || !Matches(entry, renewal) || Expired(entry)) return false;
            entries[renewal.ClientId] = entry with { Utc = clock.GetUtcNow(), Timestamp = clock.GetTimestamp() };
            return true;
        }
    }
    /// <summary>Remove a matching session without allowing a stale token to release its replacement.</summary>
    public bool Release(SessionRenewal renewal)
    {
        ArgumentNullException.ThrowIfNull(renewal);
        lock (gate) return entries.TryGetValue(renewal.ClientId, out var entry) && Matches(entry, renewal) && entries.Remove(renewal.ClientId);
    }
    /// <summary>Remove expired registrations and return their snapshots for application resource cleanup.</summary>
    public IReadOnlyList<SessionSnapshot> Expire()
    {
        lock (gate)
        {
            var expired = entries.Values.Where(Expired).ToArray();
            foreach (var entry in expired) entries.Remove(entry.Lease.ClientId);
            return expired.Select(Snapshot).ToArray();
        }
    }
    /// <summary>Return active registrations without exposing mutable registry storage.</summary>
    public IReadOnlyList<SessionSnapshot> GetSnapshot()
    {
        lock (gate) return entries.Values.Where(e => !Expired(e)).Select(Snapshot).ToArray();
    }
    private bool Expired(Entry entry) => clock.GetElapsedTime(entry.Timestamp) >= duration;
    private static bool Matches(Entry e, SessionRenewal r) => e.Lease.SessionId == r.SessionId && e.Lease.ServerInstanceId == r.ServerInstanceId;
    private static SessionSnapshot Snapshot(Entry e) => new(e.Lease, e.Name, e.Utc);
    private sealed record Entry(SessionLease Lease, string Name, DateTimeOffset Utc, long Timestamp);
}

/// <summary>Application-specific encoding of session handshake, heartbeat and release over a NetMQ channel.</summary>
public interface INetMqSessionProtocol
{
    /// <summary>Verify the application's protocol and obtain a server-issued session lease.</summary>
    Task<SessionLease> HandshakeAsync(NetMqRequestChannel channel, SessionHello hello, CancellationToken cancellationToken);
    /// <summary>Renew the session or throw if it no longer belongs to the current server instance.</summary>
    Task HeartbeatAsync(NetMqRequestChannel channel, SessionRenewal renewal, CancellationToken cancellationToken);
    /// <summary>Best-effort explicit release; leases also expire after an ungraceful disconnect.</summary>
    Task ReleaseAsync(NetMqRequestChannel channel, SessionRenewal renewal, CancellationToken cancellationToken);
}

/// <summary>A verified application session owning its NetMQ channel.</summary>
public sealed class NetMqClientSession : IAsyncDisposable
{
    private readonly INetMqSessionProtocol protocol;
    private int disposed;
    /// <summary>The channel used for both session management and application requests.</summary>
    public NetMqRequestChannel Channel { get; }
    /// <summary>The lease returned by the application handshake.</summary>
    public SessionLease Lease { get; }
    /// <summary>The session endpoint.</summary>
    public string Endpoint => Channel.Endpoint;
    private NetMqClientSession(NetMqRequestChannel channel, INetMqSessionProtocol protocol, SessionLease lease)
        => (Channel, this.protocol, Lease) = (channel, protocol, lease);
    /// <summary>Connect and handshake; dispose the owned channel if verification fails.</summary>
    public static async Task<NetMqClientSession> ConnectAsync(string endpoint, INetMqSessionProtocol protocol, SessionHello hello, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(protocol);
        ArgumentNullException.ThrowIfNull(hello);
        var channel = new NetMqRequestChannel(endpoint);
        try
        {
            var lease = await protocol.HandshakeAsync(channel, hello, cancellationToken).ConfigureAwait(false);
            if (lease is null || lease.ClientId != hello.ClientId || string.IsNullOrWhiteSpace(lease.SessionId) || string.IsNullOrWhiteSpace(lease.ServerInstanceId) || lease.LeaseDuration <= TimeSpan.Zero)
                throw new SessionRejectedException("The server returned an invalid session lease.");
            return new(channel, protocol, lease);
        }
        catch { await channel.DisposeAsync().ConfigureAwait(false); throw; }
    }
    /// <summary>Renew this session using the application's heartbeat protocol.</summary>
    public Task HeartbeatAsync(CancellationToken cancellationToken = default) => protocol.HeartbeatAsync(Channel, Renewal(), cancellationToken);
    /// <summary>Release the lease with a bounded attempt, then dispose the channel.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
        try { await protocol.ReleaseAsync(Channel, Renewal(), deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false); }
        catch { /* A crashed peer is cleaned up by lease expiration. */ }
        finally { await Channel.DisposeAsync().ConfigureAwait(false); }
    }
    private SessionRenewal Renewal() => new(Lease.ClientId, Lease.SessionId, Lease.ServerInstanceId);
}

