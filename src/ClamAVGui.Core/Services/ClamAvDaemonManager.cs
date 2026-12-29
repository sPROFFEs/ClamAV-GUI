using System.Diagnostics;
using ClamAVGui.Core.Exceptions;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClamAVGui.Core.Services;

public sealed class ClamAvDaemonManager : IClamAvDaemon
{
    private readonly IClamdProtocol _protocol;
    private readonly Func<Task<ClamAvInstallation?>> _installationProvider;
    private readonly Func<Task<ClamdEndpoint>> _endpointResolver;
    private readonly ILogger<ClamAvDaemonManager> _logger;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);

    private ManagedDaemonProcess? _managedProcess;
    private ClamAvDaemonInstance? _currentInstance;

    public ClamAvDaemonInstance? CurrentInstance
    {
        get
        {
            lock (_lock)
            {
                return _managedProcess is { Completion.IsCompleted: false } ? _currentInstance : null;
            }
        }
    }

    public ClamAvDaemonManager(
        IClamdProtocol protocol,
        Func<Task<ClamAvInstallation?>> installationProvider,
        Func<Task<ClamdEndpoint>> endpointResolver,
        ILogger<ClamAvDaemonManager>? logger = null)
    {
        _protocol = protocol;
        _installationProvider = installationProvider;
        _endpointResolver = endpointResolver;
        _logger = logger ?? NullLogger<ClamAvDaemonManager>.Instance;
    }

    public async Task<ClamdHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        var owned = CurrentInstance;
        var isOwned = owned != null;
        try
        {
            var endpoint = owned?.Endpoint ?? await _endpointResolver();
            var ping = await _protocol.PingAsync(endpoint, TimeSpan.FromSeconds(2), cancellationToken);
            var isPong = IsPong(ping);

            if (isPong)
            {
                string? version = null;
                string? stats = null;
                try
                {
                    version = await _protocol.GetVersionAsync(endpoint, TimeSpan.FromSeconds(2), cancellationToken);
                    stats = await _protocol.GetStatsAsync(endpoint, TimeSpan.FromSeconds(2), cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Failed to retrieve daemon version or stats");
                }

                return new ClamdHealth
                {
                    ProcessExists = true,
                    EndpointReachable = true,
                    ProtocolHealthy = true,
                    DatabaseLoaded = !string.IsNullOrWhiteSpace(version),
                    OwnedByApplication = isOwned,
                    Version = version,
                    Stats = stats,
                    Error = null
                };
            }

            return new ClamdHealth
            {
                ProcessExists = isOwned,
                EndpointReachable = true,
                ProtocolHealthy = false,
                DatabaseLoaded = false,
                OwnedByApplication = isOwned,
                Error = $"Unexpected response: {ping}"
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ClamdHealth
            {
                ProcessExists = isOwned,
                EndpointReachable = false,
                ProtocolHealthy = false,
                DatabaseLoaded = false,
                OwnedByApplication = isOwned,
                Error = ex.Message
            };
        }
    }

    public async Task<IManagedDaemonProcess> StartManagedAsync(
        string configPath,
        ClamdEndpoint endpoint,
        CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (CurrentInstance != null)
                throw new InvalidOperationException("A daemon started by this app is already running.");
            if (!File.Exists(configPath))
                throw new FileNotFoundException("The managed clamd configuration is missing.", configPath);

            var installation = await _installationProvider();
            if (installation?.ClamdPath == null || !File.Exists(installation.ClamdPath))
                throw new ClamAvException(ClamAvErrorCode.ClamAvNotFound, "clamd executable was not found on this system.");

            if (await RespondsAsync(endpoint, cancellationToken))
                throw new InvalidOperationException($"Another daemon already responds at {endpoint}.");

            cancellationToken.ThrowIfCancellationRequested();
            var process = Process.Start(new ProcessStartInfo
            {
                FileName = installation.ClamdPath,
                WorkingDirectory = installation.RootDirectory ?? string.Empty,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "--config-file", configPath, "--foreground" }
            }) ?? throw new ClamAvException(ClamAvErrorCode.ClamAvExecutionFailed, "Failed to launch clamd.");

            var managed = new ManagedDaemonProcess(process, _logger);
            lock (_lock)
            {
                _managedProcess = managed;
                _currentInstance = new ClamAvDaemonInstance
                {
                    Ownership = DaemonOwnership.ManagedByApplication,
                    ProcessId = managed.ProcessId, Endpoint = endpoint, ConfigPath = configPath
                };
            }

            try
            {
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.Elapsed < TimeSpan.FromSeconds(60))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (managed.Completion.IsCompleted)
                    {
                        var exitCode = await managed.Completion;
                        throw new ClamAvException(ClamAvErrorCode.DaemonUnavailable,
                            $"clamd exited with code {exitCode}. {managed.ExitDetails}".Trim());
                    }
                    if (await RespondsAsync(endpoint, cancellationToken) && !managed.Completion.IsCompleted)
                        return managed;

                    await Task.WhenAny(managed.Completion, Task.Delay(300, cancellationToken));
                }
                throw new ClamAvException(ClamAvErrorCode.DaemonUnavailable, "Timed out waiting for clamd to respond.");
            }
            catch
            {
                // A cancelled startup still owns the child. Never pass the
                // cancelled token to cleanup.
                await managed.DisposeAsync();
                throw;
            }
        }
        finally { _lifecycle.Release(); }
    }

    private static bool IsPong(string? response) =>
        string.Equals(response?.Trim(), "PONG", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> RespondsAsync(ClamdEndpoint endpoint, CancellationToken token)
    {
        try { return IsPong(await _protocol.PingAsync(endpoint, TimeSpan.FromMilliseconds(500), token)); }
        catch (ClamAvException ex) when (!token.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Daemon endpoint is not ready");
            return false;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (_managedProcess == null) return;
            await _managedProcess.StopAsync(cancellationToken);
            lock (_lock)
            {
                _managedProcess = null;
                _currentInstance = null;
            }
        }
        finally { _lifecycle.Release(); }
    }

    public async Task<string> ReloadDatabaseAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = CurrentInstance?.Endpoint ?? await _endpointResolver();
        return await _protocol.ReloadAsync(endpoint, TimeSpan.FromSeconds(5), cancellationToken);
    }
}
