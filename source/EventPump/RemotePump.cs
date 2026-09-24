using System.Text.Json;
using NetMQ;
using NetMQ.Sockets;

namespace EventPumpCore;

/// <summary>Connects a process to the clearinghouse using NetMQ request and subscription sockets.</summary>
internal sealed class RemotePump : IDisposable
{
    private readonly string publishEndpoint;
    private readonly CancellationTokenSource stop = new();
    private readonly Thread receiver;
    private readonly Action<EventMessage> dispatch;
    private readonly EventPumpDiagnostics diagnostics;
    private readonly object publishGate = new();
    private bool disposed;

    public RemotePump(
        EventPumpOptions options,
        Action<EventMessage> dispatch,
        EventPumpDiagnostics diagnostics)
    {
        publishEndpoint = options.PublishEndpoint;
        this.dispatch = dispatch;
        this.diagnostics = diagnostics;

        receiver = new Thread(() => Receive(options.SubscribeEndpoint))
        {
            IsBackground = true,
            Name = "EventPump receiver"
        };

        receiver.Start();
    }

    public void Publish(EventMessage message)
    {
        lock (publishGate)
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(GlobalPumpClient));
            }

            // A fresh socket prevents an interrupted REQ/REP exchange poisoning later publishes.
            using var socket = new RequestSocket();
            socket.Options.Linger = TimeSpan.Zero;
            socket.Connect(publishEndpoint);
            socket.SendFrame(JsonSerializer.Serialize(message));

            if (!socket.TryReceiveFrameString(TimeSpan.FromSeconds(5), out var reply))
            {
                throw new TimeoutException(
                    "EventPump clearinghouse did not acknowledge the event; its outcome is unknown.");
            }

            if (reply != message.Id.ToString("D"))
            {
                throw new InvalidOperationException($"EventPump rejected event: {reply}");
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

    public void Dispose()
    {
        lock (publishGate)
        {
            disposed = true;
        }

        stop.Cancel();

        if (Thread.CurrentThread != receiver)
        {
            receiver.Join(TimeSpan.FromSeconds(2));
        }

        stop.Dispose();
    }
}
