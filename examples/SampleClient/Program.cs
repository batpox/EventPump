using EventPumpCore;

var options = new EventPumpOptions
{
    PublishEndpoint = "tcp://127.0.0.1:51260",
    SubscribeEndpoint = "tcp://127.0.0.1:51261",
    ControlEndpoint = "tcp://127.0.0.1:51262"
};

using var global = new GlobalPumpClient(options);
using var local = new LocalPump();

global.Diagnostics.Error += error => Console.Error.WriteLine(error.Message);

using var globalSubscription = global.Subscribe(@"^Caster\.NewSection$", message =>
{
    var identifiers = message.GetPayload<NewSectionIds>();
    if (identifiers is null)
    {
        return;
    }

    Console.WriteLine(
        $"Global: look up section {identifiers.SectionId} on strand {identifiers.StrandId}");
});

using var localSubscription = local.Subscribe(@"^Ui\.StatusChanged$", message =>
{
    Console.WriteLine($"Local: {message.GetPayload<string>()}");
});

Console.WriteLine("SampleClient is subscribed. Press Enter to publish, l to list subscribers, or q to quit.");
Console.WriteLine("Run another SampleClient process to see the same global events.");

var sectionId = 100;
while (true)
{
    var input = Console.ReadLine();
    if (input?.Equals("q", StringComparison.OrdinalIgnoreCase) == true || input is null)
    {
        break;
    }

    if (input?.Equals("l", StringComparison.OrdinalIgnoreCase) == true)
    {
        foreach (var subscriber in global.GetSubscribers())
        {
            var age = DateTimeOffset.UtcNow - subscriber.LastSeenUtc;
            Console.WriteLine(
                $"{subscriber.Process}: {string.Join(", ", subscriber.Patterns)} " +
                $"({age.TotalSeconds:F0}s since heartbeat; active={subscriber.IsActive})");
        }

        continue;
    }

    sectionId++;
    local.Publish("Ui.StatusChanged", "Publishing a new caster section");
    global.Publish("Caster.NewSection", new NewSectionIds(2, sectionId));
}

internal sealed record NewSectionIds(int StrandId, int SectionId);
