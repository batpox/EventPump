using System.Text;
using Microsoft.Extensions.Logging;

namespace metalTools.LoggerLite.Hosting;

/// <summary>Forwards standard logging categories, severity, events, scopes, and exceptions to LoggerLite.</summary>
[ProviderAlias("LoggerLite")]
public sealed class LoggerLiteProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ILoggerLite destination;
    private IExternalScopeProvider scopes = new LoggerExternalScopeProvider();
    private int disposed;

    /// <summary>Creates a provider that uses but does not own the supplied LoggerLite destination.</summary>
    public LoggerLiteProvider(ILoggerLite destination) =>
        this.destination = destination ?? throw new ArgumentNullException(nameof(destination));

    /// <summary>Creates a logger for the supplied standard logging category.</summary>
    public ILogger CreateLogger(string categoryName) => new ForwardingLogger(this, categoryName);
    /// <summary>Uses the scope provider shared by the logging factory.</summary>
    public void SetScopeProvider(IExternalScopeProvider scopeProvider) =>
        scopes = scopeProvider ?? throw new ArgumentNullException(nameof(scopeProvider));
    /// <summary>Disables this provider without disposing its externally owned destination.</summary>
    public void Dispose() => Interlocked.Exchange(ref disposed, 1);

    private sealed class ForwardingLogger(LoggerLiteProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => owner.scopes.Push(state);
        public bool IsEnabled(LogLevel level) => level != LogLevel.None && Volatile.Read(ref owner.disposed) == 0;
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(level)) return;
            ArgumentNullException.ThrowIfNull(formatter);
            var text = new StringBuilder().Append('[').Append(level).Append("] ")
                .Append('[').Append(eventId.Id).Append(':').Append(eventId.Name).Append("] ")
                .Append(formatter(state, exception));
            owner.scopes.ForEachScope((scope, buffer) => buffer.Append(" | scope: ").Append(scope), text);
            if (exception is not null) text.AppendLine().Append(exception.ToString());
            owner.destination.Log(text.ToString(), category);
        }
    }
}

