# EventPump delivery and performance

See the [development strategy](../AGENTS.md#performance-and-allocation-strategy) for review criteria. Use the simplest delivery contract that meets the application's needs.

## Local events

```csharp
using var local = new LocalPump();
var pose = local.Topic<(int Id, double X)>("Cook.Pose");
using var listen = pose.Subscribe(value => UpdateCook(value.Id, value.X));
pose.Publish((3, 7.5));
```

Resolve the topic once outside the loop. Typed topics are keyed by name and payload type within one pump. They call handlers synchronously, increment the two delivery counters and report failures. They bypass the JSON envelope, GUID, timestamp, regex handlers and per-event diagnostic logging. Pass immutable data or copy borrowed state before retaining it. A local topic stays registered for the pump's lifetime. Avoid creating topic names per entity.

Use SubscribeExact("Oven.Ready", handler) for case-insensitive literal JSON-envelope subscriptions. The period is literal. Existing Subscribe expressions remain regexes. Dispatch merges matching exact handlers with regex handlers in registration order. Adding or removing listeners rebuilds a snapshot. Changes affect the next publication, including nested calls. A caller that already holds the prior snapshot can finish invoking it.

## Global events

| Profile | Acceptance | Use |
| --- | --- | --- |
| Durable | Original wire format. One journal flush to disk before reply. | Default Publish and PublishAsync |
| Buffered | Adjacent queued events share one journal flush to disk before reply. | Recorded bursts |
| Streaming | Server accepts a transient broadcast without journal persistence. | Replaceable display state |

```csharp
using var client = new GlobalPumpClient(new EventPumpOptions
{
    BatchSize = 32,
    PublishCapacity = 1024,
    PublishTimeout = TimeSpan.FromSeconds(5),
    FilterUnmatchedBroadcasts = true
});
var tickets = Enumerable.Range(1, 32)
    .Select(id => client.PublishAsync("Ticket", id, DeliveryProfile.Buffered));
await Task.WhenAll(tickets);
await client.PublishAsync("Cook.Pose", new { Id = 3, X = 7.5 },
    DeliveryProfile.Streaming, coalesceKey: "cook-3");
```

Enable AllowStreaming in GlobalPumpSettings or eventpump.json only on a server where transient traffic is permitted. Any connected publisher can then request it. GlobalPump has no authentication. Keep this disabled on journal-only services. Upgrade the server first. New clients use the legacy frame for Durable. Buffered and Streaming use EPB1 and EPS1 respectively followed by LF and up to 256 newline-separated JSON envelopes. Older services reject those frames. Broadcasts still use one legacy envelope each.

The client serializes payloads before enqueueing. One lazy owner thread reuses its publish socket and replaces it on endpoint change or exchange failure. BatchSize defaults to 64. The worker takes contiguous queued messages of one profile without delaying the first item. Awaiting one call at a time leaves little opportunity for batching. Acknowledgment uses the first event ID. A batch is validated before writing, but a crash can leave a partial journal. No profile guarantees subscriber delivery, replay or exactly-once processing.

The pending limit excludes the active batch. A full queue faults the new request with InvalidOperationException. Streaming may replace a pending update with the same case-sensitive name and key. The older task is canceled. Observe all tasks and handle that cancellation explicitly. In-flight messages cannot be replaced. Await outstanding work before disposal. Disposal rejects pending work and waits for the active exchange.

The timeout budget includes queue residence and is checked at exchange boundaries. It does not interrupt discovery or guarantee task completion at a precise deadline. After a send, missing acknowledgment means the outcome is unknown. Reconcile before retrying. Control and subscription heartbeats use independent sockets.

FilterUnmatchedBroadcasts is off by default. With only literal subscriptions it skips unmatched envelopes before payload materialization and excludes them from received diagnostics. Regex subscriptions require normal dispatch. Every subscriber still receives the wire frames. This option saves processing, not network bandwidth.

## Reproduce

```sh
dotnet run -c Release --project tests/EventPump.Smoke
dotnet run -c Release --project tests/EventPump.DiscoverySmoke
dotnet run -c Release --project benchmarks/EventPump.Benchmarks -- --filter '*' --job Short
```

PumpLab compares typed, literal and regex delivery with one matching listener among 1, 10 or 100 routes. GlobalLab uses loopback and a disposable journal for 128-event bursts. Measure acceptance separately from end-to-end subscriber latency and loss. Use isolated runs and a representative filesystem before drawing throughput conclusions. BenchmarkDotNet 0.15.2 (MIT) is used only by the lab.
