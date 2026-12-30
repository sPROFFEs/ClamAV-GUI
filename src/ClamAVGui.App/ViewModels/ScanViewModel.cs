using System.Diagnostics;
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

public sealed record TargetProgressRow(string Path, ScanTargetState State, int Files, int Infected, int? Total)
{
    public string Done => State switch
    {
        ScanTargetState.Queued => "0%",
        ScanTargetState.Counting => "—",
        ScanTargetState.Completed => "100%",
        ScanTargetState.Failed or ScanTargetState.Cancelled => "—",
        _ when Total is > 0 => $"{Math.Min(99, Files * 100L / Total.Value)}%",
        _ => "—"
    };
    public string FileCount => $"{Files:N0} / {(Total?.ToString("N0") ?? "—")}";
    public string Status => State == ScanTargetState.Completed && Infected > 0
        ? "Completed · threats found" : State == ScanTargetState.Starting ? "Starting scanner…"
        : State == ScanTargetState.Counting ? "Counting files…" : State.ToString();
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

    [ObservableProperty]
    private List<DisplayScanResult> _detailedResults = [];

    public ObservableCollection<ScanTarget> Targets { get; } = new();
    public ObservableCollection<TargetProgressRow> TargetProgress { get; } = new();
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUntrackedScans))]
    private int _untrackedScanCount;

    [ObservableProperty]
    private string _untrackedScanIds = string.Empty;

    public bool HasUntrackedScans => UntrackedScanCount > 0;
    private DispatcherTimer? _untrackedScanTimer;

    [RelayCommand]
    public void RefreshUntrackedScans()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var processes = Process.GetProcessesByName("clamscan");
            var ids = new List<int>();
            foreach (var process in processes)
            {
                using (process)
                {
                    try
                    {
                        if (!process.HasExited && !OwnedProcessLifetime.IsTracked(process.Id))
                            ids.Add(process.Id);
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            ids.Sort();
            UntrackedScanIds = string.Join(", ", ids);
            UntrackedScanCount = ids.Count;
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public int MaxTargets => ScanLimits.MaxOnDemandTargets;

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
        if (OperatingSystem.IsWindows())
        {
            RefreshUntrackedScans();
            _untrackedScanTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _untrackedScanTimer.Tick += (_, _) => RefreshUntrackedScans();
            _untrackedScanTimer.Start();
        }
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
                if (!AddTarget(target.Path, target.Type)) break;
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

    private bool AddTarget(string path, ScanTargetType type)
    {
        var fullPath = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (Targets.Any(t => string.Equals(t.Path, fullPath, comparison))) return true;
        if (Targets.Count >= MaxTargets)
        {
            ScanVerdictText = $"A scan can contain at most {MaxTargets} targets. Remove one to add another.";
            return false;
        }
        Targets.Add(new ScanTarget { Path = fullPath, Type = type });
        return true;
    }

    [RelayCommand]
    public async Task BrowseFileAsync()
    {
        var files = await _fileDialogService.SelectFilesAsync("Add files to scan");
        foreach (var file in files) if (!AddTarget(file, ScanTargetType.File)) break;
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
            bool added;
            if (isShareRoot)
                added = AddTarget(fullPath, ScanTargetType.Directory);
            else
            {
                var attributes = await Task.Run(() => File.GetAttributes(fullPath));
                added = AddTarget(fullPath, attributes.HasFlag(FileAttributes.Directory)
                    ? ScanTargetType.Directory : ScanTargetType.File);
            }
            if (!added) return;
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
            DisplayScanResult MarkQuarantined(DisplayScanResult row) => row.FilePath == item.FilePath
                ? row with { IsInfected = false, Quarantined = true, Status = $"Quarantined · {row.ThreatName}" } : row;
            Results = Results.Select(MarkQuarantined).ToList();
            DetailedResults = DetailedResults.Select(MarkQuarantined).ToList();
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
        if (origin != ScanOrigin.Monitoring && paths.Count > MaxTargets)
        {
            ScanVerdictText = $"A scan can contain at most {MaxTargets} targets.";
            return Task.CompletedTask;
        }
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

    public Task StartScheduledTargetsAsync(IReadOnlyList<string> paths) =>
        StartScanAsync(paths.Select(path => new ScanTarget { Path = path, Type = ScanTargetType.Directory }).ToArray(),
            ScanOrigin.Scheduled);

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
        DetailedResults = [];
        TargetProgress.Clear();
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
            foreach (var target in targets)
                TargetProgress.Add(new(target.Path, ScanTargetState.Queued, 0, 0, target.Type == ScanTargetType.File ? 1 : null));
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
            for (var i = 0; i < TargetProgress.Count; i++)
                if (TargetProgress[i].State is ScanTargetState.Queued or ScanTargetState.Counting or ScanTargetState.Starting or ScanTargetState.Scanning)
                    TargetProgress[i] = TargetProgress[i] with
                    {
                        State = scanCts.IsCancellationRequested ? ScanTargetState.Cancelled : ScanTargetState.Failed
                    };
            scanCts.Dispose();
            if (ReferenceEquals(_scanCts, scanCts)) _scanCts = null;
            IsScanning = false;
        }
    }

    private void UpdateTargetProgress(IEnumerable<ScanTargetProgress> updates)
    {
        foreach (var update in updates)
        {
            for (var i = 0; i < TargetProgress.Count; i++)
            {
                if (TargetProgress[i].Path != update.Path) continue;
                var row = new TargetProgressRow(update.Path, update.State, update.ScannedFiles,
                    update.InfectedFiles, update.TotalFiles);
                if (TargetProgress[i] != row) TargetProgress[i] = row;
                break;
            }
        }
    }

    // Receive callbacks directly on the reader thread. Refresh at a fixed cadence
    // instead of scheduling thousands of UI updates for large directory scans.
    private sealed class LiveResults : IProgress<ScanProgress>
    {
        private readonly Queue<(long Order, ScanProgress Value)> _recent = new();
        private readonly List<(long Order, ScanProgress Value)> _alerts = [];
        private readonly Dictionary<string, ScanTargetProgress> _targetUpdates = new();
        private long _sequence;
        private ScanProgress? _latest;

        public void Report(ScanProgress value)
        {
            lock (_recent)
            {
                if (value.Target != null) _targetUpdates[value.Target.Path] = value.Target;
                if (string.IsNullOrEmpty(value.CurrentFile)) return;
                _latest = value;
                var entry = (++_sequence, value);
                if (value.StatusMessage == "OK")
                {
                    if (_recent.Count >= 1000) _recent.Dequeue();
                    _recent.Enqueue(entry);
                }
                else _alerts.Add(entry);
            }
        }

        public void Refresh(ScanViewModel view, ScanExecutionResult? result = null)
        {
            ScanProgress? last;
            ScanProgress[] rows;
            ScanTargetProgress[] updates;
            lock (_recent)
            {
                last = _latest;
                updates = _targetUpdates.Values.ToArray();
                _targetUpdates.Clear();
                if (last == null && result == null && updates.Length == 0) return;
                _latest = null;
                rows = _alerts.Concat(_recent).OrderByDescending(row => row.Order).Select(row => row.Value).ToArray();
            }
            view.UpdateTargetProgress(updates);
            if (last == null && result == null) return;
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
            var visibleRows = rows
                .Where(row => result == null || !row.StatusMessage.EndsWith("FOUND", StringComparison.OrdinalIgnoreCase));
            DisplayScanResult Display(ScanProgress row) => new()
                { FilePath = row.CurrentFile, Status = row.StatusMessage };
            var cleanCount = 0;
            view.DetailedResults = detections.Concat(visibleRows.Select(Display)).ToList();
            view.Results = detections.Concat(visibleRows
                .Where(row => row.StatusMessage != "OK" || cleanCount++ < 100)
                .Select(Display)).ToList();
        }
    }
}
