using EventPumpCore;

try
{
    var settings = new GlobalPumpSettings
    {
        Discovery = new() { ServiceName = "SampleEventPump" },
        PublishEndpoint = "tcp://127.0.0.1:51260",
        SubscribeEndpoint = "tcp://127.0.0.1:51261",
        ControlEndpoint = "tcp://127.0.0.1:51262",
        JournalPath = "sample-eventpump-journal.jsonl"
    };

    using var globalPump = new GlobalPump(settings);

    ConsoleCancelEventHandler stopHandler = (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        globalPump.Stop();
    };

    Console.WriteLine("SampleEventPump is running until Ctrl+C.");
    Console.WriteLine($"Publish: {settings.PublishEndpoint}");
    Console.WriteLine($"Subscribe: {settings.SubscribeEndpoint}");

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

