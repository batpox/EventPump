using EventPumpCore;
using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using NetMQ;
using NetMQ.Sockets;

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
    Discovery = new() { Enabled = false },
    JournalPath = journal
};

var service = new GlobalPump(settings);
var serviceTask = Task.Run(service.Run);

try
{
    var options = new EventPumpOptions
    {
        Discovery = new() { Enabled = false },
        PublishEndpoint = settings.PublishEndpoint,
        SubscribeEndpoint = settings.SubscribeEndpoint,
        ControlEndpoint = settings.ControlEndpoint
    };

    using var client = new GlobalPumpClient(options);
    var starts = new ConcurrentQueue<Guid>();
    var recoveryErrors = 0;
    client.Diagnostics.Error += _ => throw new InvalidOperationException("Broken diagnostic observer");
    client.Diagnostics.Error += error =>
    {
        if (error.Operation == "ServerStart") Interlocked.Increment(ref recoveryErrors);
    };
    using var received = new ManualResetEventSlim();
    var deliveryCount = 0;
    using var subscription = client.Subscribe(@"^Caster\.NewSection$", message =>
    {
        var ids = message.GetPayload<SectionIds>();
        if (ids?.StrandId == 2 && ids.SectionId == 417)
        {
            Interlocked.Increment(ref deliveryCount);
            received.Set();
        }
    });

    using var brokenRecovery = client.OnServerStart(_ => throw new InvalidOperationException("Broken recovery callback"));
    using var recovery = client.OnServerStart(instanceId =>
    {
        Require(service.Subscribers.GetRegistrations().Any(entry =>
            entry.Patterns.Contains(@"^Caster\.NewSection$")), "Recovery ran before registrations were restored.");
        starts.Enqueue(instanceId);
    });

    Require(SpinWait.SpinUntil(
        () => service.Subscribers.GetRegistrations().Any(
            entry => entry.IsActive && entry.Patterns.Contains(@"^Caster\.NewSection$")),
        TimeSpan.FromSeconds(12)), "Global client did not register its subscription.");

    Require(client.GetSubscribers().Any(entry =>
        entry.IsActive && entry.Patterns.Contains(@"^Caster\.NewSection$")),
        "Publisher could not query the service subscriber list.");

    Require(SpinWait.SpinUntil(() => starts.Count == 1, TimeSpan.FromSeconds(12)),
        "First connection recovery callback was not invoked.");
    Require(starts.Single() == service.ServerInstanceId, "Recovery reported an incorrect instance ID.");
    using (var lateRecoveryRan = new ManualResetEventSlim())
    using (var lateRecovery = client.OnServerStart(_ => lateRecoveryRan.Set()))
    {
        Require(lateRecoveryRan.Wait(TimeSpan.FromSeconds(12)), "Late recovery registration missed the current server.");
    }

    // Malformed requests must receive one error reply; the next valid request must still work.
    Require(Request(settings.PublishEndpoint, "not-json").StartsWith("ERROR:"), "Invalid publication was accepted.");
    Require(Request(settings.ControlEndpoint, "null").StartsWith("ERROR:"), "Invalid registration was accepted.");
    var legacyId = Guid.NewGuid();
    var legacyRequest = System.Text.Json.JsonSerializer.Serialize(new
    {
        ClientId = legacyId, Process = "legacy-smoke", Patterns = Array.Empty<string>()
    });
    Require(Request(settings.ControlEndpoint, legacyRequest) == legacyId.ToString("D"), "Legacy reply format changed.");
    var monitoringFailures = 0;
    var secondObserver = 0;
    service.Tick += () =>
    {
        if (Interlocked.Increment(ref monitoringFailures) == 1)
            throw new InvalidOperationException("Broken monitoring observer");
    };
    service.Tick += () => Interlocked.Increment(ref secondObserver);
    Require(SpinWait.SpinUntil(() => Volatile.Read(ref secondObserver) > 0, TimeSpan.FromSeconds(3)),
        "A failed monitoring observer blocked the next observer.");

    // PUB/SUB connections need time to establish before the first test broadcast.
    Thread.Sleep(500);
    client.Publish("Caster.NewSection", new SectionIds(2, 417));
    Require(received.Wait(TimeSpan.FromSeconds(5)), "Registered client missed the sample event.");

    // Restart on the same endpoints while the client and its subscription token stay alive.
    var firstInstance = service.ServerInstanceId;
    service.Stop();
    await serviceTask;
    service.Dispose();
    service = new GlobalPump(settings);
    serviceTask = Task.Run(service.Run);
    Require(service.ServerInstanceId != firstInstance, "Restart reused the server instance UUID.");
    Require(SpinWait.SpinUntil(() => starts.Count == 2, TimeSpan.FromSeconds(15)),
        "Client did not detect server restart.");
    Require(starts.Last() == service.ServerInstanceId, "Restart callback reported an incorrect instance ID.");
    Require(Volatile.Read(ref recoveryErrors) == 2, "Recovery errors were not isolated and reported.");
    Require(service.Subscribers.GetRegistrations().Single().Patterns.Length == 1,
        "Recovery duplicated the client subscription.");
    received.Reset();
    Thread.Sleep(500); // Registration is not proof that the PUB/SUB connection is ready.
    client.Publish("Caster.NewSection", new SectionIds(2, 417));
    Require(received.Wait(TimeSpan.FromSeconds(5)), "Restored subscription did not receive a publication.");
    Thread.Sleep(250);
    Require(Volatile.Read(ref deliveryCount) == 2, "Restart duplicated event handling.");
    Thread.Sleep(5500); // An unchanged instance must not invoke recovery on every heartbeat.
    Require(starts.Count == 2, "Heartbeat repeated the recovery callback for the same instance.");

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

static string Request(string endpoint, string json)
{
    using var socket = new RequestSocket();
    socket.Options.Linger = TimeSpan.Zero;
    socket.Connect(endpoint);
    socket.SendFrame(json);
    Require(socket.TryReceiveFrameString(TimeSpan.FromSeconds(3), out var reply), "Request did not receive a reply.");
    return reply;
}

internal sealed record SectionIds(int StrandId, int SectionId);


