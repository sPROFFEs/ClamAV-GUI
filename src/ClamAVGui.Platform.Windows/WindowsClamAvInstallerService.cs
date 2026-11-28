using System.IO.Compression;
using System.Net.Http;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Services;

namespace ClamAVGui.Platform.Windows;

public sealed class WindowsClamAvInstallerService(
    IPlatformService platformService,
    ISettingsService settingsService,
    IProcessRunner processRunner,
    HttpClient? httpClient = null,
    ProxyNetwork? network = null) : IVersionedClamAvInstallerService
{
    private static readonly HttpClient DefaultHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly string[] RequiredBinaries = ["clamscan.exe", "freshclam.exe", "clamd.exe", "clamdscan.exe"];
    private string EngineDirectory => Path.Combine(platformService.UserDataDirectory, "clamav-engine");
    private string VersionsDirectory => Path.Combine(EngineDirectory, "versions");

    public bool SupportsAutomaticInstallation => RuntimeInformation.OSArchitecture is Architecture.X64 or Architecture.Arm64;
    public string RecommendedCommandOrMethod => "Install a portable package from Cisco Talos. Updating the GUI does not update the engine.";

    public async Task<IReadOnlyList<ClamAvEngineRelease>> GetReleasesAsync(CancellationToken cancellationToken = default)
    {
        using var configured = network != null ? await network.CreateClientAsync(cancellationToken) : null;
        var packages = await new WindowsClamAvReleaseCatalog(httpClient ?? configured ?? DefaultHttp)
            .GetPackagesAsync(RuntimeInformation.OSArchitecture, cancellationToken);
        return packages.Select(package => package.Release).ToArray();
    }

    public async Task<IReadOnlyList<ClamAvLocalEngine>> GetInstalledEnginesAsync(CancellationToken cancellationToken = default)
    {
        var directories = Directory.Exists(VersionsDirectory)
            ? Directory.GetDirectories(VersionsDirectory).Append(EngineDirectory)
            : new[] { EngineDirectory };
        var engines = new List<ClamAvLocalEngine>();
        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(directory, "clamscan.exe"))) continue;
            try
            {
                engines.Add(await ReadInstalledEngineAsync(directory, cancellationToken));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException or
                PlatformNotSupportedException or InvalidOperationException or InvalidDataException or TimeoutException or
                System.ComponentModel.Win32Exception)
            {
                // A deleted, incomplete or incompatible copy cannot be activated.
            }
        }
        return engines.OrderByDescending(engine => engine.Version).ThenBy(engine => engine.Directory).ToArray();
    }

    public async Task<ClamAvLocalEngine> ActivateInstalledEngineAsync(string directory, CancellationToken cancellationToken = default)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!IsLegacyDirectory(path) &&
            !string.Equals(Path.GetDirectoryName(path), VersionsDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose an engine from the downloaded engines list.");

        var engine = await ReadInstalledEngineAsync(path, cancellationToken);
        await SetActiveDirectoryAsync(engine.Directory, cancellationToken);
        return engine;
    }

    private async Task<ClamAvLocalEngine> ReadInstalledEngineAsync(string directory, CancellationToken cancellationToken)
    {
        var scanner = Path.Combine(directory, "clamscan.exe");
        var machine = ReadMachine(scanner);
        var architecture = machine switch
        {
            Machine.Arm64 when RuntimeInformation.OSArchitecture == Architecture.Arm64 => "ARM64",
            // Windows on ARM can run the x64 package installed by earlier GUI versions.
            Machine.Amd64 when SupportsAutomaticInstallation => "x64",
            _ => throw new PlatformNotSupportedException("This downloaded engine is not compatible with this Windows architecture.")
        };
        ValidateBinaries(directory, machine);
        var version = await processRunner.ReadClamAvVersionAsync(scanner, cancellationToken);
        return new ClamAvLocalEngine(directory, version, architecture, IsLegacyDirectory(directory));
    }

    private bool IsLegacyDirectory(string directory) =>
        string.Equals(directory, EngineDirectory, StringComparison.OrdinalIgnoreCase);

    public Task<bool> InstallAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default) =>
        InstallAsync(ClamAvEngineChannel.LongTermSupport, progress, cancellationToken);

    public async Task<bool> InstallAsync(ClamAvEngineChannel channel, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var stagingDirectory = Path.Combine(EngineDirectory, $".install-{Guid.NewGuid():N}");
        string? installedDirectory = null;
        var activated = false;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var token = timeout.Token;

            progress?.Report("Checking the latest engine releases from Cisco Talos…");
            var architecture = RuntimeInformation.OSArchitecture;
            using var configured = network != null ? await network.CreateClientAsync(token) : null;
            var http = httpClient ?? configured ?? DefaultHttp;
            var packages = await new WindowsClamAvReleaseCatalog(http).GetPackagesAsync(architecture, token);
            var package = packages.SingleOrDefault(candidate => candidate.Release.Channel == channel)
                ?? throw new InvalidOperationException("The selected release channel has no compatible package. Check available versions again.");
            progress?.Report($"Downloading {package.Release.Label}…");

            Directory.CreateDirectory(stagingDirectory);
            var zipPath = Path.Combine(stagingDirectory, "engine.zip");
            await DownloadVerifiedAsync(http, package, zipPath, token);

            progress?.Report("Extracting and verifying the engine…");
            var extractDirectory = Path.Combine(stagingDirectory, "archive");
            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractDirectory), token);
            token.ThrowIfCancellationRequested();

            var scanner = Directory.GetFiles(extractDirectory, "clamscan.exe", SearchOption.AllDirectories).Single();
            var binDirectory = Path.GetDirectoryName(scanner)!;
            var machine = architecture == Architecture.Arm64 ? Machine.Arm64 : Machine.Amd64;
            ValidateBinaries(binDirectory, machine);

            var actualVersion = await processRunner.ReadClamAvVersionAsync(scanner, token);
            if (actualVersion != package.Release.Version)
                throw new InvalidDataException($"clamscan reported {actualVersion}, expected {package.Release.Version}.");

            // The installation used by earlier GUI releases already stores its signatures here.
            var database = Path.Combine(EngineDirectory, "database");
            Directory.CreateDirectory(database);
            Directory.CreateDirectory(VersionsDirectory);
            installedDirectory = Path.Combine(VersionsDirectory,
                $"{package.Release.Version}-{package.Release.Architecture}-{Guid.NewGuid():N}");

            await File.WriteAllLinesAsync(Path.Combine(binDirectory, "freshclam.conf"),
                [$"DatabaseDirectory \"{database}\"", $"UpdateLogFile \"{Path.Combine(installedDirectory, "freshclam.log")}\"",
                 "DatabaseMirror database.clamav.net"], token);
            await File.WriteAllLinesAsync(Path.Combine(binDirectory, "clamd.conf"),
                [$"DatabaseDirectory \"{database}\"", $"LogFile \"{Path.Combine(installedDirectory, "clamd.log")}\"",
                 "TCPSocket 3310", "TCPAddr 127.0.0.1", "LogTime yes"], token);

            Directory.Move(binDirectory, installedDirectory);
            await SetActiveDirectoryAsync(installedDirectory, token);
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

    private async Task SetActiveDirectoryAsync(string directory, CancellationToken cancellationToken)
    {
        var settings = await settingsService.LoadSettingsAsync(cancellationToken);
        settings.CustomClamAvPath = directory;
        await settingsService.SaveSettingsAsync(settings, cancellationToken);
    }

    private static void ValidateBinaries(string directory, Machine machine)
    {
        foreach (var name in RequiredBinaries)
        {
            if (ReadMachine(Path.Combine(directory, name)) != machine)
                throw new InvalidDataException($"{name} has an unexpected processor architecture.");
        }
    }

    private static Machine ReadMachine(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (pe.PEHeaders.PEHeader == null)
            throw new BadImageFormatException($"{Path.GetFileName(path)} is not a Windows executable.");
        return pe.PEHeaders.CoffHeader.Machine;
    }

    private static async Task DownloadVerifiedAsync(HttpClient http, WindowsClamAvReleaseCatalog.Package package,
        string path, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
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
