using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using EventPumpCore;

BenchmarkSwitcher.FromAssembly(typeof(PumpLab).Assembly).Run(args);

[MemoryDiagnoser]
public class PumpLab
{
    private readonly object payload = new { Order = 100, Oven = 2 };
    private LocalPump exact = null!, regex = null!;
    private LocalTopic<int> typed = null!;

    [Params(1, 10, 100)]
    public int Routes { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        exact = new LocalPump();
        regex = new LocalPump();
        typed = exact.Topic<int>("Oven0");
        typed.Subscribe(static _ => { });
        for (int i = 0; i < Routes; i++)
        {
            exact.SubscribeExact($"Oven{i}", static _ => { });
            regex.Subscribe($"^Oven{i}$", static _ => { });
        }
    }

    [Benchmark] public void RegexJson() => regex.Publish("Oven0", payload);
    [Benchmark] public void ExactJson() => exact.Publish("Oven0", payload);
    [Benchmark] public void ExactEmpty() => exact.Publish("Oven0");
    [Benchmark] public void Typed() => typed.Publish(100);

    [GlobalCleanup]
    public void Cleanup()
    {
        exact.Dispose();
        regex.Dispose();
    }
}

[MemoryDiagnoser]
public class GlobalLab
{
    private const int Count = 128;
    private GlobalPump server = null!;
    private GlobalPumpClient client = null!;
    private Task serving = null!;
    private string directory = null!;

    [Params(DeliveryProfile.Durable, DeliveryProfile.Buffered, DeliveryProfile.Streaming)]
    public DeliveryProfile Profile { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var ports = new HashSet<int>();
        string Endpoint()
        {
            while (true)
            {
                using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                listener.Start();
                int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                if (ports.Add(port)) return $"tcp://127.0.0.1:{port}";
            }
        }

        directory = Directory.CreateTempSubdirectory().FullName;
        var settings = new GlobalPumpSettings
        {
            JournalPath = Path.Combine(directory, "run.jsonl"),
            PublishEndpoint = Endpoint(),
            SubscribeEndpoint = Endpoint(),
            ControlEndpoint = Endpoint(),
            Discovery = new() { Enabled = false },
            AllowStreaming = true
        };
        server = new GlobalPump(settings);
        serving = Task.Run(server.Run);
        client = new GlobalPumpClient(new()
        {
            PublishEndpoint = settings.PublishEndpoint,
            SubscribeEndpoint = settings.SubscribeEndpoint,
            ControlEndpoint = settings.ControlEndpoint,
            Discovery = new() { Enabled = false }
        });
        client.Publish("Warmup");
    }

    [Benchmark(OperationsPerInvoke = Count)]
    public async Task Burst()
    {
        var pending = new Task<EventMessage>[Count];
        for (int i = 0; i < Count; i++)
            pending[i] = client.PublishAsync("Oven", i, Profile);
        await Task.WhenAll(pending);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        client.Dispose();
        server.Stop();
        serving.GetAwaiter().GetResult();
        server.Dispose();
        Directory.Delete(directory, true);
    }
}
