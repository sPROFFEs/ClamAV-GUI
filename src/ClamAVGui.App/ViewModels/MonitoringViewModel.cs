using System.Collections.ObjectModel;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Quarantine;
using ClamAVGui.Platform.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed partial class MonitoringViewModel : ViewModelBase
{
    private readonly IFileSystemMonitor _monitor;
    private ApplicationSettings? _loadedSettings;
    private readonly IPlatformService _platform;
    private readonly IScanCoordinator _scanCoordinator;
    private readonly ISettingsService _settingsService;
    private readonly IFileDialogService _fileDialogService;
    private readonly INotificationService _notificationService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditRules))]
    private bool _isMonitoringActive;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditRules))]
    private bool _isChangingState;

    public bool CanEditRules => !IsMonitoringActive && !IsChangingState;

    [ObservableProperty]
    private string _newFilterText = string.Empty;

    public ObservableCollection<string> MonitoredPaths { get; } = new();
    public ObservableCollection<string> ExcludedPaths { get; } = new();
    public ObservableCollection<string> Filters { get; } = new();
    public ObservableCollection<string> LogEntries { get; } = new();

    public MonitoringViewModel(
        IFileSystemMonitor monitor,
        IPlatformService platform,
        IScanCoordinator scanCoordinator,
        ISettingsService settingsService,
        IFileDialogService fileDialogService,
        INotificationService notificationService)
    {
        _monitor = monitor;
        _platform = platform;
        _scanCoordinator = scanCoordinator;
        _settingsService = settingsService;
        _fileDialogService = fileDialogService;
        _notificationService = notificationService;

        _monitor.LogMessage += Log;
        _monitor.ScanBatchAsync = ScanBatchAsync;
    }

    private void Log(string message)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (LogEntries.Count >= 500) LogEntries.RemoveAt(LogEntries.Count - 1);
            LogEntries.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
        });
    }

    private async Task ScanBatchAsync(IReadOnlyList<string> files, CancellationToken token)
    {
        var settings = await _settingsService.LoadSettingsAsync(token);
        var targets = files.Where(file => !QuarantineService.IsManagedFile(settings.CustomQuarantinePath, file))
            .Select(file => new ScanTarget { Path = file, Type = ScanTargetType.File }).ToArray();
        if (targets.Length == 0) return;

        var result = await _scanCoordinator.QueueAsync(new ScanRequest
        {
            Origin = ScanOrigin.Monitoring,
            Targets = targets,
            Profile = new ScanProfile
            {
                Recursive = false,
                HeuristicAlerts = settings.HeuristicAlerts,
                ScanEncryptedArchives = settings.ScanEncrypted,
                LeaveTemps = settings.LeaveTemps
            },
            MoveToQuarantine = settings.MoveToQuarantine
        }, cancellationToken: token);

        foreach (var threat in result.Detections)
            Log($"{(threat.Quarantined ? "Quarantined" : "Threat found")} · {threat.ThreatName} · {threat.FilePath}");
        if (result.Verdict == ScanVerdict.Infected || result.Detections.Count > 0)
            await _notificationService.ShowAsync("Threat detected", "Review the folder scan in Protection history.", NotificationSeverity.ThreatDetected);

        if (result.ReportSaveError != null) Log(result.ReportSaveError);
        var summary = targets.Length == 1 ? targets[0].Path : $"{targets.Length} files";
        Log($"{result.Verdict} · {summary} {result.Errors.FirstOrDefault()}");
    }

    [RelayCommand]
    public async Task LoadSettingsAsync()
    {
        ApplicationSettings s;
        try { s = await _settingsService.LoadSettingsAsync(); }
        catch (Exception ex)
        {
            await _notificationService.ShowAsync("Monitoring", ex.Message, NotificationSeverity.Error);
            return;
        }
        _loadedSettings = s;
        MonitoredPaths.Clear();
        foreach (var p in s.MonitoredPaths ?? []) MonitoredPaths.Add(p);

        ExcludedPaths.Clear();
        foreach (var e in s.MonitoringExclusions ?? []) ExcludedPaths.Add(e);

        Filters.Clear();
        foreach (var f in s.MonitoringFilters ?? []) Filters.Add(f);
    }

    [RelayCommand]
    public async Task ToggleMonitoringAsync()
    {
        IsChangingState = true;
        try { await ToggleCoreAsync(); }
        catch (Exception ex)
        {
            IsMonitoringActive = _monitor.IsMonitoring;
            await _notificationService.ShowAsync("Monitoring", ex.Message, NotificationSeverity.Error);
        }
        finally { IsChangingState = false; }
    }

    private async Task ToggleCoreAsync()
    {
        if (_monitor.IsMonitoring)
        {
            await _monitor.StopAsync();
            IsMonitoringActive = false;
        }
        else
        {
            if (MonitoredPaths.Count == 0)
            {
                await _notificationService.ShowAsync("Monitoring", "Add at least one folder to monitor.", NotificationSeverity.Warning);
                return;
            }

            var paths = MonitoredPaths.ToArray();
            var filters = Filters.ToArray();
            var exclusions = ExcludedPaths.Append(_platform.UserDataDirectory).ToArray();
            await Task.Run(() => _monitor.StartAsync(paths, filters, exclusions));
            IsMonitoringActive = _monitor.IsMonitoring;
            if (IsMonitoringActive)
            {
                await _notificationService.ShowAsync("Monitoring active", "New and changed files will be scanned while the app is running.");
            }
            else await _notificationService.ShowAsync("Monitoring", "No folders could be watched. Check the activity log.", NotificationSeverity.Warning);
        }
    }

    [RelayCommand]
    public async Task AddMonitoredFolderAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Select Folder to Monitor");
        if (!string.IsNullOrWhiteSpace(folder) && !MonitoredPaths.Contains(folder))
        {
            MonitoredPaths.Add(folder);
            await SaveSettingsAsync();
        }
    }

    [RelayCommand]
    public async Task RemoveMonitoredFolderAsync(string? folder)
    {
        if (folder != null)
        {
            MonitoredPaths.Remove(folder);
            await SaveSettingsAsync();
        }
    }

    [RelayCommand]
    public async Task AddExcludedFolderAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Select Folder to Exclude");
        if (!string.IsNullOrWhiteSpace(folder) && !ExcludedPaths.Contains(folder))
        {
            ExcludedPaths.Add(folder);
            await SaveSettingsAsync();
        }
    }

    [RelayCommand]
    public async Task RemoveExcludedFolderAsync(string? folder)
    {
        if (folder != null)
        {
            ExcludedPaths.Remove(folder);
            await SaveSettingsAsync();
        }
    }

    [RelayCommand]
    public async Task AddFilterAsync()
    {
        var filter = NewFilterText?.Trim();
        if (!string.IsNullOrWhiteSpace(filter) && !Filters.Contains(filter))
        {
            Filters.Add(filter);
            NewFilterText = string.Empty;
            await SaveSettingsAsync();
        }
    }

    [RelayCommand]
    public async Task RemoveFilterAsync(string? filter)
    {
        if (filter != null)
        {
            Filters.Remove(filter);
            await SaveSettingsAsync();
        }
    }

    [RelayCommand]
    public async Task ExportLogAsync()
    {
        try
        {
            var path = await _fileDialogService.SaveFileAsync("Export monitoring log", $"ClamAV_Monitoring_{DateTime.UtcNow:yyyyMMdd_HHmmss}.log");
            if (string.IsNullOrWhiteSpace(path)) return;
            await File.WriteAllLinesAsync(path, LogEntries.ToArray());
            await _notificationService.ShowAsync("Export complete", "Monitoring log exported.");
        }
        catch (Exception ex)
        {
            await _notificationService.ShowAsync("Export failed", ex.Message, NotificationSeverity.Error);
        }
    }

    private async Task SaveSettingsAsync()
    {
        try
        {
            var s = (_loadedSettings ?? await _settingsService.LoadSettingsAsync()) with { };
            s.MonitoredPaths = MonitoredPaths.ToList();
            s.MonitoringExclusions = ExcludedPaths.ToList();
            s.MonitoringFilters = Filters.ToList();
            await _settingsService.SaveSettingsAsync(s);
            _loadedSettings = s;
        }
        catch (Exception ex)
        {
            await LoadSettingsAsync();
            await _notificationService.ShowAsync("Cannot save monitoring rules", ex.Message, NotificationSeverity.Error);
        }
    }
}
