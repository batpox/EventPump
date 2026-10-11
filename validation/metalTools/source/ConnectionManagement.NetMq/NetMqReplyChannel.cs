using NetMQ;
using NetMQ.Sockets;

namespace metalTools.ConnectionManagement.NetMq;

/// <summary>A string-frame REP channel used and disposed exclusively on the constructing host thread.</summary>
public sealed class NetMqReplyChannel : IDisposable
{
    private readonly ResponseSocket socket;
    private readonly int ownerThread = Environment.CurrentManagedThreadId;
    private bool pending;
    private bool disposed;
    /// <summary>The bound endpoint.</summary>
    public string Endpoint { get; }
    /// <summary>Bind a REP socket on the current thread without taking ownership of the global NetMQ context.</summary>
    public NetMqReplyChannel(string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        Endpoint = endpoint;
        socket = new ResponseSocket();
        socket.Options.Linger = TimeSpan.Zero;
        try { socket.Bind(endpoint); }
        catch { socket.Dispose(); throw; }
    }
    /// <summary>Poll without blocking. Every received request must have one reply before another receive.</summary>
    public bool TryReceive(out string? request)
    {
        CheckOwner();
        if (pending) throw new InvalidOperationException("Reply to the current request before receiving another.");
        pending = socket.TryReceiveFrameString(TimeSpan.Zero, out request);
        return pending;
    }
    /// <summary>Send the pending request's reply with a bounded wait, preserving REP state on failure.</summary>
    public void Reply(string response, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        CheckOwner();
        if (!pending) throw new InvalidOperationException("There is no pending request.");
        if (!socket.TrySendFrame(timeout ?? TimeSpan.FromMilliseconds(100), response))
            throw new TimeoutException("NetMQ reply send timed out.");
        pending = false;
    }
    private void CheckOwner()
    {
        if (Environment.CurrentManagedThreadId != ownerThread) throw new InvalidOperationException("The REP channel must be used on its owner thread.");
        ObjectDisposedException.ThrowIf(disposed, this);
    }
    /// <summary>Dispose on the owner thread; other NetMQ channels remain usable.</summary>
    public void Dispose()
    {
        if (disposed) return;
        CheckOwner();
        disposed = true;
        socket.Dispose();
    }
}

