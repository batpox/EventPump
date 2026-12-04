using System.Net;
using metalTools.ServiceDiscovery;
using metalTools.ServiceDiscovery.Hosting;
#if EVENTPUMP_REGISTRY_MDNS
using metalTools.ServiceDiscovery.Mdns;
#endif
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EventPumpCore;

/// <summary>Configures registry lookup, advertisement, and automatic local DiscoveryHost recovery for global pumps.</summary>
public sealed class EventPumpDiscoveryOptions
{
    /// <summary>Uses registry discovery; disable to use only the explicitly configured application endpoints.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Sets the discovery registry machine; remote registries are never replaced locally.</summary>
    public string Host { get; set; } = "127.0.0.1";
    /// <summary>Sets the discovery registry TCP port.</summary>
    public int Port { get; set; } = DiscoveryService.DefaultPort;
    /// <summary>Sets the optional DNS-SD instance used by clients to locate a LAN registry.</summary>
    public string? RegistryMdnsInstance { get; set; }
    /// <summary>Names the global server selected by its clients.</summary>
    public string ServiceName { get; set; } = "GlobalPump";
    /// <summary>Sets the reachable IP advertised for application sockets bound to a wildcard or hostname.</summary>
    public string AdvertisedAddress { get; set; } = "127.0.0.1";
    /// <summary>Sets the registration renewal and outage retry interval.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);
    /// <summary>Controls independent local DiscoveryHost startup and recovery.</summary>
    public DiscoveryLaunchOptions Launch { get; set; } = new();
}

internal sealed record PumpEndpoints(string Publish, string Subscribe, string Control);

internal static class PumpDiscovery
{
    internal static Guid EndpointId(Guid instance, byte discriminator)
    {
        var bytes = instance.ToByteArray();
        bytes[15] ^= discriminator;
        return new Guid(bytes);
    }

    internal static async Task<PumpEndpoints?> ResolveAsync(DiscoveryClient client, string serviceName, CancellationToken token)
    {
        var control = await client.FindAsync("EventPump.Control", serviceName, token).ConfigureAwait(false);
        if (control.Count == 0) return null;
        if (control.Count != 1) throw new InvalidOperationException($"Multiple GlobalPump servers named '{serviceName}' are registered. Use a distinct Discovery.ServiceName.");
        var publish = await client.FindAsync("EventPump.Publish", serviceName, token).ConfigureAwait(false);
        var subscribe = await client.FindAsync("EventPump.Subscribe", serviceName, token).ConfigureAwait(false);
        // All three records must belong to the same server instance, including during restart/renewal.
        var intake = publish.SingleOrDefault(s => s.RegistrationId == EndpointId(control[0].RegistrationId, 1));
        var outbound = subscribe.SingleOrDefault(s => s.RegistrationId == EndpointId(control[0].RegistrationId, 2));
        if (intake is null || outbound is null) return null;
        return new PumpEndpoints(Address(intake), Address(outbound), Address(control[0]));
    }

#if EVENTPUMP_REGISTRY_MDNS
    internal static async Task<PumpEndpoints?> ResolveLanAsync(
        MdnsDiscovery mdns, string instance, string serviceName, CancellationToken token)
    {
        var registries = await mdns.FindAsync("_metaltools-reg._tcp", token).ConfigureAwait(false);
        foreach (var endpoint in registries.Where(endpoint =>
            endpoint.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
            string.Equals(endpoint.Instance, instance, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(endpoint => (endpoint.Address, endpoint.Port)))
        {
            using var registry = DiscoveryService.At(endpoint.Address.ToString(), endpoint.Port);
            try
            {
                var result = await ResolveAsync(registry, serviceName, token).ConfigureAwait(false);
                if (result is not null) return result;
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or TimeoutException) { }
        }
        return null;
    }

#endif

    private static string Address(ServiceInfo service)
    {
        if (!string.Equals(service.Protocol, "tcp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GlobalPump discovery requires TCP application endpoints.");
        return new UriBuilder("tcp", service.IpAddress, service.PortNumber).Uri.GetLeftPart(UriPartial.Authority);
    }
}

internal sealed class PumpAdvertisements : IDisposable
{
    private readonly ServiceProvider services;
    private readonly IHostedService[] workers;

    internal PumpAdvertisements(EventPumpDiscoveryOptions options, PumpEndpoints endpoints, Guid instance, EventPumpDiagnostics diagnostics)
    {
        var collection = new ServiceCollection();
        collection.AddLogging(builder => builder.AddProvider(new DiagnosticLoggerProvider(diagnostics)));
        Add("EventPump.Control", endpoints.Control, instance);
        Add("EventPump.Publish", endpoints.Publish, PumpDiscovery.EndpointId(instance, 1));
        Add("EventPump.Subscribe", endpoints.Subscribe, PumpDiscovery.EndpointId(instance, 2));
        services = collection.BuildServiceProvider();
        workers = services.GetServices<IHostedService>().ToArray();
        foreach (var worker in workers) worker.StartAsync(CancellationToken.None).GetAwaiter().GetResult();

        void Add(string type, string endpoint, Guid id)
        {
            var uri = new Uri(endpoint);
            if (uri.Scheme != "tcp" || uri.Port is < 1 or > 65535)
                throw new ArgumentException("Registry advertisement requires explicit bound TCP ports.");
            string address = IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) &&
                !ip.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) ? ip.ToString() : options.AdvertisedAddress;
            var service = DiscoveryService.Server().OfType(type).Named(options.ServiceName)
                .At(address, uri.Port).IdentifiedBy(id);
            collection.AddDiscoveryRegistration(_ => service, registration =>
            {
                registration.Address = new UriBuilder("tcp", options.Host, options.Port).Uri;
                registration.Interval = options.Interval;
                registration.Launch = options.Launch;
            });
        }
    }

    public void Dispose()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            Task.WhenAll(workers.Select(w => w.StopAsync(deadline.Token))).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { }
        finally { services.Dispose(); }
    }

    private sealed class DiagnosticLoggerProvider(EventPumpDiagnostics diagnostics) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new DiagnosticLogger(diagnostics);
        public void Dispose() { }
    }
    private sealed class DiagnosticLogger(EventPumpDiagnostics diagnostics) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) diagnostics.Failed("Discovery", exception ?? new IOException(formatter(state, exception)));
        }
    }
}
