using System.Text.Json;
using System.Text.Json.Nodes;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Services;

public sealed class SettingsService : ISettingsService
{
    private readonly string _settingsFilePath;

    public SettingsService(string storageDirectory)
    {
        Directory.CreateDirectory(storageDirectory);
        _settingsFilePath = Path.Combine(storageDirectory, "settings.json");
    }

    public async Task<ApplicationSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var file = new FileStream(_settingsFilePath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            using var reader = new StreamReader(file);
            var json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            var settings = JsonSerializer.Deserialize<ApplicationSettings>(json) ?? throw new JsonException();
            settings.LoadedJson = json;
            return settings;
        }
        catch (FileNotFoundException) { return new ApplicationSettings { LoadedJson = "{}" }; }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Cannot read {_settingsFilePath}. Repair the JSON or move the file aside and reopen the app. The original was preserved.", ex);
        }
    }

    public async Task SaveSettingsAsync(ApplicationSettings settings, CancellationToken cancellationToken = default)
    {
        using var lease = await JsonStore.LockAsync(_settingsFilePath, cancellationToken).ConfigureAwait(false);
        var latest = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        var output = JsonSerializer.SerializeToNode(settings)!.AsObject();

        // A form can be open while another window changes the engine or a timer
        // records a scheduled run. Merge only the properties edited by this caller.
        if (settings.LoadedJson is { } original && original != latest.LoadedJson)
        {
            var baseline = JsonSerializer.SerializeToNode(JsonSerializer.Deserialize<ApplicationSettings>(original))!.AsObject();
            var merged = JsonSerializer.SerializeToNode(latest)!.AsObject();
            foreach (var (key, value) in output)
            {
                if (JsonNode.DeepEquals(value, baseline[key])) continue;
                if (!JsonNode.DeepEquals(merged[key], baseline[key]) && !JsonNode.DeepEquals(merged[key], value))
                    throw new InvalidOperationException($"Another window changed {key}. Reload the settings and try again.");
                merged[key] = value?.DeepClone();
            }
            output = merged;
        }
        await JsonStore.WriteAsync(_settingsFilePath, output, cancellationToken, indent: true).ConfigureAwait(false);
        // Keep the caller's own snapshot as its baseline, including unchanged fields.
        settings.LoadedJson = JsonSerializer.Serialize(settings);
    }

    public async Task<bool> TryUpdateAsync(Func<ApplicationSettings, bool> change, CancellationToken cancellationToken = default)
    {
        using var lease = await JsonStore.LockAsync(_settingsFilePath, cancellationToken).ConfigureAwait(false);
        var current = await LoadSettingsAsync(cancellationToken).ConfigureAwait(false);
        if (!change(current)) return false;
        await JsonStore.WriteAsync(_settingsFilePath, current, cancellationToken, indent: true).ConfigureAwait(false);
        return true;
    }
}
