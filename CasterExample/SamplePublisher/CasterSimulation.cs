using CasterExample;
using EventPumpCore;
using metalTools.StateMachine;

internal sealed class CasterSimulationOptions
{
    public int NumberStrands { get; init; } = 2;
    public int NumberLadlesInSequence { get; init; } = 2;
    public double LadleNetWeightLb { get; init; } = 100_000;
    public double TundishTargetWeightLb { get; init; } = 30_000;
    public double MinimumTundishWeightLb { get; init; } = 25_000;
    public double SpeedInchesPerMinute { get; init; } = 30;
    public double WidthInches { get; init; } = 12;
    public double ThicknessInches { get; init; } = 12;
    public double SteelDensityLbPerCubicInch { get; init; } = 0.2836;
    public double LadleChangeStrandSlowdownPct { get; init; } = 10;
    public double MinutesToOpenLadle { get; init; } = 0.25;
    public double ChangeoverSafetyMarginPct { get; init; } = 10;
    public int WallMillisecondsPerSimulationMinute { get; init; } = 100;
    public double? EmergencyAfterMinutes { get; init; }
}

/// <summary>Runs a deterministic, accelerated caster sequence and publishes its state and production events.</summary>
internal sealed class CasterSimulation : IDisposable
{
    private const double Epsilon = 1e-8;
    private const double MaximumStepMinutes = 1;

    private readonly IEventPump pump;
    private readonly CasterSimulationOptions options;
    private readonly CasterMachine caster;
    private readonly TurretMachine turret;
    private readonly TundishMachine tundish;
    private readonly StrandMachine[] strands;
    private readonly double castRateLbPerMinute;
    private readonly double slowRateLbPerMinute;
    private readonly double minutesToRemoveLadle;
    private readonly double minutesToLoadLadle;
    private double ladleRemainingLb;
    private double elapsedMinutes;
    private int currentLadleNumber;
    private bool stopped;

    public CasterSimulation(IEventPump pump, CasterSimulationOptions options)
    {
        this.pump = pump ?? throw new ArgumentNullException(nameof(pump));
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        ValidateOptions(options);

        castRateLbPerMinute = options.NumberStrands *
            options.SpeedInchesPerMinute *
            options.WidthInches *
            options.ThicknessInches *
            options.SteelDensityLbPerCubicInch;
        slowRateLbPerMinute = castRateLbPerMinute * options.LadleChangeStrandSlowdownPct / 100;

        double bufferMinutes =
            (options.TundishTargetWeightLb - options.MinimumTundishWeightLb) /
            slowRateLbPerMinute;
        double safetyMinutes = bufferMinutes * options.ChangeoverSafetyMarginPct / 100;
        double handlingMinutes = bufferMinutes - safetyMinutes - options.MinutesToOpenLadle;
        if (handlingMinutes <= 0)
        {
            throw new ArgumentException(
                "The tundish buffer is too small for the ladle opening time and safety margin.");
        }

        minutesToRemoveLadle = handlingMinutes / 2;
        minutesToLoadLadle = handlingMinutes / 2;

        caster = new CasterMachine(pump, () => elapsedMinutes);
        turret = new TurretMachine(pump, () => elapsedMinutes);
        tundish = new TundishMachine(pump, () => elapsedMinutes);
        double totalStrandFeet =
            options.NumberLadlesInSequence * options.LadleNetWeightLb /
            (options.NumberStrands * options.WidthInches * options.ThicknessInches *
             12 * options.SteelDensityLbPerCubicInch);
        strands = Enumerable.Range(1, options.NumberStrands)
            .Select(id => new StrandMachine(
                pump, () => elapsedMinutes, id, options.SpeedInchesPerMinute, totalStrandFeet))
            .ToArray();
    }

    public double ElapsedMinutes => elapsedMinutes;
    public double CastRateLbPerMinute => castRateLbPerMinute;
    public double MinutesToRemoveLadle => minutesToRemoveLadle;
    public double MinutesToLoadLadle => minutesToLoadLadle;
    public double TotalStrandFeet =>
        options.NumberLadlesInSequence * options.LadleNetWeightLb /
        (options.NumberStrands * options.WidthInches * options.ThicknessInches *
         12 * options.SteelDensityLbPerCubicInch);

