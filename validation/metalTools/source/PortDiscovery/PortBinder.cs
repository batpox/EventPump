namespace metalTools.PortDiscovery;

/// <summary>Selects a port by binding the caller's actual server within a TCP range.</summary>
public static class PortBinder
{
    /// <summary>Tries the preferred port first, then other candidates, and returns the successfully bound port.</summary>
    /// <param name="range">Inclusive range of candidate ports.</param>
    /// <param name="tryBind">Binds and retains the server on success; returns false for an unavailable port without retaining resources.</param>
    /// <param name="preferredPort">Optional first candidate; ignored when outside the range.</param>
    /// <returns>The port retained by the caller's successful bind.</returns>
    /// <exception cref="ArgumentNullException">The range or callback is null.</exception>
    /// <exception cref="InvalidOperationException">No candidate could be bound.</exception>
    /// <remarks>Callback exceptions propagate immediately. The caller owns the bound server and its lifetime.</remarks>
    public static int Bind(TcpPortRange range, Func<int, bool> tryBind, int? preferredPort = null)
    {
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(tryBind);

        foreach (int port in range.GetCandidates(preferredPort))
        {
            if (tryBind(port))
                return port;
        }

        throw new InvalidOperationException(
            $"Could not bind any TCP port in the inclusive range {range.FirstPort}-{range.LastPort}.");
    }
}

