# metalTools.LoggerLite

Buffered .NET 10 logging with a bounded channel, an in-memory recent activity
feed, and a JSON Lines archive. The logger favors application availability:
under overload or a failed sink, diagnostic entries may be lost. It is not an
audit log or a transactional journal.

```csharp
using metalTools.LoggerLite;

LogManager.Initialize(logDirectory: "logs", appName: "Example");
Log.It("Started", "startup");
var recent = await LogManager.Instance.GetMostRecentAsync(100);
LogManager.Shutdown();
```

Use the standard `Microsoft.Extensions.Logging.ILogger` abstraction for general
application logging. An `ILoggerProvider` adapter for this feed can be added
later so consumers need not couple to the static `Log` API.

