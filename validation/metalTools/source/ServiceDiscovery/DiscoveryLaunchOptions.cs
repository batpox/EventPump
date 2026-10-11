namespace metalTools.ServiceDiscovery;

/// <summary>Configures local discovery host startup.</summary>
public sealed class DiscoveryLaunchOptions
{
    /// <summary>Enables automatic startup for failed local requests; remote registries are never replaced.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Executable or DLL to launch; defaults to DiscoveryHost beside the application.</summary>
    public string? HostPath { get; set; }
    /// <summary>Persistent JSON table; defaults to this user's local application data directory.</summary>
    public string? TablePath { get; set; }
    /// <summary>Maximum time to acquire the startup lock and obtain a protocol response.</summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(5);
}

