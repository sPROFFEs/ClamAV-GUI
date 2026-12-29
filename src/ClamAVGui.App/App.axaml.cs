using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ClamAVGui.App.Services;
using ClamAVGui.App.ViewModels;
using ClamAVGui.App.Views;
using ClamAVGui.Core.Configuration;
using ClamAVGui.Core.History;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Parsing;
using ClamAVGui.Core.Protocol;
using ClamAVGui.Core.Quarantine;
using ClamAVGui.Core.Scanning;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Linux;
using ClamAVGui.Platform.MacOS;
using ClamAVGui.Platform.Services;
using ClamAVGui.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ClamAVGui.App;

public partial class App : Application
{
    public IServiceProvider Services { get; private set; } = null!;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Services = BuildServices();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainVm = Services.GetRequiredService<MainViewModel>();
            var maintenance = Services.GetRequiredService<ApplicationMaintenance>();
            var lifetime = new CancellationTokenSource();
            desktop.Exit += (_, _) =>
            {
                lifetime.Cancel();
                mainVm.Scan.CancelScan();
                mainVm.Update.CancelUpdate();
                _ = Services.GetRequiredService<IFileSystemMonitor>().StopAsync();
            };
            desktop.MainWindow = new MainWindow
            {
                DataContext = mainVm
            };

            var initialized = false;
            desktop.MainWindow.Opened += async (_, _) =>
            {
                if (initialized) return;
                initialized = true;
                try
                {
                    await mainVm.InitializeAsync();

                    var args = desktop.Args ?? [];
                    if (args.Length > 0 && args.All(Path.IsPathFullyQualified))
                        args = ["--scan", .. args];
                    var scheduled = args.Length > 1 && args[0] == "--scheduled-scan";
                    var scanRequested = args.Length > 1 && (scheduled || args[0].Equals("-scan", StringComparison.OrdinalIgnoreCase) ||
                        args[0].Equals("--scan", StringComparison.OrdinalIgnoreCase));
                    if (scanRequested && !scheduled && OperatingSystem.IsWindows())
                    {
                        // Tasks created by older versions use --scan for the configured schedule.
                        var settings = await Services.GetRequiredService<ISettingsService>().LoadSettingsAsync(lifetime.Token);
                        scheduled = settings.IsScheduledScanEnabled &&
                            string.Equals(settings.ScheduledScanPath, args[1], StringComparison.OrdinalIgnoreCase);
                    }
                    _ = maintenance.RunPeriodicAsync(lifetime.Token);

                    if (!scanRequested)
                    {
                        if (mainVm.Settings.StartMonitoring && mainVm.Monitoring.MonitoredPaths.Count > 0)
                            await mainVm.Monitoring.ToggleMonitoringAsync();
                        await maintenance.RunStartupAsync(false, lifetime.Token);
                        return;
                    }
                    mainVm.SelectedTabIndex = 1;
                    if (scheduled) await maintenance.RunStartupAsync(true, lifetime.Token);
                    else _ = maintenance.RunStartupAsync(false, lifetime.Token);
                    await mainVm.Scan.StartTargetsAsync(args[1..], scheduled ? ScanOrigin.Scheduled : ScanOrigin.OnDemand);
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    await Services.GetRequiredService<INotificationService>().ShowAsync("Startup", ex.Message, NotificationSeverity.Error);
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        return services.BuildServiceProvider();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder => builder.AddConsole());

        // Core parsers and process runner
        services.AddSingleton<IProcessRunner, ProcessRunner>();
        services.AddSingleton<IClamAvOutputParser, ClamAvOutputParser>();
        services.AddSingleton<IClamAvConfigParser, ClamAvConfigParser>();

        // Platform services registration
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            services.AddSingleton<IPlatformService, WindowsPlatformService>();
            services.AddSingleton<IClamAvBinaryLocator, WindowsClamAvBinaryLocator>();
            services.AddSingleton<IStartupService, WindowsStartupService>();
            services.AddSingleton<ISchedulerService, WindowsSchedulerService>();
            services.AddSingleton<ISignatureUpdateScheduler, WindowsSchedulerService>();
            services.AddSingleton<IWindowsEventLogSetup, WindowsThreatEventLog>();
            services.AddSingleton<IThreatEventSink, WindowsThreatEventLog>();
            services.AddSingleton<IClamAvInstallerService, WindowsClamAvInstallerService>();
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            services.AddSingleton<IPlatformService, MacOsPlatformService>();
            services.AddSingleton<IClamAvBinaryLocator, MacOsClamAvBinaryLocator>();
            services.AddSingleton<IStartupService, MacOsStartupService>();
            services.AddSingleton<ISchedulerService, MacOsSchedulerService>();
            services.AddSingleton<IClamAvInstallerService, MacOsClamAvInstallerService>();
        }
        else
        {
            services.AddSingleton<IPlatformService, LinuxPlatformService>();
            services.AddSingleton<IClamAvBinaryLocator, LinuxClamAvBinaryLocator>();
            services.AddSingleton<IStartupService, LinuxStartupService>();
            services.AddSingleton<ISchedulerService, LinuxSchedulerService>();
            services.AddSingleton<IClamAvInstallerService, LinuxClamAvInstallerService>();
        }

