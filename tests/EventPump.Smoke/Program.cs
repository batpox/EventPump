using EventPumpCore;
using System.Net;
using System.Net.Sockets;

var ports = Enumerable.Range(0, 3).Select(_ => AvailablePort()).ToArray();
while (ports.Distinct().Count() != ports.Length)
{
    ports = Enumerable.Range(0, 3).Select(_ => AvailablePort()).ToArray();
}

var journal = Path.Combine(Path.GetTempPath(), $"eventpump-smoke-{Guid.NewGuid():N}.jsonl");
var settings = new GlobalPumpSettings
{
    PublishEndpoint = $"tcp://127.0.0.1:{ports[0]}",
    SubscribeEndpoint = $"tcp://127.0.0.1:{ports[1]}",
    ControlEndpoint = $"tcp://127.0.0.1:{ports[2]}",
    JournalPath = journal
};

var service = new GlobalPump(settings);
var serviceTask = Task.Run(service.Run);

try
{
    var options = new EventPumpOptions
    {
        PublishEndpoint = settings.PublishEndpoint,
        SubscribeEndpoint = settings.SubscribeEndpoint,
        ControlEndpoint = settings.ControlEndpoint
    };

    var client = new GlobalPumpClient(options);
    using var received = new ManualResetEventSlim();
    var subscription = client.Subscribe(@"^Caster\.NewSection$", message =>
    {
        var ids = message.GetPayload<SectionIds>();
        if (ids?.StrandId == 2 && ids.SectionId == 417)
        {
            received.Set();
        }
    });

    Require(SpinWait.SpinUntil(
        () => service.Subscribers.GetRegistrations().Any(
            entry => entry.IsActive && entry.Patterns.Contains(@"^Caster\.NewSection$")),
        TimeSpan.FromSeconds(12)), "Global client did not register its subscription.");

    Require(client.GetSubscribers().Any(entry =>
        entry.IsActive && entry.Patterns.Contains(@"^Caster\.NewSection$")),
        "Publisher could not query the service subscriber list.");

    // PUB/SUB connections need time to establish before the first test broadcast.
    Thread.Sleep(500);
    client.Publish("Caster.NewSection", new SectionIds(2, 417));
    Require(received.Wait(TimeSpan.FromSeconds(5)), "Registered client missed the sample event.");

    subscription.Dispose();
    Require(SpinWait.SpinUntil(
        () => service.Subscribers.GetRegistrations().All(
            entry => entry.Patterns.Length == 0),
        TimeSpan.FromSeconds(5)), "Subscription disposal was not reported.");

    client.Dispose();
    Require(SpinWait.SpinUntil(
        () => service.Subscribers.ClientCount == 0,
        TimeSpan.FromSeconds(5)), "Client shutdown was not reported.");

    using var local = new LocalPump();
    var localCount = 0;
    using var localSubscription = local.Subscribe(@"^State\.Transition$", _ => localCount++);
    local.Publish("State.Transition", new { Previous = "Ready", Next = "Casting" });
    Require(localCount == 1, "Local event was not delivered synchronously.");

    Console.WriteLine("EventPump smoke test passed.");
}
finally
{
    service.Stop();
    await serviceTask;
    service.Dispose();
    File.Delete(journal);
}

static int AvailablePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

internal sealed record SectionIds(int StrandId, int SectionId);
