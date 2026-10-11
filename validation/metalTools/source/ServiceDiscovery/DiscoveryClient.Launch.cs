using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace metalTools.ServiceDiscovery;

public sealed partial class DiscoveryClient
{
    private bool IsLocalOrigin => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
        IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);

    /// <summary>Reuses or launches a local discovery host and waits until it responds; remote origins are rejected.</summary>
    public Task EnsureRunningAsync(CancellationToken cancellationToken = default)
        => EnsureRunningAsync(new DiscoveryLaunchOptions(), cancellationToken);

    /// <summary>Ensures local discovery is ready using an installed executable or DLL and a bounded startup wait.</summary>
    public async Task EnsureRunningAsync(DiscoveryLaunchOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if (options.StartupTimeout <= TimeSpan.Zero || options.StartupTimeout.TotalMilliseconds > uint.MaxValue - 1)
            throw new ArgumentOutOfRangeException(nameof(options.StartupTimeout));
        IPAddress address;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) address = IPAddress.Loopback;
        else if (!IPAddress.TryParse(host, out address!) || !IPAddress.IsLoopback(address))
            throw new InvalidOperationException("Automatic launch requires localhost or a loopback IP address. Run remote discovery hosts through their service manager.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(options.StartupTimeout);
        try
        {
            if (await IsReadyAsync(deadline.Token)) return;
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "metalBlender", "Discovery");
            Directory.CreateDirectory(directory);
            // Never unlink this file: every caller must lock the same file, including after a crash.
            var lockPath = Path.Combine(directory, $"startup-{port}.lock");
            FileStream? startupLock = null;
            while (startupLock is null)
            {
                deadline.Token.ThrowIfCancellationRequested();
                try { startupLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { await Task.Delay(100, deadline.Token); }
            }
            using (startupLock)
            {
                if (await IsReadyAsync(deadline.Token)) return;
                var path = ResolveHost(options.HostPath);
                var tablePath = Path.GetFullPath(options.TablePath ?? Path.Combine(directory, $"services-{port}.json"));
                var info = new ProcessStartInfo
                {
                    FileName = path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? "dotnet" : path,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(path)!
                };
                if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) info.ArgumentList.Add(path);
                info.ArgumentList.Add("--Discovery:Address"); info.ArgumentList.Add(address.ToString());
                info.ArgumentList.Add("--Discovery:Port"); info.ArgumentList.Add(port.ToString());
                info.ArgumentList.Add("--Discovery:TablePath"); info.ArgumentList.Add(tablePath);
                deadline.Token.ThrowIfCancellationRequested();
                using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not launch DiscoveryHost.");
                while (true)
                {
                    if (await IsReadyAsync(deadline.Token)) return;
                    if (process.HasExited)
                        throw new InvalidOperationException($"DiscoveryHost exited before becoming ready (exit code {process.ExitCode}).");
                    await Task.Delay(100, deadline.Token);
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new TimeoutException($"Discovery on {host}:{port} did not become ready within {options.StartupTimeout}."); }
    }

    private async Task<bool> IsReadyAsync(CancellationToken token)
    {
        using var probe = CancellationTokenSource.CreateLinkedTokenSource(token);
        probe.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var response = await SendCoreAsync(new DiscoveryRequest { Operation = "QUERY" }, probe.Token).ConfigureAwait(false);
            if (response.Services is null) throw new InvalidDataException("The endpoint is not a discovery registry.");
            return true;
        }
        catch (SocketException) { return false; }
        catch (IOException error) when (error.InnerException is SocketException) { return false; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        // Protocol failures propagate: an unrelated listener must never count as discovery.
    }

    private static string ResolveHost(string? configuredPath)
    {
        if (configuredPath is not null)
        {
            var fullPath = Path.GetFullPath(configuredPath, AppContext.BaseDirectory);
            if (!File.Exists(fullPath)) throw new FileNotFoundException("DiscoveryHost is not installed at the configured path.", fullPath);
            return fullPath;
        }
        foreach (var directory in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "discovery") })
        foreach (var name in new[] { OperatingSystem.IsWindows() ? "DiscoveryHost.exe" : "DiscoveryHost", "DiscoveryHost.dll" })
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Install metalTools.DiscoveryHost in the application, deploy DiscoveryHost beside it, or set DiscoveryLaunchOptions.HostPath.");
    }
}

