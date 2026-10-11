# metalBlender DiscoveryHost

.NET 10 TCP service on port 51220. Hosts the JSON registration table and removes
expired servers. This executable uses the .NET Generic Host and supports console,
Windows Service, and systemd lifetimes. It is an application, not a NuGet package.

Settings come from `appsettings.json`, environment variables, and command-line
arguments. Use `--config /path/to/settings.json` for an explicit settings file;
environment variables and command-line arguments retain precedence. Writable data
and logs default to the current account's local application-data directory.

See [Generic Host integration](../../docs/generic-host.md) for configuration,
lifecycle, deployment, and the reusable `metalTools.ServiceDiscovery.Hosting`
package. See [the discovery guide](../../docs/service-discovery.md) for the wire
protocol and registry behavior.


## Automatic local startup

Queries and registrations can reuse or start the independent local DiscoveryHost with `WithAutomaticStartup()`. Host-managed registration enables this by default. Add `metalTools.DiscoveryHost` to the executable application to deploy the host into its `discovery` folder. Remote registries are never replaced locally. See [automatic discovery](https://github.com/batpox/metalTools/blob/main/docs/automatic-discovery.md) for settings, recovery, deployment, and service ownership.
