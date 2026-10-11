using System.Collections.Concurrent;
using System.Threading.Channels;

namespace metalTools.LoggerLite;

/// <summary>Buffers log entries, stores recent snapshots, and archives batches to sinks.</summary>
public sealed class BufferedLogger : ILoggerLite, ILogActivityFeed, IAsyncDisposable
{
    private readonly LogEntryFactory factory;
    private readonly ILogSink[] sinks;
    private readonly Channel<LogEntry> channel;
    private readonly CancellationTokenSource cts = new();

    private readonly int flushBatchMax;
    private readonly TimeSpan flushInterval;

    private readonly ConcurrentQueue<LogEntry> recentEntries = new();
    private readonly int recentLimit;

    private readonly Task worker;
    private long backpressureDropCount;
    private long sinkFailureEntryCount;

    /// <summary>Number of entries dropped when the bounded channel could not retain them.</summary>
    public long BackpressureDropCount => Interlocked.Read(ref backpressureDropCount);
    /// <summary>Number of entry writes that failed at archive sinks.</summary>
    public long SinkFailureEntryCount => Interlocked.Read(ref sinkFailureEntryCount);

    /// <summary>Creates a bounded buffered logger with a recent activity feed.</summary>
    public BufferedLogger(
        LogEntryFactory factory,
        IEnumerable<ILogSink> sinks,
        TimeSpan flushInterval,
        int flushBatchMax = 1024,
        int channelCapacity = 50_000,
        int recentLimit = 400)
    {
        if (flushInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(flushInterval));

        if (flushBatchMax <= 0)
            throw new ArgumentOutOfRangeException(nameof(flushBatchMax));

        if (channelCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(channelCapacity));

        if (recentLimit <= 0)
            throw new ArgumentOutOfRangeException(nameof(recentLimit));

        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
        this.sinks = (sinks ?? throw new ArgumentNullException(nameof(sinks))).ToArray();
        this.flushInterval = flushInterval;
        this.flushBatchMax = flushBatchMax;
        this.recentLimit = recentLimit;

        channel = Channel.CreateBounded<LogEntry>(
            new BoundedChannelOptions(channelCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropWrite,
            },
            itemDropped: entry =>
            {
                Interlocked.Increment(ref backpressureDropCount);
                factory.ReturnLogEntryToPool(entry);
            });

        worker = Task.Run(WorkerAsync);
    }

    /// <inheritdoc/>
    public void Log(string message) => Log(message, category: null);

    /// <inheritdoc/>
    public void Log(string message, string? category)
    {
        var entry = factory.GetLogEntry();

        entry.Timestamp = DateTimeOffset.Now;
        entry.Category = string.IsNullOrWhiteSpace(category) ? "general" : category;
        entry.Message = message ?? string.Empty;

        AddRecentSnapshot(entry);

        if (!channel.Writer.TryWrite(entry))
        {
            // This normally means the channel has been completed,
            // not that DropWrite occurred.
            Interlocked.Increment(ref backpressureDropCount);
            factory.ReturnLogEntryToPool(entry);
        }
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<LogEntryView>> GetMostRecentAsync(int max)
    {
        var entries = GetMostRecentEntries(max);

        var views = entries
            .Select(e => new LogEntryView(
                Id: e.Id,
                Timestamp: e.Timestamp,
                Message: e.Message,
                Category: e.Category))
            .ToArray();

        return ValueTask.FromResult<IReadOnlyList<LogEntryView>>(views);
    }

    /// <summary>Returns recent log entry snapshots rather than pooled objects.</summary>
    public ValueTask<IReadOnlyList<LogEntry>> GetMostRecentEntriesAsync(int max)
    {
        var entries = GetMostRecentEntries(max);
        return ValueTask.FromResult<IReadOnlyList<LogEntry>>(entries);
    }

    /// <summary>Clears the recent activity feed without changing archived logs.</summary>
    public void Clear()
    {
        while (recentEntries.TryDequeue(out _))
        {
        }
    }

    private void AddRecentSnapshot(LogEntry source)
    {
        recentEntries.Enqueue(CloneEntry(source));

        while (recentEntries.Count > recentLimit && recentEntries.TryDequeue(out _))
        {
        }
    }

    private LogEntry[] GetMostRecentEntries(int max)
    {
        if (max <= 0)
            return Array.Empty<LogEntry>();

        var arr = recentEntries.ToArray();
        var take = Math.Min(max, arr.Length);
        var start = Math.Max(0, arr.Length - take);

        var result = new LogEntry[take];

        for (int ii = 0; ii < take; ii++)
            result[ii] = CloneEntry(arr[start + ii]);

        return result;
    }

    private static LogEntry CloneEntry(LogEntry source)
    {
        return new LogEntry
        {
            Id = source.Id,
            Timestamp = source.Timestamp,
            Category = source.Category,
            Message = source.Message
        };
    }

    private async Task WorkerAsync()
    {
        var ct = cts.Token;
        using var timer = new PeriodicTimer(flushInterval);
        var batch = new List<LogEntry>(flushBatchMax);

        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
                await FlushOnceAsync(batch, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await FlushAllAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async ValueTask FlushOnceAsync(List<LogEntry> batch, CancellationToken ct)
    {
        Drain(batch, flushBatchMax);
        await WriteAndReturnBatchAsync(batch, ct).ConfigureAwait(false);
    }

    private async ValueTask FlushAllAsync(CancellationToken ct)
    {
        var batch = new List<LogEntry>(flushBatchMax);

        while (true)
        {
            Drain(batch, flushBatchMax);

            if (batch.Count == 0)
                break;

            await WriteAndReturnBatchAsync(batch, ct).ConfigureAwait(false);
        }
    }

    private async ValueTask WriteAndReturnBatchAsync(List<LogEntry> batch, CancellationToken ct)
    {
        if (batch.Count == 0)
            return;

        foreach (var sink in sinks)
        {
            try
            {
                await sink.WriteBatchAsync(batch, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Interlocked.Add(ref sinkFailureEntryCount, batch.Count);

                System.Diagnostics.Debug.WriteLine(
                    $"Log sink failed: {sink.GetType().Name}: {ex}");
            }
        }

        foreach (var entry in batch)
            factory.ReturnLogEntryToPool(entry);

        batch.Clear();
    }

    private void Drain(List<LogEntry> batch, int max)
    {
        while (batch.Count < max && channel.Reader.TryRead(out var entry))
            batch.Add(entry);
    }

    /// <summary>Flushes pending entries and disposes the archive sinks.</summary>
    public async ValueTask DisposeAsync()
    {
        channel.Writer.TryComplete();
        cts.Cancel();

        await worker.ConfigureAwait(false);

        foreach (var sink in sinks)
            await sink.DisposeAsync().ConfigureAwait(false);

        cts.Dispose();
    }
}
