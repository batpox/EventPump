namespace metalTools.LoggerLite;

/// <summary>Receives diagnostic messages from LoggerLite.</summary>
public interface ILoggerLite
{
    /// <summary>Logs a diagnostic message in the default category.</summary>
    void Log(string message);

    /// <summary>Logs a diagnostic message in a named category.</summary>
    void Log(string message, string? category);
}

/// <summary>Archives batches of log entries.</summary>
public interface ILogSink : IAsyncDisposable
{
    /// <summary>Writes one batch to an archive destination.</summary>
    ValueTask WriteBatchAsync(IReadOnlyList<LogEntry> batch, CancellationToken ct);
}

/// <summary>Exposes recent in-memory diagnostic entries for a UI.</summary>
public interface ILogActivityFeed
{
    /// <summary>Returns recent immutable log views.</summary>
    ValueTask<IReadOnlyList<LogEntryView>> GetMostRecentAsync(int max);

    /// <summary>Clears the recent feed without deleting archived logs.</summary>
    void Clear();

    /// <summary>Returns copies of recent log entries.</summary>
    ValueTask<IReadOnlyList<LogEntry>> GetMostRecentEntriesAsync(int max);
}

