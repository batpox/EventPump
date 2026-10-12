using CasterExample;
using EventPumpCore;

using var pump = new GlobalPumpClient(new EventPumpOptions
{
    Discovery = new() { ServiceName = "SampleEventPump" }
});
pump.Diagnostics.Error += error => Console.Error.WriteLine($"EventPump {error.Operation}: {error.Message}");

using var states = pump.Subscribe(@"^(Caster|Turret|Tundish|Strand)\.StateChanged$", message =>
{
    var change = message.GetPayload<StateChanged>();
    if (change is not null)
    {
        Console.WriteLine($"{message.Timestamp:HH:mm:ss} {change.Machine}: {change.Previous} -> {change.Current}");
    }
});

using var loaded = pump.Subscribe(@"^Turret\.Loaded$", message =>
{
    var details = message.GetPayload<TurretLoaded>();
    if (details is not null)
    {
        Console.WriteLine($"{message.Timestamp:HH:mm:ss} Turret loaded: {details.NetWeightLb:N0} lb");
    }
});

using var opened = pump.Subscribe(@"^Turret\.Opened$", message =>
{
    var details = message.GetPayload<TurretOpened>();
    if (details is not null)
    {
        Console.WriteLine($"{message.Timestamp:HH:mm:ss} Turret opened at {details.TimeOpenedUtc:O}");
    }
});

using var casting = pump.Subscribe(@"^Caster\.Casting$", message =>
{
    var details = message.GetPayload<CastingStarted>();
    if (details is not null)
    {
        Console.WriteLine($"{message.Timestamp:HH:mm:ss} Casting started: {details.NumberStrands} strands");
    }
});

using var sections = pump.Subscribe(@"^Section$", message =>
{
    var section = message.GetPayload<SectionProduced>();
    if (section is not null)
    {
        Console.WriteLine($"{message.Timestamp:HH:mm:ss} Section {section.Id} | strand {section.StrandId} | counter {section.Counter} ({section.CounterInches:N0} in) | {section.NetWeightLb:N1} lb");
    }
});

using var weights = pump.Subscribe(@"^Tundish\.WeightChanged$", message =>
{
    var weight = message.GetPayload<TundishWeightChanged>();
    if (weight is not null)
    {
        Console.WriteLine($"{message.Timestamp:HH:mm:ss} Tundish {weight.NetWeightLb:N0} lb (+{weight.AddedLb:N0}, -{weight.CastLb:N0}) at {weight.ElapsedMinutes:N0} min");
    }
});

using var ended = pump.Subscribe(@"^Caster\.(Completed|EmergencyStop)$", message =>
{
    var details = message.GetPayload<CastingEnded>();
    if (details is not null)
    {
        Console.WriteLine($"{message.Timestamp:HH:mm:ss} {message.Name}: {details.Reason}; remaining tundish={details.RemainingTundishWeightLb:N0} lb; elapsed={details.ElapsedMinutes:N0} min");
    }
});

Console.WriteLine("CasterExample subscriber connected; waiting for caster events. Press Ctrl+C to exit.");
using var stop = new CancellationTokenSource();
ConsoleCancelEventHandler cancel = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stop.Cancel();
};
Console.CancelKeyPress += cancel;
try
{
    await Task.Delay(Timeout.InfiniteTimeSpan, stop.Token);
}
catch (OperationCanceledException)
{
}
finally
{
    Console.CancelKeyPress -= cancel;
}
