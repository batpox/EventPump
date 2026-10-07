using System.Text.Json;
using NetMQ;
using NetMQ.Sockets;

namespace EventPumpCore;

/// <summary>Connects a process to a GlobalPump for publishing, receiving and registration.</summary>
internal sealed class RemotePump : IDisposable
{
    private readonly string publishEndpoint;
    private readonly string controlEndpoint;
    private readonly CancellationTokenSource stop = new();
    private readonly Thread receiver;
    private readonly Thread heartbeat;
    private readonly Action<EventMessage> dispatch;
    private readonly EventPumpDiagnostics diagnostics;
    private readonly object publishGate = new();
    private readonly object registrationGate = new();
    private readonly Guid clientId = Guid.NewGuid();
    private readonly string process = Environment.ProcessPath ?? "unknown";

    private string[] patterns = Array.Empty<string>();
    private bool disposed;

    /// <summary>Starts the global broadcast receiver and registration heartbeat threads.</summary>
    public RemotePump(
        EventPumpOptions options,
        Action<EventMessage> dispatch,
        EventPumpDiagnostics diagnostics)
    {
        publishEndpoint = options.PublishEndpoint;
        controlEndpoint = options.ControlEndpoint;
        this.dispatch = dispatch;
        this.diagnostics = diagnostics;

        receiver = new Thread(() => Receive(options.SubscribeEndpoint))
        {
            IsBackground = true,
            Name = "EventPump receiver"
        };

        heartbeat = new Thread(SendHeartbeats)
        {
            IsBackground = true,
            Name = "EventPump heartbeat"
        };

        receiver.Start();
        heartbeat.Start();
    }

    /// <summary>Sends an event and waits up to five seconds for the service's acceptance acknowledgment.</summary>
    public void Publish(EventMessage message)
    {
        lock (publishGate)
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(GlobalPumpClient));
            }

            using var socket = new RequestSocket();
            socket.Options.Linger = TimeSpan.Zero;
            socket.Connect(publishEndpoint);
            socket.SendFrame(JsonSerializer.Serialize(message));

            if (!socket.TryReceiveFrameString(TimeSpan.FromSeconds(5), out var reply))
            {
                throw new TimeoutException(
                    "GlobalPump did not acknowledge the event; its outcome is unknown.");
            }

            if (reply != message.Id.ToString("D"))
            {
                throw new InvalidOperationException($"GlobalPump rejected event: {reply}");
            }
        }
    }

    /// <summary>Queries the control endpoint for a snapshot of registered clients.</summary>
    public IReadOnlyList<SubscriberRegistration> GetSubscribers()
    {
        using var socket = new RequestSocket();
        socket.Options.Linger = TimeSpan.Zero;
        socket.Connect(controlEndpoint);

        var request = new SubscriberControlRequest(
            clientId,
            process,
            Array.Empty<string>(),
            List: true);

        socket.SendFrame(JsonSerializer.Serialize(request));

        if (!socket.TryReceiveFrameString(TimeSpan.FromSeconds(2), out var reply))
        {
            throw new TimeoutException("GlobalPump did not return its subscriber list.");
        }

        if (reply.StartsWith("ERROR:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(reply);
        }

        return JsonSerializer.Deserialize<SubscriberRegistration[]>(reply)
            ?? Array.Empty<SubscriberRegistration>();
    }

    /// <summary>Replaces the reported pattern set and refreshes the service registration.</summary>
    public void UpdateSubscriptions(string[] subscriptionPatterns)
    {
        lock (registrationGate)
        {
            if (disposed)
            {
                return;
            }

            patterns = subscriptionPatterns.ToArray();
            SendControl(unregister: false);
        }
    }

    private void SendHeartbeats()
    {
        while (!stop.IsCancellationRequested)
        {
            lock (registrationGate)
            {
                if (!disposed)
                {
                    SendControl(unregister: false);
                }
            }

            if (stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
            {
                break;
            }
        }
    }

    private void SendControl(bool unregister)
    {
        try
        {
            var request = new SubscriberControlRequest(clientId, process, patterns, unregister);
            using var socket = new RequestSocket();
            socket.Options.Linger = TimeSpan.Zero;
            socket.Connect(controlEndpoint);
            socket.SendFrame(JsonSerializer.Serialize(request));

            if (!socket.TryReceiveFrameString(TimeSpan.FromSeconds(1), out var reply))
            {
                throw new TimeoutException("GlobalPump registration did not acknowledge this client.");
            }

            if (reply != clientId.ToString("D"))
            {
                throw new InvalidOperationException($"GlobalPump rejected registration: {reply}");
            }
        }
        catch (Exception ex)
        {
            if (!stop.IsCancellationRequested)
            {
                diagnostics.Failed("Registration", ex);
            }
        }
    }

    private void Receive(string endpoint)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var subscriber = new SubscriberSocket();
                subscriber.Options.Linger = TimeSpan.Zero;
                subscriber.Connect(endpoint);
                subscriber.Subscribe("");

                while (!stop.IsCancellationRequested)
                {
                    if (!subscriber.TryReceiveFrameString(TimeSpan.FromMilliseconds(250), out var json))
                    {
                        continue;
                    }

                    try
                    {
                        var message = JsonSerializer.Deserialize<EventMessage>(json);
                        if (message is not null)
                        {
                            dispatch(message);
                        }
                    }
                    catch (Exception ex)
                    {
                        diagnostics.Failed("Receive", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                diagnostics.Failed("Connection", ex);

                if (!stop.IsCancellationRequested)
                {
                    stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(1));
                }
            }
        }
    }

    /// <summary>Stops background threads, unregisters the client, and releases cancellation resources.</summary>
    public void Dispose()
    {
        lock (publishGate)
        {
            disposed = true;
        }

        stop.Cancel();

        if (Thread.CurrentThread != heartbeat)
        {
            heartbeat.Join(TimeSpan.FromSeconds(2));
        }

        lock (registrationGate)
        {
            SendControl(unregister: true);
        }

        if (Thread.CurrentThread != receiver)
        {
            receiver.Join(TimeSpan.FromSeconds(2));
        }

        stop.Dispose();
    }
}

