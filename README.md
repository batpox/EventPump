# EventPump prototype (.NET 10)

EventPump uses the same `Publish` and `Subscribe` API in two contexts. `LocalPump` delivers within one process; `GlobalPumpClient` connects to a separate `GlobalPump` service process. Each context has independent subscriptions. A process may create several instances and connect to more than one service.

An event carries a name and optional JSON payload. For example, `NewSection` may carry `StrandId` and `SectionId` so subscribers can look up further details. Names and subscription regular expressions are case-insensitive.

Read the [website](docs/index.html), [architecture and usage guide](docs/guide.html), and [Python service examples](examples/python/README.md). GitHub Pages can serve the website from `main` / `docs`.

## Build

```sh
dotnet build EventPump.sln
```

## Run the samples

In one terminal, start the long-running global service:

```sh
dotnet run --project examples/SampleEventPump
```

In another terminal, start one or more clients. Press Enter in any client to publish a new section and `q` to quit:

```sh
dotnet run --project examples/SampleClient
```

For synchronous, in-process transitions with two subscribers and no service:

```sh
dotnet run --project examples/SampleLocalPumpAndClients
```

The original configurable service can still run with `dotnet run --project source/EventPump.Service -- eventpump.json`. `EventPump.Demo` uses `eventpump-client.json` to connect to that service.

## Delivery model and limits

Local handlers execute synchronously on the publishing thread. A client subscribed through `GlobalPumpClient`, even in the publishing process, receives the event only after a round trip through `GlobalPump`. Global events are journaled before acknowledgment, but broadcasts are best effort: startup, disconnects, and slow consumers may lose messages. The journal has no replay or retention policy. Timed-out publishes have an unknown outcome and retries can duplicate events. There is no authentication, discovery, or failover. Avoid critical control events until these are addressed.

Diagnostics expose published/received/error counts, configurable logging and `Log`/`Error` events. `LiveUiEnabled` on service settings is reserved for future integration.
