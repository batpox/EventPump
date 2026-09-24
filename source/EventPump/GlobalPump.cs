using NetMQ;
using NetMQ.Sockets;
using System.Text.Json;

namespace EventPumpCore;

/// <summary>Configures the GlobalPump service endpoints, journal, and diagnostics.</summary>
public sealed class GlobalPumpSettings
{
    public string PublishEndpoint { get; set; } = "tcp://127.0.0.1:51250";
    public string SubscribeEndpoint { get; set; } = "tcp://127.0.0.1:51251";
    public string ControlEndpoint { get; set; } = "tcp://127.0.0.1:51252";
    public string JournalPath { get; set; } = "eventpump-journal.jsonl";
    public bool LiveUiEnabled { get; set; }
    public EventPumpLoggingOptions Logging { get; set; } = new();
}

/// <summary>Records accepted events and distributes them to connected clients.</summary>
public sealed class GlobalPump : IDisposable
{
    private readonly GlobalPumpSettings settings;

    private readonly EventPumpDiagnostics diagnostics;
    private readonly CancellationTokenSource stop = new();
    private readonly FileStream journal;
    private readonly StreamWriter writer;

    public GlobalPumpSettings Settings => settings;
    public EventPumpDiagnostics Diagnostics => diagnostics;
    public SubscriberRegistry Subscribers { get; } = new();

    /// <summary>Runs optional host integrations once per service polling cycle.</summary>
    public event Action? Tick;

    public GlobalPump(GlobalPumpSettings settings)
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
        using var control = new ResponseSocket();

        intake.Options.Linger = TimeSpan.Zero;
        outbound.Options.Linger = TimeSpan.Zero;
        control.Options.Linger = TimeSpan.Zero;
        intake.Bind(settings.PublishEndpoint);
        outbound.Bind(settings.SubscribeEndpoint);
        control.Bind(settings.ControlEndpoint);

        while (!stop.IsCancellationRequested)
        {
            if (control.TryReceiveFrameString(TimeSpan.Zero, out var registrationJson))
            {
                HandleRegistration(control, registrationJson);
            }

            try
            {
                Tick?.Invoke();
            }
            catch (Exception ex)
            {
                diagnostics.Failed("Monitoring", ex);
            }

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

    private void HandleRegistration(ResponseSocket control, string json)
    {
        try
        {
            var request = JsonSerializer.Deserialize<SubscriberControlRequest>(json)
                ?? throw new InvalidDataException("Null registration.");

            if (request.List)
            {
                control.SendFrame(JsonSerializer.Serialize(Subscribers.GetRegistrations()));
                return;
            }

            if (request.Unregister)
            {
                Subscribers.Unregister(request.ClientId);
            }
            else
            {
                Subscribers.Register(request);
            }

            control.SendFrame(request.ClientId.ToString("D"));
        }
        catch (Exception ex)
        {
            diagnostics.Failed("Registration", ex);
            control.SendFrame("ERROR: " + ex.Message);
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