    public async Task RunAsync()
    {
        Console.WriteLine(
            $"Combined strand draw: {castRateLbPerMinute:N1} lb/min; " +
            $"changeover slowdown: {options.LadleChangeStrandSlowdownPct:N1}%.");
        Console.WriteLine(
            $"Calculated changeover: remove {minutesToRemoveLadle:N2} min, " +
            $"load {minutesToLoadLadle:N2} min, open {options.MinutesToOpenLadle:N2} min.");
        Console.WriteLine(
            $"Tundish target/minimum: {options.TundishTargetWeightLb:N0}/{options.MinimumTundishWeightLb:N0} lb; " +
            $"sequence strand length: {TotalStrandFeet:N2} ft.");

        currentLadleNumber = 1;
        ladleRemainingLb = options.LadleNetWeightLb;
        if (!await TransitionWithTimeAsync(
                () => turret.BeginLoading(currentLadleNumber),
                minutesToLoadLadle,
                () => turret.CompleteLoading(ladleRemainingLb, currentLadleNumber)))
            return;
        caster.MakeReady();

        DateTimeOffset firstOpenUtc = DateTimeOffset.MinValue;
        if (!await TransitionWithTimeAsync(
                turret.BeginOpening,
                options.MinutesToOpenLadle,
                () =>
                {
                    firstOpenUtc = DateTimeOffset.UtcNow;
                    turret.CompleteOpening(firstOpenUtc, currentLadleNumber);
                }))
            return;
        tundish.BeginFilling();

        double initialFillMinutes = options.TundishTargetWeightLb / castRateLbPerMinute;
        if (!await AdvanceForAsync(initialFillMinutes, 0, castSteel: false, pourSteel: true))
            return;

        caster.BeginCasting(firstOpenUtc, strands.Length);
        foreach (StrandMachine strand in strands)
            strand.BeginCasting();

        for (currentLadleNumber = 1; currentLadleNumber <= options.NumberLadlesInSequence; currentLadleNumber++)
        {
            if (currentLadleNumber > 1)
            {
                if (!await TransitionWithTimeAsync(
                        turret.BeginRemoving,
                        minutesToRemoveLadle,
                        turret.CompleteRemoval,
                        SlowdownFactor,
                        castSteel: true,
                        pourSteel: false))
                    return;

                ladleRemainingLb = options.LadleNetWeightLb;
                if (!await TransitionWithTimeAsync(
                        () => turret.BeginLoading(currentLadleNumber),
                        minutesToLoadLadle,
                        () => turret.CompleteLoading(ladleRemainingLb, currentLadleNumber),
                        SlowdownFactor,
                        castSteel: true,
                        pourSteel: false))
                    return;

                if (!await TransitionWithTimeAsync(
                        turret.BeginOpening,
                        options.MinutesToOpenLadle,
                        () => turret.CompleteOpening(DateTimeOffset.UtcNow, currentLadleNumber),
                        SlowdownFactor,
                        castSteel: true,
                        pourSteel: false))
                    return;

                double recoveryDeficitLb = options.TundishTargetWeightLb - tundish.NetWeightLb;
                if (recoveryDeficitLb > Epsilon)
                {
                    double netRecoveryRate = castRateLbPerMinute - slowRateLbPerMinute;
                    double recoveryMinutes = recoveryDeficitLb / netRecoveryRate;
                    if (!await AdvanceForAsync(recoveryMinutes, SlowdownFactor, castSteel: true, pourSteel: true))
                        return;
                }
            }

            double pourMinutes = ladleRemainingLb / castRateLbPerMinute;
            if (!await AdvanceForAsync(pourMinutes, 1, castSteel: true, pourSteel: true))
                return;
            ladleRemainingLb = 0;
            pump.Publish("Turret.LadleEmpty", new LadleEmpty(currentLadleNumber, elapsedMinutes));

            if (currentLadleNumber < options.NumberLadlesInSequence)
            {
                pump.Publish(
                    "Caster.LadleChangeStarted",
                    new LadleChangeStarted(currentLadleNumber, currentLadleNumber + 1, elapsedMinutes));
            }
        }

        caster.BeginTailout();
        foreach (StrandMachine strand in strands)
            strand.BeginTailout();

        turret.BeginRemoving();
        if (!await AdvanceForAsync(minutesToRemoveLadle, 1, castSteel: true, pourSteel: false))
            return;
        turret.CompleteRemoval();

        double finalDrainMinutes = tundish.NetWeightLb / castRateLbPerMinute;
        if (finalDrainMinutes > Epsilon &&
            !await AdvanceForAsync(finalDrainMinutes, 1, castSteel: true, pourSteel: false))
            return;

        tundish.Empty();
        foreach (StrandMachine strand in strands)
            strand.ReturnToIdle();
        caster.ReturnToIdle();

        pump.Publish(
            "Caster.Completed",
            new CastingEnded(
                "Tundish empty; all ladles consumed",
                0,
                elapsedMinutes,
                strands.Min(strand => strand.CounterFeet)));
    }

