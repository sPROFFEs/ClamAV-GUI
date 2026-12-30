using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Scanning;
using ClamAVGui.Core.Services;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class ScanConcurrencyPolicyTests
{
    [Fact]
    public void UsesPhysicalMemoryBoundaryAndHonorsOverride()
    {
        const ulong gib = 1024UL * 1024 * 1024;
        var threshold = 32 * gib;
        Assert.Equal(4, ScanConcurrencyPolicy.GetMaxParallelTargets(null, false));
        Assert.Equal(4, ScanConcurrencyPolicy.GetMaxParallelTargets(16 * gib, false));
        Assert.Equal(4, ScanConcurrencyPolicy.GetMaxParallelTargets(threshold - 1, false));
        Assert.Equal(10, ScanConcurrencyPolicy.GetMaxParallelTargets(threshold, false));
        Assert.Equal(10, ScanConcurrencyPolicy.GetMaxParallelTargets(64 * gib, false));
        Assert.Equal(10, ScanConcurrencyPolicy.GetMaxParallelTargets(16 * gib, true));
        Assert.Equal(10, ScanConcurrencyPolicy.GetMaxParallelTargets(null, true));
    }

    [Theory]
    [InlineData(16, false, 4)]
    [InlineData(32, false, 10)]
    [InlineData(64, false, 10)]
    [InlineData(16, true, 10)]
    public async Task ScannerEnforcesConfiguredParallelLimit(int gib, bool bypass, int expected)
    {
        var memory = new Mock<ISystemMemoryProvider>();
        memory.Setup(m => m.GetTotalPhysicalBytes()).Returns((ulong)gib * 1024 * 1024 * 1024);
        var settings = new Mock<ISettingsService>();
        settings.Setup(s => s.LoadSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApplicationSettings { BypassScanMemoryLimit = bypass });

        var active = 0;
        var peak = 0;
        var sync = new object();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new Mock<IScanBackend>();
        backend.SetupGet(b => b.Kind).Returns(ScanBackendKind.ClamScan);
        backend.Setup(b => b.IsAvailableAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        backend.Setup(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()))
            .Returns(async (ScanRequest _, IProgress<ScanProgress>? _, CancellationToken token) =>
            {
                lock (sync)
                {
                    active++;
                    peak = Math.Max(peak, active);
                    if (active == expected) reached.TrySetResult();
                }
                try
                {
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
                    return new ScanExecutionResult { Verdict = ScanVerdict.Clean, ExitCode = 0, Backend = ScanBackendKind.ClamScan };
                }
                finally { lock (sync) active--; }
            });

        var scanner = new ClamAvScanner([backend.Object], settingsService: settings.Object, memoryProvider: memory.Object);
        var targets = Enumerable.Range(0, 10)
            .Select(i => new ScanTarget { Path = $"target-{i}", Type = ScanTargetType.File }).ToArray();
        var scan = scanner.ScanAsync(new ScanRequest { Targets = targets });
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            lock (sync) Assert.Equal(expected, peak);
        }
        finally { release.TrySetResult(); }
        var result = await scan;
        Assert.Equal(ScanVerdict.Clean, result.Verdict);
        Assert.Equal(expected, peak);
        backend.Verify(b => b.ScanAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<ScanProgress>?>(), It.IsAny<CancellationToken>()), Times.Exactly(10));
    }

    [Fact]
    public void DetectsPhysicalMemoryOnSupportedPlatforms()
    {
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            Assert.True(new SystemMemoryProvider().GetTotalPhysicalBytes() is > 0);
    }
}