        services.AddSingleton<IFileSystemMonitor, FileSystemMonitor>();
        services.AddSingleton<IFileDialogService, AvaloniaFileDialogService>();
        services.AddSingleton<INotificationService, AvaloniaNotificationService>();
        services.AddSingleton<ProxyNetwork>();
        services.AddSingleton<FreshClamProcess>();
        services.AddSingleton<ApplicationMaintenance>();

        // Core data storage services
        services.AddSingleton<ISettingsService>(sp =>
        {
            var platform = sp.GetRequiredService<IPlatformService>();
            return new SettingsService(platform.UserDataDirectory);
        });

        services.AddSingleton<IHistoryService>(sp =>
        {
            var platform = sp.GetRequiredService<IPlatformService>();
            return new HistoryService(platform.UserDataDirectory);
        });

        services.AddSingleton<IQuarantineService>(sp =>
        {
            var platform = sp.GetRequiredService<IPlatformService>();
            var settingsService = sp.GetRequiredService<ISettingsService>();
            return new QuarantineService(async () =>
            {
                var settings = await settingsService.LoadSettingsAsync();
                return settings.CustomQuarantinePath ?? Path.Combine(platform.UserDataDirectory, "Quarantine");
            });
        });

        // Protocol and transports
        services.AddSingleton<IClamdTransportFactory, ClamdTransportFactory>();
        services.AddSingleton<IClamdProtocol, ClamdProtocolClient>();

        // Configuration provider
        services.AddSingleton<IClamAvConfigurationProvider, ClamAvConfigurationProvider>();

        // Daemon manager
        services.AddSingleton<IClamAvDaemon>(sp =>
        {
            var protocol = sp.GetRequiredService<IClamdProtocol>();
            var binaryLocator = sp.GetRequiredService<IClamAvBinaryLocator>();
            var settingsService = sp.GetRequiredService<ISettingsService>();
            var configProvider = sp.GetRequiredService<IClamAvConfigurationProvider>();
            var platform = sp.GetRequiredService<IPlatformService>();

            return new ClamAvDaemonManager(
                protocol,
                async () =>
                {
                    var s = await settingsService.LoadSettingsAsync();
                    return await binaryLocator.FindInstallationAsync(s);
                },
                async () =>
                {
                    var s = await settingsService.LoadSettingsAsync();
                    var inst = await binaryLocator.FindInstallationAsync(s);
                    var cfg = await configProvider.LoadAsync(inst);
                    return cfg.DaemonEndpoint ?? (platform.Platform == PlatformKind.Windows
                        ? new TcpClamdEndpoint("127.0.0.1", 3310)
                        : new UnixClamdEndpoint(Path.Combine(platform.RuntimeDirectory, "clamd.ctl")));
                });
        });

