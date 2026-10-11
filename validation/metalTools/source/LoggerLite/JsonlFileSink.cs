
using System.Text.Json;

namespace metalTools.LoggerLite;

/// <summary>Appends buffered log entries to daily JSON Lines files.</summary>
public sealed class JsonlFileSink : ILogSink
{
    private readonly string logDir;
    private readonly string appName;

    private DateOnly currentDay;
    private string currentPath = "";

    /// <summary>Creates a JSONL sink for an application and log folder.</summary>
    public JsonlFileSink(string logDir, string appName)
    {
        this.logDir = logDir ?? throw new ArgumentNullException(nameof(logDir));
        this.appName = appName ?? throw new ArgumentNullException(nameof(appName));

        Directory.CreateDirectory(this.logDir);
        RotateIfNeeded(DateTimeOffset.Now);
    }

    private static string MakeFileSafe(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = text.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    /// <summary>Appends a batch of entries to the current log file.</summary>
    public async ValueTask WriteBatchAsync(IReadOnlyList<LogEntry> batch, CancellationToken ct)
    {
        if (batch.Count == 0) return;

        RotateIfNeeded(batch[^1].Timestamp);

        await using var stream = new FileStream(currentPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        await using var writer = new StreamWriter(stream);

        foreach (var e in batch)
        {
            var json = JsonSerializer.Serialize(e);
            await writer.WriteLineAsync(json.AsMemory(), ct).ConfigureAwait(false);
        }
    }

    private void RotateIfNeeded(DateTimeOffset dto)
    {
        var day = DateOnly.FromDateTime(dto.ToLocalTime().DateTime);
        if (day == currentDay && currentPath.Length != 0) return;

        currentDay = day;

        var pid = Environment.ProcessId;
        ////var zzz = dto.ToString("zzz");
        ////if (zzz.EndsWith(":00", StringComparison.Ordinal)) zzz = zzz[..^3];

        var safeAppName = MakeFileSafe(appName);
        var safeOffset = dto.ToString("zzz").Replace(':', '_');

        var filename = $"{safeAppName}-{day:yyMMdd}-{safeOffset}-{pid}.jsonl";
        currentPath = Path.Combine(logDir, filename);
    }

    /// <summary>Completes disposal; each write closes its own file stream.</summary>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

