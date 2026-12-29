using System.Security.Cryptography;
using ClamAVGui.Core.Services;
using ClamAVGui.Core.Exceptions;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClamAVGui.Core.Quarantine;

public sealed class QuarantineService : IQuarantineService
{
    private readonly Func<Task<string>> _directoryProvider;
    private readonly ILogger<QuarantineService> _logger;

    public QuarantineService(
        string defaultQuarantineDirectory,
        ILogger<QuarantineService>? logger = null)
        : this(() => Task.FromResult(defaultQuarantineDirectory), logger)
    {
    }

    public QuarantineService(
        Func<Task<string>> directoryProvider,
        ILogger<QuarantineService>? logger = null)
    {
        _directoryProvider = directoryProvider;
        _logger = logger ?? NullLogger<QuarantineService>.Instance;
    }

    private async Task<(string Dir, string MetaFile)> GetPathsAsync()
    {
        var dir = Path.GetFullPath(await _directoryProvider());
        Directory.CreateDirectory(dir);
        var meta = Path.Combine(dir, "quarantine.json");
        return (dir, meta);
    }

    public async Task<IReadOnlyList<QuarantineItem>> LoadItemsAsync(CancellationToken cancellationToken = default)
    {
        var (_, metaFile) = await GetPathsAsync();
        using var lease = await JsonStore.LockAsync(metaFile, cancellationToken);
        return await JsonStore.ReadListAsync<QuarantineItem>(metaFile, cancellationToken);
    }

    public async Task<QuarantineItem> QuarantineFileAsync(
        string sourcePath,
        string threatName,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("File to quarantine does not exist.", sourcePath);
        }

        var (dir, metaFile) = await GetPathsAsync();
        sourcePath = Path.GetFullPath(sourcePath);
        if (File.GetAttributes(sourcePath).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Cannot quarantine a symbolic link. Scan the original file instead.");
        if (IsManagedFile(dir, sourcePath))
            throw new IOException("This file is already managed by the quarantine vault.");

        var id = Guid.NewGuid();
        var destinationFileName = $"{id:N}.quarantine";
        var destinationPath = Path.Combine(dir, destinationFileName);

        long size;
        string sha256;

        using (var sourceStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            size = sourceStream.Length;
            using var sha = SHA256.Create();
            var hashBytes = await sha.ComputeHashAsync(sourceStream, cancellationToken);
            sha256 = Convert.ToHexString(hashBytes).ToLowerInvariant();
        }

        var item = new QuarantineItem
        {
            Id = id,
            QuarantinePath = destinationPath,
            OriginalPath = sourcePath,
            ThreatName = threatName,
            QuarantinedAt = DateTime.UtcNow,
            FileHashSha256 = sha256,
            FileSizeBytes = size,
            Notes = notes ?? string.Empty
        };

        using var lease = await JsonStore.LockAsync(metaFile, cancellationToken);
        var items = await JsonStore.ReadListAsync<QuarantineItem>(metaFile, cancellationToken);
        items.Insert(0, item);
        // Persist the restore information before removing the original. Never overwrite a
        // destination or treat an unsuccessful source deletion as a successful move.
        await JsonStore.WriteAsync(metaFile, items, cancellationToken);
        try
        {
            File.Move(sourcePath, destinationPath);
            if (File.Exists(sourcePath))
                throw new IOException($"The original still exists at {sourcePath}. Check file permissions.");
        }
        catch
        {
            if (!File.Exists(destinationPath))
            {
                items.Remove(item);
                await JsonStore.WriteAsync(metaFile, items, CancellationToken.None);
            }
            throw;
        }
        return item;
    }

