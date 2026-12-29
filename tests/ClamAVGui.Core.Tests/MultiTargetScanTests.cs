using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Scanning;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class MultiTargetScanTests
{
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
