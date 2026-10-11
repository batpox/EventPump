namespace metalTools.ServiceDiscovery.Hosting;

/// <summary>Configures host-managed discovery heartbeat and shutdown removal.</summary>
public sealed class DiscoveryRegistrationOptions
{
    /// <summary>Sets the discovery server TCP origin.</summary>
    public Uri Address { get; set; } = new("tcp://127.0.0.1:51220");
    /// <summary>Configures automatic local host startup and recovery; disable for externally managed discovery.</summary>
    public DiscoveryLaunchOptions Launch { get; set; } = new();
    /// <summary>Sets the delay between registration renewals and failed registration retries.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(15);
    /// <summary>Bounds the best-effort unregister request during shutdown.</summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(3);
}

