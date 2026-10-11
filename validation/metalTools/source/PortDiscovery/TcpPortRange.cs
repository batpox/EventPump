namespace metalTools.PortDiscovery;

/// <summary>A validated inclusive TCP port range with preferred-first candidate ordering.</summary>
public sealed record TcpPortRange
{
    /// <summary>Creates a validated inclusive TCP port range.</summary>
    public TcpPortRange(int firstPort, int lastPort)
    {
        if (firstPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(firstPort));
        if (lastPort is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(lastPort));
        if (lastPort < firstPort)
            throw new ArgumentException("The last port must be greater than or equal to the first port.");

        FirstPort = firstPort;
        LastPort = lastPort;
    }

    /// <summary>Lowest port in the inclusive range.</summary>
    public int FirstPort { get; }

    /// <summary>Highest port in the inclusive range.</summary>
    public int LastPort { get; }

    /// <summary>Returns whether the port belongs to this range.</summary>
    public bool Contains(int port) => port >= FirstPort && port <= LastPort;

    /// <summary>Returns the preferred port first, followed by the other ports in randomized order.</summary>
    public IReadOnlyList<int> GetCandidates(int? preferredPort = null, Random? random = null)
    {
        var ports = Enumerable.Range(FirstPort, LastPort - FirstPort + 1).ToList();
        random ??= Random.Shared;

        for (int index = ports.Count - 1; index > 0; index--)
        {
            int other = random.Next(index + 1);
            (ports[index], ports[other]) = (ports[other], ports[index]);
        }

        if (preferredPort.HasValue && Contains(preferredPort.Value))
        {
            ports.Remove(preferredPort.Value);
            ports.Insert(0, preferredPort.Value);
        }

        return ports;
    }

    /// <summary>Formats a TCP endpoint address without binding the port.</summary>
    public static string BuildAddress(string host, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return $"tcp://{host}:{port}";
    }
}

