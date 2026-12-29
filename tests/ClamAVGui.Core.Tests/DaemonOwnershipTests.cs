using ClamAVGui.Core.Parsing;
using ClamAVGui.Core.Configuration;
using ClamAVGui.Core.Protocol;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using Moq;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class DaemonOwnershipTests
{
    [Fact]
    public async Task PrivateDaemonRespondsAndOnlyTheOwnerCanStopIt()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/clamd")) return;
        var root = Directory.CreateTempSubdirectory();
        var db = root.CreateSubdirectory("test db");
        var endpoint = new UnixClamdEndpoint(Path.Combine(root.FullName, "private.sock"));
        var installation = new ClamAvInstallation
        {
            ClamScanPath = "/usr/bin/clamscan", ClamdPath = "/usr/sbin/clamd",
            DatabaseDirectory = db.FullName, Source = ClamAvInstallationSource.System, Version = "test"
        };
        var protocol = new ClamdProtocolClient(new ClamdTransportFactory());
        ClamAvDaemonManager Manager() => new(protocol, () => Task.FromResult<ClamAvInstallation?>(installation),
            () => Task.FromResult<ClamdEndpoint>(endpoint));
        var owner = Manager();
        var observer = Manager();
        try
        {
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("fixture"u8));
            await File.WriteAllTextAsync(Path.Combine(db.FullName, "fixture.hsb"), $"{hash}:7:Fixture.Test\n");
            var provider = new ClamAvConfigurationProvider(new ClamAvConfigParser());
            var config = await provider.InitializeManagedConfigAsync(installation, root.FullName, endpoint);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var process = await owner.StartManagedAsync(config, endpoint, timeout.Token);
            Assert.True((await owner.CheckHealthAsync(timeout.Token)).OwnedByApplication);
            await Assert.ThrowsAsync<InvalidOperationException>(() => observer.StartManagedAsync(config, endpoint, timeout.Token));
            await observer.StopAsync();
            Assert.True((await owner.CheckHealthAsync(timeout.Token)).ProtocolHealthy);
            await owner.StopAsync();
            Assert.True(process.Completion.IsCompleted);
            Assert.Null(owner.CurrentInstance);
        }
        finally
        {
            await observer.StopAsync();
            await owner.StopAsync();
            root.Delete(true);
        }
    }

    [Fact]
    public async Task StopAsync_WhenNoManagedProcess_DoesNotSendShutdownOrThrow()
    {
        var protocolMock = new Mock<IClamdProtocol>();
        var manager = new ClamAvDaemonManager(
            protocolMock.Object,
            () => Task.FromResult<ClamAvInstallation?>(null),
            () => Task.FromResult<ClamdEndpoint>(new TcpClamdEndpoint("127.0.0.1", 3310)));

        // Attempting to stop when unmanaged / external
        await manager.StopAsync();

        // Must NOT send SHUTDOWN to external endpoint
        protocolMock.Verify(p => p.ShutdownAsync(It.IsAny<ClamdEndpoint>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
