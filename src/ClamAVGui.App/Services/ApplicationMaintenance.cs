using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using Microsoft.Extensions.Logging;

namespace ClamAVGui.App.Services;

public sealed class ApplicationMaintenance(
    ISettingsService settings, IHistoryService history, IQuarantineService quarantine,
    IClamAvUpdater updater, ILogger<ApplicationMaintenance> logger)
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromDays(2);
    private DateTimeOffset _lastPeriodicAttempt;

    public async Task RunStartupAsync(bool scheduledScan, CancellationToken token)
    {
        try
        {
            var config = await settings.LoadSettingsAsync(token);
            await PruneAsync(config, token);
            await UpdateIfDueAsync(config,
                config.AutoUpdateDefinitions || scheduledScan && config.UpdateDefinitionsBeforeScheduledScan, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogWarning(ex, "Startup maintenance could not run"); }
    }

    public async Task RunPeriodicAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
        try
        {
            while (await timer.WaitForNextTickAsync(token))
            {
                try
                {
                    var config = await settings.LoadSettingsAsync(token);
                    await PruneAsync(config, token);
                    await UpdateIfDueAsync(config, false, token);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                { logger.LogWarning(ex, "Periodic maintenance will retry on the next interval"); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public async Task CheckBeforeScanAsync(CancellationToken token)
    {
        // A missed scan may start immediately after a startup signature check.
        if (DateTimeOffset.UtcNow - _lastPeriodicAttempt < TimeSpan.FromMinutes(5)) return;
        await UpdateIfDueAsync(await settings.LoadSettingsAsync(token), true, token);
    }

    public async Task<bool> RunScheduledUpdateAsync(CancellationToken token = default)
    {
        var config = await settings.LoadSettingsAsync(token);
        return !config.UpdateDefinitionsEveryTwoDays || await UpdateIfDueAsync(config, false, token);
    }

    private async Task PruneAsync(ApplicationSettings config, CancellationToken token)
    {
        if (config.HistoryRetentionDays > 0)
        {
            try { await history.PruneBeforeAsync(DateTime.UtcNow.AddDays(-config.HistoryRetentionDays), token); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogWarning(ex, "Could not apply history retention"); }
        }
        if (config.QuarantineRetentionDays > 0)
        {
            try { await quarantine.PruneBeforeAsync(DateTime.UtcNow.AddDays(-config.QuarantineRetentionDays), token); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { logger.LogWarning(ex, "Could not apply quarantine retention"); }
        }
    }

    private async Task<bool> UpdateIfDueAsync(ApplicationSettings config, bool requested, CancellationToken token)
    {
        if (!string.IsNullOrWhiteSpace(config.CustomDatabaseDirectory)) return true;
        var now = DateTimeOffset.UtcNow;
        try
        {
            if (!requested)
            {
                if (!config.UpdateDefinitionsEveryTwoDays || now - _lastPeriodicAttempt < TimeSpan.FromHours(1)) return true;
                var events = await history.LoadHistoryAsync(token);
                // The scheduler runs at fixed local times, so account for DST and execution jitter.
                if (events.Any(item => item.EventType == "Definitions Checked" &&
                    item.Timestamp > now.UtcDateTime - UpdateInterval + TimeSpan.FromHours(2)))
                    return true;
            }

            _lastPeriodicAttempt = now;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var result = await updater.UpdateDefinitionsAsync(cancellationToken: timeout.Token, unattended: true);
            if (result.WasCancelled)
            {
                token.ThrowIfCancellationRequested();
                throw new TimeoutException("Automatic update timed out.");
            }
            if (result.IsManagedBySystem) return true;

            await history.LogEventAsync(result.Success ? "Definitions Checked" : "Update Failed",
                result.Success ? "Automatic check for definitions completed." : $"Automatic update: {result.Error}", token);
            return result.Success;
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Automatic signature update could not run");
            try { await history.LogEventAsync("Update Failed", $"Automatic update: {ex.Message}", token); }
            catch (Exception historyError) when (!token.IsCancellationRequested)
            { logger.LogWarning(historyError, "Could not record automatic signature update failure"); }
            return false;
        }
    }
}
