using ClamAVGui.Core.History;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Quarantine;
using ClamAVGui.Core.Scanning;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class ScanReportingTests
{
    [Fact]
    public async Task AutomaticQuarantineAppearsInVaultAndDetectionReport()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var original = Path.Combine(directory.FullName, "scan-fixture.txt");
            await File.WriteAllTextAsync(original, "harmless scan fixture");
            var vault = new QuarantineService(Path.Combine(directory.FullName, "vault"));
            var history = new HistoryService(directory.FullName);
            var backend = new Mock<IScanBackend>();
            backend.SetupGet(value => value.Kind).Returns(ScanBackendKind.ClamScan);
            backend.Setup(value => value.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
            backend.Setup(value => value.ScanAsync(It.Is<ScanRequest>(request => !request.MoveToQuarantine),
                    It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Infected, Backend = ScanBackendKind.ClamScan, ExitCode = 1,
                    Detections = [new ThreatDetection { FilePath = original, ThreatName = "Fixture" }]
                });
            var sink = new Mock<IThreatEventSink>();
            sink.Setup(value => value.WriteAsync(It.IsAny<ScanReport>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            var coordinator = new ScanCoordinator(new ClamAvScanner([backend.Object], vault),
                history: history, eventSink: sink.Object);
            var result = await coordinator.QueueAsync(new ScanRequest
            {
                Origin = ScanOrigin.Scheduled,
                MoveToQuarantine = true,
                Targets = [new ScanTarget { Path = original, Type = ScanTargetType.File }]
            });

            Assert.Equal(ScanVerdict.Infected, result.Verdict);
            Assert.Empty(result.Errors);
            Assert.False(File.Exists(original));
            var entry = Assert.Single(await vault.LoadItemsAsync());
            Assert.True(File.Exists(entry.QuarantinePath));
            var report = Assert.IsType<ScanReport>(Assert.Single(await history.LoadHistoryAsync()).Report);
            Assert.Equal(ScanOrigin.Scheduled, report.Origin);
            Assert.Equal(entry.ThreatName, Assert.Single(report.Detections).ThreatName);
            Assert.True(report.Detections[0].Quarantined);
            sink.Verify(value => value.WriteAsync(It.Is<ScanReport>(value => value.Verdict == ScanVerdict.Infected),
                It.IsAny<CancellationToken>()), Times.Once);

            await vault.PruneBeforeAsync(entry.QuarantinedAt);
            Assert.Single(await vault.LoadItemsAsync()); // age boundary is strict
            await vault.PruneBeforeAsync(entry.QuarantinedAt.AddSeconds(1));
            Assert.Empty(await vault.LoadItemsAsync());
            Assert.False(File.Exists(entry.QuarantinePath));
            Assert.Single(await history.LoadHistoryAsync());
            await history.PruneBeforeAsync(report.FinishedAt.UtcDateTime.AddSeconds(1));
            Assert.Empty(await history.LoadHistoryAsync());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
