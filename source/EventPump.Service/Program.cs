using EventPumpCore;
using metalTools.LoggerLite;
using System.Text.Json;

var archiveInitialized = false;
try
{
    var settingsPath = args.Length > 0 ? args[0] : "eventpump.json";
    var settings = new GlobalPumpSettings();

    if (File.Exists(settingsPath))
    {
        var json = File.ReadAllText(settingsPath);
        settings = JsonSerializer.Deserialize<GlobalPumpSettings>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new GlobalPumpSettings();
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

    Console.CancelKeyPress += stopHandler;
    try
    {
        pump.Run();
    }
    catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
    {
        Console.Error.WriteLine($"{DateTimeOffset.UtcNow:O} Server terminated: {error}");
        Environment.ExitCode = 1;
    }
    finally
    {
        // Run has exited before the using declaration disposes the journal and sockets.
        Console.CancelKeyPress -= stopHandler;
    }


}
catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
{
    Console.Error.WriteLine($"{DateTimeOffset.UtcNow:O} Server startup failed: {error}");
    Environment.ExitCode = 1;
}

finally
{
    if (archiveInitialized) LogManager.Shutdown();
}
