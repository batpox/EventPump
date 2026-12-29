# EventPump-2026

Architecture, migration, Linux deployment, and language interoperability

Daniel T. Houck | October 7, 2026 | Revision 2

## 1. Purpose and design

EventPump lets a publisher announce that something happened without knowing which components will respond. A publisher supplies an event name and optional data; subscribers supply patterns and actions. The pump connects them. This keeps the event contract visible while allowing applications to add, remove, or replace subscribers independently.

The 2013 specification, revision 0.9 for EventPump 1.0.4.3, already supported case-insensitive string names, regular-expression subscriptions, small auxiliary data, multiple servers, and clients on different machines. Those ideas remain central. The major change is how they are implemented and where execution occurs.

The 2026 architecture makes the scope of that connection explicit. A LocalPump is a clearinghouse inside one process. A GlobalPump is a separate service that accepts and distributes events between processes. A GlobalPumpClient connects a .NET application to that service. Local and global clients expose the same Publish and Subscribe operations, but their execution and failure behavior differ.

The implementation targets modern .NET 10, the successor to .NET Core, rather than Windows-only .NET Framework. JSON carries application data across the process boundary, and NetMQ implements the service's ZeroMQ transport. These choices make a headless Linux host and clients written in other languages practical without requiring every participant to load a C# assembly.

EventPump-2026 is a breaking architecture/API change relative to the previous EventPump generation. Existing applications should migrate deliberately rather than substitute a new DLL and assume unchanged behavior. The key migration boundary is the event contract: agree on what an event means, where it is published, and what evidence is required before an application regards the work as complete.

### Design priorities

- Keep publication independent of subscriber identity and implementation.
- Make local versus cross-process delivery an explicit choice.
- Use readable string names and portable JSON data rather than a shared event enum or CLR object graph.
- Expose registrations, heartbeats, counters, and failures for diagnosis.
- Keep transport, user interface integration, and future delivery guarantees separate from application event meaning.

The repository currently describes this implementation as a prototype. This document describes implemented behavior and labels deployment examples and future extensions accordingly; it does not turn a proposed capability into a delivery guarantee.

## 2. From the 2013 design to 2026

The original design used a stateful EventPump Server and an EventPumpClient assembly, targeting .NET Framework 2.0. Its default transport was MSMQ private queues. A client identified itself and its server by name and address, with options for alternate names, queue purging, queue deletion, and local queue permissions. The server selected recipient clients and forwarded an event to their queues. Events received by a client entered an internal FIFO and were delivered on timer ticks.

The new design adds a direct in-process path and replaces the global queue arrangement with JSON/ZeroMQ over TCP. A local event needs no installed service or message-queue infrastructure. A global client connects to three configured service endpoints. Its .NET implementation remains packaged as a library, while the wire contract can also be implemented by Python or native-language clients.

### Architecture and execution changes

| Concern | 2013 specification | 2026 implementation |
| --- | --- | --- |
| Runtime and deployment | .NET Framework 2.0; Windows/MSMQ installation kits | .NET 10 library and console service; Linux qualification path |
| Same-process use | Server/client delivery; no separate LocalPump API documented | Explicit synchronous LocalPump with independent subscriptions |
| Global transport | Default MSMQ; an IClientServer transport abstraction | NetMQ/ZeroMQ sockets; no public pluggable transport interface |
| Client identity | Named private queue; alternate names avoid collisions | UUID per global client instance; process description for diagnostics |
| Recipient selection | Server determines each recipient client | Service broadcasts to connected SUB sockets; clients match names |
| Handler scheduling | Internal FIFO; MillisecondsPerTick and MaxEventsToProcessPerTick | Local publisher thread or global receiver thread; no tick/FIFO tuning API |
| Data and configuration | Auxiliary string; .config settings; XML information and snapshots | JSON payload contracts, JSON settings, and JSON control replies |

The reason for changing the transport is to remove Windows queue installation and queue-name/permission dependencies from participating applications. A Debian or Ubuntu service and a Python process can exchange the same envelope without Windows MSMQ or the .NET client DLL. This is a change in transport and deployment, not a claim that JSON alone makes any TCP client compatible.

