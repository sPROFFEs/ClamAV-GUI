using System.Collections.Concurrent;
using ClamAVGui.Platform.Services;
using Xunit;

namespace ClamAVGui.Platform.Tests;

public sealed class FileSystemMonitorTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task CoalescesWritesAndRespectsFiltersAndExclusions()
    {
        var ignored = _root.CreateSubdirectory("ignored");
        var path = Path.Combine(_root.FullName, "watched.TXT");
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scanned = new ConcurrentQueue<string>();
        await using var monitor = new FileSystemMonitor();
        monitor.ScanBatchAsync = (files, _) =>
        {
            foreach (var file in files) scanned.Enqueue(file);
            first.TrySetResult();
            return Task.CompletedTask;
        };
        await monitor.StartAsync([_root.FullName], [".txt"], [ignored.FullName]);
        Assert.True(monitor.IsMonitoring);
        await File.WriteAllTextAsync(Path.Combine(ignored.FullName, "ignore.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "other.log"), "b");
        for (var i = 0; i < 10; i++) await File.AppendAllTextAsync(path, "c");
        await first.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(900);
        await monitor.StopAsync();
        Assert.False(monitor.IsMonitoring);
        Assert.Equal(path, Assert.Single(scanned));
    }

    [Fact]
    public async Task StopCancelsActiveWorkAndDiscardsPendingPaths()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        int calls = 0;
        await using var monitor = new FileSystemMonitor();
        monitor.ScanBatchAsync = async (_, token) =>
        {
            calls++;
            started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { stopped = true; }
        };
        await monitor.StartAsync([_root.FullName], [], []);
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "first"), "a");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "second"), "b");
        await monitor.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(stopped);
        Assert.Equal(1, calls);
    }
}
