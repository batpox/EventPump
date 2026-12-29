using System.Diagnostics;
using System.Text.Json;
using NetMQ;
using NetMQ.Sockets;

namespace EventPumpCore;

/// <summary>Chooses the acknowledgment and persistence contract for a global publication.</summary>
public enum DeliveryProfile
{
    /// <summary>Send one event and wait for its disk flush using the original protocol.</summary>
    Durable,
    /// <summary>Share one disk flush among adjacent queued events before acknowledging the group.</summary>
    Buffered,
    /// <summary>Request transient broadcast without journal persistence on an explicitly enabled server.</summary>
    Streaming
}

/// <summary>One thread owns the REQ socket from creation through disposal.</summary>
internal sealed class PublicationQueue : IDisposable
{
    internal const int MaxBatch = 256;
    internal const string BufferedPrefix = "EPB1\n";
    internal const string StreamingPrefix = "EPS1\n";

    private sealed class Work(EventMessage message, DeliveryProfile profile, string? key)
    {
        internal readonly EventMessage Message = message;
        internal readonly DeliveryProfile Profile = profile;
        internal readonly string? Key = key;
        internal readonly long Started = Stopwatch.GetTimestamp();
        internal readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly LinkedList<Work> pending = new();
    private readonly Dictionary<(string, string), LinkedListNode<Work>> latest = new();
    private readonly Func<string> resolve;
    private readonly int capacity, batchSize;
    private readonly TimeSpan timeout;
    private Thread? owner;
    private bool closed;

    internal PublicationQueue(EventPumpOptions options, Func<string> resolve)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.PublishCapacity);
        if (options.BatchSize is < 1 or > MaxBatch)
            throw new ArgumentOutOfRangeException(nameof(options.BatchSize));
        if (options.PublishTimeout < TimeSpan.FromMilliseconds(1) || options.PublishTimeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(options.PublishTimeout));
        capacity = options.PublishCapacity;
        batchSize = options.BatchSize;
        timeout = options.PublishTimeout;
        this.resolve = resolve;
    }

    internal Task Send(EventMessage message, DeliveryProfile profile, string? key)
    {
        if (!Enum.IsDefined(profile)) throw new ArgumentOutOfRangeException(nameof(profile));
        if (key != null && (profile != DeliveryProfile.Streaming || string.IsNullOrWhiteSpace(key)))
            throw new ArgumentException("A nonempty coalescing key requires Streaming.", nameof(key));
        var item = new Work(message, profile, key);
        lock (pending)
        {
            ObjectDisposedException.ThrowIf(closed, this);
            if (owner == null)
            {
                owner = new Thread(Run) { IsBackground = true, Name = "EventPump publisher" };
                owner.Start();
            }
            if (key != null && latest.Remove((message.Name, key), out var older))
            {
                pending.Remove(older);
                older.Value.Completion.TrySetCanceled();
            }
            if (pending.Count >= capacity)
                throw new InvalidOperationException("Publish queue full. Event was not sent.");
            var node = pending.AddLast(item);
            if (key != null) latest.Add((message.Name, key), node);
            Monitor.Pulse(pending);
        }
        return item.Completion.Task;
    }

    private bool Take(List<Work> batch)
    {
        lock (pending)
        {
            while (pending.Count == 0 && !closed) Monitor.Wait(pending);
            if (closed) return false;
            var profile = pending.First!.Value.Profile;
            int limit = profile == DeliveryProfile.Durable ? 1 : batchSize;
            while (batch.Count < limit && pending.First is { } first && first.Value.Profile == profile)
            {
                var item = first.Value;
                pending.RemoveFirst();
                if (item.Key != null) latest.Remove((item.Message.Name, item.Key));
                batch.Add(item);
            }
            return true;
        }
    }

    private void Run()
    {
        RequestSocket? socket = null;
        string? endpoint = null;
        var batch = new List<Work>(batchSize);
        try
        {
            while (Take(batch))
            {
                try
                {
                    var first = batch[0];
                    string destination = resolve();
                    if (socket == null || endpoint != destination)
                    {
                        socket?.Dispose();
                        socket = new RequestSocket();
                        socket.Options.Linger = TimeSpan.Zero;
                        socket.Connect(destination);
                        endpoint = destination;
                    }
                    string frame = first.Profile == DeliveryProfile.Durable
                        ? JsonSerializer.Serialize(first.Message)
                        : (first.Profile == DeliveryProfile.Buffered ? BufferedPrefix : StreamingPrefix)
                            + string.Join('\n', batch.Select(w => JsonSerializer.Serialize(w.Message)));
                    var remaining = timeout - Stopwatch.GetElapsedTime(first.Started);
                    if (remaining <= TimeSpan.Zero || !socket.TrySendFrame(remaining, frame))
                        throw new TimeoutException("Publish deadline expired before send.");
                    remaining = timeout - Stopwatch.GetElapsedTime(first.Started);
                    if (remaining <= TimeSpan.Zero || !socket.TryReceiveFrameString(remaining, out var reply))
                        throw new TimeoutException("GlobalPump did not acknowledge publication. Outcome unknown. Do not replay automatically.");
                    if (reply != first.Message.Id.ToString("D"))
                        throw new InvalidOperationException($"GlobalPump rejected publication or returned an unexpected acknowledgment: {reply}");
                    foreach (var item in batch) item.Completion.TrySetResult();
                }
                catch (Exception error) when (ExceptionPolicy.IsRecoverable(error))
                {
                    // Never reuse a REQ socket after an incomplete exchange or replay an uncertain send.
                    socket?.Dispose();
                    socket = null;
                    foreach (var item in batch) item.Completion.TrySetException(error);
                }
                batch.Clear();
            }
        }
        finally { socket?.Dispose(); }
    }

    public void Dispose()
    {
        lock (pending)
        {
            closed = true;
            foreach (var item in pending)
                item.Completion.TrySetException(new ObjectDisposedException(nameof(GlobalPumpClient)));
            pending.Clear();
            latest.Clear();
            Monitor.PulseAll(pending);
        }
        owner?.Join();
    }
}
