using System.Collections.Concurrent;
using System.Diagnostics;

namespace metalTools.LoggerLite;


/// <summary>
/// Holds and provides LogEntry objects from a pool of LogEntries
/// so that GC is minimized. An initial blockcount of logEntries
/// are created. When our archiving task backs them up to disk, entries
/// that are old are put back into the pool.
/// </summary>
public class LogEntryFactory
{
    private readonly ConcurrentBag<LogEntry> pool = new();
    private readonly int blockCount;
    private long CurrentId;

    /// <summary>
    /// Constructor. Create a new block of entries, and initialize the ID.
    /// </summary>
    /// <param name="blockCount"></param>
    public LogEntryFactory(int blockCount)
    {
        if (blockCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(blockCount));

        this.blockCount = blockCount;

        // Prepopulate the pool
        for (int nn = 0; nn < blockCount; nn++)
        {
            pool.Add(new LogEntry());
        }

        // Get a starting value based on timestamp for the prefix
        string prefixString = $"{DateTimeOffset.Now:yyMMddHHmmss}";
        if (!long.TryParse(prefixString, out long ii))
            throw new ArgumentException($"Error Parsing prefix={prefixString} into Long.");

        CurrentId = ii * 1000000;
    }

    /// <summary>
    /// Gets an initialized (uniqueId, Timestamped) LogEntry from the pool or creates new entries if the pool is empty.
    /// The new entry is given an Id
    /// </summary>
    public LogEntry GetLogEntry()
    {
        LogEntry? logEntry;
        if (!pool.TryTake(out logEntry))
        {
            for (int nn = 0; nn < blockCount; nn++)
            {
                pool.Add(new LogEntry());
            }

            if (!pool.TryTake(out logEntry))
                throw new ArgumentException($"Cannot allocated a block of entries");
        }

        if (logEntry == null)
            throw new ArgumentException($"Attempt to get LogEntry resulted in null.");

        logEntry.ClearForUse();
        logEntry.Id = Interlocked.Increment(ref CurrentId);

        return logEntry;
    }

    /// <summary>
    /// Returns a LogEntry to the pool.
    /// </summary>
    /// <param name="logEntry">The LogEntry to return.</param>
    public void ReturnLogEntryToPool(LogEntry logEntry)
    {
        logEntry.ClearForPool();
        pool.Add(logEntry);
    }

    /// <summary>
    /// Gets the current pool size.
    /// </summary>
    public int PoolSize => pool.Count;
}