        // Scanners & Backends
        services.AddSingleton<IScanBackend>(sp =>
        {
            var runner = sp.GetRequiredService<IProcessRunner>();
            var parser = sp.GetRequiredService<IClamAvOutputParser>();
            var locator = sp.GetRequiredService<IClamAvBinaryLocator>();
            var settings = sp.GetRequiredService<ISettingsService>();
            return new ClamScanBackend(runner, parser, async () =>
            {
                var s = await settings.LoadSettingsAsync();
                return await locator.FindInstallationAsync(s);
            });
        });

        services.AddSingleton<IScanBackend>(sp =>
        {
            var runner = sp.GetRequiredService<IProcessRunner>();
            var parser = sp.GetRequiredService<IClamAvOutputParser>();
            var locator = sp.GetRequiredService<IClamAvBinaryLocator>();
            var settings = sp.GetRequiredService<ISettingsService>();
            return new ClamdScanBackend(runner, parser, async () =>
            {
                var s = await settings.LoadSettingsAsync();
                return await locator.FindInstallationAsync(s);
            });
        });

        services.AddSingleton<IScanBackend>(sp =>
        {
            var protocol = sp.GetRequiredService<IClamdProtocol>();
            var configProvider = sp.GetRequiredService<IClamAvConfigurationProvider>();
            var locator = sp.GetRequiredService<IClamAvBinaryLocator>();
            var settings = sp.GetRequiredService<ISettingsService>();
            var parser = sp.GetRequiredService<IClamAvOutputParser>();
            return new ClamdBackend(protocol, async () =>
            {
                var s = await settings.LoadSettingsAsync();
                var inst = await locator.FindInstallationAsync(s);
                var cfg = await configProvider.LoadAsync(inst);
                return cfg.DaemonEndpoint;
            }, parser);
        });

        services.AddSingleton<IClamAvScanner, ClamAvScanner>();
        services.AddSingleton<IScanCoordinator, ScanCoordinator>();

        // Updater
        services.AddSingleton<IClamAvUpdater>(sp =>
        {
            var runner = sp.GetRequiredService<IProcessRunner>();
            var parser = sp.GetRequiredService<IClamAvOutputParser>();
            var locator = sp.GetRequiredService<IClamAvBinaryLocator>();
            var settings = sp.GetRequiredService<ISettingsService>();
            var freshclam = sp.GetRequiredService<FreshClamProcess>();
            return new ClamAvUpdater(runner, parser, async () =>
            {
                var s = await settings.LoadSettingsAsync();
                return await locator.FindInstallationAsync(s);
            }, systemUpdate: OperatingSystem.IsLinux()
                ? async (installation, unattended, token) => await LinuxFreshClamService.TryUpdateAsync(runner, installation, token,
                    unattended, !string.IsNullOrWhiteSpace((await settings.LoadSettingsAsync(token)).ProxyUrl))
                : null, runFreshClam: freshclam.RunAsync);
        });

        services.AddSingleton<IDiagnosticsService, DiagnosticsService>();
        services.AddSingleton<IAppUpdateService, AppUpdateService>();

        // ViewModels
        services.AddSingleton<DashboardViewModel>(sp => new DashboardViewModel(
            sp.GetRequiredService<IClamAvBinaryLocator>(),
            sp.GetRequiredService<IHistoryService>(),
            sp.GetRequiredService<ISettingsService>(),
            () => sp.GetRequiredService<MainViewModel>().SelectedTabIndex = 1,
            () => sp.GetRequiredService<MainViewModel>().SelectedTabIndex = 2,
            () => sp.GetRequiredService<MainViewModel>().SelectedTabIndex = 9,
            () => sp.GetRequiredService<MainViewModel>().SelectedTabIndex = 6,
            () => sp.GetRequiredService<MainViewModel>().SelectedTabIndex = 5
        ));

        services.AddSingleton<ScanViewModel>();
        services.AddSingleton<UpdateViewModel>();
        services.AddSingleton<HistoryViewModel>();
        services.AddSingleton<QuarantineViewModel>();
        services.AddSingleton<DaemonViewModel>();
        services.AddSingleton<MonitoringViewModel>();
        services.AddSingleton<SchedulerViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<MainViewModel>();
    }
}