The shared IEventPump API lets application code express publication and subscription consistently. The explicit context prevents a synchronous local notification from being confused with asynchronous cross-process work. The original case-insensitive names and regex subscriptions are retained design decisions, rather than features newly introduced in 2026.

### Monitoring and recovery changes

The old server persisted client and event metadata in EventPumpState.xml and described a complete event dictionary with declarers, subscribers, counts, and last-declared times. It loaded that metadata on restart and pinged known clients. The new journal persists accepted event envelopes; the subscriber registry and counters are in memory. On restart, clients refresh their registrations, but the service does not rebuild the old dictionary or recover registry state from its journal. These are different forms of persistence.

The old [EP].Ping and OnPingReceived/OnStateChange contract is replaced by client-initiated registration heartbeats and diagnostic errors. IsActive in the new registry means recent contact with the control endpoint; it does not establish that a client is receiving broadcasts. The current client has no equivalent public active/inactive state-change event.

### Features that must be planned separately

| Old documented feature | Current status | Migration consequence |
| --- | --- | --- |
| Full XML event/client dictionary and RequestInformation | GetSubscribers returns registrations only | Build event catalogs or per-event history separately if required |
| EventPump Viewer real-time/history graphs and test tools | Optional LiveUi counters/registry; runnable samples | LiveUi is not yet a feature-equivalent replacement for the Viewer |
| RelayFile and server-to-server relay | No built-in relay | Use an explicit application bridge with loop/duplicate controls |
| Legacy Insight Event Manager compatibility goal | No compatibility adapter supplied | Keep the old boundary or implement and test a translation adapter |
| Windows Application Event Log sink | Diagnostic events and console service output | Connect diagnostics to the host's chosen logging system |
| MSMQ queue lifecycle and ACL options | No queues or matching constructor options | Review network access and journal lifecycle instead |

This redesign trades a richer Windows-specific operational package for a smaller portable core. It does not retain every old facility. Applications that relied on the Viewer, persisted dictionary, relay, or queue behavior need an explicit replacement plan. In particular, an acceptance journal is not a durable subscriber queue, a replay service, or proof of completed work. The 2013 document does not specify enough MSMQ transaction/durability details to justify claiming an old end-to-end delivery guarantee; the 2026 limits are stated directly in section 6.

## 3. The two clearinghouses

| Component | Scope and responsibility | Execution behavior |
| --- | --- | --- |
| LocalPump | Owns subscriptions inside one process | Calls matching handlers synchronously on the publisher's thread |
| GlobalPumpClient | Publishes to and receives from one GlobalPump | Publish waits for service acceptance; receive handlers run on its receiver thread |
| GlobalPump | Separate service; journal, broadcast, registry | Accepts events through request/reply and broadcasts them through a publisher socket |
| IEventPump | Common .NET interface | Publish, Subscribe, Diagnostics, and Dispose |

There is no automatic bridge between a LocalPump and a GlobalPumpClient. Each instance owns an independent subscription set. Two LocalPump instances in the same process do not share events. A process may own several global clients connected to different services.

A LocalPump publication creates an envelope and invokes matching subscriptions before Publish returns. A slow handler therefore delays the publisher. Handlers should avoid lengthy work unless that synchronous dependency is intentional. A handler that publishes another local event creates a nested call; careless cycles can recurse indefinitely.

A global publication takes a different path. The client sends the envelope to the service; the service appends it to its journal, flushes it to disk, acknowledges the event ID, and broadcasts the original JSON. Matching happens at each receiving client. Even a global subscriber in the publishing process receives through the service, without a special local shortcut.

Publish returning does not mean a global handler has run. The service sends its acknowledgment before its broadcast, and receiving is independent of the publishing call. A subscriber may receive while the publisher is returning, or later, or fail to receive altogether. Application state must not depend on the relative timing of those threads.

Global clients currently subscribe to all transport broadcasts and apply their regular expressions locally. Registry patterns support observation; they do not direct selective server-side routing. Broadcast traffic therefore grows with the complete event stream received by every client, even if a client handles only a few names.

## 4. The event contract

