using System.Diagnostics;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Windows;
using Moq;
using Xunit;

namespace ClamAVGui.Platform.Tests;

public sealed class WindowsOperationsTests
{
    [Fact]
    public async Task WritesDetectionToTheApplicationLogWhenEnabled()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CLAMAV_GUI_WINDOWS_OPERATIONS_SMOKE") != "1") return;

        // The hosted runner provisions the same registered source without an interactive UAC prompt.
        const string source = "ClamAV GUI";
        if (!EventLog.SourceExists(source)) EventLog.CreateEventSource(source, "Application");
        var settings = new Mock<ISettingsService>();
        var config = new ApplicationSettings();
        settings.Setup(service => service.LoadSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(config);
        var service = new WindowsThreatEventLog(settings.Object);
        var signature = Guid.NewGuid().ToString("N");
        var report = new ScanReport(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, ScanOrigin.Monitoring,
            [], ScanVerdict.Infected, ScanBackendKind.ClamScan, null,
            [new ThreatDetection { FilePath = "private test path", ThreatName = signature }], []);

        await service.WriteAsync(report);
        Assert.Null(FindEntry());
        config.WriteThreatsToWindowsEventLog = true;
        await service.WriteAsync(report);
        EventLogEntry? entry = null;
        for (int attempt = 0; attempt < 20 && entry == null; attempt++)
        {
            await Task.Delay(100);
            entry = FindEntry();
        }
        Assert.NotNull(entry);
        Assert.DoesNotContain("private test path", string.Join(" ", entry.ReplacementStrings));

        EventLogEntry? FindEntry()
        {
            if (!OperatingSystem.IsWindows()) return null;
            using var log = new EventLog("Application");
            return log.Entries.Cast<EventLogEntry>().LastOrDefault(item =>
                OperatingSystem.IsWindows() && item.Source == source && item.InstanceId == 1001 &&
                item.ReplacementStrings.Any(value => value.Contains(signature, StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task CanRegisterAndRemoveTheSignatureUpdateTask()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CLAMAV_GUI_WINDOWS_OPERATIONS_SMOKE") != "1") return;

        var scheduler = new WindowsSchedulerService();
        try
        {
            await scheduler.SetEveryTwoDaysAsync(true);
            using var process = Process.Start(new ProcessStartInfo("schtasks.exe")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                ArgumentList = { "/Query", "/TN", "ClamAV-GUI Signature Updates", "/XML" }
            })!;
            string xml = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            Assert.Contains("<DaysInterval>2</DaysInterval>", xml);
            Assert.Contains("--update-definitions", xml);
        }
        finally
        {
            await scheduler.SetEveryTwoDaysAsync(false);
        }
    }
}
