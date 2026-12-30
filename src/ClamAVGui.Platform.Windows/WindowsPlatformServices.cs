using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Interfaces;
using Microsoft.Win32;

namespace ClamAVGui.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsPlatformService : IPlatformService
{
    private static string? PortableRoot =>
        Environment.GetEnvironmentVariable("CLAMAV_GUI_PORTABLE_ROOT") is { Length: > 0 } root
            ? Path.GetFullPath(root) : null;

    public PlatformKind Platform => PlatformKind.Windows;
    public string Architecture => RuntimeInformation.OSArchitecture.ToString();

    public string UserDataDirectory =>
        PortableRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClamAVGui");

    public string UserCacheDirectory =>
        Path.Combine(UserDataDirectory, "Cache");

    public string RuntimeDirectory =>
        PortableRoot is null ? Path.Combine(Path.GetTempPath(), "ClamAVGui") : Path.Combine(UserDataDirectory, "Runtime");

    public PlatformCapabilities Capabilities => new()
    {
        SupportsClamScan = true,
        SupportsClamD = true,
        SupportsFreshClam = true,
        SupportsNativeOnAccess = false,
        SupportsReactiveMonitoring = true,
        SupportsScheduling = true,
        SupportsNotifications = true,
        SupportsTray = true,
        SupportsStartupRegistration = true
    };

    public void OpenContainingFolder(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"/select, \"{filePath}\"",
            UseShellExecute = true
        });
    }
}

public sealed class WindowsClamAvBinaryLocator(IPlatformService platformService) : IClamAvBinaryLocator
{
    public Task<ClamAvInstallation?> FindInstallationAsync(
        string? customPath = null,
        CancellationToken cancellationToken = default)
    {
        var searchRoots = new List<string>();

        if (!string.IsNullOrWhiteSpace(customPath) && Directory.Exists(customPath))
        {
            searchRoots.Add(customPath);
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            searchRoots.AddRange(pathEnv.Split(';', StringSplitOptions.RemoveEmptyEntries));
        }

        var progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(progFiles))
        {
            searchRoots.Add(Path.Combine(progFiles, "ClamAV"));
            searchRoots.Add(Path.Combine(progFiles, "ClamAV-GUI"));
        }

        foreach (var root in searchRoots)
        {
            if (!Directory.Exists(root)) continue;

            var clamscan = Path.Combine(root, "clamscan.exe");
            if (File.Exists(clamscan))
            {
                var freshclam = Path.Combine(root, "freshclam.exe");
                var clamd = Path.Combine(root, "clamd.exe");
                var clamdscan = Path.Combine(root, "clamdscan.exe");
                var dbDir = Path.Combine(root, "database");
                var managedRoot = Path.Combine(platformService.UserDataDirectory, "clamav-engine");
                if (string.Equals(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))),
                    Path.Combine(managedRoot, "versions"), StringComparison.OrdinalIgnoreCase))
                {
                    dbDir = Path.Combine(managedRoot, "database");
                }

                return Task.FromResult<ClamAvInstallation?>(new ClamAvInstallation
                {
                    RootDirectory = root,
                    ClamScanPath = clamscan,
                    FreshClamPath = File.Exists(freshclam) ? freshclam : null,
                    ClamdPath = File.Exists(clamd) ? clamd : null,
                    ClamdScanPath = File.Exists(clamdscan) ? clamdscan : null,
                    ConfigDirectory = root,
                    DatabaseDirectory = Directory.Exists(dbDir) ? dbDir : root,
                    Version = "Windows Native",
                    Source = string.Equals(root, customPath, StringComparison.OrdinalIgnoreCase) ? ClamAvInstallationSource.Custom : ClamAvInstallationSource.System
                });
            }
        }

        return Task.FromResult<ClamAvInstallation?>(null);
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsStartupService : IStartupService
{
    private const string AppName = "ClamAV-GUI";
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";

    public Task<bool> IsStartOnLoginEnabledAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, false);
            return Task.FromResult(key?.GetValue(AppName) != null);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    public Task SetStartOnLoginAsync(bool enable, CancellationToken cancellationToken = default)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key == null) return Task.CompletedTask;

            if (enable)
            {
                var execPath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(execPath))
                {
                    key.SetValue(AppName, $"\"{execPath}\"");
                }
            }
            else
            {
                key.DeleteValue(AppName, false);
            }
        }
        catch
        {
        }

        return Task.CompletedTask;
    }
}

