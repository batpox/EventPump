using EventPumpCore;

try
{
    string registry = Environment.GetEnvironmentVariable("EVENTPUMP_REGISTRY_HOST") ?? "127.0.0.1";
    string bind = Environment.GetEnvironmentVariable("EVENTPUMP_ADVERTISED_ADDRESS") ?? "127.0.0.1";
    var bounds = Environment.GetEnvironmentVariable("EVENTPUMP_PORT_RANGE")?.Split('-', 2);
    var settings = new GlobalPumpSettings
    {
        Discovery = new() { ServiceName = "SampleEventPump", Host = registry, AdvertisedAddress = bind },
        UsePortPool = true,
        FirstPort = bounds is null ? null : int.Parse(bounds[0]),
        LastPort = bounds is null ? null : int.Parse(bounds[1]),
        PublishEndpoint = $"tcp://{bind}:51260",
        SubscribeEndpoint = $"tcp://{bind}:51261",
        ControlEndpoint = $"tcp://{bind}:51262",
        JournalPath = "sample-eventpump-journal.jsonl"
    };

    using var globalPump = new GlobalPump(settings);

    ConsoleCancelEventHandler stopHandler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        globalPump.Stop();
    };

    Console.WriteLine("SampleEventPump is running until Ctrl+C.");

    Console.CancelKeyPress += stopHandler;
    try
    {
        globalPump.Run();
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

