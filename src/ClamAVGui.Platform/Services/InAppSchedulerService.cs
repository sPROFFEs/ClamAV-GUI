using System.Globalization;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Interfaces;
using Microsoft.Extensions.Logging;

namespace ClamAVGui.Platform.Services;

// Used on desktops without a native scheduler integration. A normal app launch
// checks for a missed run today. Command-line scans never start a second timer.
public sealed class InAppSchedulerService(
    ISettingsService settings, IScanCoordinator coordinator, INotificationService notifications,
    TimeProvider clock, ILogger<InAppSchedulerService> logger) : ISchedulerService
{
    private CancellationTokenSource? _active;
    public bool UsesInAppTimer => true;
    public bool IsRunning => _active != null;
    public event Action? RunningChanged;
    public void CancelCurrentScan() => _active?.Cancel();

    private static bool TryRead(ApplicationSettings config, out TimeOnly time) =>
        TimeOnly.TryParseExact(config.ScheduledScanTime, "HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out time) && !string.IsNullOrWhiteSpace(config.ScheduledScanPath) &&
            Path.IsPathFullyQualified(config.ScheduledScanPath);

    public async Task<bool> IsScheduledScanConfiguredAsync(CancellationToken cancellationToken = default)
    {
        var config = await settings.LoadSettingsAsync(cancellationToken);
        return config.IsScheduledScanEnabled && TryRead(config, out _);
    }

    public async Task<string> CreateOrUpdateDailyScanTaskAsync(string targetPath, TimeSpan timeOfDay,
        CancellationToken cancellationToken = default)
    {
        var path = Path.GetFullPath(targetPath);
        if (!Directory.Exists(path)) throw new DirectoryNotFoundException("Choose an existing folder.");
        var time = TimeOnly.FromTimeSpan(timeOfDay);
        var label = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        await settings.TryUpdateAsync(config =>
        {
            if (config.IsScheduledScanEnabled && config.ScheduledScanPath == path && config.ScheduledScanTime == label)
                return false;
            var now = clock.GetLocalNow().DateTime;
            config.ScheduledScanPath = path;
            config.ScheduledScanTime = label;
            config.IsScheduledScanEnabled = true;
            // Saving an already past time schedules the first check for tomorrow.
            config.LastInAppScanDate = TimeOnly.FromDateTime(now) >= time ? DateOnly.FromDateTime(now) : null;
            return true;
        }, cancellationToken);
        return $"Daily scan saved for {label} local time.";
    }

    public async Task<string> RemoveDailyScanTaskAsync(CancellationToken cancellationToken = default)
    {
        await settings.TryUpdateAsync(config =>
        {
            config.IsScheduledScanEnabled = false;
            return true;
        }, cancellationToken);
        return "Daily scan disabled.";
    }

    public async Task RunDueAsync(CancellationToken token = default,
        Func<CancellationToken, Task>? checkDefinitions = null)
    {
        var now = clock.GetLocalNow().DateTime;
        var today = DateOnly.FromDateTime(now);
        bool Due(ApplicationSettings config) => config.IsScheduledScanEnabled &&
            (config.LastInAppScanDate == null || config.LastInAppScanDate < today) &&
            TryRead(config, out var time) && TimeOnly.FromDateTime(now) >= time;

        if (!Due(await settings.LoadSettingsAsync(token))) return;
        ScanRequest? request = null;
        var shouldUpdate = false;
        // Recheck under the inter-process lock. A second open GUI must not scan
        // the same directory again, including during a repeated DST hour.
        if (!await settings.TryUpdateAsync(config =>
        {
            if (!Due(config)) return false;
            config.LastInAppScanDate = today;
            shouldUpdate = config.UpdateDefinitionsBeforeScheduledScan;
            request = new ScanRequest
            {
                Origin = ScanOrigin.Scheduled,
                Targets = [new ScanTarget { Path = config.ScheduledScanPath!, Type = ScanTargetType.Directory }],
                Profile = new ScanProfile
                {
                    HeuristicAlerts = config.HeuristicAlerts, ScanEncryptedArchives = config.ScanEncrypted,
                    LeaveTemps = config.LeaveTemps
                },
                MoveToQuarantine = config.MoveToQuarantine
            };
            return true;
        }, token)) return;

        using var active = CancellationTokenSource.CreateLinkedTokenSource(token);
        _active = active;
        try
        {
            RunningChanged?.Invoke();
            await notifications.ShowAsync("Daily scan", "Starting. You can cancel this scan in Scan scheduler.", cancellationToken: token);
            if (shouldUpdate && checkDefinitions != null)
                await checkDefinitions(active.Token);
            active.Token.ThrowIfCancellationRequested();
            var result = await coordinator.QueueAsync(request!, cancellationToken: active.Token);
            if (token.IsCancellationRequested) return;
            var severity = result.Detections.Count > 0 || result.Verdict == ScanVerdict.Infected
                ? NotificationSeverity.ThreatDetected
                : result.Verdict == ScanVerdict.Clean && result.Errors.Count == 0 && result.ReportSaveError == null
                    ? NotificationSeverity.Information : NotificationSeverity.Warning;
            var detail = result.ReportSaveError ?? "See Protection history for details.";
            await notifications.ShowAsync("Daily scan", $"{result.Verdict}. {detail}", severity, token);
        }
        catch (OperationCanceledException) when (active.IsCancellationRequested && !token.IsCancellationRequested)
        {
            await notifications.ShowAsync("Daily scan", "Cancelled.", NotificationSeverity.Warning, token);
        }
        finally
        {
            _active = null;
            RunningChanged?.Invoke();
        }
    }

    public async Task RunAsync(CancellationToken token, Func<CancellationToken, Task> checkDefinitions)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), clock);
        string? lastError = null;
        try
        {
            do
            {
                try
                {
                    await RunDueAsync(token, checkDefinitions);
                    lastError = null;
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    if (lastError == ex.Message) continue;
                    logger.LogWarning(ex, "Daily scan failed");
                    await notifications.ShowAsync("Daily scan failed", ex.Message, NotificationSeverity.Error, token);
                    lastError = ex.Message;
                }
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}
