using System.Net;
using System.Net.Sockets;
using System.Text;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Services;
using Moq;
using Xunit;

namespace ClamAVGui.Platform.Tests;

public class ProxyNetworkTests
{
    [Theory]
    [InlineData("socks5h://localhost")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://localhost:8080/path")]
    [InlineData("http://user:pass@localhost:8080")]
    public void RejectsInvalidOrUnsupportedProxySettings(string value) =>
        Assert.Throws<FormatException>(() => ProxyNetwork.Parse(value));

    [Fact]
    public async Task Socks5hUsesTheProxyForDestinationNameResolution()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var settings = new Mock<ISettingsService>();
        settings.Setup(service => service.LoadSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApplicationSettings { ProxyUrl = $"socks5h://127.0.0.1:{port}" });

        using var client = await new ProxyNetwork(settings.Object).CreateClientAsync(token);
        var response = client.GetStringAsync("http://clamav-test.invalid/check", token);
        using var connection = await listener.AcceptTcpClientAsync(token);
        await using var stream = connection.GetStream();
        var greeting = new byte[3];
        await stream.ReadExactlyAsync(greeting, token);
        Assert.Equal(new byte[] { 5, 1, 0 }, greeting);
        await stream.WriteAsync(new byte[] { 5, 0 }, token);

        var request = new byte[5];
        await stream.ReadExactlyAsync(request, token);
        Assert.Equal((byte)3, request[3]); // address type: unresolved domain name
        var destination = new byte[request[4] + 2];
        await stream.ReadExactlyAsync(destination, token);
        Assert.Equal("clamav-test.invalid", Encoding.ASCII.GetString(destination, 0, request[4]));
        await stream.WriteAsync(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 80 }, token);

        using var reader = new StreamReader(stream, leaveOpen: true);
        while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
        await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray(), token);
        Assert.Equal("OK", await response);
    }
}
