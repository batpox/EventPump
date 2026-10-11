namespace metalTools.LoggerLite.Hosting;

/// <summary>Configures the host-owned buffered logger without changing legacy static logging.</summary>
public sealed class LoggerLiteOptions
{
    /// <summary>Sets the folder for daily JSONL archives.</summary>
    public string LogDirectory { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "metalBlender", "logs");
    /// <summary>Sets the application name used in archive filenames.</summary>
    public string ApplicationName { get; set; } = "application";
    /// <summary>Sets the interval between archive flushes.</summary>
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(10);
    /// <summary>Sets the number of pooled entries allocated initially.</summary>
    public int BlockCount { get; set; } = 5000;
    /// <summary>Sets the maximum number of entries in one archive batch.</summary>
    public int FlushBatchMax { get; set; } = 1024;
    /// <summary>Sets the bounded pending archive capacity.</summary>
    public int ChannelCapacity { get; set; } = 50_000;
    /// <summary>Sets the number of entries retained in the activity feed.</summary>
    public int RecentLimit { get; set; } = 500;
}