    public static bool IsManagedFile(string? directory, string path)
    {
        if (string.IsNullOrWhiteSpace(directory) || Path.GetDirectoryName(path) is not { Length: > 0 } parent ||
            Path.GetRelativePath(directory, parent) != ".")
            return false;
        var name = Path.GetFileName(path);
        return name is "quarantine.json" or "quarantine.json.lock" ||
            name.StartsWith("quarantine.json.tmp.", StringComparison.Ordinal) &&
                Guid.TryParseExact(name["quarantine.json.tmp.".Length..], "N", out _) ||
            Path.GetExtension(name) == ".quarantine" && Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _);
    }

    private static string VaultPath(string directory, QuarantineItem item)
    {
        var expected = Path.Combine(directory, $"{item.Id:N}.quarantine");
        if (!string.Equals(expected, item.QuarantinePath, StringComparison.Ordinal))
            throw new InvalidDataException("This quarantine entry does not belong to the current vault.");
        return expected;
    }

    public async Task RestoreItemAsync(Guid id, string? targetPath = null, CancellationToken cancellationToken = default)
    {
        var (directory, metaFile) = await GetPathsAsync();
        using var lease = await JsonStore.LockAsync(metaFile, cancellationToken);
        var items = await JsonStore.ReadListAsync<QuarantineItem>(metaFile, cancellationToken);
        var item = items.FirstOrDefault(i => i.Id == id);
        if (item == null)
        {
            throw new ClamAvException(ClamAvErrorCode.QuarantineFailed, "Quarantined item not found in database.");
        }

        var path = VaultPath(directory, item);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Quarantined physical file is missing.", item.QuarantinePath);
        }

        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Cannot restore a symbolic link from quarantine.");

        var dest = targetPath ?? item.OriginalPath;
        var destDir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        // Verify hash integrity before restoring
        using (var stream = new FileStream(item.QuarantinePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var sha = SHA256.Create())
        {
            var hashBytes = await sha.ComputeHashAsync(stream, cancellationToken);
            var currentHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
            if (!string.IsNullOrEmpty(item.FileHashSha256) && !string.Equals(currentHash, item.FileHashSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ClamAvException(ClamAvErrorCode.QuarantineFailed, "Quarantined file hash mismatch - file may be corrupted.");
            }
        }

        File.Move(item.QuarantinePath, dest);

        items.Remove(item);
        await JsonStore.WriteAsync(metaFile, items, CancellationToken.None);
    }

    public async Task DeleteItemAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var (directory, metaFile) = await GetPathsAsync();
        using var lease = await JsonStore.LockAsync(metaFile, cancellationToken);
        var items = await JsonStore.ReadListAsync<QuarantineItem>(metaFile, cancellationToken);
        var item = items.FirstOrDefault(i => i.Id == id);
        if (item != null)
        {
            File.Delete(VaultPath(directory, item));

            items.Remove(item);
            await JsonStore.WriteAsync(metaFile, items, CancellationToken.None);
        }
    }

    public async Task ClearMissingFilesAsync(CancellationToken cancellationToken = default)
    {
        var (directory, metaFile) = await GetPathsAsync();
        using var lease = await JsonStore.LockAsync(metaFile, cancellationToken);
        var items = await JsonStore.ReadListAsync<QuarantineItem>(metaFile, cancellationToken);
        var existing = items.Where(i => File.Exists(i.QuarantinePath)).ToList();
        if (existing.Count != items.Count)
        {
            await JsonStore.WriteAsync(metaFile, existing, cancellationToken);
        }
    }

    public async Task PruneBeforeAsync(DateTime cutoff, CancellationToken cancellationToken = default)
    {
        var (directory, metaFile) = await GetPathsAsync();
        using var lease = await JsonStore.LockAsync(metaFile, cancellationToken);
        var items = await JsonStore.ReadListAsync<QuarantineItem>(metaFile, cancellationToken);
        int removed = 0;
        foreach (var item in items.Where(item => item.QuarantinedAt < cutoff).ToArray())
        {
            // Only delete vault objects created by the GUI, never originals or arbitrary metadata paths.
            var expected = Path.GetFullPath(Path.Combine(directory, $"{item.Id:N}.quarantine"));
            if (!string.Equals(expected, item.QuarantinePath, StringComparison.Ordinal))
                continue;
            try
            {
                File.Delete(expected);
                items.Remove(item);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not purge quarantined item {Id}", item.Id);
            }
        }
        if (removed > 0) await JsonStore.WriteAsync(metaFile, items, CancellationToken.None);
    }
}
