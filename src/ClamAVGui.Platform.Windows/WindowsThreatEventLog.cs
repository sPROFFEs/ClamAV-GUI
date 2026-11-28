using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Interfaces;
using Microsoft.Win32;

namespace ClamAVGui.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsThreatEventLog(ISettingsService settings) : IWindowsEventLogSetup, IThreatEventSink
{
    private const string Source = "ClamAV GUI";

    public async Task EnableAsync()
    {
        // A fixed command registers the source. The GUI and the scanner keep running as the user.
        const string script = "$ErrorActionPreference='Stop'; if (-not [System.Diagnostics.EventLog]::SourceExists('ClamAV GUI')) { New-EventLog -LogName Application -Source 'ClamAV GUI' }; if ([System.Diagnostics.EventLog]::LogNameFromSourceName('ClamAV GUI', '.') -ne 'Application') { exit 1 }";
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand",
            Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) info.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not open the administrator prompt.");
            await process.WaitForExitAsync();
            using var source = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\EventLog\Application\ClamAV GUI");
            if (process.ExitCode != 0 || source == null)
                throw new InvalidOperationException("Could not register ClamAV GUI in the Windows Application log.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator authorization was cancelled.");
        }
    }

    public async Task WriteAsync(ScanReport report, CancellationToken cancellationToken = default)
    {
        if (!(await settings.LoadSettingsAsync(cancellationToken)).WriteThreatsToWindowsEventLog)
            return;
        var names = string.Join(", ", report.Detections.Select(item => item.ThreatName).Distinct().Take(20));
        if (names.Length > 1500) names = names[..1500];
        using var log = new EventLog("Application") { Source = Source };
        log.WriteEntry($"ClamAV detected {report.Detections.Count} threat(s). Scan: {report.Origin}. Signatures: {names}. See Protection history for file paths.",
            EventLogEntryType.Warning, 1001);
    }
}
