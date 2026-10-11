namespace metalTools.PortDiscovery;

/// <summary>An endpoint and the caller-owned connection verified by its protocol probe.</summary>
/// <param name="Address">Verified TCP endpoint address.</param>
/// <param name="Connection">Verified connection transferred to the caller.</param>
public sealed record DiscoveredEndpoint<T>(string Address, T Connection) where T : class, IAsyncDisposable;

/// <summary>Search TCP endpoint candidates using a caller-supplied application handshake.</summary>
public static class EndpointDiscovery
{
    /// <summary>Return the first verified connection or null; dispose unsuccessful concurrent winners and propagate cancellation.</summary>
    public static async Task<DiscoveredEndpoint<T>?> FindAsync<T>(
        string host, TcpPortRange range,
        Func<string, CancellationToken, Task<T?>> probeAsync,
        int concurrency = 8, CancellationToken cancellationToken = default)
        where T : class, IAsyncDisposable
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(probeAsync);
        if (concurrency < 1) throw new ArgumentOutOfRangeException(nameof(concurrency));
        using var scan = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        DiscoveredEndpoint<T>? winner = null;
        try
        {
            await Parallel.ForEachAsync(range.GetCandidates(),
                new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = scan.Token },
                async (port, token) =>
                {
                    string address = TcpPortRange.BuildAddress(host, port);
                    // Expected connection failures must be represented as null by the probe.
                    // Unexpected application/configuration errors propagate instead of disappearing.
                    T? connection = await probeAsync(address, token).ConfigureAwait(false);
                    if (connection is null) return;
                    var found = new DiscoveredEndpoint<T>(address, connection);
                    if (token.IsCancellationRequested || Interlocked.CompareExchange(ref winner, found, null) is not null)
                        await connection.DisposeAsync().ConfigureAwait(false);
                    else
                        scan.Cancel();
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (winner is not null && !cancellationToken.IsCancellationRequested) { }
        catch
        {
            if (winner is not null) await winner.Connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        if (cancellationToken.IsCancellationRequested)
        {
            if (winner is not null) await winner.Connection.DisposeAsync().ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        return winner;
    }
}

