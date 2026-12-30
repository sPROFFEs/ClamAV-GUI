using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Scanning;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class MonitoringBatchTests
{
    [Fact]
    public async Task MonitoringFilesUseOneBackendInvocation()
    {
        var targets = Enumerable.Range(0, 64)
            .Select(i => new ScanTarget { Path = $"file-{i}", Type = ScanTargetType.File }).ToArray();
        var backend = new Mock<IScanBackend>();
        backend.SetupGet(b => b.Kind).Returns(ScanBackendKind.ClamScan);
        backend.Setup(b => b.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        backend.Setup(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns((ScanRequest request, IProgress<ScanProgress>? _, CancellationToken _) =>
            {
                Assert.Equal(targets, request.Targets);
                return Task.FromResult(new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Clean, ExitCode = 0, Backend = ScanBackendKind.ClamScan,
                    Statistics = new ScanStatistics { ScannedFiles = "64" }
                });
            });
        var result = await new ClamAvScanner([backend.Object]).ScanAsync(new ScanRequest
        {
            Origin = ScanOrigin.Monitoring, Targets = targets
        });
        Assert.Equal("64", result.Statistics?.ScannedFiles);
        backend.Verify(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ManualTargetsStillRunSeparately()
    {
        var backend = new Mock<IScanBackend>();
        backend.SetupGet(b => b.Kind).Returns(ScanBackendKind.ClamScan);
        backend.Setup(b => b.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        backend.Setup(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns((ScanRequest request, IProgress<ScanProgress>? _, CancellationToken _) =>
            {
                Assert.Single(request.Targets);
                return Task.FromResult(new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Clean, ExitCode = 0, Backend = ScanBackendKind.ClamScan
                });
            });
        await new ClamAvScanner([backend.Object]).ScanAsync(new ScanRequest
        {
            Origin = ScanOrigin.OnDemand,
            Targets = [new ScanTarget { Path = "one", Type = ScanTargetType.File },
                new ScanTarget { Path = "two", Type = ScanTargetType.File }]
        });
        backend.Verify(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(),
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }
}