    private double SlowdownFactor => options.LadleChangeStrandSlowdownPct / 100;

    private async Task<bool> TransitionWithTimeAsync(
        Action beginTransition,
        double durationMinutes,
        Action completeTransition,
        double strandSpeedFactor = 0,
        bool castSteel = false,
        bool pourSteel = false)
    {
        beginTransition();
        if (!await AdvanceForAsync(durationMinutes, strandSpeedFactor, castSteel, pourSteel))
            return false;

        completeTransition();
        return true;
    }

    private async Task<bool> AdvanceForAsync(
        double durationMinutes,
        double strandSpeedFactor,
        bool castSteel,
        bool pourSteel)
    {
        double remainingMinutes = durationMinutes;
        while (remainingMinutes > Epsilon)
        {
            if (IsEmergencyDue())
            {
                EmergencyStop();
                return false;
            }

            double stepMinutes = Math.Min(MaximumStepMinutes, remainingMinutes);
            if (castSteel && tundish.NetWeightLb > Epsilon)
            {
                foreach (StrandMachine strand in strands)
                {
                    stepMinutes = Math.Min(
                        stepMinutes,
                        strand.TimeToNextCounterBoundaryMinutes(strandSpeedFactor));
                }

                if (!pourSteel && strandSpeedFactor > 0)
                    stepMinutes = Math.Min(stepMinutes, tundish.NetWeightLb / (castRateLbPerMinute * strandSpeedFactor));
            }

            if (pourSteel)
                stepMinutes = Math.Min(stepMinutes, ladleRemainingLb / castRateLbPerMinute);

            if (options.EmergencyAfterMinutes is double emergencyAt)
                stepMinutes = Math.Min(stepMinutes, Math.Max(0, emergencyAt - elapsedMinutes));

            if (stepMinutes <= Epsilon)
            {
                if (IsEmergencyDue())
                {
                    EmergencyStop();
                    return false;
                }

                break;
            }

            double addedLb = pourSteel
                ? Math.Min(ladleRemainingLb, castRateLbPerMinute * stepMinutes)
                : 0;
            ladleRemainingLb -= addedLb;

            IReadOnlyList<StrandAdvance> advances = castSteel && tundish.NetWeightLb > Epsilon
                ? strands.Select(strand => strand.Advance(
                    stepMinutes,
                    strandSpeedFactor,
                    options.WidthInches,
                    options.ThicknessInches,
                    options.SteelDensityLbPerCubicInch)).ToArray()
                : Array.Empty<StrandAdvance>();

            double castLb = advances.Sum(advance => advance.CounterDeltaInches *
                options.WidthInches * options.ThicknessInches * options.SteelDensityLbPerCubicInch);
            elapsedMinutes += stepMinutes;
            tundish.AddAndCast(addedLb, castLb, elapsedMinutes);
            remainingMinutes -= stepMinutes;

            int wallDelay = (int)Math.Ceiling(
                options.WallMillisecondsPerSimulationMinute * stepMinutes);
            if (wallDelay > 0)
                await Task.Delay(wallDelay);

            if (IsEmergencyDue())
            {
                EmergencyStop();
                return false;
            }
        }

        return !stopped;
    }

