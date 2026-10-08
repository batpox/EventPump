using EventPumpCore;
using System.Text.Json;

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

    using var pump = new GlobalPump(settings);

    ConsoleCancelEventHandler stopHandler = (_, e) =>
    {
        e.Cancel = true;
        pump.Stop();
    };

    Console.WriteLine($"GlobalPump listening on {settings.PublishEndpoint} and {settings.SubscribeEndpoint}");
    Console.CancelKeyPress += stopHandler;
    try
    {
        pump.Run();
    }
    catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
    {
        Console.Error.WriteLine($"Server terminated: {error}");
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
    Console.Error.WriteLine($"Server startup failed: {error}");
    Environment.ExitCode = 1;
}
