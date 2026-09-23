using EventPumpCore;
using System.Text.Json;

var path = args.Length > 0 ? args[0] : "eventpump-client.json";

if (File.Exists(path))
{
    var json = File.ReadAllText(path);
    var options = JsonSerializer.Deserialize<EventPumpOptions>(
        json,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new EventPumpOptions();

    EventPump.Configure(options);
}

EventPump.Diagnostics.Log += Console.WriteLine;
EventPump.Diagnostics.Error += error => Console.Error.WriteLine(error);

using var subscription = EventPump.Subscribe(
    @"^Caster\.New.*$",
    message => Console.WriteLine($"Received {message.Name}: {message.PayloadJson}"));

EventPump.Publish("Caster.NewSection", new { Strand = 1, Section = 42 });

Console.WriteLine("Press Enter to exit.");
Console.ReadLine();

EventPump.Shutdown();
