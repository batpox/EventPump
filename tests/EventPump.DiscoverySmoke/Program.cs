using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using EventPumpCore;
using metalTools.ServiceDiscovery;

var folder = Path.Combine(Path.GetTempPath(), "EventPumpDiscovery-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var tablePath = Path.Combine(folder, "registry.json");
int registryPort = FreePort();
var discovery = new EventPumpDiscoveryOptions
{
    Port = registryPort, ServiceName = "DiscoverySmoke", Interval = TimeSpan.FromMilliseconds(100),
    Launch = new DiscoveryLaunchOptions { TablePath = tablePath, StartupTimeout = TimeSpan.FromSeconds(15) }
};
GlobalPump? server = null;
Task? running = null;
TcpListener? collision = null;
int firstPort = 0;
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
    var registered = await query.FindAsync("EventPump.Control", discovery.ServiceName);
    Require(registered.Single().PortNumber != firstPort, "Control did not skip the occupied preferred port.");
    await Task.Delay(500); // Allow the SUB connection to complete before publishing a transient event.
    client.Publish("Discovery.Event");
    Require(received.Wait(TimeSpan.FromSeconds(5)), "Discovered publish/subscribe failed.");
    await StopTestHosts();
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
    await StopTestHosts();
    // Server-first recovery follows the same registration policy.
    StartServer();
    await WaitUntilAsync(async () => (await query.FindAsync("EventPump.Control", discovery.ServiceName)).Count == 1,
        "Server-first startup did not advertise.");
    Console.WriteLine("Discovery smoke passed: LocalPump, client-first, server-first, packaged host, registry recovery, occupied port, changed endpoints, delivery, unregister.");
}
finally
{
    collision?.Stop();
    await StopServer();
    await StopTestHosts();
    Directory.Delete(folder, true);
}

void StartServer()
{
    int previousFirst = firstPort;
    do
    {
        collision?.Stop();
        collision = new TcpListener(IPAddress.Loopback, 0);
        collision.Start();
        firstPort = ((IPEndPoint)collision.LocalEndpoint).Port;
    }
    while (firstPort > 65515 || Math.Abs(firstPort - previousFirst) <= 20);
    server = new GlobalPump(new GlobalPumpSettings
    {
        Discovery = discovery, JournalPath = Path.Combine(folder, Guid.NewGuid() + ".jsonl"),
        UsePortPool = true, FirstPort = firstPort, LastPort = firstPort + 20,
        ControlEndpoint = $"tcp://127.0.0.1:{firstPort}"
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
async Task StopTestHosts()
{
    // Only stop a DiscoveryHost launched for this test's unique registry file.
    if (OperatingSystem.IsWindows())
    {
        using var query = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList =
            {
                "-NoProfile", "-Command",
                $"ConvertTo-Json -InputObject @(Get-CimInstance Win32_Process -Filter 'ParentProcessId = {Environment.ProcessId}' | Select-Object ProcessId,CommandLine) -Compress"
            }
        })!;
        var output = await query.StandardOutput.ReadToEndAsync();
        await query.WaitForExitAsync();
        if (query.ExitCode != 0) throw new InvalidOperationException("Could not identify DiscoveryHost processes.");
        if (string.IsNullOrWhiteSpace(output)) return;
        using var json = JsonDocument.Parse(output);
        foreach (var child in json.RootElement.EnumerateArray())
            if (child.GetProperty("CommandLine").GetString()?.Contains(tablePath, StringComparison.OrdinalIgnoreCase) == true)
                await StopProcess(child.GetProperty("ProcessId").GetInt32());
    }
    else if (OperatingSystem.IsLinux())
    {
        foreach (string directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), out var pid) || pid == Environment.ProcessId) continue;
            string arguments;
            try { arguments = File.ReadAllText(Path.Combine(directory, "cmdline")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (arguments.Split('\0').Contains(tablePath, StringComparer.Ordinal)) await StopProcess(pid);
        }
    }
    else
    {
        throw new PlatformNotSupportedException("The discovery recovery smoke test supports Windows and Linux.");
    }
}

static async Task StopProcess(int pid)
{
    try
    {
        using var process = Process.GetProcessById(pid);
        process.Kill();
        await process.WaitForExitAsync();
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
    {
        // The process already exited.
    }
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
