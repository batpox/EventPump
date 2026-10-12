using EventPumpCore;
#if LIVEUI
using LiveUi.Server;
#endif

int numberStrands;
int numberLadles;
double? emergencyAfterMinutes;
try
{
    numberStrands = ReadOption(args, "--strands", 2);
    numberLadles = ReadOption(args, "--ladles", 2);
    emergencyAfterMinutes = ReadOptionalDoubleOption(args, "--emergency-after-minutes");
}
catch (ArgumentException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

var options = new CasterSimulationOptions
{
    NumberStrands = numberStrands,
    NumberLadlesInSequence = numberLadles,
    LadleNetWeightLb = 100_000,
    TundishTargetWeightLb = 30_000,
    MinimumTundishWeightLb = 25_000,
    SpeedInchesPerMinute = 30,
    WidthInches = 12,
    ThicknessInches = 12,
    SteelDensityLbPerCubicInch = 0.2836,
    LadleChangeStrandSlowdownPct = 10,
    MinutesToOpenLadle = 0.25,
    ChangeoverSafetyMarginPct = 10,
    WallMillisecondsPerSimulationMinute = 100,
    EmergencyAfterMinutes = emergencyAfterMinutes
};

if (numberStrands is < 1 or > 8 || numberLadles < 1 || emergencyAfterMinutes is <= 0)
{
    Console.Error.WriteLine(
        "Use --strands 1..8, --ladles 1 or greater, and an optional positive --emergency-after-minutes value.");
    return 2;
}

using var pump = new GlobalPumpClient(new EventPumpOptions
{
    Discovery = new() { ServiceName = "SampleEventPump" }
});
pump.Diagnostics.Error += error => Console.Error.WriteLine($"EventPump {error.Operation}: {error.Message}");

Action? updateLiveUi = null;
#if LIVEUI
// Start the LiveUi host and register the decorated options target before the simulation begins.
using var liveUi = new LiveUiServer(new LiveUiServerSettings
{
    ServiceName = "CasterExample",
    DiscoveryLaunch = new() { Enabled = true }
});
liveUi.CreateAndRegisterTarget(options);
liveUi.StartLiveUiServer();
updateLiveUi = liveUi.Update;
Console.WriteLine($"CasterExample publisher connected; LiveUi at {liveUi.IpcAddress}.");
#else
Console.WriteLine("CasterExample publisher connected; LiveUi is disabled because its source checkout was not found.");
#endif

Console.WriteLine("Press Enter to initiate the first ladle load; press Ctrl+C to exit.");

// Keep servicing LiveUi while waiting for the operator to start the run.
Task<string?> inputTask = Task.Run(Console.ReadLine);
while (!inputTask.IsCompleted)
{
    updateLiveUi?.Invoke();
    await Task.Delay(20);
}
await inputTask;

// Snapshot the edited values so a LiveUi change cannot invalidate calculated flow rates mid-run.
var runOptions = options.Snapshot();
using var caster = new CasterSimulation(pump, runOptions, updateLiveUi);
await caster.RunAsync();
Console.WriteLine($"Simulation ended after {caster.ElapsedMinutes:N2} simulated minutes.");
return 0;

static int ReadOption(string[] arguments, string option, int fallback)
{
    int? value = ReadOptionalIntOption(arguments, option);
    return value ?? fallback;
}

static int? ReadOptionalIntOption(string[] arguments, string option)
{
    int index = Array.IndexOf(arguments, option);
    if (index < 0)
        return null;

    if (index + 1 >= arguments.Length || !int.TryParse(arguments[index + 1], out int value))
        throw new ArgumentException($"{option} requires a whole number.");

    return value;
}

static double? ReadOptionalDoubleOption(string[] arguments, string option)
{
    int index = Array.IndexOf(arguments, option);
    if (index < 0)
        return null;

    if (index + 1 >= arguments.Length ||
        !double.TryParse(arguments[index + 1], System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double value))
        throw new ArgumentException($"{option} requires a number.");

    return value;
}
