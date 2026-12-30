using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace ClamAVGui.Platform.Tests;

public class InAppSchedulerTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 5, 1, 8, 59, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private readonly Clock _clock = new();
    private readonly Mock<IScanCoordinator> _scans = new();

    public InAppSchedulerTests()
    {
        _scans.Setup(s => s.QueueAsync(It.IsAny<ScanRequest>(), null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ScanExecutionResult { Verdict = ScanVerdict.Clean, Backend = ScanBackendKind.ClamScan, ExitCode = 0 });
    }

    private InAppSchedulerService Scheduler() => new(new SettingsService(_root.FullName), _scans.Object,
        Mock.Of<INotificationService>(), _clock, NullLogger<InAppSchedulerService>.Instance);

    [Fact]
    public async Task TwoOpenWindowsClaimEachDaysScanOnceAndUseSavedOptions()
    {
        var scheduler = Scheduler();
        await new SettingsService(_root.FullName).SaveSettingsAsync(new ApplicationSettings
            { MoveToQuarantine = true, ScanEncrypted = true });
        await scheduler.CreateOrUpdateDailyScanTaskAsync(_root.FullName, TimeSpan.FromHours(9));
        await scheduler.RunDueAsync();
        Assert.Empty(_scans.Invocations);
        _clock.Now = _clock.Now.AddMinutes(31);
        await Task.WhenAll(scheduler.RunDueAsync(), Scheduler().RunDueAsync());
        var request = Assert.IsType<ScanRequest>(Assert.Single(_scans.Invocations).Arguments[0]);
        Assert.Equal(ScanOrigin.Scheduled, request.Origin);
        Assert.Equal(_root.FullName, Assert.Single(request.Targets).Path);
        Assert.True(request.MoveToQuarantine);
        Assert.True(request.Profile.ScanEncryptedArchives);
        _clock.Now = _clock.Now.AddDays(1);
        await Scheduler().RunDueAsync();
        Assert.Equal(2, _scans.Invocations.Count);
    }

    [Fact]
    public async Task SavingAPastTimeStartsTomorrowAndDisablingCancelsFutureRuns()
    {
        var scheduler = Scheduler();
        await scheduler.CreateOrUpdateDailyScanTaskAsync(_root.FullName, TimeSpan.Zero);
        await scheduler.RunDueAsync();
        Assert.Empty(_scans.Invocations);
        _clock.Now = _clock.Now.AddDays(1);
        await scheduler.RunDueAsync();
        Assert.Single(_scans.Invocations);
        await scheduler.RemoveDailyScanTaskAsync();
        Assert.False(await Scheduler().IsScheduledScanConfiguredAsync());
        _clock.Now = _clock.Now.AddDays(1);
        await scheduler.RunDueAsync();
        Assert.Single(_scans.Invocations);
    }

    [Fact]
    public async Task CancellingBeforeScanStopsTheUpdateAndDoesNotDisableTomorrow()
    {
        var scheduler = Scheduler();
        await new SettingsService(_root.FullName).SaveSettingsAsync(new ApplicationSettings
            { UpdateDefinitionsBeforeScheduledScan = true });
        await scheduler.CreateOrUpdateDailyScanTaskAsync(_root.FullName, TimeSpan.FromHours(9));
        _clock.Now = _clock.Now.AddMinutes(1);
        var called = false;
        await scheduler.RunDueAsync(checkDefinitions: token =>
        {
            called = true;
            Assert.True(scheduler.IsRunning);
            scheduler.CancelCurrentScan();
            return Task.FromCanceled(token);
        });
        Assert.True(called);
        Assert.False(scheduler.IsRunning);
        Assert.Empty(_scans.Invocations);
        await scheduler.RunDueAsync();
        Assert.Empty(_scans.Invocations);
        _clock.Now = _clock.Now.AddDays(1);
        await scheduler.RunDueAsync(checkDefinitions: _ => Task.CompletedTask);
        Assert.Single(_scans.Invocations);
    }

    [Fact]
    public async Task WeeklyScheduleRunsAllTargetsOnlyOnSelectedDay()
    {
        var scheduler = Scheduler();
        var other = Path.Combine(_root.FullName, "another drive");
        await scheduler.CreateOrUpdateScanTaskAsync([_root.FullName, other], TimeSpan.FromHours(9),
            ScheduledScanFrequency.Weekly, DayOfWeek.Friday);
        _clock.Now = _clock.Now.AddMinutes(2);
        await Task.WhenAll(scheduler.RunDueAsync(), Scheduler().RunDueAsync());
        var request = Assert.IsType<ScanRequest>(Assert.Single(_scans.Invocations).Arguments[0]);
        Assert.Equal(new[] { _root.FullName, other }, request.Targets.Select(t => t.Path));
        Assert.All(request.Targets, t => Assert.Equal(ScanTargetType.Directory, t.Type));
        _clock.Now = _clock.Now.AddDays(1);
        await scheduler.RunDueAsync();
        Assert.Single(_scans.Invocations);
        _clock.Now = _clock.Now.AddDays(6);
        await scheduler.RunDueAsync();
        Assert.Equal(2, _scans.Invocations.Count);
    }

    [Fact]
    public async Task WeeklyScheduleSavedAfterTimeStartsNextWeek()
    {
        var scheduler = Scheduler();
        await scheduler.CreateOrUpdateScanTaskAsync([_root.FullName], TimeSpan.FromHours(8),
            ScheduledScanFrequency.Weekly, DayOfWeek.Friday);
        await scheduler.RunDueAsync();
        _clock.Now = _clock.Now.AddDays(6);
        await scheduler.RunDueAsync();
        Assert.Empty(_scans.Invocations);
        _clock.Now = _clock.Now.AddDays(1);
        await scheduler.RunDueAsync();
        Assert.Single(_scans.Invocations);
    }

    [Fact]
    public async Task LegacySingleTargetScheduleStillRunsDaily()
    {
        var config = new ApplicationSettings
        {
            ScheduledScanPath = _root.FullName, ScheduledScanTime = "09:00", IsScheduledScanEnabled = true
        };
        await new SettingsService(_root.FullName).SaveSettingsAsync(config);
        _clock.Now = _clock.Now.AddMinutes(2);
        await Scheduler().RunDueAsync();
        var request = Assert.IsType<ScanRequest>(Assert.Single(_scans.Invocations).Arguments[0]);
        Assert.Equal(_root.FullName, Assert.Single(request.Targets).Path);
        _clock.Now = _clock.Now.AddDays(1);
        await Scheduler().RunDueAsync();
        Assert.Equal(2, _scans.Invocations.Count);
    }
    public void Dispose() => _root.Delete(true);
}
