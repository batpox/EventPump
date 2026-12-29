namespace EventPumpCore;

/// <summary>Describes the complete subscription set reported by one client.</summary>
/// <param name="ClientId">Identifies this client instance.</param>
/// <param name="Process">Identifies the registered client process.</param>
/// <param name="Patterns">Contains the client's complete reported subscription pattern set.</param>
/// <param name="LastSeenUtc">Records the latest registration or heartbeat time in UTC.</param>
/// <param name="IsActive">Indicates whether the latest heartbeat falls within the registry's active window.</param>
public sealed record SubscriberRegistration(
    Guid ClientId,
    string Process,
    string[] Patterns,
    DateTimeOffset LastSeenUtc,
    bool IsActive);

/// <summary>Accepts client registrations and exposes recent subscription snapshots.</summary>
public sealed class SubscriberRegistry
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, Registration> clients = new();

    /// <summary>Defines how recently a client must report a heartbeat to be active.</summary>
    public TimeSpan ActiveWindow { get; } = TimeSpan.FromSeconds(15);

    /// <summary>Counts all registered clients, including inactive clients.</summary>
    public int ClientCount
    {
        get
        {
            lock (gate)
            {
                return clients.Count;
            }
        }
    }

    /// <summary>Counts clients with a heartbeat inside the active window.</summary>
    public int ActiveClientCount
    {
        get
        {
            lock (gate)
            {
                var cutoff = DateTimeOffset.UtcNow - ActiveWindow;
                return clients.Values.Count(client => client.LastSeenUtc >= cutoff);
            }
        }
    }

    /// <summary>Returns a process-sorted snapshot of registered clients with current heartbeat activity.</summary>
    public IReadOnlyList<SubscriberRegistration> GetRegistrations()
    {
        lock (gate)
        {
            var cutoff = DateTimeOffset.UtcNow - ActiveWindow;
            return clients.Values
                .Select(client => new SubscriberRegistration(
                    client.ClientId,
                    client.Process,
                    client.Patterns.ToArray(),
                    client.LastSeenUtc,
                    client.LastSeenUtc >= cutoff))
                .OrderBy(client => client.Process, StringComparer.OrdinalIgnoreCase)
                .ThenBy(client => client.ClientId)
                .ToArray();
        }
    }

    internal void Register(SubscriberControlRequest request)
    {
        if (request.ClientId == Guid.Empty || string.IsNullOrWhiteSpace(request.Process))
        {
            throw new InvalidDataException("ClientId and Process are required.");
        }

        var patterns = request.Patterns ?? Array.Empty<string>();
        if (patterns.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException("Subscription patterns cannot be empty.");
        }

        lock (gate)
        {
            clients[request.ClientId] = new Registration(
                request.ClientId,
                request.Process,
                patterns.ToArray(),
                DateTimeOffset.UtcNow);
        }
    }

    internal void Unregister(Guid clientId)
    {
        lock (gate)
        {
            clients.Remove(clientId);
        }
    }

    private sealed record Registration(
        Guid ClientId,
        string Process,
        string[] Patterns,
        DateTimeOffset LastSeenUtc);
}

/// <summary>Reports a client's full subscription set or unregisters it on shutdown.</summary>
internal sealed record SubscriberControlRequest(
    Guid ClientId,
    string Process,
    string[] Patterns,
    bool Unregister = false,
    bool List = false,
    bool IncludeServerInstance = false);

/// <summary>Confirms registration and identifies the currently running server instance.</summary>
internal sealed record SubscriberControlReply(Guid ClientId, Guid ServerInstanceId);


