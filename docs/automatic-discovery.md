# Global discovery and automatic host startup

EventPump targets .NET 10. `LocalPump` remains entirely in-process: it never contacts,
starts, or advertises to DiscoveryHost. `GlobalPump` and `GlobalPumpClient` use the
shared metalTools registry by default.

The global server binds its three configured TCP sockets, then advertises
`EventPump.Control`, `EventPump.Publish`, and `EventPump.Subscribe`. Records have a
common service name and identifiers derived from the server instance ID. Clients
only accept the complete endpoint set belonging to that instance; partial renewal
or a restart cannot combine endpoints from different instances. Multiple matching
control records produce an explicit ambiguity error.

```csharp
var discovery = new EventPumpDiscoveryOptions
{
    Host = "127.0.0.1", Port = 51220, ServiceName = "MyPump",
    Launch = new() { Enabled = true, StartupTimeout = TimeSpan.FromSeconds(5) }
};
using var server = new GlobalPump(new GlobalPumpSettings { Discovery = discovery });
// Run server.Run() on its owning application thread, and call Stop() for shutdown.
using var client = new GlobalPumpClient(new EventPumpOptions { Discovery = discovery });
```

Registration renewals are managed by `metalTools.ServiceDiscovery.Hosting`. A failed
local registry request reuses or starts the independent DiscoveryHost, waits for a
protocol response, and retries once. Server renewal restores records after registry
loss. Clients can start before the application server; their heartbeat resolves the
registered endpoints when they become available. Failed application registration
clears the endpoint set and the next attempt queries the registry again, allowing
an application server to move to new configured ports. Existing subscription patterns
are restored before `OnServerStart` runs. Publications with unknown outcomes are never
automatically replayed. DiscoveryHost startup does not start a GlobalPump application.

`Launch.Enabled = false` retains discovery through an externally managed registry.
`Discovery.Enabled = false` bypasses the registry entirely and uses PublishEndpoint,
SubscribeEndpoint, and ControlEndpoint directly. This is an intentional override,
not an automatic fallback. Remote registry failures retain the configured remote
origin and report through diagnostics; no local replacement is created.

Both sides must use the same registry address and ServiceName. Set AdvertisedAddress
to a reachable IP for wildcard application binds. The registry itself defaults to
loopback: run a configured service on a reachable address for multiple machines.

## Deployment and examples

The EventPump library depends on `metalTools.DiscoveryHost`; its build target copies
the independent host and dependencies into `discovery/` in application build/publish
output. The framework-dependent host needs the .NET 10 runtime. For self-contained
deployment, publish DiscoveryHost for the target platform and set Launch.HostPath.
Disposing a client or server does not stop the shared host; unregister does not
launch a replacement during shutdown.

`SamplePublisher` and `SampleSubscriber` under `examples/CasterExample` select
`SampleEventPump` through the registry. Run the subscriber before the publisher;
DiscoveryHost starts automatically, but the `SampleEventPump` service must be running. The optional
SampleEventPump.LiveUi uses the same registry settings and current LiveUi.Core APIs.
Its source expects a sibling LiveUI checkout, or `-p:LiveUiSourcePath=/path/to/LiveUI`.

Before the matching metalTools packages are published, pull the sibling metalTools
checkout and run `pwsh -File tools/Use-MetalTools.ps1`; this builds a local feed for
normal solution restores. CI tests the exact coordinated source through a local feed.

The existing smoke suite exercises explicit endpoint transport and recovery.
`dotnet run --project tests/EventPump.DiscoverySmoke -c Release` checks client-first,
server-first, registry replacement, changed application endpoints, actual delivery,
registration removal, and LocalPump independence on Windows and Linux.
