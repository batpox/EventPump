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

Console.WriteLine("Press Enter to publish, then Enter again to exit.");
Console.ReadLine();

pump.Publish("Caster.NewSection", new { StrandId = 1, SectionId = 42 });
Console.ReadLine();
