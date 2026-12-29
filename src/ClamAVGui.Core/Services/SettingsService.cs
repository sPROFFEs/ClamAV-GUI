using System.Text.Json;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Services;

public sealed class SettingsService : ISettingsService
{
    private readonly string _settingsFilePath;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public SettingsService(string storageDirectory)
    {
        Directory.CreateDirectory(storageDirectory);
        _settingsFilePath = Path.Combine(storageDirectory, "settings.json");
    }

    public async Task<ApplicationSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_settingsFilePath))
            {
                return new ApplicationSettings();
            }

            var json = await File.ReadAllTextAsync(_settingsFilePath, cancellationToken);
            return JsonSerializer.Deserialize<ApplicationSettings>(json) ?? new ApplicationSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ApplicationSettings();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveSettingsAsync(ApplicationSettings settings, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await JsonStore.WriteAsync(_settingsFilePath, settings, cancellationToken, indent: true);
        }
        finally
        {
            _lock.Release();
        }
    }
}
