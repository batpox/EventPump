# Global discovery and automatic host startup

EventPump targets .NET 10. `LocalPump` remains entirely in-process: it never contacts,
starts, or advertises to DiscoveryHost. `GlobalPump` and `GlobalPumpClient` use the
shared metalTools registry by default.

The global server binds its three TCP sockets, then advertises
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

`SamplePublisher` and `SampleSubscriber` under `CasterExample` select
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

## Pooled ports and the LAN example

Set `GlobalPumpSettings.UsePortPool = true` to allocate the actual three
listeners through metalTools. Set both `FirstPort` and `LastPort` for an
inclusive range, or omit both for the shared default pool. The existing
endpoint settings supply bind hosts. Within an explicit range their ports
are preferred when eligible. All three listeners bind before registration.

Run `dotnet run --project tests/EventPump.DiscoverySmoke -c Release` for a
local collision and restart exercise. It holds the preferred control port
open, starts the client first, verifies delivery, and restarts the pump in
a different range.

To try DNS-SD across two machines on the same LAN, prepare a local feed from current metalTools using `tools/Use-MetalTools.ps1`. Add `-p:EnableRegistryMdns=true` to the client `dotnet run` commands until the mDNS package is published.

1. Start the [standalone DiscoveryHost](https://github.com/batpox/metalTools/blob/main/docs/automatic-discovery.md#optional-lan-advertisement)
   with `Discovery:MdnsInstance=TestRegistry` and a LAN-facing listener.
2. On the pump machine, set `EVENTPUMP_REGISTRY_HOST` to the registry's
   LAN address and `EVENTPUMP_ADVERTISED_ADDRESS` to the pump's IPv4 address.
   Set `EVENTPUMP_PORT_RANGE=51260-51279` and run
   `dotnet run --project examples/SampleEventPump`.
3. On the client machine, set `EVENTPUMP_REGISTRY_MDNS_INSTANCE=TestRegistry`
   and run `dotnet run --project CasterExample/SampleSubscriber`.
   Run the CasterExample publisher with the same variable and press Enter
   to generate events. The publisher requires the LiveUI checkout.
4. Keep the subscriber running. Restart SampleEventPump with
   `EVENTPUMP_PORT_RANGE=51300-51319`, then run the publisher again.
   The subscriber resolves the new endpoints and resumes delivery.

The server renews registrations at its configured registry address. LAN
clients browse `_metaltools-reg._tcp` before resolving the pump and browse
again after registration fails. They do not auto-launch a local registry in
this mode. Install Bonjour on Windows or Avahi on Linux.
