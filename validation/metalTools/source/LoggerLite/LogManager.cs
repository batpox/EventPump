
using System.Diagnostics;

namespace metalTools.LoggerLite;

/// <summary>
/// Provides a singleton manager for application logging, including initialization, log access, and resource management.
/// </summary>
/// <remarks>The LogManager class is responsible for configuring and managing the application's logging
/// infrastructure. It must be initialized once using the Initialize method before use. After initialization, the
/// Instance property provides access to the configured LogManager. This class also exposes methods to retrieve recent
/// log entries and to dispose of logging resources when they are no longer needed. Thread safety is ensured during
/// initialization. Attempting to access Instance before initialization or to re-initialize will result in an
/// exception.</remarks>
public sealed class LogManager : IDisposable
{
    private static LogManager? instance;
    private static readonly object lockObj = new();

    /// <summary>Gets the singleton instance of the LogManager. Provides access to the configured logging manager for the application.</summary>
    /// <remarks>Ensure that LogManager.Initialize(...) is called before accessing this property. Attempting to
    /// access Instance before initialization will result in an exception.</remarks>
    public static LogManager Instance =>
        instance ?? throw new InvalidOperationException("LogManager.Initialize(...) must be called first.");

    private readonly ILogActivityFeed activityFeed; // optional (for UI)
    private readonly BufferedLogger logger;
    private bool isDisposed;

    /// <summary>Gets the full path to the folder where log files are stored.</summary>
    public string LogFolder { get; }

    /// <summary>Number of entries dropped when the buffer was full.</summary>
    public long BackpressureDropCount => logger.BackpressureDropCount;

    /// <summary>Number of entry writes that failed at sinks.</summary>
    public long SinkFailureEntryCount => logger.SinkFailureEntryCount;



    private LogManager(
        string logFolder,
        BufferedLogger logger)
    {
        LogFolder = logFolder;
        this.logger = logger;
        activityFeed = logger;
    }

    /// <summary>
    /// Initialize the logger once. A 'must call' before using LogManager.Instance or any logging functionality. This method configures the logging system, including setting up log sinks and the core logger. It must be called once at application startup before accessing LogManager.Instance or performing any logging operations. If called multiple times, it will dispose of the previous instance and reconfigure the logging system with the new settings. Ensure that all logging operations are complete before calling Initialize again, as it will flush and dispose of the existing logger instance.
    /// </summary>
    /// <param name="logDirectory">The directory where log files will be stored.</param>
    /// <param name="appName">The name of the application for logging purposes.</param>
    /// <param name="archiveIntervalSeconds">The interval in seconds for archiving log entries.</param>
    /// <param name="blockCount">The number of log entry blocks to allocate.</param>
    /// <param name="recentCapacity">The maximum number of recent log entries to keep in memory.</param>
    /// <param name="channelCapacity">The capacity of the logging channel.</param>
    /// <param name="flushBatchMax">The maximum number of log entries to flush in a single batch.</param>
    public static void Initialize(
        string logDirectory,
        string appName,
        int archiveIntervalSeconds = 10,
        int blockCount = 5000,
        int recentCapacity = 500,
        int channelCapacity = 50_000,
        int flushBatchMax = 1024)
    {
        Debug.WriteLine($"LogManager.Initialize: LogDir={logDirectory} App={appName} Block#={blockCount}");

        if (string.IsNullOrWhiteSpace(appName))
            throw new ArgumentException("App name must be provided.", nameof(appName));

        if (string.IsNullOrWhiteSpace(logDirectory))
            throw new ArgumentException("Log directory must be provided.", nameof(logDirectory));

        Directory.CreateDirectory(logDirectory);

        lock (lockObj)
        { 
            instance?.Dispose();

            var factory = new LogEntryFactory(blockCount);

            // Sinks
            var fileSink = new JsonlFileSink(logDir: logDirectory, appName: appName);

            // Core logger
            var buffered = new BufferedLogger(
                factory: factory,
                sinks: new ILogSink[] { fileSink },
                flushInterval: TimeSpan.FromSeconds(archiveIntervalSeconds),
                flushBatchMax: flushBatchMax,
                channelCapacity: channelCapacity,
                recentLimit: recentCapacity);

            Log.SetCurrent(buffered);

            instance = new LogManager(
                logFolder: logDirectory,
                logger: buffered);
        }
    }

    /// <summary>
    /// Optional: expose the UI feed if you want it through Logger.Instance.
    /// (Or access ILogActivityFeed via DI later.)
    /// </summary>
    public ValueTask<IReadOnlyList<LogEntryView>> GetMostRecentAsync(int maxLogEntries)
    {
        return activityFeed.GetMostRecentAsync(maxLogEntries);
    }

    /// <summary>
    /// Retrieves the most recent log entries.
    /// </summary>
    /// <param name="maxLogEntries">The maximum number of log entries to retrieve.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains a read-only list of the most recent
    /// log entries.</returns>
    public ValueTask<IReadOnlyList<LogEntry>> GetMostRecentEntriesAsync(
        int maxLogEntries)
    {
        return activityFeed.GetMostRecentEntriesAsync(maxLogEntries);
    }

    /// <summary>
    /// Clear the activity feed of recent log entries. This does not delete log files or affect the underlying logger; it only clears the in-memory collection of recent entries that may be used for UI display or quick access. Use this method if you want to reset the recent log view without affecting the persisted logs.
    /// </summary>
    public void ClearRecent()
    {
        activityFeed.Clear();
    }

    /// <summary>
    /// All done. Calls Dispose on the inner logger to flush and release resources. After calling Shutdown, the LogManager instance will be disposed and cannot be used until re-initialized. Ensure that all logging operations are complete before calling this method, as it will flush any pending log entries and release resources.
    /// </summary>
    public static void Shutdown()
    {
        Instance.Dispose();
    }

    /// <summary>Dispose the LogManager and release any resources.</summary>
    public void Dispose()
    {
        if (isDisposed)
            return;

        Log.ClearCurrent(logger);

        logger.DisposeAsync().AsTask().GetAwaiter().GetResult();

        lock (lockObj)
        {
            if (ReferenceEquals(instance, this))
                instance = null;
        }

        isDisposed = true;
    }
}

