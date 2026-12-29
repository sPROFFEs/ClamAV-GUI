using ClamAVGui.Core.History;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class SettingsAndHistoryTests : IDisposable
{
    private readonly string _testDir;

    public SettingsAndHistoryTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "clamav_settings_hist_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    [Fact]
    public async Task IndependentFormsPreserveOtherChangesAndUnknownFields()
    {
        var path = Path.Combine(_testDir, "settings.json");
        await File.WriteAllTextAsync(path, """{"FutureSetting":{"enabled":true}}""");
        var first = new SettingsService(_testDir);
        var second = new SettingsService(_testDir);
        var engine = await first.LoadSettingsAsync();
        var monitor = await second.LoadSettingsAsync();
        engine.CustomClamAvPath = "bin";
        monitor.MonitoredPaths = ["Downloads"];
        await Task.WhenAll(first.SaveSettingsAsync(engine), second.SaveSettingsAsync(monitor));
        var saved = await second.LoadSettingsAsync();
        Assert.Equal("bin", saved.CustomClamAvPath);
        Assert.Equal("Downloads", Assert.Single(saved.MonitoredPaths));
        Assert.True(saved.ExtraSettings!["FutureSetting"].GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task EngineCanBeSwitchedBackWhileAnotherWindowUpdatesTheSchedule()
    {
        var service = new SettingsService(_testDir);
        var form = await service.LoadSettingsAsync();
        await service.TryUpdateAsync(s =>
        {
            s.CustomClamAvPath = "downloaded";
            s.ScheduledScanTime = "04:30";
            return true;
        });
        form = form.WithActivatedEngine("downloaded");
        form.CustomClamAvPath = null;
        await service.SaveSettingsAsync(form);
        var saved = await service.LoadSettingsAsync();
        Assert.Null(saved.CustomClamAvPath);
        Assert.Equal("04:30", saved.ScheduledScanTime);
    }

    [Fact]
    public async Task StaleFormCannotOverwriteAConflictingChange()
    {
        var service = new SettingsService(_testDir);
        var a = await service.LoadSettingsAsync();
        var b = await service.LoadSettingsAsync();
        a.CustomClamAvPath = "first";
        b.CustomClamAvPath = "second";
        await service.SaveSettingsAsync(a);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveSettingsAsync(b));
        Assert.Equal("first", (await service.LoadSettingsAsync()).CustomClamAvPath);
    }

    [Fact]
    public async Task InvalidSettingsArePreservedEvenIfAFormWasAlreadyOpen()
    {
        var service = new SettingsService(_testDir);
        var original = await service.LoadSettingsAsync();
        var path = Path.Combine(_testDir, "settings.json");
        await File.WriteAllTextAsync(path, "{broken");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.LoadSettingsAsync());
        await Assert.ThrowsAsync<InvalidDataException>(() => service.SaveSettingsAsync(original));
        Assert.Equal("{broken", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task SettingsService_SavesAndLoadsCorrectly()
    {
        var settingsService = new SettingsService(_testDir);
        var original = new ApplicationSettings
        {
            CustomClamAvPath = "/usr/bin",
            CustomDatabaseDirectory = "/usr/local/share/clamav",
            AutoUpdateDefinitions = true,
            HeuristicAlerts = true,
            MonitoredPaths = new List<string> { "/home/user/downloads" }
        };

        await settingsService.SaveSettingsAsync(original);
        var loaded = await settingsService.LoadSettingsAsync();

        Assert.Equal("/usr/bin", loaded.CustomClamAvPath);
        Assert.Equal("/usr/local/share/clamav", loaded.CustomDatabaseDirectory);
        Assert.True(loaded.AutoUpdateDefinitions);
        Assert.True(loaded.HeuristicAlerts);
        Assert.Single(loaded.MonitoredPaths);
    }

    [Fact]
    public async Task HistoryService_LogsEventsAndExportsJsonAndCsv()
    {
        var historyService = new HistoryService(_testDir);
        await historyService.LogEventAsync("Scan", "Scanned 1 file, 0 threats");
        await historyService.LogEventAsync("Update", "Signature database updated");

        var events = await historyService.LoadHistoryAsync();
        Assert.Equal(2, events.Count);

        var jsonPath = Path.Combine(_testDir, "export.json");
        var csvPath = Path.Combine(_testDir, "export.csv");

        await historyService.ExportAsJsonAsync(jsonPath);
        await historyService.ExportAsCsvAsync(csvPath);

        Assert.True(File.Exists(jsonPath));
        Assert.True(File.Exists(csvPath));
        var csvContent = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("Scanned 1 file", csvContent);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_testDir))
            {
                Directory.Delete(_testDir, true);
            }
        }
        catch
        {
        }
    }
}
