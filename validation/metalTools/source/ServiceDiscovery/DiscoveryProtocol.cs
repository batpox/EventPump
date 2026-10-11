using System.Buffers.Binary;
using System.Text.Json;

namespace metalTools.ServiceDiscovery;

/// <summary>Describes one discovery request over TCP.</summary>
public sealed record DiscoveryRequest
{
    /// <summary>REGISTER, HEARTBEAT, UNREGISTER or QUERY.</summary>
    public string Operation { get; init; } = "";
    /// <summary>Full endpoint description for registration or heartbeat.</summary>
    public ServiceInfo? Service { get; init; }
    /// <summary>Identifier to remove.</summary>
    public Guid RegistrationId { get; init; }
    /// <summary>Optional case-insensitive query type.</summary>
    public string? ServiceType { get; init; }
    /// <summary>Optional case-insensitive query name.</summary>
    public string? ServiceName { get; init; }
}

/// <summary>Contains a discovery result or error.</summary>
public sealed record DiscoveryResponse
{
    /// <summary>Server-stamped registration.</summary>
    public ServiceInfo? Service { get; init; }
    /// <summary>Live endpoints returned by a query.</summary>
    public ServiceInfo[]? Services { get; init; }
    /// <summary>Error message; null indicates success.</summary>
    public string? Error { get; init; }
}

/// <summary>Frames UTF-8 JSON with a four-byte big-endian byte length.</summary>
public static class DiscoveryProtocol
{
    /// <summary>Maximum JSON frame size, in bytes.</summary>
    public const int MaximumFrameSize = 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Writes one bounded JSON frame.</summary>
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, Json);
        if (body.Length > MaximumFrameSize) throw new InvalidDataException("Discovery frame is too large.");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, body.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(body, token);
    }

    /// <summary>Reads a complete frame even when TCP splits it across packets.</summary>
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token = default)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaximumFrameSize) throw new InvalidDataException("Invalid discovery frame length.");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, token);
        return JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException("Empty discovery message.");
    }
}

