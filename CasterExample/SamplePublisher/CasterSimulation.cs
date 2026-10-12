using CasterExample;
using EventPumpCore;
using metalTools.StateMachine;

/// <summary>Coordinates the caster, turret, tundish, and strand state machines.</summary>
internal sealed class CasterSimulation : IDisposable
{
    private readonly CasterMachine caster;
    private readonly TurretMachine turret;
    private readonly TundishMachine tundish;
    private readonly StrandMachine[] strands;
    private readonly double widthInches;
    private readonly double thicknessInches;
    private readonly double densityLbPerCubicInch;

    /// <summary>Creates and initializes the equipment state machines.</summary>
    public CasterSimulation(
        IEventPump pump,
        int numberStrands,
        double speedInchesPerMinute,
        double widthInches,
        double thicknessInches,
        double densityLbPerCubicInch)
    {
        this.widthInches = widthInches;
        this.thicknessInches = thicknessInches;
        this.densityLbPerCubicInch = densityLbPerCubicInch;
        caster = new CasterMachine(pump);
        turret = new TurretMachine(pump);
        tundish = new TundishMachine(pump);
        strands = Enumerable.Range(1, numberStrands)
            .Select(id => new StrandMachine(pump, id, speedInchesPerMinute))
            .ToArray();
    }

    /// <summary>Gets whether the ladle is open.</summary>
    public bool LadleIsOpen => turret.IsOpen;

    /// <summary>Gets or sets the weight already transferred from the ladle.</summary>
    public double LadleDeliveredLb { get; set; }

    /// <summary>Gets the current tundish inventory in pounds.</summary>
    public double TundishWeightLb => tundish.NetWeightLb;

    /// <summary>Loads the turret and transitions the caster to Ready.</summary>
    public void LoadLadle(double netWeightLb)
    {
        turret.Load(netWeightLb);
        caster.MakeReady();
    }

    /// <summary>Opens the turret and transitions the caster, tundish, and strands into casting.</summary>
    public void OpenLadle(DateTimeOffset timeOpenedUtc)
    {
        turret.Open(timeOpenedUtc);
        caster.BeginCasting(timeOpenedUtc, strands.Length);
        tundish.BeginFilling();
        foreach (StrandMachine strand in strands)
        {
            strand.BeginCasting();
        }
    }

    /// <summary>Closes the emptied ladle and starts the caster and strands in Tailout.</summary>
    public void CloseLadle()
    {
        if (!turret.IsOpen)
        {
            return;
        }

        turret.Empty();
        tundish.StopFilling();
        caster.BeginTailout();
        foreach (StrandMachine strand in strands)
        {
            strand.BeginTailout();
        }
    }

    /// <summary>Advances all strand counters and publishes each new one-foot section.</summary>
    public IReadOnlyList<StrandAdvance> AdvanceStrands(double deltaMinutes) =>
        strands.Select(strand => strand.Advance(deltaMinutes, widthInches, thicknessInches, densityLbPerCubicInch)).ToArray();

    /// <summary>Applies ladle inflow and mass consumed by strand counter movement.</summary>
    public void UpdateTundish(double addedLb, double castLb, double elapsedMinutes) =>
        tundish.AddAndCast(addedLb, castLb, elapsedMinutes);

    /// <summary>Uses the emergency transitions and reports the tundish mass left behind.</summary>
    public void EmergencyStop(double elapsedMinutes)
    {
        double remaining = tundish.NetWeightLb;
        caster.EmergencyStop();
        turret.Empty();
        tundish.StopFilling();
        foreach (StrandMachine strand in strands)
        {
            strand.EmergencyStop();
        }

        caster.Pump.Publish("Caster.EmergencyStop", new CastingEnded("Emergency", remaining, elapsedMinutes));
    }

    /// <summary>Completes tailout after the tundish inventory has been consumed.</summary>
    public void Finish(double elapsedMinutes)
    {
        tundish.Empty();
        foreach (StrandMachine strand in strands)
        {
            strand.ReturnToIdle();
        }

        caster.ReturnToIdle();
        caster.Pump.Publish("Caster.Completed", new CastingEnded("Tundish empty", 0, elapsedMinutes));
    }

    /// <summary>Releases resources owned by the simulation.</summary>
    public void Dispose()
    {
    }
}

internal interface IStateEventPublisher
{
    void EnterState(string stateName);
}

