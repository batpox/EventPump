using EventPumpCore;
using LiveUi.Server;
using LiveUi.Core;
using System.Text.Json;

namespace EventPump.LiveUi;

/// <summary>Starts a LiveUi server with GlobalPump and subscriber registry targets.</summary>
public static class EventPumpLiveUi
{
    /// <summary>Starts LiveUi monitoring for the pump and subscriber registry and returns the server.</summary>
    public static LiveUiServer Attach(GlobalPump pump, LiveUiServerSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(pump);

        var server = new LiveUiServer(settings ?? new LiveUiServerSettings
        {
            DiscoveryHost = pump.Settings.Discovery.Host,
            DiscoveryPort = pump.Settings.Discovery.Port,
            DiscoveryLaunch = pump.Settings.Discovery.Launch,
            ServiceName = pump.Settings.Discovery.ServiceName + "/LiveUi"
        });
        server.CreateAndRegisterTarget(new GlobalPumpTarget(pump));
        server.CreateAndRegisterTarget(new SubscriberRegistryTarget(pump.Subscribers));
        server.StartLiveUiServer();
        pump.Tick += server.Update;

        return server;
    }
}

/// <summary>Shows live service endpoints and counters in LiveUi.</summary>
public sealed class GlobalPumpTarget : ILiveUiTarget
{
    private readonly GlobalPump pump;

    /// <summary>Creates a LiveUi monitoring target for the supplied global pump.</summary>
    public GlobalPumpTarget(GlobalPump pump)
    {
        this.pump = pump;
    }

    /// <summary>Identifies this monitoring target in LiveUi.</summary>
    public LiveUiTargetHeader LiveUi { get; } =
        new(nameof(GlobalPumpTarget), "GlobalPump");

    /// <summary>Shows where the service accepts publish requests.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Publish endpoint", Group = "Endpoints", Description = "Read-only service setting.")]
    public string PublishEndpoint
    {
        get => pump.Settings.PublishEndpoint;
        set => throw new NotSupportedException("This is a read-only status value.");
    }

    /// <summary>Shows where the service broadcasts events.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Subscribe endpoint", Group = "Endpoints", Description = "Read-only service setting.")]
    public string SubscribeEndpoint
    {
        get => pump.Settings.SubscribeEndpoint;
        set => throw new NotSupportedException("This is a read-only status value.");
    }

    /// <summary>Shows where clients register and query subscriptions.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Control endpoint", Group = "Endpoints", Description = "Read-only registration endpoint.")]
    public string ControlEndpoint
    {
        get => pump.Settings.ControlEndpoint;
        set => throw new NotSupportedException("This is a read-only status value.");
    }

    /// <summary>Shows how many events the service has accepted.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Accepted events", Group = "Activity", Description = "Read-only counter.")]
    public string AcceptedEvents
    {
        get => pump.Diagnostics.Published.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set => throw new NotSupportedException("This is a read-only status value.");
    }

    /// <summary>Shows how many service errors have been recorded.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Errors", Group = "Activity", Description = "Read-only counter.")]
    public string Errors
    {
        get => pump.Diagnostics.Errors.ToString(System.Globalization.CultureInfo.InvariantCulture);
        set => throw new NotSupportedException("This is a read-only status value.");
    }
}

/// <summary>Shows registered subscribers and heartbeat ages in LiveUi.</summary>
public sealed class SubscriberRegistryTarget : ILiveUiTarget
{
    private readonly SubscriberRegistry registry;

    /// <summary>Creates a LiveUi monitoring target for the supplied subscriber registry.</summary>
    public SubscriberRegistryTarget(SubscriberRegistry registry)
    {
        this.registry = registry;
    }

    /// <summary>Identifies this monitoring target in LiveUi.</summary>
    public LiveUiTargetHeader LiveUi { get; } =
        new(nameof(SubscriberRegistryTarget), "Global subscribers");

    /// <summary>Shows the number of clients registered with the service.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Registered clients", Group = "Summary", Description = "Read-only count.")]
    public int RegisteredClients
    {
        get => registry.ClientCount;
        set => throw new NotSupportedException("This is a read-only status value.");
    }

    /// <summary>Shows the number of clients heard from within 15 seconds.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Active clients", Group = "Summary", Description = "Heartbeat within 15 seconds; read-only.")]
    public int ActiveClients
    {
        get => registry.ActiveClientCount;
        set => throw new NotSupportedException("This is a read-only status value.");
    }

    /// <summary>Shows registered clients, patterns, heartbeat ages, and active states.</summary>
    [global::LiveUi.Server.LiveUiAttribute("Subscriptions", Group = "Clients", Hint = "multiline", MaxLength = 16384,
        Description = "Client ID, process, patterns, seconds since last heartbeat and active state. Read-only.")]
    public string Subscriptions
    {
        get
        {
            var now = DateTimeOffset.UtcNow;
            var rows = registry.GetRegistrations().Select(client => new
            {
                client.ClientId,
                client.Process,
                client.Patterns,
                SecondsSinceHeartbeat = (int)(now - client.LastSeenUtc).TotalSeconds,
                client.IsActive
            });

            return JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true });
        }
        set => throw new NotSupportedException("This is a read-only status value.");
    }
}


