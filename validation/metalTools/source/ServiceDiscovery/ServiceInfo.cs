using System.Net;
using System.Text.Json.Serialization;

namespace metalTools.ServiceDiscovery;

/// <summary>Describes one server endpoint advertised through the discovery table.</summary>
public sealed record ServiceInfo
{
    /// <summary>Identifies one registration independently of its endpoint or name.</summary>
    [JsonPropertyName("registration-id")]
    public Guid RegistrationId { get; init; } = Guid.NewGuid();
    /// <summary>Names the machine hosting the server.</summary>
    [JsonPropertyName("machine-name")]
    public string MachineName { get; init; } = Environment.MachineName;
    /// <summary>Contains the reachable IPv4 or IPv6 address advertised by the server.</summary>
    [JsonPropertyName("ip-address")]
    public string IpAddress { get; init; } = "";
    /// <summary>Identifies the endpoint protocol, such as tcp, http or https.</summary>
    [JsonPropertyName("protocol")]
    public string Protocol { get; init; } = "tcp";
    /// <summary>Identifies the application service type, such as LiveUi or EventPump.Control.</summary>
    [JsonPropertyName("service-type")]
    public string ServiceType { get; init; } = "";
    /// <summary>Names the server instance for client selection.</summary>
    [JsonPropertyName("service-name")]
    public string ServiceName { get; init; } = "";
    /// <summary>Contains the port on which the application server is already listening.</summary>
    [JsonPropertyName("port-number")]
    public int PortNumber { get; init; }
    /// <summary>Records the last accepted registration using the discovery host's UTC clock.</summary>
    [JsonPropertyName("alive-utc-timestamp")]
    public DateTimeOffset AliveUtcTimestamp { get; init; }

    /// <summary>Sets the service type.</summary>
    public ServiceInfo OfType(string value) => this with { ServiceType = value };
    /// <summary>Sets the service instance name.</summary>
    public ServiceInfo Named(string value) => this with { ServiceName = value };
    /// <summary>Sets the machine name.</summary>
    public ServiceInfo OnMachine(string value) => this with { MachineName = value };
    /// <summary>Sets the reachable IP address and actual listening port.</summary>
    public ServiceInfo At(string ipAddress, int port) => this with { IpAddress = ipAddress, PortNumber = port };
    /// <summary>Sets the endpoint protocol.</summary>
    public ServiceInfo UsingProtocol(string value) => this with { Protocol = value };
    /// <summary>Uses a caller-supplied stable registration identifier.</summary>
    public ServiceInfo IdentifiedBy(Guid value) => this with { RegistrationId = value };

    internal void Validate()
    {
        if (RegistrationId == Guid.Empty) throw new ArgumentException("Registration ID is required.");
        ArgumentException.ThrowIfNullOrWhiteSpace(MachineName);
        ArgumentException.ThrowIfNullOrWhiteSpace(ServiceType);
        ArgumentException.ThrowIfNullOrWhiteSpace(ServiceName);
        ArgumentException.ThrowIfNullOrWhiteSpace(Protocol);
        if (!IPAddress.TryParse(IpAddress, out _)) throw new ArgumentException("A valid IP address is required.");
        if (PortNumber is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(PortNumber));
    }
}

