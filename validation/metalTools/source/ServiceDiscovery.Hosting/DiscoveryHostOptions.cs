namespace metalTools.ServiceDiscovery.Hosting;

/// <summary>Configures the discovery listener and persistent registration table.</summary>
public sealed class DiscoveryHostOptions
{
    /// <summary>Sets the IP address on which discovery listens.</summary>
    public string Address { get; set; } = "0.0.0.0";
    /// <summary>Sets the listening port, with zero allowed for an automatically assigned test port.</summary>
    public int Port { get; set; } = DiscoveryService.DefaultPort;
    /// <summary>Sets the path to the persistent JSON registration table.</summary>
    public string TablePath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "metalBlender", "Discovery", "discovery-services.json");
    /// <summary>Sets the maximum registration age before expiry.</summary>
    public double LifetimeSeconds { get; set; } = 60;
    /// <summary>Sets the interval between registration expiry checks.</summary>
    public double CleanupSeconds { get; set; } = 10;
}

