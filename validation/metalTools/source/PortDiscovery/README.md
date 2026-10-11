# metalTools.PortDiscovery

Small .NET 10 helpers for choosing a TCP port within an inclusive range.

`TcpPortRange` validates the range and returns candidates in randomized order,
with an optional preferred port first. `PortBinder.Bind` tries those candidates
using your application's actual bind callback and returns the successfully bound
port. It throws `InvalidOperationException` if every candidate returns false.

```csharp
using metalTools.PortDiscovery;

int port = PortBinder.Bind(
    new TcpPortRange(51200, 51299),
    tryBind: port => server.TryBind(port),
    preferredPort: 51200);
```

Here, `server.TryBind` represents your transport adapter: return true only after
the server has bound and retained the port; return false when the candidate is
unavailable. Clean up any partial resources before returning false. Unexpected
exceptions propagate immediately. The caller owns and disposes the server.

This avoids the race in probing a port, releasing it, and binding later.
The helper does not create sockets, reserve ports separately, or discover remote
services. Clients still need the selected endpoint through configuration or a
discovery mechanism.

You can also use `range.GetCandidates(preferredPort: 51200)` directly.
A preferred port outside the range is ignored. If a constrained range is
unnecessary, bind to port zero and let the OS assign a port instead.

See the [binding guide](../../docs/port-discovery.md) for a TCP listener example
and an EventPump integration proposal.