    private bool IsEmergencyDue() =>
        options.EmergencyAfterMinutes is double emergencyAt &&
        elapsedMinutes + Epsilon >= emergencyAt;

    private void EmergencyStop()
    {
        if (stopped)
            return;

        stopped = true;
        double remaining = tundish.NetWeightLb;
        caster.EmergencyStop();
        turret.EmergencyEmpty();
        tundish.StopFilling();
        foreach (StrandMachine strand in strands)
            strand.EmergencyStop();

        pump.Publish(
            "Caster.EmergencyStop",
            new CastingEnded(
                "Emergency stop",
                remaining,
                elapsedMinutes,
                strands.Min(strand => strand.CounterFeet)));
    }

    private static void ValidateOptions(CasterSimulationOptions value)
    {
        if (value.NumberStrands is < 1 or > 8)
            throw new ArgumentOutOfRangeException(nameof(value.NumberStrands), "Use 1 to 8 strands.");
        if (value.NumberLadlesInSequence < 1)
            throw new ArgumentOutOfRangeException(nameof(value.NumberLadlesInSequence));
        if (value.LadleNetWeightLb <= 0 ||
            value.TundishTargetWeightLb <= 0 ||
            value.MinimumTundishWeightLb < 0 ||
            value.MinimumTundishWeightLb >= value.TundishTargetWeightLb ||
            value.LadleNetWeightLb <= value.TundishTargetWeightLb)
            throw new ArgumentException(
                "Ladle weight must exceed the tundish target, and the target must exceed the nonnegative minimum.");
        if (value.SpeedInchesPerMinute <= 0 ||
            value.WidthInches <= 0 ||
            value.ThicknessInches <= 0 ||
            value.SteelDensityLbPerCubicInch <= 0)
            throw new ArgumentException("Speed, cross-section, and steel density must be positive.");
        if (value.LadleChangeStrandSlowdownPct is <= 0 or >= 100)
            throw new ArgumentOutOfRangeException(nameof(value.LadleChangeStrandSlowdownPct));
        if (value.MinutesToOpenLadle < 0)
            throw new ArgumentOutOfRangeException(nameof(value.MinutesToOpenLadle));
        if (value.ChangeoverSafetyMarginPct is < 0 or >= 100)
            throw new ArgumentOutOfRangeException(nameof(value.ChangeoverSafetyMarginPct));
        if (value.WallMillisecondsPerSimulationMinute < 0)
            throw new ArgumentOutOfRangeException(nameof(value.WallMillisecondsPerSimulationMinute));
        if (value.EmergencyAfterMinutes is <= 0)
            throw new ArgumentOutOfRangeException(nameof(value.EmergencyAfterMinutes));
    }

    public void Dispose()
    {
    }
}

internal interface IStateEventPublisher
{
    void EnterState(string stateName);
}

internal abstract class PublishingMachine<TMachine, TState>(
    IEventPump pump,
    Func<double> simulationMinute,
    string machineName,
    string eventName)
    : StateMachineBase<TMachine, TState>, IStateEventPublisher
    where TMachine : PublishingMachine<TMachine, TState>
    where TState : PublishingState<TMachine, TState>
{
    private string previous = "None";

    public IEventPump Pump { get; } = pump;
    public string MachineName { get; } = machineName;
    public string EventName { get; } = eventName;
    protected double SimulationMinute => simulationMinute();

    public void EnterState(string stateName)
    {
        Pump.Publish(
            EventName,
            new StateChanged(MachineName, previous, stateName, DateTimeOffset.UtcNow, SimulationMinute));
        previous = stateName;
    }
}

internal abstract class PublishingState<TMachine, TState>(TMachine machine, string name)
    : StateBase<TMachine, TState>(machine)
    where TMachine : PublishingMachine<TMachine, TState>
    where TState : PublishingState<TMachine, TState>
{
    protected override void OnEnter(object? entryData) =>
        ((IStateEventPublisher)StateMachine).EnterState(name);
}

internal sealed class CasterMachine : PublishingMachine<CasterMachine, CasterState>
{
    public CasterMachine(IEventPump pump, Func<double> simulationMinute)
        : base(pump, simulationMinute, "Caster", "Caster.StateChanged")
    {
        AddState(new CasterIdle(this));
        AddState(new CasterReady(this));
        AddState(new CasterCasting(this));
        AddState(new CasterTailout(this));
        CreateValidTransitions();
        SetInitialState<CasterIdle>();
    }

