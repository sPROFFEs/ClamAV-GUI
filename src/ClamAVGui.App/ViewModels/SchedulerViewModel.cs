using System.Collections.ObjectModel;
using System.Globalization;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed partial class SchedulerViewModel(ISchedulerService scheduler, ISettingsService settings,
    IFileDialogService dialogs, INotificationService notifications) : ViewModelBase
{
    public bool UsesInAppTimer => scheduler.UsesInAppTimer;
    public IReadOnlyList<ScheduledScanFrequency> Frequencies { get; } = Enum.GetValues<ScheduledScanFrequency>();
    public IReadOnlyList<DayOfWeek> Days { get; } = Enum.GetValues<DayOfWeek>();
    public ObservableCollection<string> ScheduledTargets { get; } = [];

    [ObservableProperty] private string _targetInput = string.Empty;
    [ObservableProperty] private string _scheduledScanTime = "02:00";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsWeekly))]
    private ScheduledScanFrequency _frequency = ScheduledScanFrequency.Daily;
    [ObservableProperty] private DayOfWeek _scheduledDay = DayOfWeek.Sunday;
    public bool IsWeekly => Frequency == ScheduledScanFrequency.Weekly;
    [ObservableProperty] private bool _isScheduledScanEnabled;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusMessage = string.Empty;

    [RelayCommand]
    private void CancelScan() => (scheduler as InAppSchedulerService)?.CancelCurrentScan();

    [RelayCommand]
    public Task LoadAsync() => RunAsync(async () =>
    {
        var config = await settings.LoadSettingsAsync();
        ScheduledTargets.Clear();
        foreach (var path in ScheduledScanPlan.GetPaths(config)) ScheduledTargets.Add(path);
        ScheduledScanTime = config.ScheduledScanTime;
        Frequency = config.ScheduledScanFrequency;
        ScheduledDay = config.ScheduledScanDay;
        IsScheduledScanEnabled = await scheduler.IsScheduledScanConfiguredAsync();
    });

    private void AddTarget(string path)
    {
        var normalized = ScheduledScanPlan.NormalizePaths([path])[0];
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (ScheduledTargets.Contains(normalized, comparer)) return;
        if (ScheduledTargets.Count >= ScanLimits.MaxOnDemandTargets)
            throw new ArgumentException($"A schedule can contain at most {ScanLimits.MaxOnDemandTargets} targets.");
        ScheduledTargets.Add(normalized);
    }

    [RelayCommand]
    public Task AddTargetAsync() => RunAsync(() =>
    {
        AddTarget(TargetInput);
        TargetInput = string.Empty;
        return Task.CompletedTask;
    });

    [RelayCommand]
    public Task BrowseTargetAsync() => RunAsync(async () =>
    {
        var path = await dialogs.SelectFolderAsync("Select a folder or drive to schedule");
        if (!string.IsNullOrWhiteSpace(path)) AddTarget(path);
    });

    [RelayCommand]
    private void RemoveTarget(string? path)
    {
        if (path != null && !IsBusy) ScheduledTargets.Remove(path);
    }

    [RelayCommand]
    public Task SaveScheduleAsync() => RunAsync(async () =>
    {
        if (!string.IsNullOrWhiteSpace(TargetInput))
        {
            AddTarget(TargetInput);
            TargetInput = string.Empty;
        }
        var paths = ScheduledScanPlan.NormalizePaths(ScheduledTargets);
        if (!TimeOnly.TryParseExact(ScheduledScanTime.Trim(), "HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time))
            throw new ArgumentException("Enter a 24-hour time such as 02:00.");

        var label = time.ToString("HH:mm", CultureInfo.InvariantCulture);
        var message = await scheduler.CreateOrUpdateScanTaskAsync(paths, time.ToTimeSpan(), Frequency, ScheduledDay);
        if (!UsesInAppTimer)
        {
            await settings.TryUpdateAsync(config =>
            {
                config.ScheduledScanPath = paths[0];
                config.ScheduledScanPaths = paths.ToList();
                config.ScheduledScanTime = label;
                config.ScheduledScanFrequency = Frequency;
                config.ScheduledScanDay = ScheduledDay;
                config.IsScheduledScanEnabled = true;
                return true;
            });
        }
        ScheduledScanTime = label;
        IsScheduledScanEnabled = true;
        StatusMessage = message;
    });

    [RelayCommand]
    public Task RemoveScheduleAsync() => RunAsync(async () =>
    {
        var message = await scheduler.RemoveDailyScanTaskAsync();
        if (!UsesInAppTimer)
            await settings.TryUpdateAsync(config => { config.IsScheduledScanEnabled = false; return true; });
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