An EventMessage contains five fields. The global wire format uses these exact property names.

| Field | Representation | Meaning |
| --- | --- | --- |
| Id | UUID string | Identity assigned by the publisher |
| Timestamp | ISO 8601 timestamp with offset | Publisher's event timestamp; .NET publications use UTC |
| Name | String | Event name matched by subscriber patterns |
| PayloadJson | JSON string or null | Serialized application data, inside the envelope |
| Publisher | String | Publisher description; .NET uses its process path |

PayloadJson is a string containing JSON, not a nested JSON object. A receiver decodes the envelope, then decodes PayloadJson if it is non-null. Supplying a JSON text string as the .NET Publish payload serializes that string again; normally pass a DTO or anonymous object instead.

Example global envelope:

```json
{
  "Id": "11223344-5566-4788-99aa-bbccddeeff00",
  "Timestamp": "2026-10-07T13:00:00Z",
  "Name": "Caster.NewSection",
  "PayloadJson": "{\"StrandId\":1,\"SectionId\":42}",
  "Publisher": "caster-tracking"
}
```

Name matching in .NET is case-insensitive and culture-invariant. Patterns are regular expressions, not shell wildcards or ZeroMQ topic prefixes. Use anchors for an exact event: ^Caster\.NewSection$ matches that name; an unanchored pattern can also match a substring. The .NET implementation limits each regex match to 100 milliseconds.

Names should describe application meaning, such as Caster.NewSection or Boiler.LeakDetected. Prefixing by domain reduces collisions. For incompatible application payload changes, adopt a new name or an explicit payload schema version. The present transport envelope has no protocol-version negotiation.

Use stable identifiers, explicit units, UTC timestamps, and ordinary JSON primitives. Avoid CLR type names, object references, NaN, and language-specific representations. IDs that require exact large-integer precision across languages can be encoded as strings by agreement. Python and .NET regex engines differ; use simple ASCII patterns for shared contracts and verify equivalence.

The old guidance to keep auxiliary data small still applies: publish a fact and its identifiers, then let consumers retrieve larger data through the owning application. Its roughly 1,000-byte suggestion was guidance, not a current enforced limit. The old several-hundred-events-per-second benchmark on Windows Server 2003 is not a benchmark of this implementation.

## 5. Using the .NET API

These examples are for modern .NET 10, not .NET Framework. The namespace is EventPumpCore; the library project and NuGet package are named EventPump.

```csharp
using EventPumpCore;

using IEventPump pump = new LocalPump();
using var subscription = pump.Subscribe(
    @"^Caster\.NewSection$",
    message =>
    {
        var data = message.GetPayload<SectionCreated>();
        if (data is not null)
            Console.WriteLine(data.SectionId);
    });

pump.Publish("Caster.NewSection", new SectionCreated(1, 42));

public sealed record SectionCreated(int StrandId, int SectionId);
```

Select a global context by constructing a GlobalPumpClient instead. The same Publish/Subscribe calls now communicate through the service.

```csharp
using EventPumpCore;

using var pump = new GlobalPumpClient(new EventPumpOptions
{
    PublishEndpoint = "tcp://192.168.1.40:51250",
    SubscribeEndpoint = "tcp://192.168.1.40:51251",
    ControlEndpoint = "tcp://192.168.1.40:51252"
});
using var subscription = pump.Subscribe(
    @"^Boiler\.Temperature$",
    message => Console.WriteLine(message.PayloadJson));

Console.ReadLine(); // Keep this sample client alive to receive.
```

Dispose the subscription token to unsubscribe, and dispose the pump when its owner shuts down. Own the pump at an appropriate application lifetime rather than create a new global client for every event.

Subscribe returns IDisposable, and Publish returns EventMessage. The current API uses direct constructors and methods; it does not contain a fluent builder. Applications may inject IEventPump to share application logic between contexts, but must still account for their different timing and failure semantics.

Local dispatch catches handler failures, reports them through Diagnostics.Error, and continues to later subscriptions. Publish returning is consequently not proof that all local handlers succeeded either. Global callbacks run on a background receiver thread; desktop UI changes need the UI's dispatcher. Serialize or synchronize application state shared with other threads. Long global handlers block that client's subsequent receive processing.

