using metalTools.LoggerLite.Hosting;
using metalTools.ServiceDiscovery.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

try
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });
    var configPath = builder.Configuration["config"];
    if (configPath is not null)
    {
        builder.Configuration.AddJsonFile(Path.GetFullPath(configPath), optional: false, reloadOnChange: false);
        builder.Configuration.AddEnvironmentVariables().AddCommandLine(args);
    }
    builder.Services.AddWindowsService(options => options.ServiceName = "metalTools Discovery");
    builder.Services.AddSystemd();
    builder.Services.AddOptions<DiscoveryHostOptions>().Bind(builder.Configuration.GetSection("Discovery"));
    builder.Services.AddDiscoveryHost();
    builder.Services.AddOptions<LoggerLiteOptions>().Bind(builder.Configuration.GetSection("LoggerLite"));
    builder.Logging.AddLoggerLite();
    using var host = builder.Build();
    await host.RunAsync();
}
catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
{
    Console.Error.WriteLine(error);
    Environment.ExitCode = 1;
}

