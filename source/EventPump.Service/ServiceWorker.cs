using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

internal sealed class ServiceWorker(
    Func<CancellationToken, Task> run,
    IHostApplicationLifetime lifetime,
    ILogger<ServiceWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await run(stoppingToken);
            if (!stoppingToken.IsCancellationRequested)
                throw new InvalidOperationException("The service stopped unexpectedly.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            logger.LogError(error, "The service terminated.");
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }
}
