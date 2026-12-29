using System.Collections.ObjectModel;
using Avalonia.Threading;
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
    public bool Quarantined { get; init; }
    public string ThreatName { get; init; } = string.Empty;
}

public sealed partial class ScanViewModel : ViewModelBase
{
    private readonly IScanCoordinator _scanCoordinator;
    private readonly IFileDialogService _fileDialogService;
    private readonly IPlatformService _platformService;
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

    [ObservableProperty]
    private List<DisplayScanResult> _results = [];

    public ObservableCollection<ScanTarget> Targets { get; } = new();

    public void ApplyDefaults(SettingsViewModel settings)
    {
        HeuristicAlerts = settings.HeuristicAlerts;
        ScanEncrypted = settings.ScanEncrypted;
        MoveToQuarantine = settings.MoveToQuarantine;
    }

    public ScanViewModel(
        IScanCoordinator scanCoordinator,
        IFileDialogService fileDialogService,
        IPlatformService platformService,
        ISettingsService settingsService,
        IQuarantineService quarantineService,
        INotificationService notificationService)
    {
        _scanCoordinator = scanCoordinator;
        _fileDialogService = fileDialogService;
        _platformService = platformService;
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
        var downloads = _platformService.DownloadsDirectory;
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
            Results = Results.Select(row => row.FilePath == item.FilePath
                ? row with { IsInfected = false, Quarantined = true, Status = $"Quarantined · {row.ThreatName}" } : row).ToList();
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

    public Task ActiveScan { get; private set; } = Task.CompletedTask;

    public Task StartTargetsAsync(IReadOnlyList<string> paths, ScanOrigin origin = ScanOrigin.OnDemand)
    {
        if (paths.Count == 0) return Task.CompletedTask;
        return BeginScanAsync(token => Task.Run<IReadOnlyList<ScanTarget>>(() => paths
            .Select(Path.GetFullPath)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Select(path => new ScanTarget
            {
                Path = path,
                Type = Directory.Exists(path) ? ScanTargetType.Directory : ScanTargetType.File
            }).ToArray(), token),
            paths.Count == 1 ? paths[0] : $"{paths.Count} targets", origin);
    }

    private Task StartScanAsync(IReadOnlyList<ScanTarget> targets, ScanOrigin origin = ScanOrigin.OnDemand)
    {
        if (targets.Count == 0) return Task.CompletedTask;
        return BeginScanAsync(_ => Task.FromResult(targets),
            targets.Count == 1 ? targets[0].Path : $"{targets.Count} targets", origin);
    }

    private Task BeginScanAsync(Func<CancellationToken, Task<IReadOnlyList<ScanTarget>>> resolveTargets,
        string label, ScanOrigin origin)
    {
        if (IsScanning) return Task.CompletedTask;
        IsScanning = true;
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        return ActiveScan = RunScanAsync(resolveTargets, label, origin);
    }

    private async Task RunScanAsync(Func<CancellationToken, Task<IReadOnlyList<ScanTarget>>> resolveTargets,
        string label, ScanOrigin origin)
    {
        var scanCts = _scanCts!;
        Results = [];
        CurrentSummary = null;
        ScanVerdictText = "Scanning in progress...";
        ScannedFilesCount = 0;
        CurrentScanningFile = label;

        var progress = new LiveResults();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => progress.Refresh(this);
        try
        {
            var targets = await resolveTargets(scanCts.Token);
            scanCts.Token.ThrowIfCancellationRequested();
            var settings = await _settingsService.LoadSettingsAsync(scanCts.Token);
            var request = new ScanRequest
            {
                Origin = origin,
                Targets = targets,
                Profile = new ScanProfile
                {
                    Recursive = true,
                    HeuristicAlerts = HeuristicAlerts,
                    ScanEncryptedArchives = ScanEncrypted,
                    LeaveTemps = settings.LeaveTemps
                },
                MoveToQuarantine = MoveToQuarantine,
                QuarantineDirectory = settings.CustomQuarantinePath ?? Path.Combine(_platformService.UserDataDirectory, "Quarantine")
            };

            timer.Start();
            var result = await _scanCoordinator.QueueAsync(request, progress, scanCts.Token);
            timer.Stop();
            progress.Refresh(this, result);
            CurrentSummary = result.Statistics;
            if (int.TryParse(CurrentSummary?.ScannedFiles, out var scannedFiles))
                ScannedFilesCount = scannedFiles;

            ScanVerdictText = result.Verdict switch
            {
                ScanVerdict.Clean when result.Errors.Count > 0 => "Scan completed with warnings.",
                ScanVerdict.Clean => "Scan complete. No threats found.",
                ScanVerdict.Infected => $"Threats detected. Found {result.Detections.Count} infected item(s).",
                ScanVerdict.Cancelled => $"Scan cancelled. Some targets may be incomplete. {result.Detections.Count} threat(s) detected.",
                _ => $"Scan failed (exit code {result.ExitCode}). {string.Join(" ", result.Errors.Take(3))}"
            };
            if (result.Detections.Count > 0)
                ScanVerdictText += $" Detections: {result.Detections.Count}. Quarantined: {result.Detections.Count(d => d.Quarantined)}.";
            if (result.Errors.Count > 0)
                ScanVerdictText += $" {string.Join(" ", result.Errors.Take(2))}";
            if (result.ReportSaveError != null)
                ScanVerdictText += $" {result.ReportSaveError}";
            if (result.Verdict == ScanVerdict.Infected || result.Detections.Count > 0)
                await _notificationService.ShowAsync("Threat detected", "Review the results below.", NotificationSeverity.ThreatDetected);
        }
        catch (OperationCanceledException)
        {
            ScanVerdictText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            ScanVerdictText = $"Scan failed: {ex.Message}";
        }
        finally
        {
            timer.Stop();
            scanCts.Dispose();
            if (ReferenceEquals(_scanCts, scanCts)) _scanCts = null;
            IsScanning = false;
        }
    }

    // Receive callbacks directly on the reader thread. Refresh at a fixed cadence
    // instead of scheduling thousands of UI updates for large directory scans.
    private sealed class LiveResults : IProgress<ScanProgress>
    {
        private readonly Queue<ScanProgress> _recent = new();
        private readonly List<ScanProgress> _alerts = [];
        private ScanProgress? _latest;

        public void Report(ScanProgress value)
        {
            lock (_recent)
            {
                _latest = value;
                if (value.StatusMessage == "OK")
                {
                    if (_recent.Count >= 100) _recent.Dequeue();
                    _recent.Enqueue(value);
                }
                else _alerts.Add(value);
            }
        }

        public void Refresh(ScanViewModel view, ScanExecutionResult? result = null)
        {
            ScanProgress? last;
            ScanProgress[] rows;
            lock (_recent)
            {
                last = _latest;
                if (last == null && result == null) return;
                _latest = null;
                rows = _alerts.Concat(_recent.Reverse()).ToArray();
            }
            if (last != null)
            {
                view.CurrentScanningFile = last.CurrentFile;
                view.ScannedFilesCount = last.ScannedFiles;
            }

            var detections = result?.Detections.Select(d => new DisplayScanResult
            {
                FilePath = d.FilePath,
                Status = d.Quarantined ? $"Quarantined · {d.ThreatName}" : $"{d.ThreatName} FOUND",
                Quarantined = d.Quarantined,
                IsInfected = !d.Quarantined,
                ThreatName = d.ThreatName
            }) ?? [];
            view.Results = detections.Concat(rows
                .Where(row => result == null || !row.StatusMessage.EndsWith("FOUND", StringComparison.OrdinalIgnoreCase))
                .Select(row => new DisplayScanResult { FilePath = row.CurrentFile, Status = row.StatusMessage })).ToList();
        }
    }
}
