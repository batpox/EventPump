using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using EventPumpCore;
using metalTools.ServiceDiscovery;

var folder = Path.Combine(Path.GetTempPath(), "EventPumpDiscovery-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var prior = Process.GetProcessesByName("dotnet");
var priorIds = prior.Select(p => p.Id).ToHashSet();
foreach (var p in prior) p.Dispose();
int registryPort = FreePort();
var discovery = new EventPumpDiscoveryOptions
{
    Port = registryPort, ServiceName = "DiscoverySmoke", Interval = TimeSpan.FromMilliseconds(100),
    Launch = new DiscoveryLaunchOptions { TablePath = Path.Combine(folder, "registry.json"), StartupTimeout = TimeSpan.FromSeconds(15) }
};
GlobalPump? server = null;
Task? running = null;
try
{
    using (var local = new LocalPump())
    {
        bool delivered = false;
        using var subscription = local.Subscribe("Local", _ => delivered = true);
        local.Publish("Local");
        Require(SpinWait.SpinUntil(() => delivered, TimeSpan.FromSeconds(2)), "LocalPump delivery failed.");
    }
    using var client = new GlobalPumpClient(new EventPumpOptions { Discovery = discovery });
    using var received = new ManualResetEventSlim();
    using var subscriptionToken = client.Subscribe("Discovery.Event", _ => received.Set());
    // The client is started first; its registry may run while the application service is absent.
    using var query = DiscoveryService.At("localhost", registryPort).WithAutomaticStartup(discovery.Launch);
    Require((await query.FindAsync("EventPump.Control", discovery.ServiceName)).Count == 0, "Unexpected server before startup.");
    StartServer();
    await WaitUntil(() => server!.Subscribers.GetRegistrations().Any(s => s.IsActive), "Client did not resolve the registered endpoints.");
    await Task.Delay(500); // Allow the SUB connection to complete before publishing a transient event.
    client.Publish("Discovery.Event");
    Require(received.Wait(TimeSpan.FromSeconds(5)), "Discovered publish/subscribe failed.");
    await KillNewHosts();
    await WaitUntilAsync(async () => (await query.FindAsync("EventPump.Control", discovery.ServiceName)).Count == 1,
        "Registry was not restarted and registration restored.");
    var oldId = server!.ServerInstanceId;
    await StopServer();
    Require((await query.FindAsync("EventPump.Control", discovery.ServiceName)).Count == 0, "Server did not unregister.");
    StartServer(); // New application ports force rediscovery instead of NetMQ reconnecting an old endpoint.
    await WaitUntil(() => server!.Subscribers.GetRegistrations().Any(s => s.IsActive), "Client did not rediscover a changed server endpoint.");
    Require(server!.ServerInstanceId != oldId, "Restart must have a new instance identity.");
    await Task.Delay(500);
    received.Reset();
    client.Publish("Discovery.Event");
    Require(received.Wait(TimeSpan.FromSeconds(5)), "Delivery failed after registry/server recovery.");
    await StopServer();
    await KillNewHosts();
    // Server-first recovery follows the same registration policy.
    StartServer();
    await WaitUntilAsync(async () => (await query.FindAsync("EventPump.Control", discovery.ServiceName)).Count == 1,
        "Server-first startup did not advertise.");
    Console.WriteLine("Discovery smoke passed: LocalPump, client-first, server-first, packaged host, registry recovery, changed endpoints, delivery, unregister.");
}
finally
{
    await StopServer();
    await KillNewHosts();
    Directory.Delete(folder, true);
}

void StartServer()
{
    var ports = new HashSet<int>();
    while (ports.Count < 3) ports.Add(FreePort());
    var selected = ports.ToArray();
    server = new GlobalPump(new GlobalPumpSettings
    {
        Discovery = discovery, JournalPath = Path.Combine(folder, Guid.NewGuid() + ".jsonl"),
        PublishEndpoint = $"tcp://127.0.0.1:{selected[0]}", SubscribeEndpoint = $"tcp://127.0.0.1:{selected[1]}",
        ControlEndpoint = $"tcp://127.0.0.1:{selected[2]}"
    });
    var current = server;
    running = Task.Run(current.Run);
}
async Task StopServer()
{
    if (server is null) return;
    server.Stop();
    await running!.WaitAsync(TimeSpan.FromSeconds(10));
    server.Dispose();
    server = null;
}
async Task KillNewHosts()
{
    foreach (var p in Process.GetProcessesByName("dotnet"))
        using (p) if (!priorIds.Contains(p.Id)) { p.Kill(); await p.WaitForExitAsync(); }
}
static int FreePort()
{
    using var socket = new TcpListener(IPAddress.Loopback, 0);
    socket.Start();
    return ((IPEndPoint)socket.LocalEndpoint).Port;
}
static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static Task WaitUntil(Func<bool> ready, string message) => WaitUntilAsync(() => Task.FromResult(ready()), message);
static async Task WaitUntilAsync(Func<Task<bool>> ready, string message)
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (!deadline.IsCancellationRequested)
    {
        if (await ready()) return;
        await Task.Delay(100);
    }
    throw new InvalidOperationException(message);
}