## 6. Delivery, persistence, and failure

| Observation | What it establishes | What it does not establish |
| --- | --- | --- |
| Local Publish returned | Synchronous dispatch was attempted | Every handler succeeded |
| Global acknowledgment equals Id | The service journaled and flushed the event before acknowledging | A subscriber received or completed it |
| Registration is active | The service recently heard from that client | Its subscriptions are ready or its handlers are healthy |
| An event exists in the journal | The service recorded the submitted JSON | It can currently replay or redeliver it |

Global publishing uses a five-second reply timeout. A timeout means the outcome is unknown: the service may have recorded the event while the reply was lost or delayed. Blind retries can produce duplicates. The service currently does not deduplicate IDs; the public .NET Publish API assigns a new UUID on each call. For operations that might be retried, carry a stable application operation ID and make processing idempotent.

Broadcasts are best effort. Late subscriptions, startup connection establishment, disconnects, slow consumers, and process failures can lose messages. There are no subscriber acknowledgments, durable subscriber queues, automatic replay, or exactly-once processing. A registration acknowledgment is not a subscription readiness barrier.

The append-only JSON-lines journal records accepted submissions independently of diagnostic logging. Turning logging off does not disable journaling. There is no built-in journal rotation, retention, recovery reader, or replay API. Provision disk space, monitor growth, and define an operational archival procedure. A disk flush before acceptance improves the acceptance boundary; it does not provide downstream completion or unlimited storage durability.

The service has a single polling loop and flushes every accepted event to disk. Throughput and latency depend on storage, event size, publication rate, and subscribers. Benchmark the actual workload before assigning performance expectations. There are no application-level size limits or complete schema validation at service intake; trusted publishers must still validate their own contracts.

For required work, an application-level request/result protocol can carry an operation ID and publish a result event, with timeouts and idempotency. That protocol remains best effort unless its state, retry rules, and recovery are durable. A future guaranteed-delivery extension needs an explicit specification for acknowledgment, replay, deduplication, retention, and subscriber progress.

## 7. Migrating an existing application

The migration should preserve business meaning while replacing assumptions about implementation. Do not equate a similar event name with compatible calling, threading, serialization, or delivery behavior.

| 2013 API or option | 2026 replacement | Migration detail |
| --- | --- | --- |
| EventPumpClient(client/server names and addresses, options) | LocalPump or GlobalPumpClient(EventPumpOptions) | Choose scope; global options specify three endpoints |
| RaiseSingleEvent(name, parameters) | Publish(name, payload) | Returns an EventMessage; payload is serialized as JSON |
| Subscribe(exactName) | Subscribe(anchoredRegex, handler) | Use Regex.Escape when constructing an exact-name pattern |
| SubscribeByPattern(pattern) and OnEventRaised | Subscribe(pattern, handler) | Callback receives EventMessage, including payload and metadata |
| UnSubscribe / UnSubscribeByPattern | Dispose the returned subscription token | Retain tokens; disposing a pump clears all its subscriptions |
| RequestInformation / OnInfoReceived | GlobalPumpClient.GetSubscribers() | Synchronous query; registrations only, not the old XML dictionary |
| OnLogRaised / OnProblem | Diagnostics.Log / Diagnostics.Error | Review error meaning; no identical separation by old event name |
| OnPingReceived / OnStateChange | Registration heartbeats and errors | No public equivalent state-change event or server ping callback |
| FIFO count and tick/batch properties | No corresponding tuning API | Add a bounded application work queue if isolation is required |
| alternateNames, purgeQueueOnStart, deleteQueueOnFinish, localUsergroup | No corresponding queue options | UUID instances, disposable subscriptions, and network access policy |

### Changes that can silently alter behavior

The old FAQ promised one notification per client when an explicit subscription and a regex both matched. In 2026, each Subscribe call creates a registration and each matching registration invokes its handler. Registering the same handler for ^HeatOpen$ and ^Heat can call it twice for one envelope. Repeating Subscribe adds another registration; it is not a harmless refresh. Keep subscription tokens, avoid redundant patterns for the same action, and dispose before replacing. If an adapter requires once-per-event behavior, implement and test that policy explicitly.

