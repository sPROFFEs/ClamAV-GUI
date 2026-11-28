using ClamAVGui.Core.Parsing;
using ClamAVGui.Core.Configuration;
using ClamAVGui.Core.Models;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class ConfigParserTests
{
    private readonly ClamAvConfigParser _parser = new();

    [Fact]
    public async Task ManagedConfig_UsesUserOwnedLogAndSocketDirectoriesWithoutBom()
    {
        var directory = Path.Combine(Path.GetTempPath(), "clamav-config-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var database = Directory.CreateDirectory(Path.Combine(directory, "signatures")).FullName;
            var externalLog = Path.Combine(directory, "system-logs");
            var endpoint = new UnixClamdEndpoint(Path.Combine(directory, "runtime", "clamd.ctl"));
            var installation = new ClamAvInstallation
            {
                ClamScanPath = "/usr/bin/clamscan",
                DatabaseDirectory = database,
                LogDirectory = externalLog,
                Version = "test",
                Source = ClamAvInstallationSource.System
            };

            var path = await new ClamAvConfigurationProvider(_parser)
                .InitializeManagedConfigAsync(installation, directory, endpoint);
            var bytes = await File.ReadAllBytesAsync(path);
            var text = await File.ReadAllTextAsync(path);

            Assert.Equal((byte)'D', bytes[0]);
            Assert.Contains($"DatabaseDirectory \"{database}\"", text);
            Assert.Contains($"LogFile \"{Path.Combine(directory, "clamd.log")}\"", text);
            Assert.False(Directory.Exists(externalLog));
            Assert.True(Directory.Exists(Path.Combine(directory, "runtime")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Parse_ExactDirectiveMatching_DoesNotConfuseLogFileWithLogFileMaxSize()
    {
        var config = @"
# Sample configuration
LogFile /var/log/clamav/clamd.log
LogFileMaxSize 10M
LogTime yes
TCPSocket 3310
TCPAddr 127.0.0.1
";

        var directives = _parser.Parse(config);

        var logFile = _parser.GetDirectiveValue(directives, "LogFile");
        var logFileMaxSize = _parser.GetDirectiveValue(directives, "LogFileMaxSize");
        var tcpAddr = _parser.GetDirectiveValue(directives, "TCPAddr");

        Assert.Equal("/var/log/clamav/clamd.log", logFile);
        Assert.Equal("10M", logFileMaxSize);
        Assert.Equal("127.0.0.1", tcpAddr);
    }

    [Fact]
    public void Parse_IgnoresCommentsAndSampleMarker()
    {
        var config = @"
Example
# DatabaseDirectory /var/lib/clamav
; LogClean yes
DatabaseDirectory /opt/clamav/database
";

        var directives = _parser.Parse(config);

        Assert.Single(directives);
        Assert.Equal("DatabaseDirectory", directives[0].Name);
        Assert.Equal("/opt/clamav/database", directives[0].Value);
    }

    [Fact]
    public void SetOrUpdateDirective_UpdatesExistingAndAppendsNew()
    {
        var original = "TCPSocket 3310\nTCPAddr 0.0.0.0";
        var updated = _parser.SetOrUpdateDirective(original, "TCPAddr", "127.0.0.1");

        var directives = _parser.Parse(updated);
        Assert.Equal("127.0.0.1", _parser.GetDirectiveValue(directives, "TCPAddr"));
        Assert.Equal("3310", _parser.GetDirectiveValue(directives, "TCPSocket"));
    }
}
