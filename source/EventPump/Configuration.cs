using System.Text.Json;

namespace metalBlender.EventPumpCore;

public sealed class EventPumpBuilder
{
    internal string Domain { get; private set; } = "default";
    internal string PumpName { get; private set; } = Environment.ProcessId.ToString();
    internal EventScope DefaultEventScope { get; private set; } = EventScope.Process;
    internal JsonSerializerOptions JsonOptions { get; private set; } = CreateJsonOptions();
    internal List<RouteDefinition> Routes { get; } = [];
    internal List<BridgeDefinition> Bridges { get; } = [];
    internal DiagnosticOptions DiagnosticOptions { get; } = new();

    public EventPumpBuilder Identity(string domain, string pumpName)
    {
        Domain = NormalizeName(domain, nameof(domain));
        PumpName = NormalizeName(pumpName, nameof(pumpName));
        return this;
    }

    public EventPumpBuilder DefaultScope(EventScope scope)
    {
        DefaultEventScope = scope;
        return this;
    }

    public EventPumpBuilder Route(string topicPattern, EventScope scope)
    {
        Routes.Add(new RouteDefinition(TopicPattern.Compile(topicPattern), scope));
        return this;
    }

    public EventPumpBuilder ConfigureJson(Action<JsonSerializerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(JsonOptions);
        return this;
    }

    public EventPumpBuilder Bridge(string name, Action<EventBridgeBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var bridge = new EventBridgeBuilder(NormalizeName(name, nameof(name)));
        configure(bridge);
        Bridges.Add(bridge.Build());
        return this;
    }

    public EventPumpBuilder Diagnostics(Action<DiagnosticOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(DiagnosticOptions);
        return this;
    }

    private static string NormalizeName(string name, string argumentName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name, argumentName);
        return name.Trim().ToLowerInvariant();
    }

    private static JsonSerializerOptions CreateJsonOptions() => new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };
}

public sealed class EventBridgeBuilder
{
    private IEventTransport? transport;
    private readonly List<TopicPattern> exports = [];
    private readonly List<TopicPattern> exportExclusions = [];
    private readonly List<TopicPattern> imports = [];

    internal string Name { get; }

    internal EventBridgeBuilder(string name) => Name = name;

    public EventBridgeBuilder Use(IEventTransport eventTransport)
    {
        transport = eventTransport ?? throw new ArgumentNullException(nameof(eventTransport));
        return this;
    }

    public EventBridgeBuilder Export(params string[] patterns)
    {
        exports.AddRange(patterns.Select(TopicPattern.Compile));
        return this;
    }

    public EventBridgeBuilder Exclude(params string[] patterns)
    {
        exportExclusions.AddRange(patterns.Select(TopicPattern.Compile));
        return this;
    }

    public EventBridgeBuilder Import(params string[] patterns)
    {
        imports.AddRange(patterns.Select(TopicPattern.Compile));
        return this;
    }

    internal BridgeDefinition Build()
    {
        if (transport is null)
            throw new InvalidOperationException($"Bridge '{Name}' has no transport.");
        return new BridgeDefinition(Name, transport, exports, exportExclusions, imports);
    }
}

public sealed class DiagnosticOptions
{
    public bool ReportUnmatchedPublications { get; private set; }
    public bool ReportNeverMatchedSubscriptions { get; private set; }
    public int RecentEventCapacity { get; private set; } = 1_000;
    public int DuplicateCacheCapacity { get; private set; } = 20_000;

    public DiagnosticOptions WarnOnUnmatchedPublications(bool enabled = true)
    {
        ReportUnmatchedPublications = enabled;
        return this;
    }

    public DiagnosticOptions WarnOnNeverMatchedSubscriptions(bool enabled = true)
    {
        ReportNeverMatchedSubscriptions = enabled;
        return this;
    }

    public DiagnosticOptions RetainRecentEvents(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        RecentEventCapacity = capacity;
        return this;
    }

    public DiagnosticOptions DuplicateCache(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        DuplicateCacheCapacity = capacity;
        return this;
    }
}

internal sealed record RouteDefinition(TopicPattern Pattern, EventScope Scope);

internal sealed record BridgeDefinition(
    string Name,
    IEventTransport Transport,
    IReadOnlyList<TopicPattern> Exports,
    IReadOnlyList<TopicPattern> ExportExclusions,
    IReadOnlyList<TopicPattern> Imports)
{
    public bool CanExport(string topic) =>
        Exports.Any(x => x.IsMatchNormalized(topic)) &&
        !ExportExclusions.Any(x => x.IsMatchNormalized(topic));

    public bool CanImport(string topic) => Imports.Any(x => x.IsMatchNormalized(topic));
}