The old Subscribe accepted an exact name separately from SubscribeByPattern. The new Subscribe always interprets its first argument as regex. An exact-name adapter should construct "^" + Regex.Escape(name) + "$". This is especially important for dotted names: a plain dot is a regex wildcard. Preserve existing event names during initial migration; adding a Caster prefix is a separate contract change.

The old client buffered messages and processed them on ticks. The new LocalPump runs inline; a global handler runs directly in the receiver loop. Move lengthy work into a bounded application queue when appropriate, with an explicit overflow policy. Do not infer a UI thread from the old timer description or carry its tuning properties into the new API.

### Carrying forward the HeatOpen example

The original example publishes HeatOpen with a heat identifier such as B2344. A structured 2026 contract can retain that event name:

```csharp
using EventPumpCore;

using IEventPump pump = new GlobalPumpClient();
using var subscription = pump.Subscribe(@"^HeatOpen$", message =>
    Console.WriteLine(message.GetPayload<HeatOpened>()?.HeatId));

pump.Publish("HeatOpen", new HeatOpened("B2344"));
Console.ReadLine(); // Keep the sample alive; startup reception is best effort.

public sealed record HeatOpened(string HeatId);
```

All participants must adopt the new payload shape. Publishing "B2344" as a .NET string instead produces a JSON string payload, which a receiver reads with GetPayload<string>(); it is not equivalent to the HeatOpened object. An old/new adapter must translate this deliberately and translate the transport as well.

First inventory event names, producers, consumers, payloads, expected ordering, and required responses. Mark each event as a local notification, a shared notification, or required work. State whether lost, duplicated, or delayed processing is acceptable.

Next define small DTOs and shared examples for each payload. Replace legacy entry points with the 2026 API behind an application adapter where useful. Migrate a cohesive event flow first, then run producer and consumer together. Confirm case matching, absent payloads, malformed data, exceptions, lifecycle cleanup, and UI dispatch behavior.

If old and new systems coexist, bridge only the intended direction. Include an origin or correlation value to avoid feedback loops, and define how duplicate observations are handled. A compatibility adapter may ease call-site changes; it cannot manufacture synchronous remote execution or guaranteed delivery.

Test global startup and restart explicitly: start clients before the service, restart the service, stop a subscriber during publication, and simulate an unknown publish outcome. Use application IDs to verify effects rather than merely counting journal entries. Test local and global contexts separately because a successful local test says little about transport behavior.

The rationale for accepting this break is a clearer separation between application meaning, process scope, transport, and observation. It enables the same application contract to be used by a desktop component, a Linux service, or a Python analysis process without forcing them into one runtime or one process. Compatibility should be deliberate at the application contract, not assumed at the old binary interface.

## 8. Linux: Debian first, Ubuntu as a second target

The core library and standalone service are ordinary net10.0 projects with no Windows-specific target framework. This makes Debian and Ubuntu sensible deployment targets, but source portability is not a completed platform qualification. The current CI builds on ubuntu-latest; that alone does not prove end-to-end runtime behavior on Debian or on every CPU architecture.

Use a distribution and CPU architecture supported by .NET 10, following Microsoft's current installation instructions. The SDK is needed to build; a framework-dependent deployment needs the appropriate .NET runtime on its host. A self-contained deployment packages the runtime but still has operating-system dependencies. This console service does not require ASP.NET Core simply to operate EventPump.

Build and exercise the samples from the repository root:

```sh
dotnet build EventPump.sln
dotnet run --project tests/EventPump.Smoke
dotnet run --project source/EventPump.Service -- eventpump.json
# In other terminals:
dotnet run --project CasterExample/SampleSubscriber
# In another terminal:
dotnet run --project CasterExample/SamplePublisher
dotnet run --project examples/SampleLocalPumpAndClients
```

Example publish commands for a glibc Linux host:

```sh
dotnet publish source/EventPump.Service -c Release \
  -r linux-x64 --self-contained true -o publish/linux-x64
# For a supported 64-bit ARM host, use a separate output:
dotnet publish source/EventPump.Service -c Release \
  -r linux-arm64 --self-contained true -o publish/linux-arm64
```

Choose the RID for the actual host. Copy a reviewed settings file separately; the service does not automatically include the repository-root eventpump.json in published output. Supply its absolute path when starting the service. Give JournalPath an absolute writable path, because a relative path resolves against the process working directory.

Start with Debian x64 qualification, then Debian ARM64 if needed, and Ubuntu on the intended release. Exercise C# to C#, C# to Python, and Python to C# in both directions, including startup, disconnects, and service restart. Measure flush latency and sustained throughput on the real storage. A headless Linux host can run the pump while a separate Windows application displays monitoring data.

Do not assume Native AOT compatibility: this project currently uses reflection-based JSON serialization and has not established an AOT publishing path. Regular framework-dependent or self-contained .NET publishing is the initial deployment approach.

## 9. Running as a Linux service

The following systemd unit is a proposed deployment example for a self-contained build. Create the eventpump account and directories, install the executable under /opt/eventpump, and ensure /var/lib/eventpump is writable by that account. Configure JournalPath to /var/lib/eventpump/events.jsonl.

```ini
[Unit]
Description=EventPump global clearinghouse
After=network.target

[Service]
Type=simple
User=eventpump
Group=eventpump
WorkingDirectory=/var/lib/eventpump
ExecStart=/opt/eventpump/EventPump.Service /etc/eventpump/eventpump.json
Restart=on-failure
RestartSec=3
KillSignal=SIGINT
TimeoutStopSec=15

[Install]
WantedBy=multi-user.target
```

KillSignal=SIGINT aligns with the standalone host's current Console.CancelKeyPress handler. The host has no explicit SIGTERM shutdown handler; qualification should verify clean stopping with this unit before production deployment. In a framework-dependent deployment, ExecStart instead invokes dotnet with the published DLL and settings path.

Default endpoints bind to loopback only. To serve other machines, set the service's three bind endpoints to its LAN address or tcp://*:51250, tcp://*:51251, and tcp://*:51252. Clients must use the server's actual address, not the wildcard and not 127.0.0.1 unless they run on that host. Restrict all three ports to intended hosts. A remote publisher only needs intake; a receiving client needs broadcasts and control registration.

The prototype does not implement authentication, encryption, discovery, or failover. Keep it within the intended trusted network or use an authenticated encrypted tunnel where required. A TLS certificate installed on a host does not secure these ZeroMQ endpoints; they are not HTTPS. Opening a LAN bind changes the trust boundary and must be an explicit deployment decision.

The standalone program silently falls back to defaults if its settings path does not exist. Verify the installed configuration path, bindings, and actual journal location at startup. Monitor errors, disk space, journal growth, heartbeat age, and publication rates. Avoid configuring multiple service instances to use the same journal file or endpoint set.

The optional LiveUi adapter is separate from the core solution and currently requires a sibling LiveUI repository. LiveUiEnabled in the settings is reserved; setting it to true does not create a monitoring server. Validate the adapter and its host separately from the headless core service.

## 10. Python and native language interoperability

The global service is the interoperability boundary. A non-.NET process does not instantiate LocalPump or link EventPump.dll. It implements the envelope and ZeroMQ socket protocol, normally through a library such as PyZMQ or native libzmq.

| Endpoint | Service socket | Client socket and behavior |
| --- | --- | --- |
| tcp://127.0.0.1:51250 | REP | REQ: send one JSON envelope frame; receive UUID acknowledgment or ERROR text |
| tcp://127.0.0.1:51251 | PUB | SUB: subscribe to empty prefix; receive one JSON envelope frame; filter Name locally |
| tcp://127.0.0.1:51252 | REP | REQ: register, unregister, or list clients; receive a reply |

ZeroMQ over TCP uses ZMTP framing and socket semantics. Sending a JSON line through an ordinary TCP socket is not compatible. Do not implement the underlying wire protocol from scratch when a supported ZeroMQ library is available. The broadcast is one frame with no separate topic frame; filtering the transport subscription by an event-name prefix will not implement the current contract.