internal abstract class PublishingMachine<TMachine, TState>(IEventPump pump, string machineName, string eventName)
    : StateMachineBase<TMachine, TState>, IStateEventPublisher
    where TMachine : PublishingMachine<TMachine, TState>
    where TState : PublishingState<TMachine, TState>
{
    private string previous = "None";

    public IEventPump Pump { get; } = pump;
    public string MachineName { get; } = machineName;
    public string EventName { get; } = eventName;

    public void EnterState(string stateName)
    {
        Pump.Publish(EventName, new StateChanged(MachineName, previous, stateName, DateTimeOffset.UtcNow));
        previous = stateName;
    }
}

internal abstract class PublishingState<TMachine, TState>(TMachine machine, string name)
    : StateBase<TMachine, TState>(machine)
    where TMachine : PublishingMachine<TMachine, TState>
    where TState : PublishingState<TMachine, TState>
{
    protected override void OnEnter(object? entryData) => ((IStateEventPublisher)StateMachine).EnterState(name);
}

internal sealed class CasterMachine : PublishingMachine<CasterMachine, CasterState>
{
    public CasterMachine(IEventPump pump) : base(pump, "Caster", "Caster.StateChanged")
    {
        AddState(new CasterIdle(this));
        AddState(new CasterReady(this));
        AddState(new CasterCasting(this));
        AddState(new CasterTailout(this));
        CreateValidTransitions();
        SetInitialState<CasterIdle>();
    }

    public void MakeReady() => TransitionTo<CasterReady>();

    public void BeginCasting(DateTimeOffset timeOpenedUtc, int strandCount)
    {
        if (TransitionTo<CasterCasting>())
        {
            Pump.Publish("Caster.Casting", new CastingStarted(timeOpenedUtc, strandCount));
        }
    }

    public void BeginTailout() => TransitionTo<CasterTailout>();
    public void EmergencyStop() => TransitionTo<CasterIdle>();
    public void ReturnToIdle() => TransitionTo<CasterIdle>();

    protected override void CreateValidTransitions()
    {
        AddValidTransition<CasterIdle>(typeof(CasterReady));
        AddValidTransition<CasterReady>(typeof(CasterCasting), typeof(CasterIdle));
        AddValidTransition<CasterCasting>(typeof(CasterTailout), typeof(CasterIdle));
        AddValidTransition<CasterTailout>(typeof(CasterIdle));
    }
}

internal abstract class CasterState(CasterMachine machine, string name)
    : PublishingState<CasterMachine, CasterState>(machine, name) { }
internal sealed class CasterIdle(CasterMachine machine) : CasterState(machine, "Idle") { }
internal sealed class CasterReady(CasterMachine machine) : CasterState(machine, "Ready") { }
internal sealed class CasterCasting(CasterMachine machine) : CasterState(machine, "Casting") { }
internal sealed class CasterTailout(CasterMachine machine) : CasterState(machine, "Tailout") { }

internal sealed class TurretMachine : PublishingMachine<TurretMachine, TurretState>
{
    public TurretMachine(IEventPump pump) : base(pump, "Turret", "Turret.StateChanged")
    {
        AddState(new TurretEmptyState(this));
        AddState(new TurretLoadedState(this));
        AddState(new TurretOpenedState(this));
        CreateValidTransitions();
        SetInitialState<TurretEmptyState>();
    }

    public bool IsOpen => CurrentState is TurretOpenedState;

    public void Load(double netWeightLb)
    {
        if (TransitionTo<TurretLoadedState>())
        {
            Pump.Publish("Turret.Loaded", new CasterExample.TurretLoaded(netWeightLb));
        }
    }

    public void Open(DateTimeOffset timeOpenedUtc)
    {
        if (TransitionTo<TurretOpenedState>())
        {
            Pump.Publish("Turret.Opened", new CasterExample.TurretOpened(timeOpenedUtc));
        }
    }

    public void Empty() => TransitionTo<TurretEmptyState>();

    protected override void CreateValidTransitions()
    {
        AddValidTransition<TurretEmptyState>(typeof(TurretLoadedState));
        AddValidTransition<TurretLoadedState>(typeof(TurretOpenedState), typeof(TurretEmptyState));
        AddValidTransition<TurretOpenedState>(typeof(TurretEmptyState));
    }
}

internal abstract class TurretState(TurretMachine machine, string name)
    : PublishingState<TurretMachine, TurretState>(machine, name) { }
