using CasterExample;
using EventPumpCore;
using metalTools.StateMachine;
#if LIVEUI
using LiveUi.Core;
using LiveUi.Server;
#endif

/// <summary>
/// Holds the caster example settings and exposes their ranges and tooltip descriptions to LiveUi.
/// </summary>
#if LIVEUI
internal sealed class CasterSimulationOptions : ILiveUiTarget
#else
internal sealed class CasterSimulationOptions
#endif
{
#if LIVEUI
    /// <summary>Identifies this set of simulation options in the LiveUi client.</summary>
    public LiveUiTargetHeader LiveUi { get; } =
        new(nameof(CasterSimulationOptions), "Caster simulation options");

#endif
    /// <summary>Number of independent strands to cast.</summary>
#if LIVEUI
    [LiveUi("Number of strands", Group = "Caster", Min = 1, Max = 8, Step = 1,
        Description = "Number of strands sharing the tundish. The example supports 1 to 8 strands.")]
#endif
    public int NumberStrands { get; set; } = 2;

    /// <summary>Number of ladles poured in this casting sequence.</summary>
#if LIVEUI
    [LiveUi("Ladles in sequence", Group = "Ladles", Min = 1, Max = 20, Step = 1,
        Description = "Total ladles in the sequence. The final ladle triggers strand tailout.")]
#endif
    public int NumberLadlesInSequence { get; set; } = 2;

    /// <summary>Usable steel weight in each ladle, in pounds.</summary>
#if LIVEUI
    [LiveUi("Ladle net weight (lb)", Group = "Ladles", Min = 1000, Max = 300000, Step = 1000,
        Description = "Usable steel mass in one ladle. It must exceed the tundish target weight.")]
#endif
    public double LadleNetWeightLb { get; set; } = 100_000;

    /// <summary>Desired tundish steel inventory after each ladle change, in pounds.</summary>
#if LIVEUI
    [LiveUi("Tundish target (lb)", Group = "Tundish", Min = 1000, Max = 100000, Step = 500,
        Description = "Tundish inventory restored after ladle replacement and before strands return to full speed.")]
#endif
    public double TundishTargetWeightLb { get; set; } = 30_000;

    /// <summary>Minimum tundish steel inventory permitted during ladle replacement, in pounds.</summary>
#if LIVEUI
    [LiveUi("Tundish minimum (lb)", Group = "Tundish", Min = 0, Max = 99000, Step = 500,
        Description = "The target-minus-minimum inventory buffer reserves time for ladle removal, loading, and opening.")]
#endif
    public double MinimumTundishWeightLb { get; set; } = 25_000;

    /// <summary>Nominal casting speed for each strand, in inches per minute.</summary>
#if LIVEUI
    [LiveUi("Strand speed (in/min)", Group = "Strands", Min = 1, Max = 120, Step = 1,
        Description = "Nominal strand speed. The configured slowdown percentage scales this during ladle changes.")]
#endif
    public double SpeedInchesPerMinute { get; set; } = 30;

    /// <summary>Width of each strand's rectangular cross-section, in inches.</summary>
#if LIVEUI
    [LiveUi("Strand width (in)", Group = "Strands", Min = 1, Max = 60, Step = 0.5,
        Description = "Width used with strand thickness and steel density to calculate mass flow.")]
#endif
    public double WidthInches { get; set; } = 12;

    /// <summary>Thickness of each strand's rectangular cross-section, in inches.</summary>
#if LIVEUI
    [LiveUi("Strand thickness (in)", Group = "Strands", Min = 1, Max = 30, Step = 0.5,
        Description = "Thickness used with strand width and steel density to calculate mass flow.")]
#endif
    public double ThicknessInches { get; set; } = 12;

    /// <summary>Steel mass density, in pounds per cubic inch.</summary>
#if LIVEUI
    [LiveUi("Steel density (lb/in³)", Group = "Strands", Min = 0.1, Max = 0.5, Step = 0.0001,
        Description = "Constant steel density used for tundish mass balance and section weights.")]
#endif
    public double SteelDensityLbPerCubicInch { get; set; } = 0.2836;

    /// <summary>Strand speed during ladle handling, as a percentage of nominal speed.</summary>
#if LIVEUI
    [LiveUi("Changeover speed (%)", Group = "Ladles", Min = 1, Max = 99, Step = 1,
        Description = "Strands run at this percentage of nominal speed while the turret changes ladles and the tundish recovers.")]
#endif
    public double LadleChangeStrandSlowdownPct { get; set; } = 10;

    /// <summary>Time needed to open a loaded ladle, in simulated minutes.</summary>
#if LIVEUI
    [LiveUi("Ladle opening time (min)", Group = "Ladles", Min = 0, Max = 10, Step = 0.05,
        Description = "Simulated delay between a ladle being loaded and opened over the tundish.")]
#endif
    public double MinutesToOpenLadle { get; set; } = 0.25;

    /// <summary>Percentage of the tundish buffer reserved as a changeover safety margin.</summary>
#if LIVEUI
    [LiveUi("Changeover safety margin (%)", Group = "Ladles", Min = 0, Max = 50, Step = 1,
        Description = "This share of the target-to-minimum buffer is held back; the remainder is split equally between removal and loading.")]
#endif
    public double ChangeoverSafetyMarginPct { get; set; } = 10;

    /// <summary>Wall-clock milliseconds used to represent one simulated minute.</summary>
#if LIVEUI
    [LiveUi("Wall time per sim minute (ms)", Group = "Timing", Min = 0, Max = 1000, Step = 10,
        Description = "Controls simulation playback speed. Zero runs without a wall-clock delay.")]
#endif
    public int WallMillisecondsPerSimulationMinute { get; set; } = 100;

    /// <summary>Optional simulation minute at which to trigger an emergency stop.</summary>
#if LIVEUI
    [LiveUi("Emergency after (min)", Group = "Timing", Min = 0.01, Max = 10000, Step = 0.1,
        Description = "Leave unset for a normal sequence; set a positive simulated minute to exercise the emergency stop.")]
#endif
    public double? EmergencyAfterMinutes { get; set; }

    /// <summary>Captures a stable configuration for one simulation run.</summary>
    public CasterSimulationOptions Snapshot() => new()
    {
        NumberStrands = NumberStrands,
        NumberLadlesInSequence = NumberLadlesInSequence,
        LadleNetWeightLb = LadleNetWeightLb,
        TundishTargetWeightLb = TundishTargetWeightLb,
        MinimumTundishWeightLb = MinimumTundishWeightLb,
        SpeedInchesPerMinute = SpeedInchesPerMinute,
        WidthInches = WidthInches,
        ThicknessInches = ThicknessInches,
        SteelDensityLbPerCubicInch = SteelDensityLbPerCubicInch,
        LadleChangeStrandSlowdownPct = LadleChangeStrandSlowdownPct,
        MinutesToOpenLadle = MinutesToOpenLadle,
        ChangeoverSafetyMarginPct = ChangeoverSafetyMarginPct,
        WallMillisecondsPerSimulationMinute = WallMillisecondsPerSimulationMinute,
        EmergencyAfterMinutes = EmergencyAfterMinutes
    };
}

/// <summary>Runs a deterministic, accelerated caster sequence and publishes its state and production events.</summary>
internal sealed class CasterSimulation : IDisposable
{
    private const double Epsilon = 1e-8;
    private const double MaximumStepMinutes = 1;

    private readonly IEventPump pump;
    private readonly CasterSimulationOptions options;
    private readonly Action? updateLiveUi;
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

    public CasterSimulation(IEventPump pump, CasterSimulationOptions options, Action? updateLiveUi = null)
    {
        this.pump = pump ?? throw new ArgumentNullException(nameof(pump));
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        this.updateLiveUi = updateLiveUi;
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

            // Service LiveUi requests on the simulation's owning thread between time steps.
            updateLiveUi?.Invoke();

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
