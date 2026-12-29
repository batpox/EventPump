using EventPumpCore;
using System.Text.Json;

var path = args.Length > 0 ? args[0] : "eventpump-client.json";
var options = new EventPumpOptions();

if (File.Exists(path))
{
    var json = File.ReadAllText(path);
    options = JsonSerializer.Deserialize<EventPumpOptions>(
        json,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new EventPumpOptions();
}

using var pump = new GlobalPumpClient(options);
pump.Diagnostics.Log += Console.WriteLine;
pump.Diagnostics.Error += error => Console.Error.WriteLine(error);

using var subscription = pump.Subscribe(
    @"^Caster\.New.*$",
    message => Console.WriteLine($"Received {message.Name}: {message.PayloadJson}"));

using var recovery = pump.OnServerStart(instanceId =>
    Console.WriteLine($"Server instance {instanceId}: subscriptions restored; refresh state if needed."));

Console.WriteLine("Press Enter to publish, then Enter again to exit.");
Console.ReadLine();

try
{
    pump.Publish("Caster.NewSection", new { StrandId = 1, SectionId = 42 });
}
catch (TimeoutException error)
{
    Console.Error.WriteLine($"{error.Message} Do not blindly retry this operation.");
}
catch (InvalidOperationException error)
{
    Console.Error.WriteLine($"Publication rejected: {error.Message}");
}
Console.ReadLine();

