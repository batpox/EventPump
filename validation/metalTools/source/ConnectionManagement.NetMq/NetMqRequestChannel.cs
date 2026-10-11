using System.Collections.Concurrent;
using System.Diagnostics;
using NetMQ;
using NetMQ.Sockets;
using NetMQ.Monitoring;

namespace metalTools.ConnectionManagement.NetMq;

/// <summary>A serialized string-frame REQ channel whose socket is created, used and disposed on one dedicated thread.</summary>
public sealed class NetMqRequestChannel : IDisposable, IAsyncDisposable
{
    private readonly BlockingCollection<Work> queue = new(1024);
    private readonly CancellationTokenSource shutdown = new();
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread owner;
    private int disposed;
    private int transportConnected;
    private RequestSocket? socket;
    private NetMQMonitor? monitor;
    private Task? monitorTask;

    /// <summary>The TCP endpoint used by this channel.</summary>
    public string Endpoint { get; }
    /// <summary>Transport monitor observation; a connected socket does not prove application health.</summary>
    public bool TransportConnected => Volatile.Read(ref transportConnected) != 0;

    /// <summary>Create a channel; socket ownership begins on the dedicated worker thread.</summary>
    public NetMqRequestChannel(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "tcp" || uri.Port < 1)
            throw new ArgumentException("A tcp://host:port endpoint is required.", nameof(endpoint));
        Endpoint = endpoint;
        owner = new Thread(Run) { IsBackground = true, Name = "metalTools-NetMq-REQ" };
        owner.Start();
    }

    /// <summary>Queue one request with an overall deadline, including queue time; cancellation never replays the request.</summary>
    public Task<string> RequestAsync(string request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var work = new Work(request, timeout, cancellationToken);
        work.Registration = cancellationToken.Register(() => work.Completion.TrySetCanceled(cancellationToken));
        try
        {
            if (!queue.TryAdd(work)) throw new InvalidOperationException("The NetMQ request queue is full.");
        }
        catch
        {
            work.Registration.Dispose();
            throw;
        }
        return work.Completion.Task;
    }

    private void Run()
    {
        try
        {
            foreach (var work in queue.GetConsumingEnumerable(shutdown.Token))
            {
                bool sent = false;
                try
                {
                    Check(work);
                    EnsureSocket();
                    while (!socket!.TrySendFrame(TimeSpan.FromMilliseconds(10), work.Request)) Check(work);
                    sent = true;
                    string? reply;
                    while (!socket!.TryReceiveFrameString(TimeSpan.FromMilliseconds(10), out reply)) Check(work);
                    sent = false;
                    Check(work);
                    work.Completion.TrySetResult(reply!);
                }
                catch (OperationCanceledException)
                {
                    sent = true;
                    work.Completion.TrySetCanceled(work.Token.IsCancellationRequested ? work.Token : shutdown.Token);
                }
                catch (Exception ex) { sent = true; work.Completion.TrySetException(ex); }
                finally
                {
                    if (sent) CloseSocket(); // REQ must be recreated after an incomplete exchange.
                    work.Registration.Dispose();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            while (queue.TryTake(out var work)) { work.Registration.Dispose(); work.Completion.TrySetException(ex); }
        }
        finally
        {
            try { CloseSocket(); }
            catch (Exception ex) { stopped.TrySetException(ex); }
            finally
            {
                while (queue.TryTake(out var work)) { work.Registration.Dispose(); work.Completion.TrySetCanceled(shutdown.Token); }
                stopped.TrySetResult();
            }
        }
    }

    private void Check(Work work)
    {
        shutdown.Token.ThrowIfCancellationRequested();
        work.Token.ThrowIfCancellationRequested();
        if (Stopwatch.GetElapsedTime(work.Started) >= work.Timeout) throw new TimeoutException($"NetMQ request to {Endpoint} timed out.");
    }

    private void EnsureSocket()
    {
        if (socket is not null) return;
        socket = new RequestSocket();
        socket.Options.Linger = TimeSpan.Zero;
        socket.Options.SendHighWatermark = 100;
        socket.Options.ReceiveHighWatermark = 100;
        monitor = new NetMQMonitor(socket, $"inproc://metalTools-monitor-{Guid.NewGuid():N}", SocketEvents.Connected | SocketEvents.Disconnected);
        monitor.Timeout = TimeSpan.FromMilliseconds(10);
        monitor.Connected += (_, _) => Volatile.Write(ref transportConnected, 1);
        monitor.Disconnected += (_, _) => Volatile.Write(ref transportConnected, 0);
        monitorTask = monitor.StartAsync();
        socket.Connect(Endpoint);
    }

    private void CloseSocket()
    {
        try
        {
            if (monitor is not null)
            {
                try { monitor.Stop(); monitorTask?.GetAwaiter().GetResult(); }
                catch (TerminatingException) { /* A host ended the global context. */ }
                finally { monitor.Dispose(); monitor = null; monitorTask = null; }
            }
        }
        finally
        {
            socket?.Dispose();
            socket = null;
            Volatile.Write(ref transportConnected, 0);
        }
    }

    /// <summary>Cancel outstanding work and await owner-thread socket cleanup.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 0) { queue.CompleteAdding(); shutdown.Cancel(); }
        await stopped.Task.ConfigureAwait(false);
    }
    /// <summary>Cancel outstanding work and synchronously await owner-thread cleanup.</summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class Work(string request, TimeSpan timeout, CancellationToken token)
    {
        public string Request { get; } = request;
        public TimeSpan Timeout { get; } = timeout;
        public CancellationToken Token { get; } = token;
        public long Started { get; } = Stopwatch.GetTimestamp();
        public CancellationTokenRegistration Registration;
        public TaskCompletionSource<string> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