Runnable Python examples already exist under examples/python:

```sh
python3 -m venv .venv
. .venv/bin/activate
python -m pip install -r examples/python/requirements.txt
# Start subscriber first, in one terminal:
python examples/python/subscribe.py --pattern '^Caster\.New.*$'
# Publish from another activated terminal:
python examples/python/publish.py Caster.NewSection \
  '{"StrandId":1,"SectionId":42}'
```

Allow subscription connections to establish before relying on a demonstration broadcast; this does not create a delivery guarantee. Pass the scripts' endpoint options when using a remote service.

Native C/C++ clients on Linux can use libzmq with a JSON library and the same request/reply and subscription patterns. Other language bindings can do likewise if they implement compatible ZeroMQ framing. No C/C++ EventPump client is supplied in the current repository.

REQ sockets alternate send and receive. After a timed-out request, the supplied clients dispose that socket and create a fresh one rather than attempt another send in its unfinished request state. Set finite receive timeouts and deliberate shutdown linger. Treat an intake timeout as unknown acceptance, not certain rejection.

## 11. Registry and embedded devices

Global clients report their full current pattern set and refresh every five seconds. A heartbeat within 15 seconds counts as active. A clean shutdown unregisters; a crashed client remains visible as inactive. Entries are in memory, and the registry does not persist across a service restart.

Example control request:

```json
{
  "ClientId": "11223344-5566-4788-99aa-bbccddeeff00",
  "Process": "python:1234",
  "Patterns": ["^Caster\\.NewSection$"],
  "Unregister": false,
  "List": false
}
```

A registration reply is the client UUID. Send the complete pattern set on every update; it replaces the previous set. Unregister uses Unregister=true. List=true requests a JSON array containing ClientId, Process, Patterns, LastSeenUtc, and IsActive. A subscriber can receive broadcasts without registration, so this list is an observation mechanism, not access control or proof that every listener is known.

### Arduino C/C++ and similar microcontrollers

Arduino sketches normally use C++. A network-capable microcontroller may have TCP or MQTT libraries while lacking a practical ZeroMQ implementation. JSON portability does not remove that transport requirement. The current repository has no Arduino client and no MQTT, serial, HTTP, or raw-TCP gateway.

The proposed first integration is a gateway on a Debian host. A device sends a small, bounded message over serial, MQTT, or another deliberately selected device protocol. The gateway validates device identity, name, payload shape, size, and units; assigns or preserves an operation ID; creates the EventPump envelope; and publishes through a GlobalPumpClient or PyZMQ. Reverse traffic is translated into the device protocol for selected events only.

That gateway must define its own reconnect, queue bounds, duplicate handling, and acknowledgment meanings. An acknowledgment to a device should explicitly mean gateway receipt, GlobalPump acceptance, or completed application action. Those are different states. Preserve original device time separately when the gateway supplies the envelope timestamp, especially for devices without synchronized clocks.

A Linux-capable Arduino device is a different case: its Linux side may run a compatible .NET or Python client if its OS and CPU are supported. The microcontroller side can communicate with that Linux process through a board-specific bridge. Qualify the actual hardware; a familiar product name does not establish runtime compatibility.

For sensors and room displays, this split keeps hardware details in the gateway and application meaning in EventPump. Time-critical control and device fail-safe behavior should remain in the responsible controller; a best-effort notification path cannot replace them.

## 12. Diagnostics, validation, and next extensions

Every .NET context exposes Diagnostics with Published, Received, and Errors counters, mutable logging controls, and Log/Error events. Received counts envelopes dispatched to the context, including envelopes that match no handler; it is not a count of successful application actions. Logging can select names by regex and optionally include payloads.

The optional LiveUi integration exposes service settings/counters and subscriber heartbeat information through actual LiveUi targets. It is an observation tool. It does not change acknowledgment, ordering, persistence, or delivery behavior.

### Qualification checklist

