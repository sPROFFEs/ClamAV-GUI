using System.Diagnostics;
using System.Text;
using ClamAVGui.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClamAVGui.Core.Services;

public sealed class ManagedDaemonProcess : IManagedDaemonProcess
{
    private readonly Process _process;
    private readonly OwnedProcessLifetime _lifetime;
    private readonly ILogger _logger;
    private readonly object _gate = new();
    private bool _exited;

    public int ProcessId { get; }
    public Task<int> Completion { get; }
    internal string ExitDetails { get; private set; } = string.Empty;

    public ManagedDaemonProcess(Process process, ILogger? logger = null)
    {
        _process = process;
        try { _lifetime = OwnedProcessLifetime.Attach(process); }
        catch { process.Dispose(); throw; }
        _logger = logger ?? NullLogger.Instance;
        ProcessId = process.Id;
        Completion = ObserveAsync();
    }

    private async Task<int> ObserveAsync()
    {
        // Drain both streams for the lifetime of the daemon, independently of
        // the startup token. Keep only the tail for startup error messages.
        var stdout = _process.StartInfo.RedirectStandardOutput ? ReadTailAsync(_process.StandardOutput) : Task.FromResult("");
        var stderr = _process.StartInfo.RedirectStandardError ? ReadTailAsync(_process.StandardError) : Task.FromResult("");
        try
        {
            await _process.WaitForExitAsync().ConfigureAwait(false);
            var exitCode = _process.ExitCode;
            var output = await Task.WhenAll(stderr, stdout).ConfigureAwait(false);
            ExitDetails = output.FirstOrDefault(line => !string.IsNullOrWhiteSpace(line)) ?? string.Empty;
            _logger.LogInformation("Managed clamd process {Pid} exited with code {ExitCode}", ProcessId, exitCode);
            return exitCode;
        }
        finally
        {
            lock (_gate)
            {
                _exited = true;
                _process.Dispose();
                _lifetime.Dispose();
            }
        }
    }

    private static async Task<string> ReadTailAsync(StreamReader stream)
    {
        const int limit = 4096;
        var tail = new StringBuilder(limit);
        var buffer = new char[1024];
        int read;
        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            tail.Append(buffer, 0, read);
            if (tail.Length > limit) tail.Remove(0, tail.Length - limit);
        }
        return tail.ToString().Trim();
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_exited && !_process.HasExited)
            {
                // A socket can have changed owners since the last PING. Only
                // terminate the foreground process for which we hold a handle.
                try { _process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (_process.HasExited) { }
            }
        }
        await Completion.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
