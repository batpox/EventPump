# metalTools.ServiceDiscovery.Hosting

Optional .NET 10 Generic Host integration for the TCP discovery listener and endpoint advertisements. Core `metalTools.ServiceDiscovery` clients and leases remain independent of hosting dependencies.

Use `builder.Services.AddDiscoveryHost(...)` to start the listener before background workers run, observe listener/expiry failures, and stop it during graceful shutdown. Bind `DiscoveryHostOptions` from the host's `Discovery` configuration section. Relative table paths resolve against the host content root; deployed services should use an absolute writable data path. Default storage uses the service account's local application data folder.

Use `builder.Services.AddDiscoveryRegistration(services => serviceDescription, options => ...)` to advertise an application endpoint, renew it, retry a registry outage, and attempt bounded unregister during shutdown. The descriptor factory runs when the registration background worker begins; advertise only an endpoint already listening. An application's asynchronous background startup is not proof of readiness: coordinate readiness explicitly before exposing its endpoint. Defaults are localhost:51220, a 15-second renewal/retry interval, and a three-second unregister timeout. Registry lifetime must exceed the heartbeat interval. Configure these options at registration time.

Register the listener/application service before its advertisement. The default host stops services in reverse registration order, so an advertisement can unregister before its registry/listener stops. Do not enable concurrent startup/shutdown without explicitly coordinating readiness and unregister ordering.

The host adapter does not launch registry processes automatically. Standalone `EnsureRunningAsync` and `KeepAliveAsync` APIs remain available. Invalid descriptions/configuration fail the worker; network outages are logged and retried. An unreachable registry on shutdown is handled by expiry.

`DiscoveryHost` moved from the executable assembly into this package, retaining its namespace and standalone `Create(string[])`, `StartAsync`, and `StopAsync` APIs. Consumers referencing its old executable assembly should rebuild against this package. `DiscoveryHost.Completion` exposes worker faults. Always stop/await before disposal.


## Automatic local startup

Queries and registrations can reuse or start the independent local DiscoveryHost with `WithAutomaticStartup()`. Host-managed registration enables this by default. Add `metalTools.DiscoveryHost` to the executable application to deploy the host into its `discovery` folder. Remote registries are never replaced locally. See [automatic discovery](https://github.com/batpox/metalTools/blob/main/docs/automatic-discovery.md) for settings, recovery, deployment, and service ownership.
