# EventPump prototype (.NET 10)

See [server restart recovery](docs/server-recovery.md) for automatic subscription restoration, `OnServerStart` callbacks, wire compatibility, and server exception boundaries.

EventPump uses the same `Publish` and `Subscribe` API in two contexts. `LocalPump` delivers within one process; `GlobalPumpClient` connects to a separate `GlobalPump` service process. Each context has independent subscriptions. A process may create several instances and connect to more than one service.

An event carries a name and optional JSON payload. For example, `NewSection` may carry `StrandId` and `SectionId` so subscribers can look up further details. Names and subscription regular expressions are case-insensitive.

Read the [EventPump-2026 architecture and migration document](docs/EventPump-2026.md) ([Word version](docs/EventPump-2026.docx)), the [website](docs/index.html), [architecture and usage guide](docs/guide.html), and [Python service examples](examples/python/README.md). GitHub Pages can serve the website from `main` / `docs`.

## Build

```sh
dotnet build EventPump.sln
```

## Run the samples

In one terminal, start the long-running global service:

```sh
dotnet run --project examples/SampleEventPump
```

In separate terminals, start a subscriber first, then the caster publisher:

```sh
dotnet run --project examples/CasterExample/SampleSubscriber
dotnet run --project examples/CasterExample/SamplePublisher
```

`CasterExample` uses `metalTools.StateMachine` to model the caster, turret, tundish, and each strand. It publishes state transitions, turret load/open events, tundish mass updates, and a `Section` event at every foot of strand travel. Start the global service above before these processes.

The accelerated defaults are 2 strands, a 100,000 lb ladle emptied over 2 simulated minutes, 30 in/min casting speed, and a 12 x 12 in cross-section. Steel density is 0.2836 lb/in³, and one simulated minute takes 100 ms. Tundish mass changes by ladle inflow minus `crossSection × density × counterDistance` for all strands. These values make a short demonstration; they are not operating setpoints. Use `dotnet run --project examples/CasterExample/SamplePublisher -- --strands 3` to change the strand count, or `--emergency-after-minutes 1` to exercise emergency transitions.

For synchronous, in-process transitions with two subscribers and no service:

```sh
dotnet run --project examples/SampleLocalPumpAndClients
```

The original configurable service can still run with `dotnet run --project source/EventPump.Service -- eventpump.json`. `EventPump.Demo` uses `eventpump-client.json` to connect to that service.

## Subscriber registration and LiveUi

Every `GlobalPumpClient` reports its complete subscription patterns to the GlobalPump control endpoint (default port 51252). It refreshes them every five seconds and unregisters on clean shutdown. `GlobalPump.Subscribers.GetRegistrations()` returns client IDs, process names, patterns, last heartbeat UTC and active status. Publishers can call `GlobalPumpClient.GetSubscribers()` to inspect the same service list. A heartbeat within the last 15 seconds counts as active. A crashed client remains listed as inactive; registration indicates recent contact, not receipt of a particular event. Python subscribers also use this protocol.

For the optional [LiveUi integration](integrations/EventPump.LiveUi), check out `batpox/LiveUI` beside this repository. Run `dotnet run --project examples/SampleEventPump.LiveUi` instead of SampleEventPump. It registers two actual LiveUi targets: GlobalPump endpoints/counters and the SubscriberRegistry client list with heartbeat ages. This adapter is separate from the core solution because LiveUI currently lives in its own private repository and is not a declared package dependency. Its target values are monitoring-only.

## Delivery model and limits

Local handlers execute synchronously on the publishing thread. A client subscribed through `GlobalPumpClient`, even in the publishing process, receives the event only after a round trip through `GlobalPump`. Global events are journaled before acknowledgment, but broadcasts are best effort: startup, disconnects, and slow consumers may lose messages. The journal has no replay or retention policy. Timed-out publishes have an unknown outcome and retries can duplicate events. There is no authentication, discovery, or failover. Registrations are observational; they do not guarantee broadcast delivery. Avoid critical control events until these are addressed.

Diagnostics expose published/received/error counts, configurable logging and `Log`/`Error` events. `LiveUiEnabled` on service settings is reserved for future integration.

## Repository layout

| Path | Purpose |
| --- | --- |
| `source/EventPump` | Local and global pump library |
| `source/EventPump.Service` | Configurable standalone service |
| `examples/` | .NET and Python runnable examples |
| `integrations/EventPump.LiveUi` | Optional LiveUi adapter; requires a sibling `LiveUI` checkout |
| `tests/EventPump.Smoke` | Standalone smoke checks |
| `docs/` | GitHub Pages website and usage guide |
| `eventpump.json`, `eventpump-client.json` | Example service and client settings |

The standard library and service build through `EventPump.sln`; the optional LiveUi adapter is outside that solution because it references a separate repository. Source projects live under `source/`.

## License

EventPump is licensed under the [Apache License 2.0](LICENSE.txt). The library project declares `Apache-2.0` for NuGet packages.



## Automatic global discovery

GlobalPump advertises its bound endpoints through metalTools and GlobalPumpClient resolves them by service name. The shared local DiscoveryHost starts and recovers automatically; LocalPump remains independent. See [automatic discovery](https://github.com/batpox/EventPump/blob/main/docs/automatic-discovery.md) for configuration, explicit endpoint mode, deployment, and recovery tests.
