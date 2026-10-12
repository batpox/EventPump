using EventPumpCore;

const double ladleWeightLb = 100_000;
const double timeForLadleMinutes = 2;
const double speedInchesPerMinute = 30;
const double widthInches = 12;
const double thicknessInches = 12;
const double steelDensityLbPerCubicInch = 0.2836;
const int wallMillisecondsPerSimulationMinute = 100;

int numberStrands;
int? emergencyAfterMinutes;
try
{
    numberStrands = ReadOption(args, "--strands", 2);
    emergencyAfterMinutes = ReadOptionalOption(args, "--emergency-after-minutes");
}
catch (ArgumentException error)
{
    Console.Error.WriteLine(error.Message);
    return 2;
}

if (numberStrands is < 1 or > 8 || emergencyAfterMinutes is <= 0)
{
    Console.Error.WriteLine("Use --strands 1..8 and an optional positive --emergency-after-minutes value.");
    return 2;
}

using var pump = new GlobalPumpClient(new EventPumpOptions
{
    Discovery = new() { ServiceName = "SampleEventPump" }
});
pump.Diagnostics.Error += error => Console.Error.WriteLine($"EventPump {error.Operation}: {error.Message}");

using var caster = new CasterSimulation(
    pump, numberStrands, speedInchesPerMinute, widthInches, thicknessInches, steelDensityLbPerCubicInch);

Console.WriteLine("CasterExample publisher connected; starting one ladle.");
Console.WriteLine($"Strands: {numberStrands}; ladle: {ladleWeightLb:N0} lb over {timeForLadleMinutes:N0} simulated minutes.");
Console.WriteLine($"Cross-section: {widthInches:g} x {thicknessInches:g} in; speed: {speedInchesPerMinute:g} in/min; one Section event per foot.");
Console.WriteLine($"Steel density: {steelDensityLbPerCubicInch} lb/in³. One simulated minute takes {wallMillisecondsPerSimulationMinute} ms.");

caster.LoadLadle(ladleWeightLb);
caster.OpenLadle(DateTimeOffset.UtcNow);

double elapsedMinutes = 0;
while (caster.TundishWeightLb > 0)
{
    if (emergencyAfterMinutes is int emergencyMinute && elapsedMinutes >= emergencyMinute)
    {
        caster.EmergencyStop(elapsedMinutes);
        break;
    }

    double feedLb = caster.LadleIsOpen
        ? Math.Min(ladleWeightLb - caster.LadleDeliveredLb, ladleWeightLb / timeForLadleMinutes)
        : 0;
    caster.LadleDeliveredLb += feedLb;
    if (caster.LadleDeliveredLb >= ladleWeightLb)
    {
        caster.CloseLadle();
    }

    double castRateLbPerMinute = numberStrands * speedInchesPerMinute * widthInches * thicknessInches * steelDensityLbPerCubicInch;
    double stepMinutes = Math.Min(1, (caster.TundishWeightLb + feedLb) / castRateLbPerMinute);
    var advances = caster.AdvanceStrands(stepMinutes);
    double castLb = advances.Sum(advance =>
        advance.CounterDeltaInches * widthInches * thicknessInches * steelDensityLbPerCubicInch);
    elapsedMinutes += stepMinutes;
    caster.UpdateTundish(feedLb, castLb, elapsedMinutes);

    if (caster.TundishWeightLb <= 0)
    {
        caster.Finish(elapsedMinutes);
        break;
    }

    await Task.Delay(Math.Max(1, (int)Math.Ceiling(wallMillisecondsPerSimulationMinute * stepMinutes)));
}

Console.WriteLine($"Simulation ended after {elapsedMinutes:N0} simulated minutes.");
return 0;

static int ReadOption(string[] arguments, string option, int fallback) =>
    ReadOptionalOption(arguments, option) ?? fallback;

static int? ReadOptionalOption(string[] arguments, string option)
{
    int index = Array.IndexOf(arguments, option);
    if (index < 0)
    {
        return null;
    }

    if (index + 1 >= arguments.Length || !int.TryParse(arguments[index + 1], out int value))
    {
        throw new ArgumentException($"{option} requires a whole number.");
    }

    return value;
}
