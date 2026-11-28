using System.IO.Compression;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;

namespace ClamAVGui.Platform.Windows;

public sealed class WindowsClamAvInstallerService(
    IPlatformService platformService,
    ISettingsService settingsService,
    IProcessRunner processRunner,
    HttpClient? httpClient = null) : IVersionedClamAvInstallerService
{
    private static readonly HttpClient DefaultHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly string[] RequiredBinaries = ["clamscan.exe", "freshclam.exe", "clamd.exe", "clamdscan.exe"];
    private readonly HttpClient _http = httpClient ?? DefaultHttp;

    public bool SupportsAutomaticInstallation => RuntimeInformation.OSArchitecture is Architecture.X64 or Architecture.Arm64;
    public string RecommendedCommandOrMethod => "Install a portable package from Cisco Talos. Updating the GUI does not update the engine.";

    public async Task<IReadOnlyList<ClamAvEngineRelease>> GetReleasesAsync(CancellationToken cancellationToken = default)
    {
        var packages = await new WindowsClamAvReleaseCatalog(_http)
            .GetPackagesAsync(RuntimeInformation.OSArchitecture, cancellationToken);
        return packages.Select(package => package.Release).ToArray();
    }

    public Task<bool> InstallAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
        InstallAsync(ClamAvEngineChannel.LongTermSupport, progress, cancellationToken);

    public async Task<bool> InstallAsync(ClamAvEngineChannel channel, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var engineDirectory = Path.Combine(platformService.UserDataDirectory, "clamav-engine");
        var stagingDirectory = Path.Combine(engineDirectory, $".install-{Guid.NewGuid():N}");
        string? installedDirectory = null;
        var activated = false;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var token = timeout.Token;

            progress?.Report("Checking the latest engine releases from Cisco Talos…");
            var architecture = RuntimeInformation.OSArchitecture;
            var packages = await new WindowsClamAvReleaseCatalog(_http).GetPackagesAsync(architecture, token);
            var package = packages.SingleOrDefault(candidate => candidate.Release.Channel == channel)
                ?? throw new InvalidOperationException("The selected release channel has no compatible package. Check available versions again.");
            progress?.Report($"Downloading {package.Release.Label}…");

            Directory.CreateDirectory(stagingDirectory);
            var zipPath = Path.Combine(stagingDirectory, "engine.zip");
            await DownloadVerifiedAsync(package, zipPath, token);

            progress?.Report("Extracting and verifying the engine…");
            var extractDirectory = Path.Combine(stagingDirectory, "archive");
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDirectory), token);
            token.ThrowIfCancellationRequested();

            var scanner = Directory.GetFiles(extractDirectory, "clamscan.exe", SearchOption.AllDirectories).Single();
            var binDirectory = Path.GetDirectoryName(scanner)!;
            var machine = architecture == Architecture.Arm64 ? Machine.Arm64 : Machine.Amd64;
            foreach (var name in RequiredBinaries)
            {
                using var exe = File.OpenRead(Path.Combine(binDirectory, name));
                using var pe = new PEReader(exe);
                if (pe.PEHeaders.PEHeader == null || pe.PEHeaders.CoffHeader.Machine != machine)
                    throw new InvalidDataException($"{name} does not match the selected {package.Release.Architecture} package.");
            }

            var actualVersion = await processRunner.ReadClamAvVersionAsync(scanner, token);
            if (actualVersion != package.Release.Version)
                throw new InvalidDataException($"clamscan reported {actualVersion}, expected {package.Release.Version}.");

            // The installation used by earlier GUI releases already stores its signatures here.
            var database = Path.Combine(engineDirectory, "database");
            Directory.CreateDirectory(database);
            var versionsDirectory = Path.Combine(engineDirectory, "versions");
            Directory.CreateDirectory(versionsDirectory);
            installedDirectory = Path.Combine(versionsDirectory,
                $"{package.Release.Version}-{package.Release.Architecture}-{Guid.NewGuid():N}");

            await File.WriteAllLinesAsync(Path.Combine(binDirectory, "freshclam.conf"),
                [$"DatabaseDirectory \"{database}\"", $"UpdateLogFile \"{Path.Combine(installedDirectory, "freshclam.log")}\"",
                 "DatabaseMirror database.clamav.net"], token);
            await File.WriteAllLinesAsync(Path.Combine(binDirectory, "clamd.conf"),
                [$"DatabaseDirectory \"{database}\"", $"LogFile \"{Path.Combine(installedDirectory, "clamd.log")}\"",
                 "TCPSocket 3310", "TCPAddr 127.0.0.1", "LogTime yes"], token);

            Directory.Move(binDirectory, installedDirectory);
            var settings = await settingsService.LoadSettingsAsync(token);
            settings.CustomClamAvPath = installedDirectory;
            await settingsService.SaveSettingsAsync(settings, token);
            activated = true;
            progress?.Report($"{package.Release.Label} installed. Run a signature update if the database is empty.");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            progress?.Report($"Engine installation failed. {ex.Message}");
            return false;
        }
        finally
        {
            DeleteDirectory(stagingDirectory);
            if (!activated && installedDirectory != null) DeleteDirectory(installedDirectory);
        }
    }

    private async Task DownloadVerifiedAsync(WindowsClamAvReleaseCatalog.Package package,
        string path, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var destination = File.Create(path))
            await source.CopyToAsync(destination, cancellationToken);

        await using var archive = File.OpenRead(path);
        if (archive.Length != package.Size ||
            !CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(archive, cancellationToken), package.Digest))
            throw new InvalidDataException("The downloaded ZIP does not match the size or SHA-256 published by Talos.");
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
