using EventPumpCore;
using System.Text.Json;
using NetMQ;
using NetMQ.Sockets;

internal static class PerformanceChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Local()
    {
        using var pump = new LocalPump();
        var order = new List<int>();
        IDisposable? second = null;
        using var first = pump.Subscribe("Oven", _ =>
        {
            order.Add(1);
            second!.Dispose();
        });
        second = pump.SubscribeExact("oven.1", _ => order.Add(2));
        using var third = pump.Subscribe("Oven", _ => order.Add(3));
        pump.Publish("OVEN.1");
        pump.Publish("Oven.1");
        pump.Publish("OvenX1");
        Check(order.SequenceEqual(new[] { 1, 2, 3, 1, 3, 1, 3 }), "Mixed snapshot order changed.");

        var topic = pump.Topic<int>("Oven.1");
        Check(ReferenceEquals(topic, pump.Topic<int>("OVEN.1")), "Topic was not reused.");
        int calls = 0;
        using var listener = topic.Subscribe(value => Interlocked.Add(ref calls, value));
        const int warmup = 2_000;
        const int publications = 100_000;
        const int rounds = 3;
        for (int i = 0; i < warmup; i++) topic.Publish(1);
        Check(calls == warmup, $"Typed warmup delivered {calls} of {warmup} events.");

        // The smoke executable disables tiered compilation to keep JIT transitions
        // out of this allocation assertion. Production and benchmarks are unchanged.
        for (int round = 1; round <= rounds; round++)
        {
            int before = calls;
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < publications; i++) topic.Publish(1);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;

            Check(calls - before == publications,
                $"Typed round {round} delivered {calls - before} of {publications} events.");
            Check(order.Count == 7, "Typed delivery invoked JSON subscribers.");
            Check(bytes == 0, $"Typed round {round} allocated {bytes} bytes for {publications} publications.");
            Console.WriteLine($"Typed round {round}: {publications} publications, {bytes} allocated bytes.");
        }
        using (topic.Subscribe(_ => throw new IOException("Observer")))
            topic.Publish(1);
        Check(pump.Diagnostics.Errors == 1, "Handler failure lost.");
        Parallel.For(0, 10_000, _ =>
        {
            using var extra = topic.Subscribe(static _ => { });
            topic.Publish(1);
        });
        Check(calls == warmup + rounds * publications + 10_001, "Subscription churn lost a stable listener.");
        pump.Dispose();
        try { topic.Publish(1); }
        catch (ObjectDisposedException) { return; }
        throw new InvalidOperationException("Disposed topic remained live.");
    }

    // The service keeps an append-only writer open with FileShare.Read.
    // On Windows the reader must also permit that already-open writer.
    private static string[] ReadJournal(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines.ToArray();
    }

    internal static async Task Profiles(GlobalPumpClient client, GlobalPumpSettings settings)
    {
        var before = ReadJournal(settings.JournalPath).Length;
        bool rejected = false;
        try { await client.PublishAsync("Pose", 1, DeliveryProfile.Streaming); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("disabled")) { rejected = true; }
        Check(rejected, "Default server accepted a transient event.");
        var group = await Task.WhenAll(Enumerable.Range(0, 128)
            .Select(i => client.PublishAsync("Ticket", i, DeliveryProfile.Buffered)));
        var journal = ReadJournal(settings.JournalPath).Skip(before)
            .Select(line => JsonSerializer.Deserialize<EventMessage>(line)!.Id);
        Check(journal.SequenceEqual(group.Select(item => item.Id)), "Buffered order or persistence changed.");
        settings.AllowStreaming = true;
        var received = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = client.SubscribeExact("Pose", message => received.TrySetResult(message.GetPayload<int>()));
        long start = client.Diagnostics.Received;
        await client.PublishAsync("Ignored", 7, DeliveryProfile.Streaming);
        await client.PublishAsync("pose", 12, DeliveryProfile.Streaming);
        Check(await received.Task.WaitAsync(TimeSpan.FromSeconds(5)) == 12, "Transient broadcast missed.");
        Check(client.Diagnostics.Received == start + 1, "Unmatched envelopes reached dispatch.");
        Check(ReadJournal(settings.JournalPath).Length == before + group.Length, "Transient event reached disk.");
    }

    // Hold the REP reply so overflow and supersession occur deterministically.
    internal static void Backpressure(EventPumpOptions options)
    {
        using var server = new ResponseSocket();
        server.Options.Linger = TimeSpan.Zero;
        int port = server.BindRandomPort("tcp://127.0.0.1");
        using var client = new GlobalPumpClient(new()
        {
            Discovery = new() { Enabled = false },
            PublishEndpoint = $"tcp://127.0.0.1:{port}",
            ControlEndpoint = options.ControlEndpoint,
            SubscribeEndpoint = options.SubscribeEndpoint,
            PublishCapacity = 1
        });
        var first = client.PublishAsync("start");
        Check(server.TryReceiveFrameString(TimeSpan.FromSeconds(3), out var request), "Missing first request.");
        var pending = client.PublishAsync("Pose", 1, DeliveryProfile.Streaming, "cook");
        var newest = client.PublishAsync("Pose", 2, DeliveryProfile.Streaming, "cook");
        var overflow = client.PublishAsync("full");
        Check(overflow.Exception?.GetBaseException().Message.Contains("queue full") == true, "Overflow silently accepted.");
        Check(SpinWait.SpinUntil(() => pending.IsCanceled, 2000), "Old pose still pending.");
        server.SendFrame(JsonSerializer.Deserialize<EventMessage>(request!)!.Id.ToString("D"));
        Check(server.TryReceiveFrameString(TimeSpan.FromSeconds(3), out request), "Missing replacement.");
        var pose = JsonSerializer.Deserialize<EventMessage>(request!.Split('\n')[1])!;
        Check(pose.GetPayload<int>() == 2, "Stale pose sent.");
        server.SendFrame(pose.Id.ToString("D"));
        Task.WaitAll(first, newest);

        using var timed = new GlobalPumpClient(new()
        {
            Discovery = new() { Enabled = false },
            PublishEndpoint = $"tcp://127.0.0.1:{port}",
            ControlEndpoint = options.ControlEndpoint,
            SubscribeEndpoint = options.SubscribeEndpoint,
            PublishTimeout = TimeSpan.FromSeconds(1)
        });
        var uncertain = timed.PublishAsync("uncertain");
        Check(server.TryReceiveFrameString(TimeSpan.FromSeconds(3), out request), "No request before timeout.");
        Check(SpinWait.SpinUntil(() => uncertain.IsCompleted, 4000), "Publish failed to time out.");
        Check(uncertain.Exception?.GetBaseException() is TimeoutException, "Timeout outcome missing.");
        server.SendFrame("late");
        var recovered = timed.PublishAsync("recovered");
        Check(server.TryReceiveFrameString(TimeSpan.FromSeconds(3), out request), "No request after timeout.");
        var next = JsonSerializer.Deserialize<EventMessage>(request!)!;
        Check(next.Name == "recovered", "Uncertain request was replayed.");
        server.SendFrame(next.Id.ToString("D"));
        recovered.GetAwaiter().GetResult();
    }
}