internal sealed class TurretEmptyState(TurretMachine machine) : TurretState(machine, "Empty") { }
internal sealed class TurretLoadedState(TurretMachine machine) : TurretState(machine, "Loaded") { }
internal sealed class TurretOpenedState(TurretMachine machine) : TurretState(machine, "Opened") { }

internal sealed class TundishMachine : PublishingMachine<TundishMachine, TundishState>
{
    public TundishMachine(IEventPump pump) : base(pump, "Tundish", "Tundish.StateChanged")
    {
        AddState(new TundishIdle(this));
        AddState(new TundishFilling(this));
        CreateValidTransitions();
        SetInitialState<TundishIdle>();
    }

    public double NetWeightLb { get; private set; }
    public void BeginFilling() => TransitionTo<TundishFilling>();
    public void StopFilling() => TransitionTo<TundishIdle>();
    public void Empty() => TransitionTo<TundishIdle>();

    public void AddAndCast(double addedLb, double castLb, double elapsedMinutes)
    {
        NetWeightLb = Math.Max(0, NetWeightLb + addedLb - castLb);
        Pump.Publish("Tundish.WeightChanged", new TundishWeightChanged(NetWeightLb, addedLb, castLb, elapsedMinutes));
    }

    protected override void CreateValidTransitions()
    {
        AddValidTransition<TundishIdle>(typeof(TundishFilling));
        AddValidTransition<TundishFilling>(typeof(TundishIdle));
    }
}

internal abstract class TundishState(TundishMachine machine, string name)
    : PublishingState<TundishMachine, TundishState>(machine, name) { }
internal sealed class TundishIdle(TundishMachine machine) : TundishState(machine, "Idle") { }
internal sealed class TundishFilling(TundishMachine machine) : TundishState(machine, "Filling") { }

internal sealed class StrandMachine : PublishingMachine<StrandMachine, StrandState>
{
    private readonly int id;
    private readonly double speedInchesPerMinute;
    private long sectionCounter;
    private double counterInches;

    public StrandMachine(IEventPump pump, int id, double speedInchesPerMinute)
        : base(pump, $"Strand {id}", "Strand.StateChanged")
    {
        this.id = id;
        this.speedInchesPerMinute = speedInchesPerMinute;
        AddState(new StrandIdle(this));
        AddState(new StrandCasting(this));
        AddState(new StrandTailout(this));
        CreateValidTransitions();
        SetInitialState<StrandIdle>();
    }

    public void BeginCasting() => TransitionTo<StrandCasting>();
    public void BeginTailout() => TransitionTo<StrandTailout>();
    public void EmergencyStop() => TransitionTo<StrandIdle>();
    public void ReturnToIdle() => TransitionTo<StrandIdle>();

    public StrandAdvance Advance(double deltaMinutes, double widthInches, double thicknessInches, double densityLbPerCubicInch)
    {
        if (CurrentState is not StrandCasting and not StrandTailout)
        {
            return new StrandAdvance(0, Array.Empty<SectionProduced>());
        }

        double previousCounter = counterInches;
        counterInches += speedInchesPerMinute * deltaMinutes;
        long completedFeet = (long)Math.Floor(counterInches / 12);
        var sections = new List<SectionProduced>();
        while (sectionCounter < completedFeet)
        {
            sectionCounter++;
            var section = new SectionProduced(
                Guid.NewGuid(), id, sectionCounter, sectionCounter * 12,
                widthInches * thicknessInches * 12 * densityLbPerCubicInch);
            sections.Add(section);
            Pump.Publish("Section", section);
        }

        return new StrandAdvance(counterInches - previousCounter, sections);
    }

    protected override void CreateValidTransitions()
    {
        AddValidTransition<StrandIdle>(typeof(StrandCasting));
        AddValidTransition<StrandCasting>(typeof(StrandTailout), typeof(StrandIdle));
        AddValidTransition<StrandTailout>(typeof(StrandIdle));
    }
}

internal abstract class StrandState(StrandMachine machine, string name)
    : PublishingState<StrandMachine, StrandState>(machine, name) { }
internal sealed class StrandIdle(StrandMachine machine) : StrandState(machine, "Idle") { }
internal sealed class StrandCasting(StrandMachine machine) : StrandState(machine, "Casting") { }
internal sealed class StrandTailout(StrandMachine machine) : StrandState(machine, "Tailout") { }

/// <summary>Records strand counter movement and sections produced in one update.</summary>
internal sealed record StrandAdvance(double CounterDeltaInches, IReadOnlyList<SectionProduced> Sections);
