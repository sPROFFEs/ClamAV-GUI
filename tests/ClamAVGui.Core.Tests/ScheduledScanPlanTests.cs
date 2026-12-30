using ClamAVGui.Core.Models;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class ScheduledScanPlanTests
{
    [Fact]
    public void NormalizesAndDeduplicatesWithoutRequiringOnlineFolders()
    {
        var offline = Path.Combine(Path.GetTempPath(), "offline-share-example");
        var paths = ScheduledScanPlan.NormalizePaths([offline, offline]);
        Assert.Equal(offline, Assert.Single(paths));
        if (OperatingSystem.IsWindows())
        {
            const string unc = @"\\server\share\folder";
            Assert.Equal(unc, Assert.Single(ScheduledScanPlan.NormalizePaths([unc])));
        }
    }

    [Fact]
    public void RejectsRelativeAndExcessTargets()
    {
        Assert.Throws<ArgumentException>(() => ScheduledScanPlan.NormalizePaths(["relative"]));
        Assert.Throws<ArgumentException>(() => ScheduledScanPlan.NormalizePaths([]));
        var paths = Enumerable.Range(0, ScanLimits.MaxOnDemandTargets + 1)
            .Select(i => Path.Combine(Path.GetTempPath(), $"target-{i}"));
        Assert.Throws<ArgumentException>(() => ScheduledScanPlan.NormalizePaths(paths));
    }

    [Fact]
    public void PrefersListAndFallsBackToLegacyPath()
    {
        var config = new ApplicationSettings { ScheduledScanPath = "legacy" };
        Assert.Equal("legacy", Assert.Single(ScheduledScanPlan.GetPaths(config)));
        config.ScheduledScanPaths = ["first", "second"];
        Assert.Equal(new[] { "first", "second" }, ScheduledScanPlan.GetPaths(config));
    }
}