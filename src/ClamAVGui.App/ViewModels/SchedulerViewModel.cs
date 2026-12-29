using System.Globalization;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed partial class SchedulerViewModel(ISchedulerService scheduler, ISettingsService settings,
    IFileDialogService dialogs, INotificationService notifications) : ViewModelBase
{
    public bool UsesInAppTimer => scheduler.UsesInAppTimer;

    [ObservableProperty] private string _scheduledScanPath = string.Empty;
    [ObservableProperty] private string _scheduledScanTime = "02:00";
    [ObservableProperty] private bool _isScheduledScanEnabled;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isRunning;

    [RelayCommand]
    private void CancelScan() => (scheduler as InAppSchedulerService)?.CancelCurrentScan();

    [ObservableProperty] private string _statusMessage = string.Empty;

    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        var config = await settings.LoadSettingsAsync();
        ScheduledScanPath = config.ScheduledScanPath ?? string.Empty;
        ScheduledScanTime = config.ScheduledScanTime;
        IsScheduledScanEnabled = await scheduler.IsScheduledScanConfiguredAsync();
    });

    [RelayCommand]
    public Task BrowsePathAsync() => RunAsync(async () =>
    {
        var path = await dialogs.SelectFolderAsync("Select a folder for the daily scan");
        if (!string.IsNullOrWhiteSpace(path)) ScheduledScanPath = path;
    });

    [RelayCommand]
    public Task SaveScheduleAsync() => RunAsync(async () =>
    {
        var path = ScheduledScanPath.Trim().Trim('"');
        if (!Directory.Exists(path)) throw new ArgumentException("Choose an existing folder to scan.");
        if (!TimeOnly.TryParseExact(ScheduledScanTime.Trim(), "HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
            throw new ArgumentException("Enter a 24-hour time such as 02:00.");

        path = Path.GetFullPath(path);
        var label = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        var message = await scheduler.CreateOrUpdateDailyScanTaskAsync(path, time.ToTimeSpan());
        if (!UsesInAppTimer)
        {
            await settings.TryUpdateAsync(config =>
            {
                config.ScheduledScanPath = path;
                config.ScheduledScanTime = label;
                config.IsScheduledScanEnabled = true;
                return true;
            });
        }
        ScheduledScanPath = path;
        ScheduledScanTime = label;
        IsScheduledScanEnabled = true;
        StatusMessage = message;
    });

    [RelayCommand]
    public Task RemoveScheduleAsync() => RunAsync(async () =>
    {
        var message = await scheduler.RemoveDailyScanTaskAsync();
        if (!UsesInAppTimer)
        {
            await settings.TryUpdateAsync(config =>
            {
                config.IsScheduledScanEnabled = false;
                return true;
            });
        }
        IsScheduledScanEnabled = false;
        StatusMessage = message;
    });

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = string.Empty;
        try { await action(); }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            await notifications.ShowAsync("Scheduler", StatusMessage, NotificationSeverity.Warning);
        }
        finally { IsBusy = false; }
    }
}
