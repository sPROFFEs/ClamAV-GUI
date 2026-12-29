using Avalonia.Threading;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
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
    }

    [RelayCommand]
    public async Task BrowseFileAsync()
    {
        var files = await _fileDialogService.SelectFilesAsync("Select files to scan");
        if (files.Count > 0) await StartTargetsAsync(files);
    }

    [RelayCommand]
    public async Task BrowseFolderAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Select Folder to Scan");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            SelectedTargetPath = folder;
            await StartTargetsAsync([folder]);
        }
    }

    [RelayCommand]
    public async Task ScanSelectedTargetAsync()
    {
        if (IsScanning) return;
        var path = SelectedTargetPath.Trim().Trim('"');
        if (Directory.Exists(path) || File.Exists(path))
            await StartTargetsAsync([path]);
        else
            ScanVerdictText = "Enter an existing file or folder path.";
    }

    [RelayCommand]
    public async Task QuickScanHomeAsync()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var downloads = _platformService.DownloadsDirectory;
        var target = Directory.Exists(downloads) ? downloads : home;
        SelectedTargetPath = target;
        await StartTargetsAsync([target]);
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

    public Task ActiveScan { get; private set; } = Task.CompletedTask;

    public Task StartTargetsAsync(IReadOnlyList<string> paths, ScanOrigin origin = ScanOrigin.OnDemand)
    {
        if (IsScanning || paths.Count == 0) return Task.CompletedTask;
        return ActiveScan = ScanAsync(paths, origin);
    }

    private async Task ScanAsync(IReadOnlyList<string> paths, ScanOrigin origin)
    {

        IsScanning = true;
        SelectedTargetPath = paths.Count == 1 ? paths[0] : string.Empty;
        Results = [];
        CurrentSummary = null;
        ScanVerdictText = "Scanning in progress...";
        ScannedFilesCount = 0;
        CurrentScanningFile = paths.Count == 1 ? paths[0] : $"{paths.Count} targets";

        _scanCts?.Cancel();
        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();

        var progress = new LiveResults();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => progress.Refresh(this);
        try
        {
            var settings = await _settingsService.LoadSettingsAsync(_scanCts.Token);
            var request = new ScanRequest
            {
                Origin = origin,
                Targets = paths.Select(Path.GetFullPath).Distinct().Select(path => new ScanTarget
                {
                    Path = path,
                    Type = Directory.Exists(path) ? ScanTargetType.Directory : ScanTargetType.File
                }).ToArray(),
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
            var result = await _scanCoordinator.QueueAsync(request, progress, _scanCts.Token);
            timer.Stop();
            progress.Refresh(this, result);
            CurrentSummary = result.Statistics;
            if (int.TryParse(CurrentSummary?.ScannedFiles, out var scannedFiles))
                ScannedFilesCount = scannedFiles;

            ScanVerdictText = result.Verdict switch
            {
                ScanVerdict.Clean when result.Errors.Count > 0 => "Scan completed with warnings.",
                ScanVerdict.Clean => "Scan complete. No threats found.",
                ScanVerdict.Infected => "Threats detected.",
                ScanVerdict.Cancelled => "Scan cancelled. Results are partial.",
                _ => $"Scan failed (exit code {result.ExitCode})."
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
            IsScanning = false;
            _scanCts.Dispose();
            _scanCts = null;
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
