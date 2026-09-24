using EventPumpCore;
using System.Text.Json;

var settingsPath = args.Length > 0 ? args[0] : "eventpump.json";
var settings = new GlobalPumpSettings();

if (File.Exists(settingsPath))
{
    var json = File.ReadAllText(settingsPath);
    settings = JsonSerializer.Deserialize<GlobalPumpSettings>(
        json,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new GlobalPumpSettings();
}

using var pump = new GlobalPump(settings);

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    pump.Stop();
};

Console.WriteLine($"GlobalPump listening on {settings.PublishEndpoint} and {settings.SubscribeEndpoint}");
pump.Run();
