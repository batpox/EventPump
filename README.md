# EventPump prototype (.NET 10)

A process-wide `EventPump` facade supports direct in-process dispatch (`Local`) and a separate NetMQ clearinghouse (`Service`). Names and subscription regexes are case-insensitive. Event payloads are JSON in service mode; local mode currently uses the same envelope for API consistency. The `source` directory follows the project's naming convention.

Documentation site: [overview](docs/index.html) · [architecture and usage guide](docs/guide.html) · [Python service examples](examples/python/README.md). GitHub Pages can serve this site from the `/docs` directory after Pages is enabled.\n\n## Build and try

```sh
dotnet build EventPump.sln
dotnet run --project source/EventPump.Service -- eventpump.json
# In another terminal, set Mode to Service in eventpump-client.json:
dotnet run --project examples/EventPump.Demo -- eventpump-client.json
```

The default client mode is `Local`, so the demo can run without the service. Call `EventPump.Configure(options)` once before first use or let it default to Local. `Subscribe(regex, callback)` returns a disposable registration. `Publish(name, payload)` returns the generated envelope. Call `Shutdown()` during application shutdown. Subscriber callback failures are reported via `Diagnostics.Error` and do not stop delivery.

## LiveUi integration

`EventPump.Diagnostics` exposes counters, mutable `LoggingEnabled`, `EventPattern`, `IncludePayload`, and `Log`/`Error` events. Register that instance with your LiveUi server in the host process; the actual LiveUi package/API was not supplied, so no binding is fabricated. Likewise `LiveUiEnabled` is reserved configuration and does not start LiveUi yet. Logging is diagnostic; the service's journal is independent of its switch.

## Present limits

This is a runnable architectural prototype, not production reliable messaging. Service subscriptions use NetMQ broadcast with regex matching in each client. ZeroMQ PUB/SUB may lose events during initial connection, disconnects, or slow consumer conditions. The clearinghouse journals accepted messages before acknowledging them, but it does not replay missed messages or resume subscriptions. A timed-out publish has an unknown outcome; retrying may duplicate the event, and there is no deduplication or monotonically ordered service ID. The journal is append-only, with no rotation, startup recovery, snapshot, or retention policy. Only one active service is supported; standby election, shared state, fencing, authentication, cross-language schema versioning, and service discovery are future work. Avoid relying on it for critical caster events until those are implemented and verified.

Local dispatch runs handlers synchronously on the publishing thread; service dispatch runs on the receiver thread. Do not block long-running handlers. JSON settings are read by the demo/service; the DLL also accepts options directly. EzConfig integration requires its concrete API.
