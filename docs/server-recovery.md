# Server restart recovery

Each `GlobalPump` has a fresh `ServerInstanceId` UUID and can run once. Create a new instance for each service run. The global client sends its complete current subscription set on every heartbeat, including after reconnecting. Register application subscriptions once.

```csharp
using EventPumpCore;

using var client = new GlobalPumpClient();
client.Diagnostics.Error += error => Console.Error.WriteLine($"{error.Operation}: {error.Message}");
using var events = client.Subscribe(@"^Caster\.NewSection$", message => Console.WriteLine(message.Name));
using var recovery = client.OnServerStart(instanceId =>
    Console.WriteLine($"Server {instanceId}: refresh application state here."));
Console.ReadLine();
```

`OnServerStart(Action<Guid>)` returns a disposable registration token. Its callback runs on the heartbeat thread after a successful acknowledgment of the full subscription set. It runs once per callback registration for each detected server instance, including the first connection. A handler registered after connection is notified of the current instance on the next successful heartbeat. Disposing the token prevents future callbacks; an already executing callback may finish. Client disposal removes all registrations.

Register subscriptions before the recovery callback. Do not call `Subscribe` again inside recovery: each call adds a separate handler. Use recovery to announce application state, invalidate cached values, or schedule a state query. Keep handlers short; marshal UI work to the UI thread and queue long operations in a bounded work queue. Handler exceptions are reported through `Diagnostics.Error` with operation `ServerStart`, and remaining handlers still run. Callbacks run outside registration and transport locks and can publish or dispose the client.

Heartbeats normally run every five seconds; registration requests have a one-second acknowledgment timeout. Recovery work can delay the next heartbeat. Transient network failures against the same UUID do not trigger another callback. If several server runs occur while disconnected, the client detects the instance it reconnects to, not every intervening run.

Registration proves the control-plane pattern set was accepted. It does not prove the PUB/SUB connection is ready, replay missed events, or guarantee delivery. Reconcile important application state separately. A timed-out publication has an unknown outcome; do not blindly retry non-idempotent work.

## Wire compatibility

Registration and heartbeat requests may include `"IncludeServerInstance": true`. A successful reply then has this form:

```json
{"ClientId":"11223344-5566-4788-99aa-bbccddeeff00","ServerInstanceId":"aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee"}
```

The server replies after registering the full pattern set. Unregister requests can request the same response shape. Requests without this flag still receive the plain client UUID. Subscriber-list requests still receive their existing JSON array. New .NET and Python clients accept the old UUID-only acknowledgment, allowing registration against an older server; restart detection requires an updated server. Error replies retain the `ERROR:` prefix.

## Server exception boundaries

Malformed publications and control requests are logged and receive one error reply. Monitoring observers are isolated so one failure does not skip the others. Diagnostic error observers are also isolated. Recoverable NetMQ receive, reply, and broadcast failures are logged; affected sockets are recreated on the service thread. A broadcast error after acceptance never attempts a second REP reply.

Endpoint bind/rebind and journal write/flush failures are critical: they are logged and propagate to the host, which exits with failure so a supervisor can restart it. No acceptance acknowledgment is sent before a successful journal flush. Process failures such as out-of-memory errors are not routine request errors. Service examples detach console cancellation handlers and dispose resources after `Run` exits. Hosts must call `Stop`, wait for `Run` to finish, and then dispose the pump.


## Automatic global discovery

GlobalPump advertises its bound endpoints through metalTools and GlobalPumpClient resolves them by service name. The shared local DiscoveryHost starts and recovers automatically; LocalPump remains independent. See [automatic discovery](https://github.com/batpox/EventPump/blob/main/docs/automatic-discovery.md) for configuration, explicit endpoint mode, deployment, and recovery tests.
