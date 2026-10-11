using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace metalTools.ServiceDiscovery.Hosting;

/// <summary>Integrates discovery listening and server registration with the Generic Host lifecycle.</summary>
public static class DiscoveryHostingExtensions
{
    /// <summary>Adds a discovery listener whose startup, background faults, and shutdown are managed by the host.</summary>
    public static IServiceCollection AddDiscoveryHost(this IServiceCollection services, Action<DiscoveryHostOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddOptions<DiscoveryHostOptions>();
        if (configure is not null) services.Configure(configure);
        services.TryAddSingleton(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<DiscoveryHostOptions>>().Value;
            return DiscoveryHost.Create(new DiscoveryHostOptions
            {
                Address = settings.Address,
                Port = settings.Port,
                TablePath = Path.GetFullPath(settings.TablePath, provider.GetRequiredService<IHostEnvironment>().ContentRootPath),
                LifetimeSeconds = settings.LifetimeSeconds,
                CleanupSeconds = settings.CleanupSeconds
            }, provider.GetRequiredService<ILogger<DiscoveryHost>>());
        });
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, DiscoveryListenerWorker>());
        return services;
    }

    /// <summary>Adds one host-managed endpoint advertisement that retries discovery outages and unregisters on shutdown.</summary>
    public static IServiceCollection AddDiscoveryRegistration(this IServiceCollection services,
        Func<IServiceProvider, ServiceInfo> serviceFactory, Action<DiscoveryRegistrationOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(serviceFactory);
        var options = new DiscoveryRegistrationOptions();
        configure?.Invoke(options);
        if (options.Interval <= TimeSpan.Zero || options.ShutdownTimeout <= TimeSpan.Zero)
            throw new ArgumentException("Discovery intervals and shutdown timeout must be positive.");
        services.AddSingleton<IHostedService>(provider => new DiscoveryRegistrationWorker(
            () => serviceFactory(provider), options, provider.GetRequiredService<ILogger<DiscoveryRegistrationWorker>>()));
        return services;
    }
}

internal sealed class DiscoveryListenerWorker(DiscoveryHost discovery) : BackgroundService
{
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await discovery.StartAsync();
        await base.StartAsync(cancellationToken);
    }
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => discovery.Completion.WaitAsync(stoppingToken);
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await discovery.StopAsync().WaitAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }
}

internal sealed class DiscoveryRegistrationWorker : BackgroundService
{
    private readonly DiscoveryClient client;
    private readonly Func<ServiceInfo> serviceFactory;
    private readonly TimeSpan interval;
    private readonly TimeSpan shutdownTimeout;
    private readonly ILogger logger;
    public DiscoveryRegistrationWorker(Func<ServiceInfo> serviceFactory, DiscoveryRegistrationOptions options, ILogger logger)
    {
        this.serviceFactory = serviceFactory;
        client = DiscoveryService.At(options.Address).WithAutomaticStartup(options.Launch);
        interval = options.Interval;
        shutdownTimeout = options.ShutdownTimeout;
        this.logger = logger;
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var service = serviceFactory() ?? throw new InvalidOperationException("Discovery service factory returned null.");
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try { await client.RegisterAsync(service, stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException or OperationCanceledException or TimeoutException or InvalidOperationException)
                { logger.LogWarning(error, "Discovery registration failed for {ServiceName}; retrying", service.ServiceName); }
                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            using var deadline = new CancellationTokenSource(shutdownTimeout);
            try { await client.UnregisterAsync(service.RegistrationId, deadline.Token); }
            catch (Exception error) when (error is System.Net.Sockets.SocketException or IOException or OperationCanceledException or TimeoutException or InvalidOperationException)
            { logger.LogWarning(error, "Discovery unregister failed; registration will expire"); }
        }
    }
    public override void Dispose()
    {
        base.Dispose();
        client.Dispose();
    }
}

