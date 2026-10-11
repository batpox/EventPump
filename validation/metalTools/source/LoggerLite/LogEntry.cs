namespace metalTools.LoggerLite;

/// <summary>Represents a single log entry with timestamp, message, and metadata for logging operations.</summary>
/// <remarks>
/// This class supports object pooling through the <see cref="ClearForPool"/> and <see cref="ClearForUse"/> methods.
/// Log entries can be stored in memory or persisted to disk.
/// </remarks>
public class LogEntry
{
    /// <summary>Gets or sets the category of the log entry.</summary>
    /// <value>The category name. Defaults to "general".</value>
    public string Category { get; set; } = "general";


    /// <summary>Incrementing long of the count within the log file.</summary>
    internal long _Id;
    
    /// <summary>Gets or sets the unique identifier for this log entry within the log file.</summary>
    /// <value>A sequential number representing the position of this entry in the log.</value>
    public long Id
    {
        get { return _Id; }
        set { _Id = value; }
    }

    /// <summary>Gets or sets the timestamp when the log entry was created.</summary>
    /// <value>A <see cref="DateTimeOffset"/> representing when the log entry occurred.</value>
    public DateTimeOffset Timestamp { get; set; }
    
    /// <summary>Gets or sets the log message content.</summary>
    /// <value>The text message of the log entry. Defaults to an empty string.</value>
    public string Message { get; set; } = string.Empty;

    /// <summary>Initializes a new instance of the <see cref="LogEntry"/> class.</summary>
    /// <remarks>
    /// Parameterless constructor required for serialization.
    /// </remarks>
    public LogEntry()
    {

    }

    /// <summary>Initializes a new instance of the <see cref="LogEntry"/> class with the specified timestamp and message.</summary>
    /// <param name="timestamp">The timestamp for the log entry.</param>
    /// <param name="message">The log message content.</param>
    public LogEntry(DateTimeOffset timestamp, string message)
    {
        Timestamp = timestamp;
        Message = message;
    }

    /// <summary>Resets the log entry to a pooled state, clearing all data.</summary>
    /// <remarks>
    /// Sets ID to 0, timestamp to minimum value, category to "general", and message to empty.
    /// Use this method to prepare the log entry for return to an object pool.
    /// </remarks>
    public void ClearForPool()
    {
        _Id = 0;
        Timestamp = DateTimeOffset.MinValue;
        Category = "general";
        Message = string.Empty;
    }

    /// <summary>Resets the log entry to a ready-to-use state with default values.</summary>
    /// <remarks>
    /// Sets ID to 0, timestamp to minimum value, category to "general", and message to empty.
    /// Use this method to prepare a pooled log entry for reuse.
    /// </remarks>
    public void ClearForUse()
    {
        _Id = 0;
        Timestamp = DateTimeOffset.MinValue;
        Category = "general";
        Message = string.Empty;
    }

    /// <summary>Returns a string representation of the log entry.</summary>
    /// <returns>A formatted string containing the ID, timestamp (HH:mm:ss.fff), and message.</returns>
    public override string ToString()
    {
        return $"LogEntry: ID={Id} [{Timestamp:HH:mm:ss.fff}]: {Message}";
    }
}


