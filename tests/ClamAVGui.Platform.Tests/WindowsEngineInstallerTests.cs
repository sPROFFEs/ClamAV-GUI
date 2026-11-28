using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Windows;
using Moq;
using Xunit;

namespace ClamAVGui.Platform.Tests;

public sealed class WindowsEngineInstallerTests
{
    [Theory]
    [InlineData(Architecture.X64, "x64")]
    [InlineData(Architecture.Arm64, "arm64")]
    public async Task CatalogSelectsNewestPatchedStableAndLtsForNativeArchitecture(Architecture architecture, string suffix)
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.True(request.Headers.CacheControl?.NoCache);
            return Catalog(Release("1.4.7"), Release("1.5.5"), Release("1.4.10"), Release("1.5.10"),
                Release("2.0.0", prerelease: true), Release("2.1.0", draft: true));
        }));

        var packages = await new WindowsClamAvReleaseCatalog(http).GetPackagesAsync(architecture, default);
        Assert.Collection(packages,
            lts => AssertPackage(lts, ClamAvEngineChannel.LongTermSupport, "1.4.10"),
            stable => AssertPackage(stable, ClamAvEngineChannel.Stable, "1.5.10"));

        void AssertPackage(WindowsClamAvReleaseCatalog.Package package, ClamAvEngineChannel channel, string version)
        {
            Assert.Equal(channel, package.Release.Channel);
            Assert.Equal(Version.Parse(version), package.Release.Version);
            Assert.Equal(suffix, package.Release.Architecture);
            Assert.EndsWith($"/clamav-{version}.win.{suffix}.zip", package.Url.AbsoluteUri);
        }
    }

    [Fact]
    public async Task InstallRefreshesCatalogAndRejectsTamperedZipWithoutSwitchingEngine()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var reads = 0;
            using var http = new HttpClient(new Handler(request =>
            {
                if (request.RequestUri!.Host == "api.github.com")
                    return Catalog(Release(++reads == 1 ? "1.4.7" : "1.4.8"));

                Assert.Contains("/clamav-1.4.8/", request.RequestUri.AbsoluteUri);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([42]) };
            }));
            var settings = new Mock<ISettingsService>(MockBehavior.Strict);
            var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
            var service = new WindowsClamAvInstallerService(PlatformAt(directory.FullName), settings.Object, runner.Object, http);
            Assert.Equal(new Version(1, 4, 7), Assert.Single(await service.GetReleasesAsync()).Version);

            var progress = new Messages();
            Assert.False(await service.InstallAsync(ClamAvEngineChannel.LongTermSupport, progress));
            Assert.Equal(2, reads);
            Assert.Contains(progress.Entries, message => message.Contains("SHA-256", StringComparison.Ordinal));
            Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(directory.FullName, "clamav-engine")));
            settings.VerifyNoOtherCalls();
            runner.VerifyNoOtherCalls();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task OfficialWindowsPackagesCanBeSwitchedOfflineAndPreserveExistingDatabase()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("CLAMAV_GUI_WINDOWS_ENGINE_SMOKE") != "1")
            return;

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var platform = PlatformAt(directory.FullName);
            var settings = new SettingsService(directory.FullName);
            var legacyEngine = Path.Combine(directory.FullName, "clamav-engine");
            var database = Directory.CreateDirectory(Path.Combine(legacyEngine, "database")).FullName;
            var preserved = Path.Combine(database, "preserved.txt");
            await File.WriteAllTextAsync(preserved, "existing signatures");
            await settings.SaveSettingsAsync(new ApplicationSettings { CustomClamAvPath = legacyEngine });

            var runner = new ProcessRunner();
            var service = new WindowsClamAvInstallerService(platform, settings, runner);
            var releases = await service.GetReleasesAsync();
            var release = Assert.Single(releases, item => item.Channel == ClamAvEngineChannel.LongTermSupport);
            var progress = new Messages();
            Assert.True(await service.InstallAsync(release.Channel, progress), string.Join(Environment.NewLine, progress.Entries));
            var saved = await settings.LoadSettingsAsync();
            var active = await new WindowsClamAvBinaryLocator(platform).FindInstallationAsync(saved.CustomClamAvPath);
            Assert.NotNull(active);
            Assert.NotEqual(legacyEngine, active.RootDirectory);
            Assert.Equal(database, active.DatabaseDirectory);
            Assert.Equal("existing signatures", await File.ReadAllTextAsync(preserved));
            Assert.True(await runner.ReadClamAvVersionAsync(active.ClamScanPath) >= release.Version);

            var ltsDirectory = active.RootDirectory!;
            foreach (var file in Directory.EnumerateFiles(ltsDirectory))
            {
                if (Path.GetExtension(file) is ".dll" or ".exe")
                    File.Copy(file, Path.Combine(legacyEngine, Path.GetFileName(file)));
            }
            Assert.True(await service.InstallAsync(ClamAvEngineChannel.Stable, progress),
                string.Join(Environment.NewLine, progress.Entries));

            using var offline = new HttpClient(new Handler(_ => throw new InvalidOperationException("Unexpected network request.")));
            var local = new WindowsClamAvInstallerService(platform, settings, runner, offline);
            var engines = await local.GetInstalledEnginesAsync();
            Assert.Equal(3, engines.Count);
            var lts = Assert.Single(engines, item => item.Directory == ltsDirectory);
            var legacy = Assert.Single(engines, item => item.IsLegacy);
            saved = await settings.LoadSettingsAsync();
            var stable = Assert.Single(engines, item => item.Directory == saved.CustomClamAvPath);
            Assert.True(stable.Version > lts.Version);

            foreach (var engine in new[] { lts, legacy, stable })
            {
                Assert.Equal(engine, await local.ActivateInstalledEngineAsync(engine.Directory));
                saved = await settings.LoadSettingsAsync();
                Assert.Equal(engine.Directory, saved.CustomClamAvPath);
                active = await new WindowsClamAvBinaryLocator(platform).FindInstallationAsync(saved.CustomClamAvPath);
                Assert.NotNull(active);
                Assert.Equal(database, active.DatabaseDirectory);
                Assert.Equal(engine.Version, await runner.ReadClamAvVersionAsync(active.ClamScanPath));
            }
            Assert.Equal("existing signatures", await File.ReadAllTextAsync(preserved));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ActivationRejectsFoldersOutsideTheManagedEngineDirectory()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var settings = new Mock<ISettingsService>(MockBehavior.Strict);
            var runner = new Mock<IProcessRunner>(MockBehavior.Strict);
            var service = new WindowsClamAvInstallerService(PlatformAt(directory.FullName), settings.Object, runner.Object);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ActivateInstalledEngineAsync(directory.FullName));
            settings.VerifyNoOtherCalls();
            runner.VerifyNoOtherCalls();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static IPlatformService PlatformAt(string path)
    {
        var platform = new Mock<IPlatformService>();
        platform.SetupGet(value => value.UserDataDirectory).Returns(path);
        return platform.Object;
    }

    private static HttpResponseMessage Catalog(params object[] releases) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(releases) };

    private static object Release(string version, bool prerelease = false, bool draft = false) => new
    {
        tag_name = $"clamav-{version}", prerelease, draft,
        assets = new[] { "x64", "arm64" }.Select(suffix => new
        {
            name = $"clamav-{version}.win.{suffix}.zip",
            browser_download_url = $"https://github.com/Cisco-Talos/clamav/releases/download/clamav-{version}/clamav-{version}.win.{suffix}.zip",
            state = "uploaded",
            size = 1,
            digest = "sha256:" + new string('0', 64)
        })
    };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class Messages : IProgress<string>
    {
        public List<string> Entries { get; } = new();
        public void Report(string value) => Entries.Add(value);
    }
}