    public bool IsIdle => CurrentState is CasterIdle;
    public void MakeReady() => TransitionTo<CasterReady>();

    public void BeginCasting(DateTimeOffset openedUtc, int strandCount)
    {
        if (TransitionTo<CasterCasting>())
            Pump.Publish("Caster.Casting", new CastingStarted(openedUtc, strandCount, SimulationMinute));
    }

    public void BeginTailout() => TransitionTo<CasterTailout>();
    public void EmergencyStop()
    {
        if (!IsIdle)
            TransitionTo<CasterIdle>();
    }
    public void ReturnToIdle()
    {
        if (!IsIdle)
            TransitionTo<CasterIdle>();
    }

    protected override void CreateValidTransitions()
    {
        AddValidTransition<CasterIdle>(typeof(CasterIdle), typeof(CasterReady));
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
    public TurretMachine(IEventPump pump, Func<double> simulationMinute)
        : base(pump, simulationMinute, "Turret", "Turret.StateChanged")
    {
        AddState(new TurretEmptyState(this));
        AddState(new TurretLoadingState(this));
        AddState(new TurretLoadedState(this));
        AddState(new TurretOpeningState(this));
        AddState(new TurretOpenedState(this));
        AddState(new TurretRemovingState(this));
        CreateValidTransitions();
        SetInitialState<TurretEmptyState>();
    }

    public bool IsEmpty => CurrentState is TurretEmptyState;

    public void BeginLoading(int ladleNumber) => TransitionTo<TurretLoadingState>();

    public void CompleteLoading(double netWeightLb, int ladleNumber)
    {
        if (TransitionTo<TurretLoadedState>())
            Pump.Publish("Turret.Loaded", new TurretLoaded(netWeightLb, ladleNumber, SimulationMinute));
    }

    public void BeginOpening() => TransitionTo<TurretOpeningState>();

    public void CompleteOpening(DateTimeOffset openedUtc, int ladleNumber)
    {
        if (TransitionTo<TurretOpenedState>())
            Pump.Publish("Turret.Opened", new TurretOpened(openedUtc, ladleNumber, SimulationMinute));
    }

    public void BeginRemoving() => TransitionTo<TurretRemovingState>();
    public void CompleteRemoval() => TransitionTo<TurretEmptyState>();

    public void EmergencyEmpty()
    {
        if (!IsEmpty)
            TransitionTo<TurretEmptyState>();
    }

    protected override void CreateValidTransitions()
    {
        AddValidTransition<TurretEmptyState>(typeof(TurretLoadingState));
        AddValidTransition<TurretLoadingState>(typeof(TurretLoadedState), typeof(TurretEmptyState));
        AddValidTransition<TurretLoadedState>(typeof(TurretOpeningState), typeof(TurretEmptyState));
        AddValidTransition<TurretOpeningState>(typeof(TurretOpenedState), typeof(TurretEmptyState));
        AddValidTransition<TurretOpenedState>(typeof(TurretRemovingState), typeof(TurretEmptyState));
        AddValidTransition<TurretRemovingState>(typeof(TurretEmptyState));
    }
}

internal abstract class TurretState(TurretMachine machine, string name)
    : PublishingState<TurretMachine, TurretState>(machine, name) { }
internal sealed class TurretEmptyState(TurretMachine machine) : TurretState(machine, "Empty") { }
internal sealed class TurretLoadingState(TurretMachine machine) : TurretState(machine, "Loading") { }
internal sealed class TurretLoadedState(TurretMachine machine) : TurretState(machine, "Loaded") { }
internal sealed class TurretOpeningState(TurretMachine machine) : TurretState(machine, "Opening") { }
internal sealed class TurretOpenedState(TurretMachine machine) : TurretState(machine, "Opened") { }
internal sealed class TurretRemovingState(TurretMachine machine) : TurretState(machine, "Removing") { }

internal sealed class TundishMachine : PublishingMachine<TundishMachine, TundishState>
{
    public TundishMachine(IEventPump pump, Func<double> simulationMinute)
        : base(pump, simulationMinute, "Tundish", "Tundish.StateChanged")
    {
        AddState(new TundishIdle(this));
        AddState(new TundishFilling(this));
        CreateValidTransitions();
        SetInitialState<TundishIdle>();
    }

