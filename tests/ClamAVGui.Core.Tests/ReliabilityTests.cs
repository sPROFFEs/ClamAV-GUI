using System.Text.Json;
using ClamAVGui.Core.History;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Parsing;
using ClamAVGui.Core.Quarantine;
using ClamAVGui.Core.Scanning;
using ClamAVGui.Core.Services;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public sealed class ReliabilityTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task IndependentHistoryWritersDoNotLoseReports()
    {
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            new HistoryService(_root.FullName).LogEventAsync("Scan", i.ToString())));
        var events = await new HistoryService(_root.FullName).LoadHistoryAsync();
        Assert.Equal(12, events.Select(e => e.Details).Distinct().Count());
    }

    [Fact]
    public async Task InterruptedHistoryWriteLeavesExistingFileAlone()
    {
        var path = Path.Combine(_root.FullName, "history.json");
        await File.WriteAllTextAsync(path, "[{");
        var history = new HistoryService(_root.FullName);
        await Assert.ThrowsAsync<InvalidDataException>(() => history.LogEventAsync("Scan", "Example"));
        Assert.Equal("[{", await File.ReadAllTextAsync(path));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => history.LoadHistoryAsync(new CancellationToken(true)));
    }

    [Fact]
    public async Task InvalidIndexDoesNotOrphanOriginal()
    {
        var source = Path.Combine(_root.FullName, "sample.txt");
        await File.WriteAllTextAsync(source, "original");
        var index = Path.Combine(_root.FullName, "quarantine.json");
        await File.WriteAllTextAsync(index, "invalid");
        var vault = new QuarantineService(_root.FullName);
        await Assert.ThrowsAsync<InvalidDataException>(() => vault.QuarantineFileAsync(source, "Test"));
        Assert.Equal("original", await File.ReadAllTextAsync(source));
        Assert.Equal("invalid", await File.ReadAllTextAsync(index));
        Assert.Empty(_root.GetFiles("*.quarantine"));
    }

    [Fact]
    public async Task VaultOnlyManagesItsOwnFiles()
    {
        var source = Path.Combine(_root.FullName, "fixture");
        await File.WriteAllTextAsync(source, "original");
        var vault = new QuarantineService(_root.FullName);
        var item = await vault.QuarantineFileAsync(source, "Test");
        await Assert.ThrowsAsync<IOException>(() => vault.QuarantineFileAsync(item.QuarantinePath, "Test"));
        await File.WriteAllTextAsync(source, "new file");
        await File.WriteAllTextAsync(Path.Combine(_root.FullName, "quarantine.json"),
            JsonSerializer.Serialize(new[] { item with { QuarantinePath = source } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => vault.DeleteItemAsync(item.Id));
        await Assert.ThrowsAsync<InvalidDataException>(() => vault.RestoreItemAsync(item.Id));
        Assert.Equal("new file", await File.ReadAllTextAsync(source));
        Assert.Equal("original", await File.ReadAllTextAsync(item.QuarantinePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ProcessScansStreamCleanPathsAndKeepFindingsOnCancellation(bool cancelled)
    {
        var runner = new Mock<IProcessRunner>();
        var path = Path.Combine(_root.FullName, "SCAN SUMMARY.txt");
        var clean = Path.Combine(_root.FullName, "clean file.txt");
        runner.Setup(r => r.RunAsync(It.IsAny<ProcessRequest>(), It.IsAny<Action<string>>(),
                It.IsAny<Action<string>?>(), It.IsAny<CancellationToken>()))
            .Returns((ProcessRequest req, Action<string> onLine, Action<string>? _, CancellationToken _) =>
            {
                Assert.Equal(path, req.Arguments[^1]);
                string[] lines = [$"{clean}: OK", $"{path}: Test FOUND"];
                foreach (var line in lines) onLine(line);
                var captured = string.Join("\n", lines.Where(req.CaptureOutputLine!));
                return Task.FromResult(new ProcessResult
                {
                    WasCancelled = cancelled,
                    ExitCode = cancelled ? -1 : 1,
                    StandardError = "",
                    StandardOutput = captured + (cancelled ? "" : "\n--- SCAN SUMMARY ---\nScanned files: 2")
                });
            });
        var backend = new ClamScanBackend(runner.Object, new ClamAvOutputParser(), () =>
            Task.FromResult<ClamAvInstallation?>(new ClamAvInstallation
            {
                ClamScanPath = Environment.ProcessPath!, Source = ClamAvInstallationSource.System, Version = "test"
            }));
        var result = await backend.ScanAsync(new ScanRequest
        {
            Targets = [new ScanTarget { Path = clean, Type = ScanTargetType.File },
                new ScanTarget { Path = path, Type = ScanTargetType.File }]
        });
        Assert.Equal(cancelled ? ScanVerdict.Cancelled : ScanVerdict.Infected, result.Verdict);
        Assert.Equal(path, Assert.Single(result.Detections).FilePath);
        Assert.DoesNotContain(clean, result.RawOutput);
        Assert.Equal("2", result.Statistics?.ScannedFiles);
    }

    [Theory]
    [InlineData("", ScanVerdict.Error, 0)]
    [InlineData("UNKNOWN COMMAND", ScanVerdict.Error, 0)]
    [InlineData("/tmp/a: Test FOUND\0/tmp/b: Test FOUND\0", ScanVerdict.Infected, 2)]
    public async Task DaemonHandlesEachReplyAndRejectsMissingVerdicts(string response, ScanVerdict verdict, int count)
    {
        var protocol = new Mock<IClamdProtocol>();
        var endpoint = new TcpClamdEndpoint("127.0.0.1", 3310);
        protocol.Setup(p => p.ScanPathAsync(endpoint, "/tmp", true, default, default)).ReturnsAsync(response);
        var backend = new ClamdBackend(protocol.Object, () => Task.FromResult<ClamdEndpoint?>(endpoint), new ClamAvOutputParser());
        var result = await backend.ScanAsync(new ScanRequest
        {
            Targets = [new ScanTarget { Path = "/tmp", Type = ScanTargetType.Directory }]
        });
        Assert.Equal(verdict, result.Verdict);
        Assert.Equal(count, result.Detections.Count);
    }

    [Fact]
    public async Task HistoryFailurePreservesVerdictAndSurfacesWarning()
    {
        var scanner = new Mock<IClamAvScanner>();
        scanner.Setup(s => s.ScanAsync(It.IsAny<ScanRequest>(), null, default))
            .ReturnsAsync(new ScanExecutionResult { Verdict = ScanVerdict.Infected, ExitCode = 1, Backend = ScanBackendKind.ClamScan });
        var history = new Mock<IHistoryService>();
        history.Setup(h => h.LogScanReportAsync(It.IsAny<ScanReport>(), default)).ThrowsAsync(new IOException("storage full"));
        var result = await new ScanCoordinator(scanner.Object, history: history.Object).QueueAsync(new ScanRequest());
        Assert.Equal(ScanVerdict.Infected, result.Verdict);
        Assert.Contains("storage full", result.ReportSaveError);
    }

    [Fact]
    public async Task AutomaticMoveStaysWithinRequestedDirectory()
    {
        var root = _root.CreateSubdirectory("scan");
        var other = Path.Combine(_root.FullName, "scan-other");
        await File.WriteAllTextAsync(other, "original");
        var backend = new Mock<IScanBackend>();
        backend.Setup(b => b.IsAvailableAsync(default)).ReturnsAsync(true);
        backend.Setup(b => b.ScanAsync(It.IsAny<ScanRequest>(), null, default))
            .ReturnsAsync(new ScanExecutionResult
            {
                Verdict = ScanVerdict.Infected, ExitCode = 1, Backend = ScanBackendKind.ClamScan,
                Detections = [new ThreatDetection { FilePath = other, ThreatName = "Test" }]
            });
        var scanner = new ClamAvScanner([backend.Object], new QuarantineService(_root.FullName));
        var result = await scanner.ScanAsync(new ScanRequest
        {
            Targets = [new ScanTarget { Path = root.FullName, Type = ScanTargetType.Directory }],
            MoveToQuarantine = true
        });
        Assert.False(Assert.Single(result.Detections).Quarantined);
        Assert.Single(result.Errors);
        Assert.Equal("original", await File.ReadAllTextAsync(other));
    }

    [Fact]
    public async Task CancelledRunnerDoesNotStartProcess()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ProcessRunner().RunAsync(
            new ProcessRequest { FileName = "missing-command" }, cancellationToken: new CancellationToken(true)));
    }
}
