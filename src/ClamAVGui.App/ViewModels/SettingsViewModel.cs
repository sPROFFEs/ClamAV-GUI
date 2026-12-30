using ClamAVGui.App.Services;
using ClamAVGui.Core.Configuration;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Scanning;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed record RetentionPeriod(int Days, string Label);

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly ulong? _totalPhysicalMemory;
    private ApplicationSettings? _loadedSettings;
    private readonly IClamAvBinaryLocator _binaryLocator;
    private readonly IStartupService _startupService;
    private readonly IFileDialogService _fileDialogService;
    private readonly INotificationService _notificationService;
    private readonly IClamAvInstallerService _installerService;
    private readonly IAppUpdateService _appUpdateService;
    private readonly IProcessRunner _processRunner;
    private readonly IClamAvDaemon _daemon;
    private readonly IWindowsEventLogSetup? _eventLogSetup;
    private readonly ISignatureUpdateScheduler? _updateScheduler;
    private IVersionedClamAvInstallerService? VersionedInstaller => _installerService as IVersionedClamAvInstallerService;

    [ObservableProperty]
    private string _customClamAvPath = string.Empty;

    [ObservableProperty]
    private string _customDatabaseDirectory = string.Empty;

    [ObservableProperty]
    private string _customQuarantinePath = string.Empty;

    [ObservableProperty]
    private bool _autoUpdateDefinitions;

    [ObservableProperty] private bool _updateDefinitionsEveryTwoDays;
    [ObservableProperty] private bool _updateDefinitionsBeforeScheduledScan;
    [ObservableProperty] private bool _writeThreatsToWindowsEventLog;
    [ObservableProperty] private string _proxyUrl = string.Empty;
    [ObservableProperty] private RetentionPeriod? _historyRetention;
    [ObservableProperty] private RetentionPeriod? _quarantineRetention;

    public bool SupportsWindowsEventLog => _eventLogSetup != null;
    public IReadOnlyList<RetentionPeriod> RetentionPeriods { get; } =
    [
        new(0, "Keep everything"), new(3, "3 days"), new(7, "1 week"), new(14, "2 weeks"),
        new(30, "30 days"), new(90, "90 days")
    ];

    [ObservableProperty]
    private bool _minimizeToTray;

    public bool HasTray => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
    public IReadOnlyList<string> Themes { get; } = ["Dark", "Light", "System"];
    [ObservableProperty] private string _theme = "Dark";
    [ObservableProperty] private bool _startMonitoring;
    [ObservableProperty] private bool _minimizeOnCloseEnabled;

    private void ApplyAppearance(ApplicationSettings settings)
    {
        MinimizeOnCloseEnabled = settings.MinimizeToTray;
        if (Avalonia.Application.Current is { } app)
            app.RequestedThemeVariant = settings.Theme switch
            {
                "Light" => Avalonia.Styling.ThemeVariant.Light,
                "System" => Avalonia.Styling.ThemeVariant.Default,
                _ => Avalonia.Styling.ThemeVariant.Dark
            };
    }

    [ObservableProperty]
    private bool _startOnLogin;

    [ObservableProperty]
    private bool _moveToQuarantine;

    [ObservableProperty]
    private bool _heuristicAlerts;

    [ObservableProperty]
    private bool _scanEncrypted;

    [ObservableProperty]
    private bool _leaveTemps;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScanConcurrencyDescription))]
    private bool _bypassScanMemoryLimit;

    public string ScanConcurrencyDescription
    {
        get
        {
            var memory = _totalPhysicalMemory is { } bytes
                ? $"{bytes / (1024d * 1024 * 1024):F1} GB detected"
                : "System memory could not be detected";
            var limit = ScanConcurrencyPolicy.GetMaxParallelTargets(_totalPhysicalMemory, BypassScanMemoryLimit);
            return $"{memory}. Up to {limit} targets can run at once.";
        }
    }

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallEngine))]
    [NotifyPropertyChangedFor(nameof(CanCheckEngineVersions))]
    [NotifyPropertyChangedFor(nameof(ShowCancelEngineInstall))]
    [NotifyPropertyChangedFor(nameof(CanUseDownloadedEngine))]
    [NotifyPropertyChangedFor(nameof(CanRefreshDownloadedEngines))]
    private bool _isInstallingEngine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallEngine))]
    [NotifyPropertyChangedFor(nameof(CanCheckEngineVersions))]
    private bool _isCheckingEngineVersions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DownloadedEngineWarning))]
    private IReadOnlyList<ClamAvEngineRelease> _engineReleases = Array.Empty<ClamAvEngineRelease>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallEngine))]
    [NotifyPropertyChangedFor(nameof(EngineUpdateStatus))]
    private ClamAvEngineRelease? _selectedEngineRelease;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineUpdateStatus))]
    private Version? _installedEngineVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseDownloadedEngine))]
    private string? _activeEngineDirectory;

    [ObservableProperty]
    private IReadOnlyList<ClamAvLocalEngine> _downloadedEngines = Array.Empty<ClamAvLocalEngine>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseDownloadedEngine))]
    [NotifyPropertyChangedFor(nameof(DownloadedEngineWarning))]
    private ClamAvLocalEngine? _selectedDownloadedEngine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUseDownloadedEngine))]
    [NotifyPropertyChangedFor(nameof(CanRefreshDownloadedEngines))]
    [NotifyPropertyChangedFor(nameof(CanInstallEngine))]
    private bool _isManagingDownloadedEngines;

    [ObservableProperty]
    private string _downloadedEngineStatus = string.Empty;

    [ObservableProperty]
    private string _installedEngineText = "Checking active engine…";

    [ObservableProperty]
    private string _engineInstallStatus = string.Empty;

    [ObservableProperty]
    private bool _isCheckingAppUpdates;

    [ObservableProperty]
    private string _appUpdateStatusMessage = string.Empty;

    [ObservableProperty]
    private AppReleaseInfo? _availableAppRelease;

    public string CurrentAppVersion => _appUpdateService.CurrentVersion;
    public string RecommendedInstallCommand => _installerService.RecommendedCommandOrMethod;
    public bool HasEngineVersionSelector => VersionedInstaller != null;
    public bool ShowCancelEngineInstall => HasEngineVersionSelector && IsInstallingEngine;
    public bool CanCheckEngineVersions => HasEngineVersionSelector && _installerService.SupportsAutomaticInstallation &&
        !IsCheckingEngineVersions && !IsInstallingEngine;
    public bool CanInstallEngine => _installerService.SupportsAutomaticInstallation &&
        !IsCheckingEngineVersions && !IsInstallingEngine && !IsManagingDownloadedEngines &&
        (!HasEngineVersionSelector || SelectedEngineRelease != null);
    public bool CanRefreshDownloadedEngines => HasEngineVersionSelector && !IsManagingDownloadedEngines && !IsInstallingEngine;
    public bool CanUseDownloadedEngine => CanRefreshDownloadedEngines && SelectedDownloadedEngine is { } engine &&
        !string.Equals(engine.Directory, ActiveEngineDirectory, StringComparison.OrdinalIgnoreCase);
    public string DownloadedEngineWarning
    {
        get
        {
            if (SelectedDownloadedEngine is not { } installed) return string.Empty;
            var patch = EngineReleases.FirstOrDefault(release => release.Version.Major == installed.Version.Major &&
                release.Version.Minor == installed.Version.Minor && release.Version > installed.Version);
            if (patch != null) return $"A newer patch, ClamAV {patch.Version}, is available for this release line.";
            return installed.IsLegacy ? "This copy was installed by an older GUI. Check for engine updates." : string.Empty;
        }
    }
    public string EngineUpdateStatus
    {
        get
        {
            if (SelectedEngineRelease is not { } selected || InstalledEngineVersion is not { } installed)
                return string.Empty;
            if (selected.Version == installed)
                return "The active engine has the selected version. You can reinstall the native package.";
            if (selected.Version < installed)
                return "Installing this channel switches to an earlier version.";
            return $"ClamAV {selected.Version} is available to replace {installed}.";
        }
    }
    public event Func<Task>? EngineSettingsSaved;

    public SettingsViewModel(
        ISettingsService settingsService,
        IClamAvBinaryLocator binaryLocator,
        IStartupService startupService,
        IFileDialogService fileDialogService,
        INotificationService notificationService,
        IClamAvInstallerService installerService,
        IAppUpdateService appUpdateService,
        IProcessRunner processRunner,
        IClamAvDaemon daemon,
        IWindowsEventLogSetup? eventLogSetup = null,
        ISignatureUpdateScheduler? updateScheduler = null,
        ISystemMemoryProvider? memoryProvider = null)
    {
        _settingsService = settingsService;
        _totalPhysicalMemory = (memoryProvider ?? new SystemMemoryProvider()).GetTotalPhysicalBytes();
        _binaryLocator = binaryLocator;
        _startupService = startupService;
        _fileDialogService = fileDialogService;
        _notificationService = notificationService;
        _installerService = installerService;
        _appUpdateService = appUpdateService;
        _processRunner = processRunner;
        _daemon = daemon;
        _eventLogSetup = eventLogSetup;
        _updateScheduler = updateScheduler;
    }

    [RelayCommand]
    public async Task LoadSettingsAsync()
    {
        ApplicationSettings s;
        try { s = await _settingsService.LoadSettingsAsync(); }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
            await _notificationService.ShowAsync("Settings", StatusMessage, NotificationSeverity.Error);
            return;
        }
        _loadedSettings = s;
        CustomClamAvPath = s.CustomClamAvPath ?? string.Empty;
        CustomDatabaseDirectory = s.CustomDatabaseDirectory ?? string.Empty;
        CustomQuarantinePath = s.CustomQuarantinePath ?? string.Empty;
        AutoUpdateDefinitions = s.AutoUpdateDefinitions;
        UpdateDefinitionsEveryTwoDays = s.UpdateDefinitionsEveryTwoDays;
        UpdateDefinitionsBeforeScheduledScan = s.UpdateDefinitionsBeforeScheduledScan;
        WriteThreatsToWindowsEventLog = s.WriteThreatsToWindowsEventLog;
        ProxyUrl = s.ProxyUrl ?? string.Empty;
        HistoryRetention = RetentionPeriods.FirstOrDefault(period => period.Days == s.HistoryRetentionDays) ?? RetentionPeriods[0];
        QuarantineRetention = RetentionPeriods.FirstOrDefault(period => period.Days == s.QuarantineRetentionDays) ?? RetentionPeriods[0];
        MinimizeToTray = s.MinimizeToTray;
        StartMonitoring = s.StartMonitoring;
        Theme = Themes.Contains(s.Theme) ? s.Theme : "Dark";
        ApplyAppearance(s);
        MoveToQuarantine = s.MoveToQuarantine;
        HeuristicAlerts = s.HeuristicAlerts;
        ScanEncrypted = s.ScanEncrypted;
        LeaveTemps = s.LeaveTemps;
        BypassScanMemoryLimit = s.BypassScanMemoryLimit;

        StartOnLogin = await _startupService.IsStartOnLoginEnabledAsync();
    }

    [RelayCommand]
    public async Task CheckAppUpdatesAsync()
    {
        IsCheckingAppUpdates = true;
        AppUpdateStatusMessage = "Checking GitHub for new releases...";
        AvailableAppRelease = null;

        try
        {
            var release = await _appUpdateService.CheckForUpdatesAsync();
            if (release != null && !string.Equals(release.TagName, CurrentAppVersion, StringComparison.OrdinalIgnoreCase))
            {
                AvailableAppRelease = release;
                AppUpdateStatusMessage = $"New version {release.TagName} is available!";
                await _notificationService.ShowAsync("App Update Available", $"Version {release.TagName} is ready to install.");
            }
            else
            {
                AppUpdateStatusMessage = $"ClamAV GUI is up to date ({CurrentAppVersion}).";
            }
        }
        catch (Exception ex)
        {
            AppUpdateStatusMessage = $"Could not check updates: {ex.Message}";
        }
        finally
        {
            IsCheckingAppUpdates = false;
        }
    }

    [RelayCommand]
    public async Task ApplyAppUpdateAsync()
    {
        if (AvailableAppRelease == null) return;
        AppUpdateStatusMessage = "Applying update...";

        var progress = new Progress<string>(msg =>
        {
            AppUpdateStatusMessage = msg;
        });

        await _appUpdateService.ApplyUpdateAndRestartAsync(AvailableAppRelease, progress);
    }

    [RelayCommand]
    public async Task RefreshEnginePanelAsync()
    {
        await RefreshDownloadedEnginesAsync();
        await CheckEngineVersionsAsync();
    }

    [RelayCommand]
    public async Task RefreshDownloadedEnginesAsync()
    {
        if (!CanRefreshDownloadedEngines) return;
        IsManagingDownloadedEngines = true;
        try
        {
            await LoadDownloadedEnginesAsync();
        }
        catch (Exception ex)
        {
            DownloadedEngineStatus = $"Could not list downloaded engines. {ex.Message}";
        }
        finally
        {
            IsManagingDownloadedEngines = false;
        }
    }

    private async Task LoadDownloadedEnginesAsync()
    {
        if (VersionedInstaller is not { } installer) return;
        await RefreshInstalledEngineAsync();
        var selectedPath = SelectedDownloadedEngine?.Directory;
        DownloadedEngines = await installer.GetInstalledEnginesAsync();
        SelectedDownloadedEngine = DownloadedEngines.FirstOrDefault(engine =>
            string.Equals(engine.Directory, selectedPath, StringComparison.OrdinalIgnoreCase))
            ?? DownloadedEngines.FirstOrDefault(engine =>
                string.Equals(engine.Directory, ActiveEngineDirectory, StringComparison.OrdinalIgnoreCase))
            ?? DownloadedEngines.FirstOrDefault();
        DownloadedEngineStatus = DownloadedEngines.Count == 0 ? "No engines downloaded by this app." : string.Empty;
    }

    [RelayCommand]
    public async Task UseDownloadedEngineAsync()
    {
        if (!CanUseDownloadedEngine || SelectedDownloadedEngine is not { } selected ||
            VersionedInstaller is not { } installer) return;

        IsManagingDownloadedEngines = true;
        try
        {
            if (await IsAppDaemonRunningAsync())
            {
                DownloadedEngineStatus = "Stop the ClamAV daemon started by this app before switching engines.";
                return;
            }

            var engine = await installer.ActivateInstalledEngineAsync(selected.Directory);
            CustomClamAvPath = engine.Directory;
            _loadedSettings = _loadedSettings?.WithActivatedEngine(engine.Directory);
            SetActiveEngine(engine.Directory, engine.Version, Path.Combine(engine.Directory, "clamscan.exe"));
            DownloadedEngineStatus = $"Now using {engine.Label}.";
            if (EngineSettingsSaved != null) await EngineSettingsSaved();
        }
        catch (Exception ex)
        {
            DownloadedEngineStatus = $"Could not switch engines. {ex.Message}";
        }
        finally
        {
            IsManagingDownloadedEngines = false;
        }
    }

    private async Task<bool> IsAppDaemonRunningAsync(CancellationToken cancellationToken = default) =>
        _daemon.CurrentInstance != null && (await _daemon.CheckHealthAsync(cancellationToken)).OwnedByApplication;

    [RelayCommand]
    public async Task CheckEngineVersionsAsync()
    {
        if (!CanCheckEngineVersions || VersionedInstaller is not { } installer) return;
        IsCheckingEngineVersions = true;
        var channel = SelectedEngineRelease?.Channel;
        try
        {
            EngineInstallStatus = "Checking available engine versions from Cisco Talos…";
            EngineReleases = await installer.GetReleasesAsync();
            channel ??= InstalledEngineVersion is { } installed && installed >= new Version(1, 5)
                ? ClamAvEngineChannel.Stable
                : ClamAvEngineChannel.LongTermSupport;
            SelectedEngineRelease = EngineReleases.FirstOrDefault(release => release.Channel == channel)
                ?? EngineReleases.FirstOrDefault();
            EngineInstallStatus = string.Empty;
        }
        catch (Exception ex)
        {
            EngineReleases = Array.Empty<ClamAvEngineRelease>();
            SelectedEngineRelease = null;
            EngineInstallStatus = $"Could not check engine versions. {ex.Message}";
        }
        finally
        {
            IsCheckingEngineVersions = false;
        }
    }

    private async Task RefreshInstalledEngineAsync()
    {
        var settings = await _settingsService.LoadSettingsAsync();
        var installation = await _binaryLocator.FindInstallationAsync(settings);
        ActiveEngineDirectory = installation?.RootDirectory;
        InstalledEngineVersion = null;
        if (installation == null)
        {
            InstalledEngineText = "No active ClamAV engine detected.";
            return;
        }

        try
        {
            var version = await _processRunner.ReadClamAvVersionAsync(installation.ClamScanPath);
            SetActiveEngine(installation.RootDirectory, version, installation.ClamScanPath);
        }
        catch (Exception)
        {
            InstalledEngineText = $"Could not read the version of {installation.ClamScanPath}.";
        }
    }

    private void SetActiveEngine(string? directory, Version version, string scannerPath)
    {
        ActiveEngineDirectory = directory;
        InstalledEngineVersion = version;
        InstalledEngineText = $"Active engine: ClamAV {version}  ·  {scannerPath}";
    }

    [RelayCommand(IncludeCancelCommand = true)]
    public async Task InstallEngineAsync(CancellationToken cancellationToken)
    {
        if (!CanInstallEngine) return;
        var selected = SelectedEngineRelease;
        IsInstallingEngine = true;
        EngineInstallStatus = "Initiating ClamAV installation...";

        var progress = new Progress<string>(msg =>
        {
            EngineInstallStatus = msg;
        });

        try
        {
            if (selected != null && await IsAppDaemonRunningAsync(cancellationToken))
            {
                EngineInstallStatus = "Stop the ClamAV daemon started by this app before switching engines.";
                return;
            }

            var success = selected != null && VersionedInstaller is { } installer
                ? await installer.InstallAsync(selected.Channel, progress, cancellationToken)
                : await _installerService.InstallAsync(progress);
            if (success)
            {
                await LoadSettingsAsync();
                var installation = await _binaryLocator.FindInstallationAsync(CustomClamAvPath);
                if (installation == null)
                {
                    EngineInstallStatus = "Package manager finished, but clamscan was not found. Check the installation and try Auto-Detect.";
                    await _notificationService.ShowAsync("ClamAV Engine", EngineInstallStatus, NotificationSeverity.Warning);
                    return;
                }

                if (HasEngineVersionSelector)
                {
                    await LoadDownloadedEnginesAsync();
                    if (selected != null && InstalledEngineVersion is { } version && version != selected.Version)
                    {
                        var current = selected with { Version = version };
                        EngineReleases = EngineReleases.Select(release => release.Channel == current.Channel ? current : release).ToArray();
                        SelectedEngineRelease = current;
                    }
                    EngineInstallStatus = ClamAvDatabase.Inspect(installation.DatabaseDirectory) == DatabaseStatus.Available
                        ? "ClamAV engine installed."
                        : "ClamAV engine installed. Run a signature update to download the database.";
                }
                else
                {
                    EngineInstallStatus = $"ClamAV detected at {installation.ClamScanPath}. You can start scanning now.";
                }
                if (EngineSettingsSaved != null) await EngineSettingsSaved();
                await _notificationService.ShowAsync("ClamAV Engine", EngineInstallStatus);
            }
            else
            {
                await _notificationService.ShowAsync("ClamAV Engine", EngineInstallStatus, NotificationSeverity.Warning);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            EngineInstallStatus = "Engine installation cancelled.";
        }
        catch (Exception ex)
        {
            EngineInstallStatus = $"Installation failed: {ex.Message}";
            await _notificationService.ShowAsync("Engine Install Error", ex.Message, NotificationSeverity.Error);
        }
        finally
        {
            IsInstallingEngine = false;
        }
    }

    [RelayCommand]
    public async Task AutoDetectClamAvAsync()
    {
        var installation = await _binaryLocator.FindInstallationAsync();
        if (installation != null && !string.IsNullOrWhiteSpace(installation.RootDirectory))
        {
            CustomClamAvPath = installation.RootDirectory;
            StatusMessage = $"Found {installation.ClamScanPath}. Select Save settings to use this location.";
        }
        else
        {
            StatusMessage = "Could not find ClamAV in standard paths. Please specify directory manually or click 'Install ClamAV Engine'.";
            await _notificationService.ShowAsync("Auto-Detect", StatusMessage, NotificationSeverity.Warning);
        }
    }

    [RelayCommand]
    public async Task BrowseClamAvPathAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Select ClamAV Binary Directory");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            CustomClamAvPath = folder;
        }
    }

    [RelayCommand]
    public async Task BrowseQuarantinePathAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Select Quarantine Directory");
        if (!string.IsNullOrWhiteSpace(folder))
        {
            CustomQuarantinePath = folder;
        }
    }

    [RelayCommand]
    public async Task SaveSettingsAsync()
    {
        try { await SaveCoreAsync(); }
        catch (Exception ex)
        {
            StatusMessage = $"Could not apply settings. {ex.Message}";
            await _notificationService.ShowAsync("Settings", StatusMessage, NotificationSeverity.Error);
        }
    }

    private async Task SaveCoreAsync()
    {
        if (IsInstallingEngine || IsManagingDownloadedEngines) return;
        var s = (_loadedSettings ?? await _settingsService.LoadSettingsAsync()) with { };
        if (!string.IsNullOrWhiteSpace(CustomQuarantinePath) &&
            (!Path.IsPathFullyQualified(CustomQuarantinePath.Trim()) || File.Exists(CustomQuarantinePath.Trim())))
            throw new ArgumentException("Choose an absolute folder path for quarantine.");
        var databaseDirectory = CustomDatabaseDirectory.Trim();
        if (databaseDirectory.Length > 0 &&
            (!Path.IsPathFullyQualified(databaseDirectory) || !Directory.Exists(databaseDirectory) ||
             databaseDirectory.IndexOfAny(new[] { '\r', '\n', '"' }) >= 0))
        {
            StatusMessage = "Choose an existing signature database folder with a valid absolute path.";
            await _notificationService.ShowAsync("Settings", StatusMessage, NotificationSeverity.Warning);
            return;
        }

        try
        {
            s.ProxyUrl = ProxyNetwork.Parse(ProxyUrl)?.AbsoluteUri;
            if (WriteThreatsToWindowsEventLog && !s.WriteThreatsToWindowsEventLog && _eventLogSetup != null)
            {
                await _eventLogSetup.EnableAsync();
            }
            if (_updateScheduler != null && s.UpdateDefinitionsEveryTwoDays != UpdateDefinitionsEveryTwoDays)
            {
                await _updateScheduler.SetEveryTwoDaysAsync(UpdateDefinitionsEveryTwoDays);
            }
        }
        catch (Exception ex)
        {
            WriteThreatsToWindowsEventLog = s.WriteThreatsToWindowsEventLog;
            StatusMessage = $"Could not save settings. {ex.Message}";
            await _notificationService.ShowAsync("Settings", StatusMessage, NotificationSeverity.Warning);
            return;
        }

        s.CustomClamAvPath = string.IsNullOrWhiteSpace(CustomClamAvPath) ? null : CustomClamAvPath.Trim();
        s.CustomDatabaseDirectory = databaseDirectory.Length == 0 ? null : databaseDirectory;
        s.CustomQuarantinePath = string.IsNullOrWhiteSpace(CustomQuarantinePath) ? null : CustomQuarantinePath.Trim();
        s.AutoUpdateDefinitions = AutoUpdateDefinitions;
        s.UpdateDefinitionsEveryTwoDays = UpdateDefinitionsEveryTwoDays;
        s.UpdateDefinitionsBeforeScheduledScan = UpdateDefinitionsBeforeScheduledScan;
        s.WriteThreatsToWindowsEventLog = WriteThreatsToWindowsEventLog;
        s.HistoryRetentionDays = HistoryRetention?.Days ?? 0;
        s.QuarantineRetentionDays = QuarantineRetention?.Days ?? 0;
        s.MinimizeToTray = MinimizeToTray;
        s.Theme = Theme;
        s.StartMonitoring = StartMonitoring;
        s.MoveToQuarantine = MoveToQuarantine;
        s.HeuristicAlerts = HeuristicAlerts;
        s.ScanEncrypted = ScanEncrypted;
        s.LeaveTemps = LeaveTemps;
        s.BypassScanMemoryLimit = BypassScanMemoryLimit;

        await _settingsService.SaveSettingsAsync(s);
        var requestedStartup = StartOnLogin;
        await LoadSettingsAsync();
        StartOnLogin = requestedStartup;
        s = _loadedSettings ?? s;
        var startupFailed = false;
        if (await _startupService.IsStartOnLoginEnabledAsync() != StartOnLogin)
        {
            await _startupService.SetStartOnLoginAsync(StartOnLogin);
            if (await _startupService.IsStartOnLoginEnabledAsync() != StartOnLogin)
                startupFailed = true;
        }
        if (HasEngineVersionSelector) await RefreshInstalledEngineAsync();
        if (EngineSettingsSaved != null) await EngineSettingsSaved();

        var installation = await _binaryLocator.FindInstallationAsync(s);
        StatusMessage = installation != null
            ? $"Settings saved. {ClamAvDatabase.Describe(ClamAvDatabase.Inspect(installation.DatabaseDirectory))}."
            : "Settings saved. ClamAV was not found.";

        if (startupFailed) StatusMessage += " Could not change the login registration.";
        await _notificationService.ShowAsync("Settings", StatusMessage);
    }

    [RelayCommand]
    public async Task BrowseDatabaseDirectoryAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Select signature database folder");
        if (!string.IsNullOrWhiteSpace(folder)) CustomDatabaseDirectory = folder;
    }
}