    public double NetWeightLb { get; private set; }
    public void BeginFilling() => TransitionTo<TundishFilling>();
    public void StopFilling()
    {
        if (CurrentState is TundishFilling)
            TransitionTo<TundishIdle>();
    }
    public void Empty()
    {
        NetWeightLb = 0;
        StopFilling();
    }

    public void AddAndCast(double addedLb, double castLb, double simulationMinute)
    {
        NetWeightLb = Math.Max(0, NetWeightLb + addedLb - castLb);
        if (addedLb <= 1e-8 && castLb <= 1e-8)
            return;

        Pump.Publish(
            "Tundish.WeightChanged",
            new TundishWeightChanged(NetWeightLb, addedLb, castLb, simulationMinute));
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
    private const double Epsilon = 1e-8;
    private readonly int id;
    private readonly double speedInchesPerMinute;
    private readonly double targetCounterInches;
    private long sectionCounter;
    private double counterInches;

    public StrandMachine(
        IEventPump pump,
        Func<double> simulationMinute,
        int id,
        double speedInchesPerMinute,
        double totalStrandFeet)
        : base(pump, simulationMinute, $"Strand {id}", "Strand.StateChanged")
    {
        this.id = id;
        this.speedInchesPerMinute = speedInchesPerMinute;
        targetCounterInches = totalStrandFeet * 12;
        AddState(new StrandIdle(this));
        AddState(new StrandCasting(this));
        AddState(new StrandTailout(this));
        CreateValidTransitions();
        SetInitialState<StrandIdle>();
    }

    public double CounterFeet => counterInches / 12;
    public bool IsIdle => CurrentState is StrandIdle;
    public void BeginCasting() => TransitionTo<StrandCasting>();

    public void BeginTailout()
    {
        if (TransitionTo<StrandTailout>())
            Pump.Publish("Strand.TailoutStarted", new TailoutStarted(id, CounterFeet, SimulationMinute));
    }

    public void EmergencyStop()
    {
        if (!IsIdle)
            TransitionTo<StrandIdle>();
    }

    public void ReturnToIdle()
    {
        if (!IsIdle)
            TransitionTo<StrandIdle>();
    }

    public double TimeToNextCounterBoundaryMinutes(double speedFactor)
    {
        if (speedFactor <= 0 || IsIdle)
            return double.PositiveInfinity;

        double remainder = counterInches % 12;
        double inchesToSection = remainder < Epsilon ? 12 : 12 - remainder;
        double inchesToTarget = Math.Max(0, targetCounterInches - counterInches);
        return Math.Min(inchesToSection, inchesToTarget) / (speedInchesPerMinute * speedFactor);
    }

    public StrandAdvance Advance(
        double deltaMinutes,
        double speedFactor,
        double widthInches,
        double thicknessInches,
        double densityLbPerCubicInch)
    {
        if (IsIdle || speedFactor <= 0)
            return new StrandAdvance(0, Array.Empty<SectionProduced>());

        double previousCounter = counterInches;
        double movement = speedInchesPerMinute * speedFactor * deltaMinutes;
        counterInches = Math.Min(targetCounterInches, counterInches + movement);
        long completedFeet = (long)Math.Floor((counterInches + Epsilon) / 12);
        var sections = new List<SectionProduced>();
        while (sectionCounter < completedFeet)
        {
            sectionCounter++;
            var section = new SectionProduced(
                Guid.NewGuid(),
                id,
                sectionCounter,
                sectionCounter * 12,
                widthInches * thicknessInches * 12 * densityLbPerCubicInch,
                SimulationMinute);
            sections.Add(section);
            Pump.Publish("Section", section);
        }

        if (CurrentState is StrandTailout && counterInches >= targetCounterInches - Epsilon)
            TransitionTo<StrandIdle>();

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

internal sealed record StrandAdvance(double CounterDeltaInches, IReadOnlyList<SectionProduced> Sections);
