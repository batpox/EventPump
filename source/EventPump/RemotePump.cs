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
    private volatile bool disposed;
    private readonly List<ServerStartRegistration> recoveryHandlers = new();
    private Guid serverInstanceId;
    private int runningThreads = 2;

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

        receiver = new Thread(() => RunBackground(() => Receive(options.SubscribeEndpoint)))
        {
            IsBackground = true,
            Name = "EventPump receiver"
        };

        heartbeat = new Thread(() => RunBackground(SendHeartbeats))
        {
            IsBackground = true,
            Name = "EventPump heartbeat"
        };

        receiver.Start();
        heartbeat.Start();
    }

    /// <summary>Registers a callback for the current and subsequent detected server instances.</summary>
    public IDisposable OnServerStart(Action<Guid> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        lock (registrationGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var registration = new ServerStartRegistration(handler, RemoveRecovery);
            recoveryHandlers.Add(registration);
            return registration;
        }
    }

    private void RemoveRecovery(ServerStartRegistration registration)
    {
        lock (registrationGate)
        {
            recoveryHandlers.Remove(registration);
        }
    }

    private void RunBackground(Action work)
    {
        try
        {
            work();
        }
        finally
        {
            // A callback may dispose its own client; keep cancellation alive until both threads exit.
            if (Interlocked.Decrement(ref runningThreads) == 0)
            {
                stop.Dispose();
            }
        }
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
            ServerStartRegistration[] notify = Array.Empty<ServerStartRegistration>();
            Guid instance = Guid.Empty;
            lock (registrationGate)
            {
                if (!disposed)
                {
                    var acknowledged = SendControl(unregister: false);
                    instance = acknowledged ? serverInstanceId : Guid.Empty;
                    if (instance != Guid.Empty)
                    {
                        notify = recoveryHandlers.Where(handler => handler.LastInstance != instance).ToArray();
                        foreach (var handler in notify)
                        {
                            handler.LastInstance = instance;
                        }
                    }
                }
            }

            // No transport or registration locks are held while application recovery runs.
            foreach (var registration in notify)
            {
                if (disposed || registration.IsDisposed)
                {
                    continue;
                }

                try
                {
                    registration.Handler(instance);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    diagnostics.Failed("ServerStart", ex);
                }
            }

            if (stop.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)))
            {
                break;
            }
        }
    }

    private bool SendControl(bool unregister)
    {
        try
        {
            var request = new SubscriberControlRequest(
                clientId, process, patterns, unregister, IncludeServerInstance: true);
            using var socket = new RequestSocket();
            socket.Options.Linger = TimeSpan.Zero;
            socket.Connect(controlEndpoint);
            socket.SendFrame(JsonSerializer.Serialize(request));

            if (!socket.TryReceiveFrameString(TimeSpan.FromSeconds(1), out var reply))
            {
                throw new TimeoutException("GlobalPump registration did not acknowledge this client.");
            }

            // Older servers return only the client UUID; registration still works without restart detection.
            if (Guid.TryParse(reply, out var legacyId) && legacyId == clientId)
            {
                serverInstanceId = Guid.Empty;
                return true;
            }

            if (reply.StartsWith("ERROR:", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"GlobalPump rejected registration: {reply}");
            }

            var acknowledgment = JsonSerializer.Deserialize<SubscriberControlReply>(reply);
            if (acknowledgment is null || acknowledgment.ClientId != clientId || acknowledgment.ServerInstanceId == Guid.Empty)
            {
                throw new InvalidDataException("Invalid GlobalPump registration acknowledgment.");
            }

            if (!unregister)
            {
                // The server accepted the full pattern set before sending this acknowledgment.
                serverInstanceId = acknowledgment.ServerInstanceId;
            }

            return true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            if (!stop.IsCancellationRequested)
            {
                diagnostics.Failed("Registration", ex);
            }

            return false;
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
                    catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                    {
                        diagnostics.Failed("Receive", ex);
                    }
                }
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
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
            if (disposed)
            {
                return;
            }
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
            recoveryHandlers.Clear();
        }

        if (Thread.CurrentThread != receiver)
        {
            receiver.Join(TimeSpan.FromSeconds(2));
        }

    }

    private sealed class ServerStartRegistration(Action<Guid> handler, Action<ServerStartRegistration> remove) : IDisposable
    {
        private int disposed;
        /// <summary>Gets the recovery callback invoked on the heartbeat thread.</summary>
        public Action<Guid> Handler { get; } = handler;
        /// <summary>Tracks the most recent instance notified to this registration.</summary>
        public Guid LastInstance { get; set; }
        /// <summary>Indicates whether the registration token has been disposed.</summary>
        public bool IsDisposed => Volatile.Read(ref disposed) != 0;

        /// <summary>Removes this recovery registration once.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                remove(this);
            }
        }
    }
}


