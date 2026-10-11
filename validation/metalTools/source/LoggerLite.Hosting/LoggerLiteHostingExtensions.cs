using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace metalTools.LoggerLite.Hosting;

/// <summary>Connects host logging and the activity feed to one host-owned LoggerLite instance.</summary>
public static class LoggerLiteHostingExtensions
{
    /// <summary>Adds a buffered LoggerLite provider and activity feed, flushing archives when the host is disposed.</summary>
    public static ILoggingBuilder AddLoggerLite(this ILoggingBuilder builder, Action<LoggerLiteOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.AddOptions<LoggerLiteOptions>();
        if (configure is not null) builder.Services.Configure(configure);
        builder.Services.TryAddSingleton<LoggerLiteRuntime>();
        builder.Services.TryAddSingleton<ILoggerLite>(services => services.GetRequiredService<LoggerLiteRuntime>());
        builder.Services.TryAddSingleton<ILogActivityFeed>(services => services.GetRequiredService<LoggerLiteRuntime>());
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, LoggerLiteProvider>());
        return builder;
    }
}

