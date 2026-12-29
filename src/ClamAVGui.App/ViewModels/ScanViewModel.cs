using System.Collections.ObjectModel;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed record DisplayScanResult
{
    public required string FilePath { get; init; }
    public required string Status { get; init; }
    public bool IsInfected { get; init; }
    public string ThreatName { get; init; } = string.Empty;
}

public sealed partial class ScanViewModel : ViewModelBase
{
    private readonly IScanCoordinator _scanCoordinator;
    private readonly IFileDialogService _fileDialogService;
    private readonly IPlatformService _platformService;
    private readonly IHistoryService _historyService;
    private readonly ISettingsService _settingsService;
    private readonly IQuarantineService _quarantineService;
    private readonly INotificationService _notificationService;
    private readonly ScanTargetStore _targetStore;
    private CancellationTokenSource? _scanCts;

    [ObservableProperty]
    private string _selectedTargetPath = string.Empty;

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private string _currentScanningFile = string.Empty;

    [ObservableProperty]
    private int _scannedFilesCount;

    [ObservableProperty]
    private ScanStatistics? _currentSummary;

    [ObservableProperty]
    private string _scanVerdictText = string.Empty;

    [ObservableProperty]
    private bool _heuristicAlerts;

    [ObservableProperty]
    private bool _scanEncrypted;

    [ObservableProperty]
    private bool _moveToQuarantine;

    public ObservableCollection<DisplayScanResult> Results { get; } = new();
    public ObservableCollection<ScanTarget> Targets { get; } = new();

    public ScanViewModel(
        IScanCoordinator scanCoordinator,
        IFileDialogService fileDialogService,
        IPlatformService platformService,
        IHistoryService historyService,
        ISettingsService settingsService,
        IQuarantineService quarantineService,
        INotificationService notificationService)
    {
        _scanCoordinator = scanCoordinator;
        _fileDialogService = fileDialogService;
        _platformService = platformService;
        _historyService = historyService;
        _settingsService = settingsService;
        _quarantineService = quarantineService;
        _notificationService = notificationService;
        _targetStore = new ScanTargetStore(platformService.UserDataDirectory);
    }

    public async Task LoadTargetsAsync()
    {
        try
        {
            var saved = await _targetStore.LoadAsync();
            Targets.Clear();
            foreach (var target in saved)
            {
                if (target == null || string.IsNullOrWhiteSpace(target.Path) ||
                    !Path.IsPathFullyQualified(target.Path) || !Enum.IsDefined(target.Type)) continue;
                // Keep disconnected network targets so they can be used when the share returns.
                AddTarget(target.Path, target.Type);
            }
        }
        catch (Exception ex)
        {
            await _notificationService.ShowAsync("Scan targets", $"Could not load saved targets: {ex.Message}", NotificationSeverity.Warning);
        }
    }

    private async Task SaveTargetsAsync()
    {
        try
        {
            await _targetStore.SaveAsync(Targets.ToArray());
        }
        catch (Exception ex)
        {
            await _notificationService.ShowAsync("Scan targets", $"Could not save targets: {ex.Message}", NotificationSeverity.Warning);
        }
    }

