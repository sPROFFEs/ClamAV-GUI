using ClamAVGui.Core.Configuration;
using System.Reflection;
using ClamAVGui.Core.Services;
using ClamAVGui.Core.Models;
using System.Runtime.InteropServices;
using System.Text;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Platform.Interfaces;

namespace ClamAVGui.Platform.Services;

public sealed class DiagnosticsService : IDiagnosticsService
{
    private readonly IPlatformService _platformService;
    private readonly IClamAvBinaryLocator _binaryLocator;
    private readonly IClamAvDaemon _daemon;
    private readonly IClamAvConfigurationProvider _configProvider;
    private readonly ISettingsService _settingsService;
    private readonly IProcessRunner _runner;
    private readonly IFileSystemMonitor _monitor;

    public DiagnosticsService(
        IPlatformService platformService,
        IClamAvBinaryLocator binaryLocator,
        IClamAvDaemon daemon,
        IClamAvConfigurationProvider configProvider,
        ISettingsService settingsService, IProcessRunner runner, IFileSystemMonitor monitor)
    {
        _platformService = platformService;
        _binaryLocator = binaryLocator;
        _daemon = daemon;
        _configProvider = configProvider;
        _settingsService = settingsService;
        _runner = runner;
        _monitor = monitor;
    }

    public async Task<DiagnosticsReport> CollectReportAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _settingsService.LoadSettingsAsync(cancellationToken);
        var installation = await _binaryLocator.FindInstallationAsync(settings, cancellationToken);
        var config = await _configProvider.LoadAsync(installation, cancellationToken);
        var health = await _daemon.CheckHealthAsync(cancellationToken);
        var databaseDirectory = installation?.DatabaseDirectory ?? settings.CustomDatabaseDirectory;
        var databaseStatus = ClamAvDatabase.Inspect(databaseDirectory);

        string? scannerVersion = null;
        var healthLines = new List<string>();
        if (installation == null)
        {
            healthLines.Add("FAIL: ClamAV installation was not found.");
        }
        else
        {
            try
            {
                scannerVersion = (await _runner.ReadClamAvVersionAsync(installation.ClamScanPath, cancellationToken)).ToString();
                healthLines.Add("OK: clamscan responded to --version.");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                healthLines.Add($"WARN: clamscan version check failed. {ex.Message}");
            }
            healthLines.Add(installation.FreshClamPath != null ? $"OK: freshclam found at '{installation.FreshClamPath}'" : "INFO: freshclam missing (optional for offline updates).");
            healthLines.Add(installation.ClamdPath != null ? $"OK: clamd found at '{installation.ClamdPath}'" : "INFO: clamd missing (daemon features unavailable).");
            healthLines.Add(health.ProtocolHealthy ? $"OK: ClamAV daemon is healthy ({health.Version})" : (health.EndpointReachable ? $"WARN: Daemon reachable but protocol unhealthy: {health.Error}" : $"INFO: Daemon endpoint unreachable: {health.Error}"));
        }
        healthLines.Add($"{(databaseStatus == DatabaseStatus.Available ? "OK" : databaseStatus == DatabaseStatus.Unknown ? "INFO" : "WARN")}: {ClamAvDatabase.Describe(databaseStatus)}.");

        return new DiagnosticsReport
        {
            ApplicationVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "Unknown",
            ScannerVersion = scannerVersion,
            DatabaseStatus = ClamAvDatabase.Describe(databaseStatus),
            DotNetRuntime = RuntimeInformation.FrameworkDescription,
            OperatingSystem = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            ClamScanPath = installation?.ClamScanPath,
            FreshClamPath = installation?.FreshClamPath,
            ClamdPath = installation?.ClamdPath,
            ClamdScanPath = installation?.ClamdScanPath,
            ClamOnAccPath = installation?.ClamOnAccPath,
            ConfigDirectory = installation?.ConfigDirectory,
            DatabaseDirectory = databaseDirectory,
            DaemonEndpoint = (health.OwnedByApplication ? _daemon.CurrentInstance?.Endpoint : config.DaemonEndpoint)?.ToString(),
            DaemonRunning = health.ProtocolHealthy,
            DaemonVersion = health.Version,
            DaemonStats = health.Stats,
            RealTimeMode = !_platformService.Capabilities.SupportsReactiveMonitoring ? "Unsupported"
                : _monitor.IsMonitoring ? "Active (file watcher)" : "Stopped",
            SchedulerBackend = !_platformService.Capabilities.SupportsScheduling ? "None"
                : _platformService.Platform == PlatformKind.Windows ? "Windows Task Scheduler" : "In-app daily timer",
            QuarantineDirectory = settings.CustomQuarantinePath ?? Path.Combine(_platformService.UserDataDirectory, "Quarantine"),
            HealthCheckOutput = healthLines
        };
    }

    public string FormatReport(DiagnosticsReport report, bool redactSensitivePaths = true)
    {
        string Location(string? value, string fallback = "Not found") =>
            string.IsNullOrWhiteSpace(value) ? fallback : redactSensitivePaths ? "[hidden]" : value;

        var sb = new StringBuilder();
        sb.AppendLine("=== ClamAV GUI Diagnostics Report ===");
        sb.AppendLine($"Timestamp (UTC): {report.CollectedUtc:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"App Version:     {report.ApplicationVersion}");
        sb.AppendLine($"OS / Platform:   {report.OperatingSystem} ({report.Architecture})");
        sb.AppendLine($".NET Runtime:    {report.DotNetRuntime}");
        sb.AppendLine();
        sb.AppendLine("--- ClamAV Components ---");
        sb.AppendLine($"Scanner version: {report.ScannerVersion ?? (report.ClamScanPath == null ? "Not installed" : "Version check failed")}");
        sb.AppendLine($"clamscan:        {Location(report.ClamScanPath)}");
        sb.AppendLine($"freshclam:       {Location(report.FreshClamPath)}");
        sb.AppendLine($"clamd:           {Location(report.ClamdPath)}");
        sb.AppendLine($"clamdscan:       {Location(report.ClamdScanPath)}");
        sb.AppendLine($"clamonacc:       {Location(report.ClamOnAccPath)}");
        sb.AppendLine($"Config Dir:      {Location(report.ConfigDirectory)}");
        sb.AppendLine($"Database Dir:    {Location(report.DatabaseDirectory, "ClamAV default")}");
        sb.AppendLine($"Database status: {report.DatabaseStatus}");
        sb.AppendLine($"Quarantine Dir:  {Location(report.QuarantineDirectory)}");
        sb.AppendLine();
        sb.AppendLine("--- Services ---");
        sb.AppendLine($"Daemon Endpoint: {Location(report.DaemonEndpoint, "None")}");
        sb.AppendLine($"Daemon Running:  {(report.DaemonRunning ? "Yes" : "No")}");
        sb.AppendLine($"Monitoring:      {report.RealTimeMode}");
        sb.AppendLine($"Scheduler:       {report.SchedulerBackend}");

        // Raw replies and error messages may contain arbitrary paths or network names.
        if (!redactSensitivePaths)
        {
            sb.AppendLine($"Daemon Version:  {report.DaemonVersion ?? "N/A"}");
            sb.AppendLine();
            sb.AppendLine("--- Health Check Summary ---");
            foreach (var line in report.HealthCheckOutput) sb.AppendLine(line);
        }
        return sb.ToString();
    }
}
