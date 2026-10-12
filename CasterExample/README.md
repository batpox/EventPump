# CasterExample

A .NET 10 publisher/subscriber example for EventPump. The publisher runs a timed, accelerated caster sequence using metalTools.StateMachine; the subscriber displays state changes, ladle changes, tundish weight, and one-foot strand sections.

This is a simulation example and a starting point for the future CasterSimulator in CasterFramework. It does not model temperature, flow dynamics, or operating controls.

## Run it

Start the EventPump service:

~~~sh
dotnet run --project examples/SampleEventPump
~~~

In another terminal, start the subscriber:

~~~sh
dotnet run --project CasterExample/SampleSubscriber
~~~

Then start the publisher:

~~~sh
dotnet run --project CasterExample/SamplePublisher
~~~

Press Enter in the publisher to initiate the first ladle load. Start the subscriber first so it sees the initial transitions.

The defaults run two strands and two ladles. Options:

~~~sh
dotnet run --project CasterExample/SamplePublisher -- --strands 3 --ladles 4
dotnet run --project CasterExample/SamplePublisher -- --emergency-after-minutes 1
~~~

The optional emergency time is measured in simulation minutes.

## LiveUi options

The publisher starts a LiveUi server and registers the `CasterSimulationOptions` target as
`CasterExample`. The CasterExample publisher requires the sibling `LiveUI` checkout and is
built independently of `EventPump.sln`, which keeps the core solution build independent of that
private repository. The target groups the model settings and gives LiveUi ranges, steps, and
tooltip descriptions. Each option also has an XML `<summary>`; the LiveUi tooltip text is
provided by the matching `LiveUiAttribute.Description`.

LiveUi is in the sibling `LiveUI` repository. Build and run the publisher with that checkout
available (the property can be omitted when LiveUI is checked out at `../LiveUI`):

~~~sh
dotnet run --project CasterExample/SamplePublisher -p:LiveUiSourcePath=/path/to/LiveUI
~~~

The LiveUi server uses the local metalTools discovery registry, starts its update loop while
waiting for Enter, and continues servicing it on the simulation thread during the run. When Enter
is pressed, the publisher snapshots the current settings so edits during a run cannot change
calculated flow rates partway through the sequence.

## State sequences

| Equipment | Normal sequence | Emergency or completion |
| --- | --- | --- |
| Caster | Idle → Ready → Casting → Tailout → Idle | Ready or Casting can return to Idle on emergency |
| Turret | Empty → Loading → Loaded → Opening → Opened → Removing → Empty | Emergency returns it to Empty |
| Tundish | Idle → Filling → Idle | Inventory is tracked in pounds |
| Each strand | Idle → Casting → Tailout → Idle | Casting can return directly to Idle on emergency |

The initial load and each ladle replacement are timed. The publisher advances one virtual clock; it does not create a timer thread for each state machine.

## Ladle and tundish model

The combined nominal strand draw is:

~~~text
CastRateLbPerMinute =
    Σ (strand speed in inches/minute
       × strand width in inches
       × strand thickness in inches
       × steel density in lb/cubic inch)
~~~

With the defaults—two 12 × 12 inch strands at 30 in/min and steel density 0.2836 lb/in³—the combined draw is about 2,450 lb/min.

The first ladle opens over an empty tundish. Strands remain idle while the ladle fills the tundish to TundishTargetWeightLb at the combined draw rate. Casting then starts. The rest of that ladle is poured at the same fixed rate as nominal strand draw, keeping tundish inventory steady while strands run at full speed.

When a ladle empties and another remains in the sequence:

1. Strands slow to LadleChangeStrandSlowdownPct of nominal speed.
2. The empty ladle is removed, the next ladle is loaded, and it is opened.
3. The new ladle pours at the fixed nominal draw rate. Strands stay slow until the tundish recovers to its target weight.
4. Strands return to nominal speed. The ladle inflow and strand draw then balance.

The changeover window is calculated from the tundish buffer while the strands are slowed:

~~~text
BufferMinutes = (TundishTargetWeightLb - MinimumTundishWeightLb)
                / (CastRateLbPerMinute × LadleChangeStrandSlowdownPct / 100)
~~~

A 10% safety reserve and the ladle opening time are subtracted from that window. The remaining time is divided equally between ladle removal and loading. If the target/minimum buffer cannot fit those delays, the configuration is rejected.

With the defaults, the target is 30,000 lb, the minimum is 25,000 lb, the slowdown is 10%, the opening delay is 0.25 simulated minutes, and the safety reserve is 10% of the buffer window. Removal and loading each take about 9.1 simulated minutes.

When the final ladle empties, each strand enters Tailout and publishes its counter position. The strands continue consuming tundish inventory until it is empty; then the strands and caster return to Idle.

## Sections and timing

Every strand advances by its configured speed, scaled during ladle replacement and tundish recovery. Each completed 12 inches publishes a Section event with a unique ID, strand ID, section counter, counter position, nominal section weight, and simulation minute.

One simulated minute takes 100 ms of wall time by default. The simulation splits updates at section boundaries so each section event is emitted at its simulated production time. State and tundish events include the virtual simulation minute; their EventPump envelope timestamp remains the real UTC publication time.

## Event topics

| Topic | Meaning |
| --- | --- |
| Caster.StateChanged | Caster state transition |
| Turret.StateChanged | Turret state transition |
| Tundish.StateChanged | Tundish state transition |
| Strand.StateChanged | Strand state transition |
| Turret.Loaded / Turret.Opened | Ladle load and opening |
| Turret.LadleEmpty | Ladle has delivered its net weight |
| Caster.LadleChangeStarted | Automatic replacement begins |
| Caster.Casting | Initial casting start |
| Strand.TailoutStarted | Strand counter captured at tailout |
| Tundish.WeightChanged | Added, cast, and remaining tundish mass |
| Section | One completed foot of strand |
| Caster.Completed / Caster.EmergencyStop | Sequence outcome |

## Scope and next use

The pour rate is constant by design. Real ladle flow varies; this model keeps the rate equal to nominal combined strand draw so the mass balance is easy to follow. The CasterFramework simulator can later add richer flow behavior while retaining the timed sequence, state transitions, and event contract.
