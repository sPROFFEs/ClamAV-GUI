using System.IO.Enumeration;
using ClamAVGui.Platform.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClamAVGui.Platform.Services;

public sealed class FileSystemMonitor : IFileSystemMonitor
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly ILogger<FileSystemMonitor> _logger;
    private CancellationTokenSource? _session;
    private Task _worker = Task.CompletedTask;

    public bool IsMonitoring => _session != null;
    public Func<IReadOnlyList<string>, CancellationToken, Task>? ScanBatchAsync { get; set; }
    public event Action<string>? LogMessage;

    public FileSystemMonitor(ILogger<FileSystemMonitor>? logger = null)
    {
        _logger = logger ?? NullLogger<FileSystemMonitor>.Instance;
    }

    public async Task StartAsync(IEnumerable<string> paths, IEnumerable<string> filters, IEnumerable<string> exclusions,
        CancellationToken cancellationToken = default)
    {
        var roots = paths.Distinct(Paths).ToArray();
        var patterns = filters.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => f.Trim())
            .Select(f => f.StartsWith('.') ? "*" + f : f).ToArray();
        var ignored = exclusions.Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => Path.TrimEndingDirectorySeparator(Path.GetFullPath(e))).ToArray();
        var pending = new Dictionary<string, long>(Paths);

        void Schedule(object sender, FileSystemEventArgs e)
        {
            var path = e.FullPath;
            if (ignored.Any(root => Paths.Equals(path, root) ||
                path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))) return;
            if (patterns.Length > 0 && !patterns.Any(p =>
                FileSystemName.MatchesSimpleExpression(p, Path.GetFileName(path), ignoreCase: true))) return;
            lock (pending) pending[path] = Environment.TickCount64 + 600;
        }

        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            await StopInternalAsync();
            foreach (var path in roots)
            {
                FileSystemWatcher? watcher = null;
                try
                {
                    watcher = new FileSystemWatcher(path)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                        InternalBufferSize = 32768
                    };
                    watcher.Created += Schedule;
                    watcher.Changed += Schedule;
                    watcher.Renamed += Schedule;
                    watcher.Error += (_, e) => LogMessage?.Invoke($"Watcher error on {path}. Run a manual scan. {e.GetException().Message}");
                    watcher.EnableRaisingEvents = true;
                    _watchers.Add(watcher);
                    LogMessage?.Invoke($"Monitoring started for {path}");
                }
                catch (Exception ex)
                {
                    watcher?.Dispose();
                    LogMessage?.Invoke($"Cannot monitor {path}. {ex.Message}");
                    _logger.LogError(ex, "Failed to start watcher on {Path}", path);
                }
            }

            if (_watchers.Count == 0) return;
            _session = new CancellationTokenSource();
            _worker = ProcessAsync(pending, _session.Token);
        }
        finally { _lifecycle.Release(); }
    }

    // One consumer per session. A second write postpones a pending file, and a
    // write during a scan queues a new check without racing the prior callback.
    private async Task ProcessAsync(Dictionary<string, long> pending, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (token.IsCancellationRequested) return;
                var files = new List<string>();
                var now = Environment.TickCount64;
                var length = 0;
                lock (pending)
                {
                    foreach (var (path, due) in pending)
                    {
                        if (due > now) continue;
                        // Leave space for switches and quoting on Windows.
                        if (files.Count > 0 && length + path.Length > 24000) break;
                        files.Add(path);
                        length += path.Length + 3;
                        if (files.Count == 64) break;
                    }
                    foreach (var path in files) pending.Remove(path);
                }

                files.RemoveAll(path => !File.Exists(path));
                if (files.Count == 0 || ScanBatchAsync is not { } scan) continue;
                try
                {
                    token.ThrowIfCancellationRequested();
                    await scan(files, token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) return;
                    LogMessage?.Invoke($"Monitoring scan failed. {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try { await StopInternalAsync(); }
        finally { _lifecycle.Release(); }
    }

    private async Task StopInternalAsync()
    {
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
        if (_session == null) return;
        _session.Cancel();
        try { await _worker; }
        finally
        {
            _session.Dispose();
            _session = null;
        }
        LogMessage?.Invoke("Monitoring stopped.");
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}
