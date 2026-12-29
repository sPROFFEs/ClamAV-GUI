using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using ClamAVGui.Platform.Services;
using ClamAVGui.Platform.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClamAVGui.App.Services;

public sealed record AppReleaseAsset(
    string Name,
    [property: JsonPropertyName("browser_download_url")] string Url,
    string? Digest);

public sealed record AppReleaseInfo
{
    public bool Draft { get; init; }
    public bool Prerelease { get; init; }
    public AppReleaseAsset[] Assets { get; init; } = [];
    [JsonPropertyName("tag_name")]
    public string TagName { get; init; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("body")]
    public string Body { get; init; } = string.Empty;

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; init; } = string.Empty;
}

public interface IAppUpdateService
{
    string CurrentVersion { get; }
    Task<AppReleaseInfo?> CheckForUpdatesAsync(CancellationToken cancellationToken = default);
    Task<bool> ApplyUpdateAndRestartAsync(AppReleaseInfo release, IProgress<string>? progress = null, CancellationToken cancellationToken = default);
}

public sealed class AppUpdateService : IAppUpdateService
{
    private const string Repo = "sPROFFEs/ClamAV-GUI";
    private readonly ProxyNetwork _network;
    private readonly ILogger<AppUpdateService> _logger;

    public string CurrentVersion
    {
        get
        {
            var infoVer = typeof(AppUpdateService).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
            {
                var plusIdx = infoVer.IndexOf('+');
                var ver = plusIdx > 0 ? infoVer[..plusIdx] : infoVer;
                return ver.StartsWith('v') ? ver : $"v{ver}";
            }

            var verObj = Assembly.GetExecutingAssembly().GetName().Version;
            return verObj != null ? $"v{verObj.Major}.{verObj.Minor}.{verObj.Build}" : "v2.0.0-beta.1";
        }
    }

    public AppUpdateService(
        ProxyNetwork network,
        ILogger<AppUpdateService>? logger = null)
    {
        _network = network;
        _logger = logger ?? NullLogger<AppUpdateService>.Instance;
    }

    public async Task<AppReleaseInfo?> CheckForUpdatesAsync(CancellationToken cancellationToken = default)
    {
        using var client = await _network.CreateClientAsync(cancellationToken);
        client.DefaultRequestHeaders.Add("User-Agent", "ClamAV-GUI-Updater");
        client.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
        var releases = await client.GetFromJsonAsync<List<AppReleaseInfo>>(
            $"https://api.github.com/repos/{Repo}/releases?per_page=20", cancellationToken);
        var current = ParseVersion(CurrentVersion);
        var latest = releases?
            .Where(release => !release.Prerelease && !release.Draft && ParseVersion(release.TagName) != null)
            .MaxBy(release => ParseVersion(release.TagName));
        if (latest == null || current == null)
            throw new InvalidDataException("GitHub did not return a stable application release to compare.");
        return ParseVersion(latest.TagName) > current ? latest : null;
    }

    public async Task<bool> ApplyUpdateAndRestartAsync(
        AppReleaseInfo release,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        DirectoryInfo? staging = null;
        try
        {
            progress?.Report("Downloading and verifying the application update…");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(10));
            var token = timeout.Token;
            var windows = OperatingSystem.IsWindows();
            var os = windows ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
            var arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => throw new PlatformNotSupportedException("Unsupported update architecture.")
            };
            var extension = windows ? "zip" : "tar.gz";
            var assetName = $"ClamAV-GUI-{release.TagName}-{os}-{arch}.{extension}";
            var assetUrl = $"https://github.com/{Repo}/releases/download/{release.TagName}/{assetName}";
            var asset = release.Assets.SingleOrDefault(item => item.Name == assetName && item.Url == assetUrl);
            if (ParseVersion(release.TagName) == null ||
                asset?.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                throw new InvalidDataException("The release has no compatible package with a SHA-256 digest.");

            using var client = await _network.CreateClientAsync(token);
            staging = Directory.CreateTempSubdirectory("clamav-gui-update-");
            var archive = Path.Combine(staging.FullName, assetName);
            await using (var source = await client.GetStreamAsync(assetUrl, token))
            await using (var destination = File.Create(archive))
                await source.CopyToAsync(destination, token);
            await using (var file = File.OpenRead(archive))
            {
                if (!CryptographicOperations.FixedTimeEquals(await SHA256.HashDataAsync(file, token),
                    Convert.FromHexString(digest[7..])))
                    throw new InvalidDataException("The update archive did not match the published SHA-256 digest.");
            }

            var scriptName = windows ? "install.ps1" : "install.sh";
            var scriptPath = Path.Combine(staging.FullName, scriptName);
            var sourceUrl = $"https://raw.githubusercontent.com/{Repo}/{release.TagName}/{scriptName}";
            await File.WriteAllTextAsync(scriptPath, await client.GetStringAsync(sourceUrl, token), token);

            var start = new ProcessStartInfo { FileName = windows ? "powershell.exe" : "bash", UseShellExecute = false };
            if (windows)
            {
                foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File" })
                    start.ArgumentList.Add(argument);
            }
            start.ArgumentList.Add(scriptPath);
            start.Environment["CLAMAV_GUI_PACKAGE"] = archive;
            start.Environment["CLAMAV_GUI_UPDATE_PID"] = Environment.ProcessId.ToString();
            if (Avalonia.Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime
                { MainWindow: { } window })
                throw new InvalidOperationException("The desktop window is unavailable.");
            using var installer = Process.Start(start) ?? throw new InvalidOperationException("Could not start the update installer.");
            staging = null; // The installer now owns the verified package.
            window.Close();
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not apply GUI update");
            progress?.Report($"Update failed: {ex.Message}");
            return false;
        }
        finally
        {
            if (staging != null)
            {
                try { staging.Delete(recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static Version? ParseVersion(string tag) =>
        Version.TryParse(tag.TrimStart('v'), out var version) && version.Build >= 0 && version.Revision < 0 &&
        tag == $"v{version}" ? version : null;
}
