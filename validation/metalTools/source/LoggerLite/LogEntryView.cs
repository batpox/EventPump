namespace metalTools.LoggerLite;

/// <summary>
/// A read-only view of a log entry for safe and efficient retrieval and display.
/// </summary>
/// <param name="Id">The unique identifier of the log entry.</param>
/// <param name="Timestamp">The date and time when the log entry was created.</param>
/// <param name="Message">The log message content.</param>
/// <param name="Category">The category of the log entry.</param>
public readonly record struct LogEntryView(
    long Id,
    DateTimeOffset Timestamp,
    string Message,
    string Category
);

