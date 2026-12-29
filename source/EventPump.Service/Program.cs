using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using EventPumpCore;
using metalTools.LoggerLite;
using System.Text.Json;

if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService())
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
    var dataPath = builder.Configuration["ServiceData"]
        ?? throw new InvalidOperationException("The Windows service requires --ServiceData.");
    var settingsPath = Path.Combine(dataPath, "eventpump.json");
    if (!File.Exists(settingsPath)) settingsPath = Path.Combine(AppContext.BaseDirectory, "eventpump.json");
    var statePath = Path.Combine(dataPath, "State");

    builder.Services.AddWindowsService(options => options.ServiceName = "EventPump");
    builder.Services.AddHostedService(services => new ServiceWorker(token =>
    {
        RunPump(settingsPath, statePath, token);
        return Task.CompletedTask;
    }, services.GetRequiredService<IHostApplicationLifetime>(),
        services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<ServiceWorker>>()));
    await builder.Build().RunAsync();
}
else
{
    RunPump(args.Length > 0 ? args[0] : "eventpump.json", null, CancellationToken.None);
}

static void RunPump(string settingsPath, string? statePath, CancellationToken stoppingToken)
{
    var archiveInitialized = false;
    try
    {
        var settings = new GlobalPumpSettings();

        if (File.Exists(settingsPath))
        {
            var json = File.ReadAllText(settingsPath);
            settings = JsonSerializer.Deserialize<GlobalPumpSettings>(
                json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new GlobalPumpSettings();
        }

        if (statePath is not null)
        {
            settings.JournalPath = Path.GetFullPath(settings.JournalPath, statePath);
            if (!string.IsNullOrWhiteSpace(settings.DiagnosticsDirectory))
                settings.DiagnosticsDirectory = Path.GetFullPath(settings.DiagnosticsDirectory, statePath);
        }

        if (!string.IsNullOrWhiteSpace(settings.DiagnosticsDirectory))
        {
            try
            {
                LogManager.Initialize(settings.DiagnosticsDirectory, "EventPump");
                archiveInitialized = true;
                settings.Logging.Sink = Log.Current;
                Console.WriteLine($"{DateTimeOffset.UtcNow:O} LoggerLite diagnostics: {LogManager.Instance.LogFolder}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"{DateTimeOffset.UtcNow:O} LoggerLite archive unavailable; using console diagnostics: {error.Message}");
            }
        }
        using var pump = new GlobalPump(settings);

        ConsoleCancelEventHandler stopHandler = (_, e) =>
        {
            e.Cancel = true;
            pump.Stop();
        };

        using var registration = stoppingToken.Register(pump.Stop);
        if (statePath is null) Console.CancelKeyPress += stopHandler;
        try
        {
            pump.Run();
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
        {
            if (statePath is not null) throw;
            Console.Error.WriteLine($"{DateTimeOffset.UtcNow:O} Server terminated: {error}");
            Environment.ExitCode = 1;
        }
        finally
        {
            // Run has exited before the using declaration disposes the journal and sockets.
            if (statePath is null) Console.CancelKeyPress -= stopHandler;
        }


    }
    catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
    {
        if (statePath is not null) throw;
        Console.Error.WriteLine($"{DateTimeOffset.UtcNow:O} Server startup failed: {error}");
        Environment.ExitCode = 1;
    }

    finally
    {
        if (archiveInitialized) LogManager.Shutdown();
    }
}
