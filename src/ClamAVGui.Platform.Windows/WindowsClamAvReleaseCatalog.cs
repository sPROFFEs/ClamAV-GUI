using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Platform.Windows;

internal sealed class WindowsClamAvReleaseCatalog(HttpClient http)
{
    private const string Source = "https://github.com/Cisco-Talos/clamav/releases/download/";
    private const string Api = "https://api.github.com/repos/Cisco-Talos/clamav/releases?per_page=30";
    private const string TagPrefix = "clamav-";
    // Reject releases older than the November 2026 Talos security fixes.
    private static readonly Version MinimumLts = new(1, 4, 7);
    private static readonly Version MinimumStable = new(1, 5, 5);

    internal sealed record Package(ClamAvEngineRelease Release, Uri Url, byte[] Digest, long Size);

    public async Task<IReadOnlyList<Package>> GetPackagesAsync(Architecture architecture, CancellationToken cancellationToken)
    {
        var suffix = architecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => throw new PlatformNotSupportedException($"Windows architecture {architecture} is unsupported.")
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, Api);
        request.Headers.UserAgent.ParseAdd("ClamAV-GUI");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var releases = await response.Content.ReadFromJsonAsync<Release[]>(cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("Talos returned an empty release catalog.");

        var stableReleases = releases
            .Where(release => !release.Prerelease && !release.Draft &&
                release.Tag.StartsWith(TagPrefix, StringComparison.Ordinal))
            .Select(release => (Release: release, Version: ParseVersion(release.Tag[TagPrefix.Length..])))
            .Where(item => item.Version != null)
            .OrderByDescending(item => item.Version)
            .ToArray();

        var packages = new List<Package>(2);
        var lts = stableReleases.FirstOrDefault(item => item.Version!.Major == 1 && item.Version.Minor == 4);
        var stable = stableReleases.FirstOrDefault(item => item.Version! >= MinimumStable);
        if (lts.Version != null && lts.Version >= MinimumLts &&
            ToPackage(lts.Release, lts.Version, ClamAvEngineChannel.LongTermSupport) is { } ltsPackage)
            packages.Add(ltsPackage);
        if (stable.Version != null && ToPackage(stable.Release, stable.Version, ClamAvEngineChannel.Stable) is { } stablePackage)
            packages.Add(stablePackage);

        if (packages.Count == 0)
            throw new InvalidDataException($"Talos did not publish a supported Windows {suffix} ZIP with a SHA-256 digest.");
        return packages;

        Package? ToPackage(Release release, Version version, ClamAvEngineChannel channel)
        {
            var expectedName = $"clamav-{version}.win.{suffix}.zip";
            var expectedUrl = $"{Source}{release.Tag}/{expectedName}";
            var asset = release.Assets.FirstOrDefault(item => item.Name == expectedName &&
                item.Url == expectedUrl && item.State == "uploaded" && item.Size > 0);
            if (asset?.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                return null;
            try
            {
                return new Package(new ClamAvEngineRelease(channel, version, suffix),
                    new Uri(expectedUrl), Convert.FromHexString(digest[7..]), asset.Size);
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }

    private static Version? ParseVersion(string text) =>
        Version.TryParse(text, out var version) && version.Build >= 0 && version.Revision < 0 &&
        version.ToString() == text ? version : null;

    private sealed record Release(
        [property: JsonPropertyName("tag_name")] string Tag, bool Prerelease, bool Draft, Asset[] Assets);

    private sealed record Asset(string Name, [property: JsonPropertyName("browser_download_url")] string Url,
        string State, long Size, string? Digest);
}
