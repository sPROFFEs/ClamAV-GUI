using System.Diagnostics;
using System.Text.Json;

namespace ClamAVGui.Core.Services;

internal static class JsonStore
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // The desktop, scheduled scans and unattended updates can run in separate processes.
    // Use a stable lock file because the data file is atomically replaced on every write.
    public static async Task<FileStream> LockAsync(string path, CancellationToken token)
    {
        var started = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (started.Elapsed < TimeSpan.FromSeconds(5))
            {
                await Task.Delay(25, token).ConfigureAwait(false);
            }
        }
    }

    public static async Task<List<T>> ReadListAsync<T>(string path, CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                16384, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var items = await JsonSerializer.DeserializeAsync<List<T>>(file, cancellationToken: token).ConfigureAwait(false);
            if (items == null || items.Any(item => item == null)) throw new JsonException();
            return items;
        }
        catch (FileNotFoundException) { return []; }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Cannot read {path}. The original file has been preserved.", ex);
        }
    }

    public static async Task WriteAsync<T>(string path, T data, CancellationToken token, bool indent = false)
    {
        var temp = path + ".tmp." + Guid.NewGuid().ToString("N");
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                16384, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(file, data, indent ? Indented : null, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
