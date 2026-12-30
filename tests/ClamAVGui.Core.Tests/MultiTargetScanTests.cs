using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Scanning;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class MultiTargetScanTests
{
    private sealed class ProgressCapture : IProgress<ScanProgress>
    {
        public System.Collections.Concurrent.ConcurrentQueue<ScanProgress> Updates { get; } = new();
        public void Report(ScanProgress value) => Updates.Enqueue(value);
    }

    [Fact]
    public async Task CountsDirectoryFilesBeforeScanning()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "one.txt"), "one");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "two.txt"), "two");
            var backend = new Mock<IScanBackend>();
            backend.SetupGet(b => b.Kind).Returns(ScanBackendKind.ClamScan);
            backend.Setup(b => b.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
            backend.Setup(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Clean, ExitCode = 0, Backend = ScanBackendKind.ClamScan,
                    Statistics = new ScanStatistics { ScannedFiles = "2" }
                });
            var capture = new ProgressCapture();
            await new ClamAvScanner([backend.Object]).ScanAsync(new ScanRequest
            {
                Targets = [new ScanTarget { Path = directory.FullName, Type = ScanTargetType.Directory }]
            }, capture);
            var updates = capture.Updates.Select(p => p.Target!).ToArray();
            Assert.Contains(updates, p => p.State == ScanTargetState.Counting);
            Assert.Contains(updates, p => p.State == ScanTargetState.Starting && p.TotalFiles == 2);
            Assert.Equal(ScanTargetState.Completed, updates.Last().State);
            Assert.Equal(2, updates.Last().ScannedFiles);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task ReportsPerTargetStatesAndCounts()
    {
        var backend = new Mock<IScanBackend>();
        backend.SetupGet(b => b.Kind).Returns(ScanBackendKind.ClamScan);
        backend.Setup(b => b.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        backend.Setup(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns((ScanRequest request, IProgress<ScanProgress>? progress, CancellationToken _) =>
            {
                progress?.Report(new ScanProgress { CurrentFile = "file", ScannedFiles = 1, StatusMessage = "Fixture FOUND" });
                return Task.FromResult(new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Infected, ExitCode = 1, Backend = ScanBackendKind.ClamScan,
                    Statistics = new ScanStatistics { ScannedFiles = "1" },
                    Detections = [new ThreatDetection { FilePath = "file", ThreatName = "Fixture" }]
                });
            });
        var capture = new ProgressCapture();
        await new ClamAvScanner([backend.Object]).ScanAsync(new ScanRequest
        {
            Targets = [new ScanTarget { Path = "one", Type = ScanTargetType.File },
                new ScanTarget { Path = "two", Type = ScanTargetType.File }]
        }, capture);

        foreach (var path in new[] { "one", "two" })
        {
            var updates = capture.Updates.Where(p => p.Target?.Path == path).Select(p => p.Target!).ToArray();
            Assert.Equal(ScanTargetState.Queued, updates.First().State);
            Assert.Contains(updates, p => p.State == ScanTargetState.Starting);
            Assert.Contains(updates, p => p.State == ScanTargetState.Scanning && p.InfectedFiles == 1);
            Assert.Equal(ScanTargetState.Completed, updates.Last().State);
            Assert.Equal(1, updates.Last().ScannedFiles);
            Assert.Equal(1, updates.Last().InfectedFiles);
        }
    }

    [Fact]
    public async Task RejectsMoreThanTenUserTargets()
    {
        var scanner = new ClamAvScanner([]);
        var targets = Enumerable.Range(0, ScanLimits.MaxOnDemandTargets + 1)
            .Select(i => new ScanTarget { Path = $"target-{i}", Type = ScanTargetType.File }).ToArray();
        await Assert.ThrowsAsync<ArgumentException>(() => scanner.ScanAsync(new ScanRequest { Targets = targets }));
    }

    [Fact]
    public async Task TargetsRunConcurrentlyAndFailuresAreReported()
    {
        var entered = 0;
        var bothStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new Mock<IScanBackend>();
        backend.SetupGet(b => b.Kind).Returns(ScanBackendKind.ClamScan);
        backend.Setup(b => b.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        backend.Setup(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(async (ScanRequest request, IProgress<ScanProgress>? progress, CancellationToken token) =>
            {
                if (Interlocked.Increment(ref entered) == 2) bothStarted.TrySetResult();
                await bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
                Assert.Single(request.Targets);
                if (request.Targets[0].Path == "unavailable") throw new IOException("Share unavailable");
                return new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Infected, ExitCode = 1, Backend = ScanBackendKind.ClamScan,
                    Detections = [new ThreatDetection { FilePath = "file", ThreatName = "Fixture" }],
                    Statistics = new ScanStatistics { ScannedFiles = "3" }
                };
            });
        var scanner = new ClamAvScanner([backend.Object]);
        var result = await scanner.ScanAsync(new ScanRequest
        {
            Targets = [new ScanTarget { Path = "local", Type = ScanTargetType.Directory },
                new ScanTarget { Path = "unavailable", Type = ScanTargetType.Directory }]
        });
        Assert.Equal(ScanVerdict.Infected, result.Verdict);
        Assert.Single(result.Detections);
        Assert.Contains(result.Errors, e => e.Contains("Share unavailable"));
        Assert.Equal("3", result.Statistics?.ScannedFiles);
    }

    [Fact]
    public async Task CancelledBatchReturnsCancelled()
    {
        var backend = new Mock<IScanBackend>();
        backend.SetupGet(b => b.Kind).Returns(ScanBackendKind.ClamScan);
        backend.Setup(b => b.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var scanner = new ClamAvScanner([backend.Object]);
        var result = await scanner.ScanAsync(new ScanRequest
        {
            Targets = [new ScanTarget { Path = "one", Type = ScanTargetType.Directory },
                new ScanTarget { Path = "two", Type = ScanTargetType.Directory }]
        }, cancellationToken: new CancellationToken(true));
        Assert.Equal(ScanVerdict.Cancelled, result.Verdict);
    }
}
