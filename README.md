# EventPump (.NET 10)

See [server restart recovery](docs/server-recovery.md) for automatic subscription restoration, `OnServerStart` callbacks, wire compatibility, and server exception boundaries.

EventPump uses the same `Publish` and `Subscribe` API in two contexts. `LocalPump` delivers within one process; `GlobalPumpClient` connects to a separate `GlobalPump` service process. Each context has independent subscriptions. A process may create several instances and connect to more than one service.

An event carries a name and optional JSON payload. For example, `NewSection` may carry `StrandId` and `SectionId` so subscribers can look up further details. Names and subscription regular expressions are case-insensitive.

Read the [EventPump-2026 architecture and migration document](docs/EventPump-2026.md) ([Word version](docs/EventPump-2026.docx)), the [website](docs/index.html), [architecture and usage guide](docs/guide.html), and [Python service examples](examples/python/README.md). The 2026 document includes a comparison and API migration map for the [May 2013 specification](docs/EventPump.docx), which is retained as a historical reference. GitHub Pages can serve the website from `main` / `docs`.

## License, support and safe deployment

EventPump is provided under the **Apache License 2.0**, as-is, without warranty or guaranteed support. No service-level agreement or commitment to maintenance, updates, or technical support is implied. See the [license](https://github.com/batpox/EventPump/blob/main/LICENSE.txt), including Sections 7 and 8, and [copyright notice](https://github.com/batpox/EventPump/blob/main/NOTICE.txt).

**For industrial applications:** EventPump is not designed or certified for safety-critical control, interlocks, or emergency shutdown. Users are responsible for validating suitability in their own environments. GlobalPump has no built-in authentication or authorization: keep its endpoints and discovery registry on trusted, access-controlled networks; never expose them directly to the public internet. See the [security and support policy](https://github.com/batpox/EventPump/blob/main/SECURITY.md) for reporting and deployment guidance.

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
dotnet run --project CasterExample/SampleSubscriber
dotnet run --project CasterExample/SamplePublisher
```

`CasterExample` models timed ladle loading, tundish filling and recovery, strand slowdown during changeover, and tailout with `metalTools.StateMachine`. Press Enter in the publisher to initiate the first ladle load. See the [CasterExample README](CasterExample/README.md) for the timing model, equations, event topics, defaults, and command-line options. Start the global service above before these processes. The publisher uses LiveUi and requires a sibling LiveUI checkout. It builds separately from the core solution.

For synchronous, in-process transitions with two subscribers and no service:

```sh
dotnet run --project examples/SampleLocalPumpAndClients
```

The original configurable service can still run with `dotnet run --project source/EventPump.Service -- eventpump.json`. `EventPump.Demo` uses `eventpump-client.json` to connect to that service.

## Subscriber registration and LiveUi

Every `GlobalPumpClient` reports its complete subscription patterns to the GlobalPump control endpoint (default port 51252). It refreshes them every five seconds and unregisters on clean shutdown. `GlobalPump.Subscribers.GetRegistrations()` returns client IDs, process names, patterns, last heartbeat UTC and active status. Publishers can call `GlobalPumpClient.GetSubscribers()` to inspect the same service list. A heartbeat within the last 15 seconds counts as active. A crashed client remains listed as inactive; registration indicates recent contact, not receipt of a particular event. Python subscribers also use this protocol.

For the optional [LiveUi integration](integrations/EventPump.LiveUi), check out `batpox/LiveUI` beside this repository. Run `dotnet run --project examples/SampleEventPump.LiveUi` instead of SampleEventPump. It registers two actual LiveUi targets: GlobalPump endpoints/counters and the SubscriberRegistry client list with heartbeat ages. This adapter is separate from the core solution because LiveUI currently lives in its own private repository and is not a declared package dependency. Its target values are monitoring-only.

## Delivery model and limits

Local handlers execute synchronously on the publishing thread. A client subscribed through `GlobalPumpClient`, even in the publishing process, receives the event only after a round trip through `GlobalPump`. Durable and Buffered events are journaled before acknowledgment. Optional Streaming events bypass the journal, but broadcasts are best effort: startup, disconnects, and slow consumers may lose messages. The journal has no replay or retention policy. Timed-out publishes have an unknown outcome and retries can duplicate events. There is no authentication or automatic failover. Registrations are observational; they do not guarantee broadcast delivery. Avoid critical control events until these are addressed.

Diagnostics expose published/received/error counts, configurable logging and `Log`/`Error` events. An application can provide a caller-owned `ILoggerLite` in `EventPumpLoggingOptions.Sink`. The standalone service archives timestamped LoggerLite diagnostics under `logs/` by default. Set `DiagnosticsDirectory` in `eventpump.json` to change the path, or set it to `null` for console-only diagnostics. Event payload logging is off unless `IncludePayload` is enabled. LoggerLite diagnostics and the acknowledgment journal have independent lifecycles and delivery guarantees. `LiveUiEnabled` on service settings is reserved for future integration.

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


## Verify and release

```sh
dotnet build EventPump.sln -c Release
dotnet run --project tests/EventPump.Smoke -c Release
dotnet run --project tests/EventPump.DiscoverySmoke -c Release
dotnet pack source/EventPump/EventPump.csproj -c Release --no-build -o artifacts/packages
python3 tools/verify_api_docs.py
```

The **2026.12.07** source release packs as NuGet **2026.12.7**. The GitHub publish workflow runs on a version tag or manual dispatch and uses NuGet trusted publishing. Configure the `EventPump` publishing policy for this repository, workflow `nuget-release.yml`, and environment `nuget-release`. The job uses the repository variable `NUGET_USER` for the authorized NuGet account. Verify the package is on the feed before upgrading dependent repositories.

## Timestamped Windows releases

Run Publish from the repository checkout on the development PC with the .NET 10 SDK:

```powershell
.\scripts\Release.ps1 Publish
```

Publish stages a framework-dependent Windows x64 build in a temporary folder, then renames it to `yyyy-MM-dd_HHmmss_fff` under `D:\Releases\EventPump`. Transfer the complete timestamped folder to the corresponding location on the service host. Install the **.NET 10 Runtime** there. Use `-ReleaseRoot` on either machine to override `D:\Releases`.

Keep the host-specific settings in the persistent service data folder described below.

Copy `scripts\Release.ps1` to the host if it has no checkout. From an elevated Windows PowerShell prompt on the host, run:

```powershell
.\scripts\Release.ps1 Deploy
```

Deploy takes the newest timestamp and moves it to `Services\<timestamp>`. It preserves the existing service account, startup mode, and recovery settings. First installs use LocalService and start automatically. If the service fails its startup check, Deploy restores the previous service command and running state. The check verifies service process startup. Check the application's normal endpoint or client after deploying.

For manual rollback, select the previous timestamp:

```powershell
.\scripts\Release.ps1 Deploy -Release '2026-12-11_130000_000'
```

The release contains the standalone GlobalPump executable and its example eventpump.json. Put host overrides in Services\ServiceData\eventpump.json. Relative journal and diagnostics paths resolve under Services\ServiceData\State; move any existing journal there before switching. Verify discovery and publish/subscribe from a client after deploying.

## Performance

See [performance guidance and benchmarks](docs/Performance.md) for configuration, limits and regression checks.
