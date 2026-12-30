using System.Text.Json;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Services;

/// <summary>Stores the last on-demand target list independently of other settings.</summary>
public sealed class ScanTargetStore(string storageDirectory)
{
    private readonly string _path = Path.Combine(storageDirectory, "scan-targets.json");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<ScanTarget>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(_path)) return [];
            var json = await File.ReadAllTextAsync(_path, cancellationToken);
            return JsonSerializer.Deserialize<List<ScanTarget>>(json) ?? [];
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(IReadOnlyList<ScanTarget> targets, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        string? temp = null;
        try
        {
            Directory.CreateDirectory(storageDirectory);
            temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var json = JsonSerializer.Serialize(targets, new JsonSerializerOptions { WriteIndented = true });
            await File.WriteAllTextAsync(temp, json, cancellationToken);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            try { if (temp != null && File.Exists(temp)) File.Delete(temp); }
            finally { _gate.Release(); }
        }
    }
}