public sealed class WindowsSchedulerService : ISchedulerService, ISignatureUpdateScheduler
{
    private const string TaskName = "ClamAV-GUI Daily Scan";
    private const string UpdateTaskName = "ClamAV-GUI Signature Updates";

    public async Task<bool> IsScheduledScanConfiguredAsync(CancellationToken cancellationToken = default)
    {
        var res = await RunSchtasksAsync(["/Query", "/TN", TaskName], cancellationToken);
        return res.ExitCode == 0;
    }

    public async Task<string> CreateOrUpdateDailyScanTaskAsync(string targetPath, TimeSpan timeOfDay, CancellationToken cancellationToken = default)
    {
        var exec = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exec)) throw new InvalidOperationException("Could not determine process path.");

        var formattedTime = $"{timeOfDay.Hours:00}:{timeOfDay.Minutes:00}";
        var target = targetPath.EndsWith('\\') ? targetPath + "\\" : targetPath;
        var tr = $"\"{exec}\" --scheduled-scan \"{target}\"";

        var res = await RunSchtasksAsync(["/Create", "/F", "/SC", "DAILY", "/TN", TaskName, "/TR", tr, "/ST", formattedTime],
            cancellationToken);
        if (res.ExitCode != 0) throw new InvalidOperationException($"Failed to schedule scan. {res.Output}");
        return $"Scheduled daily scan at {formattedTime}";
    }

    public async Task<string> CreateOrUpdateScanTaskAsync(IReadOnlyList<string> paths, TimeSpan timeOfDay,
        ScheduledScanFrequency frequency, DayOfWeek day, CancellationToken cancellationToken = default)
    {
        _ = ScheduledScanPlan.NormalizePaths(paths);
        if (!Enum.IsDefined(frequency) || !Enum.IsDefined(day)) throw new ArgumentException("Invalid schedule frequency or day.");
        _ = TimeOnly.FromTimeSpan(timeOfDay);
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not determine process path.");
        var action = $"\"{executable}\" --scheduled-scan-config";
        var portableRoot = Environment.GetEnvironmentVariable("CLAMAV_GUI_PORTABLE_ROOT");
        if (!string.IsNullOrWhiteSpace(portableRoot))
            action += $" --portable-root \"{Path.TrimEndingDirectorySeparator(Path.GetFullPath(portableRoot))}\"";
        var time = timeOfDay.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture);
        var arguments = new List<string> { "/Create", "/F", "/SC", frequency == ScheduledScanFrequency.Weekly ? "WEEKLY" : "DAILY",
            "/TN", TaskName, "/TR", action, "/ST", time, "/IT" };
        if (frequency == ScheduledScanFrequency.Weekly)
            arguments.AddRange(["/D", day.ToString()[..3].ToUpperInvariant(), "/MO", "1"]);
        var result = await RunSchtasksAsync(arguments.ToArray(), cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException($"Failed to schedule scan. {result.Output}");
        return $"Scheduled {frequency.ToString().ToLowerInvariant()} scan at {time} local time.";
    }
    public async Task<string> RemoveDailyScanTaskAsync(CancellationToken cancellationToken = default)
    {
        var res = await RunSchtasksAsync(["/Delete", "/F", "/TN", TaskName], cancellationToken);
        if (res.ExitCode != 0) throw new InvalidOperationException($"Failed to remove schedule. {res.Output}");
        return "Scheduled scan removed.";
    }

    public async Task SetEveryTwoDaysAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!enabled)
        {
            var existing = await RunSchtasksAsync(["/Query", "/TN", UpdateTaskName], cancellationToken);
            if (existing.ExitCode != 0) return;
        }

        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not find the app executable.");
        string[] arguments = enabled
            ? ["/Create", "/F", "/SC", "DAILY", "/MO", "2", "/ST", "12:00", "/IT", "/TN",
               UpdateTaskName, "/TR", $"\"{executable}\" --update-definitions"]
            : ["/Delete", "/F", "/TN", UpdateTaskName];
        var result = await RunSchtasksAsync(arguments, cancellationToken);
        if (result.ExitCode != 0) throw new InvalidOperationException(result.Output);
    }

    private static async Task<(int ExitCode, string Output)> RunSchtasksAsync(string[] arguments, CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var combined = $"{await stdout}\n{await stderr}";
            return (process.ExitCode, combined.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
