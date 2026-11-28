# EventPump Communications Design

EventPump already supports Windows and Linux through its .NET 10 GlobalPump client. The proposed ESP32 integration adds an ASP.NET Core HTTP gateway that publishes through the same client. DNS-SD over mDNS lets panels discover the gateway on the local network without a compiled server address or application port.

## Discovery and connection

| Participant | Discovery | Transport |
| --- | --- | --- |
| Windows and Linux applications | Resolve `HouseEventPump` through the existing metalTools registry | GlobalPump's ZeroMQ endpoints |
| ESP32 panels | Browse `_eventpump-http._tcp.local.` | HTTP with JSON |
| HTTP gateway | Resolve the same GlobalPump as the .NET clients | GlobalPump's ZeroMQ endpoints |

The gateway advertises an instance such as `House Events` after its HTTP listener is ready. A panel joins Wi-Fi, discovers the gateway's address and port, then declares its events. If no instance responds, it retries while keeping the UI responsive. If several gateways respond, it uses a remembered selection or asks the operator to choose. After a connection failure, it can discover the endpoint again.

## Declare and publish

A **declaration** identifies an event a particular device can produce and the payload schema version it supports. A **publication** is one occurrence of that event with its data. A declaration can appear in LiveUi before the device publishes any readings. The declaration operation replaces the device's complete list, so repeating it after reconnect is safe.

## Windows and Linux example

This uses the existing EventPump API on .NET 10. Deployment settings supply the registry host and port. The registry resolves GlobalPump's publish, subscribe, and control endpoints.

```csharp
using EventPumpCore;

using var pump = new GlobalPumpClient(new EventPumpOptions
{
    Discovery = new()
    {
        Host = settings.RegistryHost,
        Port = settings.RegistryPort,
        ServiceName = "HouseEventPump"
    }
});

using var subscription = pump.Subscribe(
    @"^ArcPanel\.TemperatureMeasured$",
    message => Console.WriteLine(message.PayloadJson));

// Keep the pump and subscription alive for the application's lifetime.
```

## ESP32 example

This Arduino fragment assumes Wi-Fi and `MDNS.begin()` are already initialized and one matching gateway is available. The `sendJson` helper wraps Arduino `HTTPClient` and returns the HTTP status. `deviceId` is the panel's stable hardware identifier. The first POST illustrates a reading. Subsequent POSTs run on the panel's normal reporting interval.

```cpp
int count = MDNS.queryService("eventpump-http", "tcp");
if (count != 1) return;  // Retry discovery or select an instance.

String baseUrl = "http://" + MDNS.address(0).toString()
               + ":" + String(MDNS.port(0));
String publisherUrl = baseUrl + "/v1/publishers/" + deviceId;

int declared = sendJson("PUT", publisherUrl + "/declarations", R"json(
  [{"name":"ArcPanel.TemperatureMeasured","schemaVersion":1}]
)json");

if (declared != 204) return;

int published = sendJson("POST", publisherUrl + "/events", R"json(
  {"name":"ArcPanel.TemperatureMeasured","schemaVersion":1,
   "data":{"temperatureF":68.4}}
)json");
```

## Proposed gateway

The following ASP.NET Core route sketch assumes an initialized `pump` and a proposed `publishers` registry. The registry validates device IDs, event names, supported schema versions, and payload shape, size, and units. Enforce a request-size limit at the HTTP boundary as well.

```csharp
using System.Text.Json;

// Map these routes on the gateway's WebApplication.
app.MapPut("/v1/publishers/{deviceId}/declarations",
    (string deviceId, EventDeclaration[] declarations) =>
        publishers.ReplaceDeclarations(deviceId, declarations)
            ? Results.NoContent()
            : Results.BadRequest());

app.MapPost("/v1/publishers/{deviceId}/events",
    (string deviceId, DeviceEvent reading) =>
    {
        if (!publishers.Accepts(deviceId, reading))
            return Results.BadRequest();

        var accepted = pump.Publish(reading.Name, new
        {
            DeviceId = deviceId,
            reading.SchemaVersion,
            reading.Data
        });

        publishers.RecordAcceptance(deviceId, reading.Name, accepted.Id);
        return Results.Ok(new { EventId = accepted.Id });
    });

record EventDeclaration(string Name, int SchemaVersion);
record DeviceEvent(string Name, int SchemaVersion, JsonElement Data);
```

A successful POST means GlobalPump accepted and journaled the event. A timeout leaves the outcome unknown. If retries are needed, include a stable application operation ID and make consumers idempotent. When the application needs confirmation that a consumer completed work, publish a result event referencing the original event or operation ID.

## LiveUi and scope

The publisher registry can expose declared events, last contact, and last accepted event through LiveUi. Arc could display that view alongside GlobalPump's existing subscriber list. Windows and Linux publishers can use the same declaration API if their capabilities should appear in the publisher list. Discovery shows reachable gateways. The gateway's request records show which publishers contacted it and what happened to their requests.

The examples cover publishing on a trusted LAN. ESP32 subscriptions, device authentication, and encrypted transport require additional design. A hardware ID identifies a device in the registry. The example HTTP routes do not authenticate that identity.

## References

- [EventPump automatic discovery](automatic-discovery.md)
- [EventPump architecture and delivery semantics](EventPump-2026.md)
- [DNS-Based Service Discovery, RFC 6763](https://www.rfc-editor.org/rfc/rfc6763)
- [Espressif Arduino ESP32 DNS-SD example](https://github.com/espressif/arduino-esp32/blob/master/libraries/ESPmDNS/examples/mDNS-SD_Extended/mDNS-SD_Extended.ino)
