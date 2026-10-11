using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;

namespace metalTools.LoggerLite.Hosting;

internal sealed class LoggerLiteRuntime : ILoggerLite, ILogActivityFeed, IDisposable, IAsyncDisposable
{
    private readonly BufferedLogger logger;
    private readonly object gate = new();
    private Task? disposal;

    public LoggerLiteRuntime(IOptions<LoggerLiteOptions> options, IHostEnvironment environment)
    {
        var settings = options.Value;
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.LogDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.ApplicationName);
        if (settings.BlockCount <= 0 || settings.FlushBatchMax <= 0 || settings.ChannelCapacity <= 0 ||
            settings.RecentLimit <= 0 || settings.FlushInterval <= TimeSpan.Zero)
            throw new ArgumentException("LoggerLite buffer sizes and flush interval must be positive.");
        var sink = new JsonlFileSink(Path.GetFullPath(settings.LogDirectory, environment.ContentRootPath), settings.ApplicationName);
        logger = new BufferedLogger(new LogEntryFactory(settings.BlockCount), new[] { sink },
            settings.FlushInterval, settings.FlushBatchMax, settings.ChannelCapacity, settings.RecentLimit);
    }

    public void Log(string message) => Log(message, null);
    public void Log(string message, string? category)
    {
        lock (gate)
        {
            if (disposal is null) logger.Log(message, category);
        }
    }
    public void Clear() => logger.Clear();
    public ValueTask<IReadOnlyList<LogEntryView>> GetMostRecentAsync(int max) => logger.GetMostRecentAsync(max);
    public ValueTask<IReadOnlyList<LogEntry>> GetMostRecentEntriesAsync(int max) => logger.GetMostRecentEntriesAsync(max);
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            return new ValueTask(disposal ??= logger.DisposeAsync().AsTask());
        }
    }
}

