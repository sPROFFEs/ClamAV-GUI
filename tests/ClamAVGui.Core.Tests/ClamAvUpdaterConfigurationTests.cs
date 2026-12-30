using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class ClamAvUpdaterConfigurationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingConfigurationUsesScannerDatabaseAndCleansUp(bool fail)
    {
        var root = Directory.CreateTempSubdirectory("clamav updater test ");
        try
        {
            var database = Directory.CreateDirectory(Path.Combine(root.FullName, "database with spaces")).FullName;
            var executable = Path.Combine(root.FullName, "freshclam.exe");
            await File.WriteAllTextAsync(executable, "");
            var installation = new ClamAvInstallation
            {
                RootDirectory = root.FullName, ClamScanPath = executable, FreshClamPath = executable,
                ConfigDirectory = root.FullName, DatabaseDirectory = database,
                Version = "test", Source = ClamAvInstallationSource.Custom
            };
            string? generated = null;
            var parser = new Mock<IClamAvOutputParser>();
            parser.Setup(p => p.ParseUpdateOutput("", "", 0, false))
                .Returns(new UpdateResult { Success = true, Output = "", Error = "" });
            var updater = new ClamAvUpdater(new Mock<IProcessRunner>().Object, parser.Object,
                () => Task.FromResult<ClamAvInstallation?>(installation),
                runFreshClam: async (request, token) =>
                {
                    var args = request.Arguments.ToList();
                    var index = args.IndexOf("--config-file");
                    Assert.True(index >= 0);
                    generated = args[index + 1];
                    var bytes = await File.ReadAllBytesAsync(generated, token);
                    Assert.False(bytes.Take(3).SequenceEqual(new byte[] { 0xef, 0xbb, 0xbf }));
                    var content = System.Text.Encoding.UTF8.GetString(bytes);
                    Assert.Contains($"DatabaseDirectory \"{database}\"", content);
                    Assert.Contains("DatabaseMirror database.clamav.net", content);
                    if (fail) throw new IOException("Simulated failure");
                    return new ProcessResult { ExitCode = 0, StandardOutput = "", StandardError = "" };
                });
            if (fail) await Assert.ThrowsAsync<IOException>(() => updater.UpdateDefinitionsAsync());
            else Assert.True((await updater.UpdateDefinitionsAsync()).Success);
            Assert.NotNull(generated);
            Assert.False(File.Exists(generated));
            Assert.False(File.Exists(Path.Combine(root.FullName, "freshclam.conf")));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task ExistingConfigurationIsPreserved()
    {
        var root = Directory.CreateTempSubdirectory("clamav updater test ");
        try
        {
            var executable = Path.Combine(root.FullName, "freshclam.exe");
            var config = Path.Combine(root.FullName, "freshclam.conf");
            await File.WriteAllTextAsync(executable, "");
            await File.WriteAllTextAsync(config, "custom configuration");
            var installation = new ClamAvInstallation
            {
                RootDirectory = root.FullName, ClamScanPath = executable, FreshClamPath = executable,
                ConfigDirectory = root.FullName, DatabaseDirectory = root.FullName,
                Version = "test", Source = ClamAvInstallationSource.Custom
            };
            var updater = new ClamAvUpdater(new Mock<IProcessRunner>().Object,
                new ClamAVGui.Core.Parsing.ClamAvOutputParser(),
                () => Task.FromResult<ClamAvInstallation?>(installation),
                runFreshClam: (request, _) =>
                {
                    Assert.Equal(config, request.Arguments.ToList()[request.Arguments.ToList().IndexOf("--config-file") + 1]);
                    return Task.FromResult(new ProcessResult { ExitCode = 0, StandardOutput = "", StandardError = "" });
                });
            await updater.UpdateDefinitionsAsync();
            Assert.Equal("custom configuration", await File.ReadAllTextAsync(config));
        }
        finally { root.Delete(recursive: true); }
    }
}