    private void AddTarget(string path, ScanTargetType type)
    {
        var fullPath = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Targets.Any(t => string.Equals(t.Path, fullPath, comparison)))
            Targets.Add(new ScanTarget { Path = fullPath, Type = type });
    }

    [RelayCommand]
    public async Task BrowseFileAsync()
    {
        var files = await _fileDialogService.SelectFilesAsync("Add files to scan");
        foreach (var file in files) AddTarget(file, ScanTargetType.File);
        if (files.Count > 0) await SaveTargetsAsync();
    }

    [RelayCommand]
    public async Task BrowseFolderAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Add folder to scan");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            AddTarget(folder, ScanTargetType.Directory);
            await SaveTargetsAsync();
        }
    }

    [RelayCommand]
    public async Task AddPathAsync()
    {
        var path = SelectedTargetPath.Trim();
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            // Network path checks can take time. Keep them off the UI thread.
            var fullPath = Path.GetFullPath(path);
            // Windows may reject attribute queries for a UNC share root.
            var isShareRoot = OperatingSystem.IsWindows() && fullPath.StartsWith(@"\\") &&
                !fullPath.StartsWith(@"\\?\") &&
                fullPath.TrimEnd('\\', '/').Equals(Path.GetPathRoot(fullPath)?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            if (isShareRoot)
                AddTarget(fullPath, ScanTargetType.Directory);
            else
            {
                var attributes = await Task.Run(() => File.GetAttributes(fullPath));
                AddTarget(fullPath, attributes.HasFlag(FileAttributes.Directory)
                    ? ScanTargetType.Directory : ScanTargetType.File);
            }
            SelectedTargetPath = string.Empty;
            ScanVerdictText = string.Empty;
            await SaveTargetsAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ScanVerdictText = $"Cannot access '{path}': {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RemoveTargetAsync(ScanTarget? target)
    {
        if (target != null && Targets.Remove(target)) await SaveTargetsAsync();
    }

    [RelayCommand]
    public async Task ScanSelectedTargetAsync()
    {
        if (!string.IsNullOrWhiteSpace(SelectedTargetPath))
        {
            await AddPathAsync();
            if (!string.IsNullOrWhiteSpace(SelectedTargetPath)) return;
        }
        if (Targets.Count == 0)
        {
            ScanVerdictText = "Add at least one file or folder to scan.";
            return;
        }
        await StartScanAsync(Targets.ToArray());
    }

    [RelayCommand]
    public async Task QuickScanHomeAsync()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = Path.Combine(home, "Downloads");
        var target = Directory.Exists(downloads) ? downloads : home;
        await StartScanAsync(target, ScanTargetType.Directory);
    }

    [RelayCommand]
    public void CancelScan()
    {
        _scanCts?.Cancel();
    }

    [RelayCommand]
    public void OpenContainingFolder(DisplayScanResult? item)
    {
        if (item != null && !string.IsNullOrWhiteSpace(item.FilePath))
        {
            _platformService.OpenContainingFolder(item.FilePath);
        }
    }

    [RelayCommand]
    public async Task QuarantineItemAsync(DisplayScanResult? item)
    {
        if (item == null || string.IsNullOrWhiteSpace(item.FilePath) || !File.Exists(item.FilePath))
        {
            await _notificationService.ShowAsync("Quarantine", "File not found.", NotificationSeverity.Warning);
            return;
        }

        try
        {
            await _quarantineService.QuarantineFileAsync(item.FilePath, item.ThreatName);
            await _notificationService.ShowAsync("Quarantined", $"Moved {Path.GetFileName(item.FilePath)} to quarantine.");
        }
        catch (Exception ex)
        {
            await _notificationService.ShowAsync("Quarantine Error", ex.Message, NotificationSeverity.Error);
        }
    }

    public Task StartScanAsync(string targetPath, ScanTargetType targetType, ScanOrigin origin = ScanOrigin.OnDemand)
        => string.IsNullOrWhiteSpace(targetPath) ? Task.CompletedTask
            : StartScanAsync([new ScanTarget { Path = targetPath, Type = targetType }], origin);

    private async Task StartScanAsync(IReadOnlyList<ScanTarget> targets, ScanOrigin origin = ScanOrigin.OnDemand)
    {
        if (IsScanning || targets.Count == 0) return;

        IsScanning = true;
        var targetPath = string.Join(", ", targets.Select(t => t.Path));
        Results.Clear();
        CurrentSummary = null;
        ScanVerdictText = "Scanning in progress...";
        ScannedFilesCount = 0;
        CurrentScanningFile = targetPath;

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();

        var settings = await _settingsService.LoadSettingsAsync();
        var profile = new ScanProfile
        {
            Recursive = true,
            HeuristicAlerts = HeuristicAlerts || settings.HeuristicAlerts,
            ScanEncryptedArchives = ScanEncrypted || settings.ScanEncrypted,
            LeaveTemps = settings.LeaveTemps
        };

        var request = new ScanRequest
        {
            Origin = origin,
            Targets = targets,
            Profile = profile,
            MoveToQuarantine = MoveToQuarantine || settings.MoveToQuarantine,
            QuarantineDirectory = settings.CustomQuarantinePath ?? Path.Combine(_platformService.UserDataDirectory, "Quarantine")
        };

        var progress = new Progress<ScanProgress>(p =>
        {
            CurrentScanningFile = p.CurrentFile;
            ScannedFilesCount = p.ScannedFiles;
            var isInfected = p.StatusMessage.EndsWith("FOUND", StringComparison.OrdinalIgnoreCase);
            var threat = isInfected ? p.StatusMessage[..^"FOUND".Length].Trim() : string.Empty;

            Results.Insert(0, new DisplayScanResult
            {
                FilePath = p.CurrentFile,
                Status = p.StatusMessage,
                IsInfected = isInfected,
                ThreatName = threat
            });
        });

        try
        {
            await _historyService.LogEventAsync("Scan", $"Scan started for: {targetPath}");
            var result = await _scanCoordinator.QueueAsync(request, progress, _scanCts.Token);

            CurrentSummary = result.Statistics;
            if (int.TryParse(CurrentSummary?.ScannedFiles, out var scannedFiles))
            {
                ScannedFilesCount = scannedFiles;
            }
            ScanVerdictText = result.Verdict switch
            {
                ScanVerdict.Clean => "Scan complete. No threats found.",
                ScanVerdict.Infected => $"Threats detected. Found {result.Detections.Count} infected item(s).",
                ScanVerdict.Cancelled => $"Scan cancelled. Some targets may be incomplete. {result.Detections.Count} threat(s) detected.",
                _ => $"Scan failed (exit code {result.ExitCode}). {string.Join(" ", result.Errors.Take(3))}"
            };
            if (result.Verdict == ScanVerdict.Infected && result.Errors.Count > 0)
            {
                ScanVerdictText += $" {string.Join(" ", result.Errors.Take(3))}";
            }

            if (result.Verdict == ScanVerdict.Infected)
            {
                await _notificationService.ShowAsync("Threat Detected!", $"Found {result.Detections.Count} threat(s) during scan.", NotificationSeverity.ThreatDetected);
            }
            else if (result.Verdict == ScanVerdict.Clean)
            {
                await _notificationService.ShowAsync("Scan Finished", "No threats found in the scanned files.");
            }
        }
        catch (OperationCanceledException)
        {
            ScanVerdictText = "Scan Cancelled.";
        }
        catch (Exception ex)
        {
            ScanVerdictText = $"Scan failed: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
            _scanCts?.Dispose();
            _scanCts = null;
        }
    }
}