- Build the core solution and run the existing smoke program on each intended Linux target.
- Verify synchronous local callbacks, global callback threading, and subscriber disposal.
- Verify the same JSON contract from C# and Python in both publishing directions.
- Exercise delayed connection establishment, stopped subscribers, restart, and unknown publish outcomes.
- Confirm configured network binds, writable journal paths, disk-full behavior, and service shutdown.
- Measure throughput, disk-flush latency, and slow-handler behavior under the expected load.
- For a gateway, validate bounded inputs, reconnects, duplicate effects, and device acknowledgment semantics.

### Future extensions, not current capabilities

The next interoperability step is a documented, versioned protocol contract with shared fixtures. A small maintained Python client and a native C/C++ example can build on the current scripts. A device gateway can then implement a narrow, explicit bridge rather than extend the core with each hardware protocol.

For stronger delivery, first specify the required guarantee. Durable subscriber state, replay positions, acknowledgments, bounded retention, deduplication, and idempotent application effects are separate concerns. Discovery, authenticated transport, authorization, and failover likewise need their own contracts. Benchmarking should precede changing the current per-event disk-flush boundary.

### Reference material

Historical specification: docs/EventPump.docx, dated May 1, 2013, document revision 0.9 for EventPump 1.0.4.3. Relevant sections: Design Goals; Architecture; Example Usage; EventPump Server / Operation; EventPump Client; Using Event Viewer; Guidelines and Best Practices; Frequently Asked Questions. It remains the historical specification; this document describes the 2026 replacement. Historical document Git blob: f670245549119f9386e52e12cfde016a2da5e9ef.

Implementation: source/EventPump/EventPump.cs, EventPumpOptions.cs, GlobalPump.cs, RemotePump.cs, and SubscriberRegistry.cs; standalone host: source/EventPump.Service/Program.cs; interoperability: examples/python; monitoring: integrations/EventPump.LiveUi. 2026 source baseline: main commit 806ee89ceff8c17e24487dbcccfb745339b81e6e.

Microsoft installation guidance: https://learn.microsoft.com/en-us/dotnet/core/install/linux-debian and https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu-decision. Platform support: https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md.

ZeroMQ socket model: https://zeromq.org/socket-api/; TCP transport: https://api.zeromq.org/4-2:zmq-tcp; ZMTP: https://rfc.zeromq.org/spec/37/; Python binding: https://zeromq.org/languages/python/.

EventPump is licensed under Apache License 2.0. Consult LICENSE.txt and THIRD-PARTY-NOTICES.md for the repository and dependency notices.

## 13. Updated frequently asked questions

### Will a publisher receive its own event?

Only if that same context has a matching subscription. For LocalPump, the callback runs within Publish. For GlobalPumpClient, receipt is through the service and remains best effort. A subscription on another LocalPump instance will not receive it automatically.

### Will overlapping subscriptions invoke the same action twice?

They can. Each matching registration invokes its handler. This changes the old FAQ's once-per-client rule. A repeated Subscribe call also creates a new registration. Keep and dispose the returned tokens; heartbeat refreshes happen internally without re-subscribing.

### Do events still need to be predeclared?

No. Both generations use names that can be published and subscribed to without an enum or central declaration. Applications still need agreed payload schemas and name conventions. The current service does not build the old persistent event dictionary automatically.

### Are [EP].Ping and [EP].EventRaised still produced?

No. These old operational events have no current equivalent broadcast contract. Use the registry and Diagnostics for observation. Preserve the old namespace for legacy integration rather than repurpose it ambiguously. Patterns that contain literal brackets must escape them.

### Is the old Viewer replaced by LiveUi?

LiveUi currently covers selected counters, settings, and registrations. The old timeline/history graphs, complete event catalog, and Viewer test tools are not implemented equivalents. The supplied samples can test publication and subscription.

### Can a 2013 MSMQ client connect to GlobalPump?

No. The assemblies, APIs, transport, configuration, and monitoring contracts differ. A migration adapter must translate both application data and transport. Changing the server address or installing the new library does not provide compatibility.

### Can Arduino firmware send JSON directly to port 51250?

An ordinary TCP JSON write is insufficient because that endpoint expects ZeroMQ. Use a compatible client or a gateway. A Debian host can run the .NET or Python side while a microcontroller communicates through a separately specified bridge.
