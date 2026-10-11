namespace metalTools.LoggerLite;

/// <summary>Provides concise access to the configured diagnostic logger.</summary>
public static class Log
{
    private static ILoggerLite? current;
    private static readonly object sync = new();

    /// <summary>Gets the logger initialized by LogManager.</summary>
    public static ILoggerLite Current =>
        current ?? throw new InvalidOperationException(
            "LoggerLite has not been initialized. Call LogManager.Initialize(...) first.");

    /// <summary>
    /// Sets or replaces the current logger instance.
    /// Explicit initialization overrides lazy defaults.
    /// </summary>
    internal static void SetCurrent(ILoggerLite logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        lock (sync)
        {
            current = logger;
        }
    }

    internal static void ClearCurrent(ILoggerLite logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        lock (sync)
        {
            if (ReferenceEquals(current, logger))
                current = null;
        }
    }

    /// <summary>Logs the specified message using the current logger instance.</summary>
    /// <param name="message">The message to log. Cannot be null.</param>
    public static void It(string message) => Current.Log(message);


    /// <summary>Logs a message with an optional category at the informational level.</summary>
    /// <param name="message">The message to log. Cannot be null.</param>
    /// <param name="category">The category associated with the log message, or null to log without a category.</param>
    public static void It(string message, string? category) => Current.Log(message, category);
}

