using System.Text.Json;

namespace metalTools.ServiceDiscovery;

/// <summary>Maintains a synchronized JSON table of server registrations and expiring leases.</summary>
public sealed class RegistrationTable
{
    private readonly object gate = new();
    private readonly string path;
    private readonly TimeProvider clock;
    private List<ServiceInfo> entries;
    private TimeSpan lifetime = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private RegistrationTable(string path, TimeProvider clock)
    {
        this.path = Path.GetFullPath(path);
        this.clock = clock;
        entries = File.Exists(this.path)
            ? JsonSerializer.Deserialize<List<ServiceInfo>>(File.ReadAllText(this.path)) 
                ?? throw new InvalidDataException("The registration table must be a JSON array.")
            : new();
        foreach (var entry in entries) entry.Validate();
        if (entries.Select(entry => entry.RegistrationId).Distinct().Count() != entries.Count)
            throw new InvalidDataException("The table contains duplicate registration IDs.");
    }

    /// <summary>Loads a table from JSON, or starts empty when the file does not exist.</summary>
    public static RegistrationTable Open(string path, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new RegistrationTable(path, clock ?? TimeProvider.System);
    }

    /// <summary>Sets how long a registration remains available without renewal.</summary>
    public RegistrationTable WithLifetime(TimeSpan value)
    {
        if (value <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(value));
        lock (gate) lifetime = value;
        return this;
    }

    /// <summary>Inserts or renews a registration and stamps it using the host's UTC clock.</summary>
    public RegistrationTable Register(ServiceInfo service) => Register(service, out _);

    /// <summary>Registers an endpoint and returns the exact server-stamped entry.</summary>
    public RegistrationTable Register(ServiceInfo service, out ServiceInfo registered)
    {
        ArgumentNullException.ThrowIfNull(service);
        service.Validate();
        lock (gate)
        {
            var next = LiveEntries();
            next.RemoveAll(entry => entry.RegistrationId == service.RegistrationId);
            registered = service with { AliveUtcTimestamp = clock.GetUtcNow() };
            next.Add(registered);
            Save(next);
        }
        return this;
    }

    /// <summary>Returns live entries, optionally filtered by case-insensitive type and name.</summary>
    public IReadOnlyList<ServiceInfo> Find(string? serviceType = null, string? serviceName = null)
    {
        lock (gate)
            return LiveEntries().Where(entry =>
                (serviceType is null || string.Equals(entry.ServiceType, serviceType, StringComparison.OrdinalIgnoreCase)) &&
                (serviceName is null || string.Equals(entry.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
    }

    /// <summary>Removes the registration with the specified identifier.</summary>
    public RegistrationTable Remove(Guid registrationId)
    {
        lock (gate)
        {
            var next = new List<ServiceInfo>(entries);
            next.RemoveAll(entry => entry.RegistrationId == registrationId);
            if (next.Count != entries.Count) Save(next);
        }
        return this;
    }

    /// <summary>Removes expired registrations and persists the resulting table.</summary>
    public RegistrationTable RemoveExpired()
    {
        lock (gate)
        {
            var next = LiveEntries();
            if (next.Count != entries.Count) Save(next);
        }
        return this;
    }

    private List<ServiceInfo> LiveEntries()
    {
        var cutoff = clock.GetUtcNow() - lifetime;
        return entries.Where(entry => entry.AliveUtcTimestamp > cutoff).ToList();
    }

    private void Save(List<ServiceInfo> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next, Json);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
            entries = next;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

