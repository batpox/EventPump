using EventPumpCore;
using NetMQ;
using NetMQ.Sockets;
using System.Text.Json;

var settingsPath = args.Length > 0 ? args[0] : "eventpump.json";
var settings = new ServiceSettings();

if (File.Exists(settingsPath))
{
    var json = File.ReadAllText(settingsPath);
    settings = JsonSerializer.Deserialize<ServiceSettings>(
        json,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new ServiceSettings();
}

using var pump = new Clearinghouse(settings);

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    pump.Stop();
};

Console.WriteLine($"EventPump listening on {settings.PublishEndpoint} and {settings.SubscribeEndpoint}");
pump.Run();

/// <summary>Configures the clearinghouse endpoints, journal, and diagnostics.</summary>
public sealed class ServiceSettings
{
    public string PublishEndpoint { get; set; } = "tcp://127.0.0.1:51250";
    public string SubscribeEndpoint { get; set; } = "tcp://127.0.0.1:51251";
    public string JournalPath { get; set; } = "eventpump-journal.jsonl";
    public bool LiveUiEnabled { get; set; }
    public EventPumpLoggingOptions Logging { get; set; } = new();
}

/// <summary>Records accepted events and distributes them to connected subscribers.</summary>
public sealed class Clearinghouse : IDisposable
{
    private readonly ServiceSettings settings;
    private readonly EventPumpDiagnostics diagnostics;
    private readonly CancellationTokenSource stop = new();
    private readonly FileStream journal;
    private readonly StreamWriter writer;

    public Clearinghouse(ServiceSettings settings)
    {
        this.settings = settings;
        diagnostics = new(settings.Logging);
        diagnostics.Log += Console.WriteLine;
        diagnostics.Error += error =>
            Console.Error.WriteLine($"{error.Timestamp:O} {error.Operation}: {error.Message}");

        var parent = Path.GetDirectoryName(Path.GetFullPath(settings.JournalPath))!;
        Directory.CreateDirectory(parent);

        journal = new FileStream(settings.JournalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
        writer = new StreamWriter(journal) { AutoFlush = true };
    }

    public void Run()
    {
        using var intake = new ResponseSocket();
        using var outbound = new PublisherSocket();

        intake.Options.Linger = TimeSpan.Zero;
        outbound.Options.Linger = TimeSpan.Zero;
        intake.Bind(settings.PublishEndpoint);
        outbound.Bind(settings.SubscribeEndpoint);

        while (!stop.IsCancellationRequested)
        {
            if (!intake.TryReceiveFrameString(TimeSpan.FromMilliseconds(100), out var json))
            {
                continue;
            }

            try
            {
                var message = JsonSerializer.Deserialize<EventMessage>(json)
                    ?? throw new InvalidDataException("Null event.");

                if (message.Id == Guid.Empty || string.IsNullOrWhiteSpace(message.Name))
                {
                    throw new InvalidDataException("Invalid event.");
                }

                writer.WriteLine(json);
                journal.Flush(flushToDisk: true);
                intake.SendFrame(message.Id.ToString("D"));
                diagnostics.PublishedEvent(message);
                outbound.SendFrame(json);
            }
            catch (Exception ex)
            {
                diagnostics.Failed("Publish", ex);
                intake.SendFrame("ERROR: " + ex.Message);
            }
        }
    }

    public void Stop()
    {
        stop.Cancel();
    }

    public void Dispose()
    {
        stop.Cancel();
        writer.Dispose();
        journal.Dispose();
        stop.Dispose();
    }
}
