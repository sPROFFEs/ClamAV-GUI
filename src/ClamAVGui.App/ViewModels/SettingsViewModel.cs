using ClamAVGui.App.Services;
using ClamAVGui.Core.Configuration;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVGui.App.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settingsService;
    private readonly IClamAvBinaryLocator _binaryLocator;
    private readonly IStartupService _startupService;
    private readonly IFileDialogService _fileDialogService;
    private readonly INotificationService _notificationService;
    private readonly IClamAvInstallerService _installerService;
    private readonly IAppUpdateService _appUpdateService;
    private readonly IProcessRunner _processRunner;
    private readonly IClamAvDaemon _daemon;
    private IVersionedClamAvInstallerService? VersionedInstaller => _installerService as IVersionedClamAvInstallerService;

    [ObservableProperty]
    private string _customClamAvPath = string.Empty;

    [ObservableProperty]
    private string _customDatabaseDirectory = string.Empty;

    [ObservableProperty]
    private string _customQuarantinePath = string.Empty;

    [ObservableProperty]
    private bool _autoUpdateDefinitions;

    [ObservableProperty]
    private bool _minimizeToTray;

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
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallEngine))]
    [NotifyPropertyChangedFor(nameof(CanCheckEngineVersions))]
    [NotifyPropertyChangedFor(nameof(ShowCancelEngineInstall))]
    private bool _isInstallingEngine;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallEngine))]
    [NotifyPropertyChangedFor(nameof(CanCheckEngineVersions))]
    private bool _isCheckingEngineVersions;

    [ObservableProperty]
    private IReadOnlyList<ClamAvEngineRelease> _engineReleases = Array.Empty<ClamAvEngineRelease>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallEngine))]
    [NotifyPropertyChangedFor(nameof(EngineUpdateStatus))]
    private ClamAvEngineRelease? _selectedEngineRelease;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EngineUpdateStatus))]
    private Version? _installedEngineVersion;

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
        !IsCheckingEngineVersions && !IsInstallingEngine && (!HasEngineVersionSelector || SelectedEngineRelease != null);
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
        IClamAvDaemon daemon)
    {
        _settingsService = settingsService;
        _binaryLocator = binaryLocator;
        _startupService = startupService;
        _fileDialogService = fileDialogService;
        _notificationService = notificationService;
        _installerService = installerService;
        _appUpdateService = appUpdateService;
        _processRunner = processRunner;
        _daemon = daemon;
    }

    [RelayCommand]
    public async Task LoadSettingsAsync()
    {
        var s = await _settingsService.LoadSettingsAsync();
        CustomClamAvPath = s.CustomClamAvPath ?? string.Empty;
        CustomDatabaseDirectory = s.CustomDatabaseDirectory ?? string.Empty;
        CustomQuarantinePath = s.CustomQuarantinePath ?? string.Empty;
        AutoUpdateDefinitions = s.AutoUpdateDefinitions;
        MinimizeToTray = s.MinimizeToTray;
        MoveToQuarantine = s.MoveToQuarantine;
        HeuristicAlerts = s.HeuristicAlerts;
        ScanEncrypted = s.ScanEncrypted;
        LeaveTemps = s.LeaveTemps;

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
    public async Task CheckEngineVersionsAsync()
    {
        if (!CanCheckEngineVersions || VersionedInstaller is not { } installer) return;
        IsCheckingEngineVersions = true;
        var channel = SelectedEngineRelease?.Channel;
        try
        {
            EngineInstallStatus = "Checking available engine versions from Cisco Talos…";
            await RefreshInstalledEngineAsync();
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
        InstalledEngineVersion = null;
        if (installation == null)
        {
            InstalledEngineText = "No active ClamAV engine detected.";
            return;
        }

        try
        {
            InstalledEngineVersion = await _processRunner.ReadClamAvVersionAsync(installation.ClamScanPath);
            InstalledEngineText = $"Active engine: ClamAV {InstalledEngineVersion}  ·  {installation.ClamScanPath}";
        }
        catch (Exception)
        {
            InstalledEngineText = $"Could not read the version of {installation.ClamScanPath}.";
        }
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
            if (selected != null && _daemon.CurrentInstance != null &&
                (await _daemon.CheckHealthAsync(cancellationToken)).OwnedByApplication)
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
                    await RefreshInstalledEngineAsync();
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
        if (IsInstallingEngine) return;
        var s = await _settingsService.LoadSettingsAsync();
        var databaseDirectory = CustomDatabaseDirectory.Trim();
        if (databaseDirectory.Length > 0 &&
            (!Path.IsPathFullyQualified(databaseDirectory) || !Directory.Exists(databaseDirectory) ||
             databaseDirectory.IndexOfAny(new[] { '\r', '\n', '"' }) >= 0))
        {
            StatusMessage = "Choose an existing signature database folder with a valid absolute path.";
            await _notificationService.ShowAsync("Settings", StatusMessage, NotificationSeverity.Warning);
            return;
        }

        s.CustomClamAvPath = string.IsNullOrWhiteSpace(CustomClamAvPath) ? null : CustomClamAvPath.Trim();
        s.CustomDatabaseDirectory = databaseDirectory.Length == 0 ? null : databaseDirectory;
        s.CustomQuarantinePath = string.IsNullOrWhiteSpace(CustomQuarantinePath) ? null : CustomQuarantinePath;
        s.AutoUpdateDefinitions = AutoUpdateDefinitions;
        s.MinimizeToTray = MinimizeToTray;
        s.MoveToQuarantine = MoveToQuarantine;
        s.HeuristicAlerts = HeuristicAlerts;
        s.ScanEncrypted = ScanEncrypted;
        s.LeaveTemps = LeaveTemps;

        await _settingsService.SaveSettingsAsync(s);
        await _startupService.SetStartOnLoginAsync(StartOnLogin);
        if (HasEngineVersionSelector) await RefreshInstalledEngineAsync();
        if (EngineSettingsSaved != null) await EngineSettingsSaved();

        var installation = await _binaryLocator.FindInstallationAsync(s);
        StatusMessage = installation != null
            ? $"Settings saved. {ClamAvDatabase.Describe(ClamAvDatabase.Inspect(installation.DatabaseDirectory))}."
            : "Settings saved. ClamAV was not found.";

        await _notificationService.ShowAsync("Settings", StatusMessage);
    }

    [RelayCommand]
    public async Task BrowseDatabaseDirectoryAsync()
    {
        var folder = await _fileDialogService.SelectFolderAsync("Select signature database folder");
        if (!string.IsNullOrWhiteSpace(folder)) CustomDatabaseDirectory = folder;
    }
}
