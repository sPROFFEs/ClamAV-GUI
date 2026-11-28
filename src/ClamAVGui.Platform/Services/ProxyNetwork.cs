using System.Net;
using ClamAVGui.Core.Interfaces;

namespace ClamAVGui.Platform.Services;

public sealed class ProxyNetwork(ISettingsService settings)
{
    public static Uri? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var proxy) ||
            proxy.Scheme is not ("http" or "https" or "socks5" or "socks5h") ||
            string.IsNullOrWhiteSpace(proxy.Host) || proxy.Port is < 1 or > 65535 ||
            proxy.AbsolutePath != "/" || proxy.Query.Length > 0 || proxy.Fragment.Length > 0 ||
            proxy.UserInfo.Length > 0)
            throw new FormatException("Enter an HTTP or SOCKS5 proxy URL with host and port, without credentials.");
        return proxy;
    }

    public async Task<Uri?> GetProxyAsync(CancellationToken token = default) =>
        Parse((await settings.LoadSettingsAsync(token)).ProxyUrl);

    public async Task<HttpClient> CreateClientAsync(CancellationToken token = default)
    {
        var proxy = await GetProxyAsync(token);
        if (proxy == null) return new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // .NET uses remote DNS with socks5://; FreshClam/libcurl uses socks5h://.
        if (proxy.Scheme == "socks5h")
            proxy = new UriBuilder(proxy) { Scheme = "socks5" }.Uri;
        return new HttpClient(new HttpClientHandler { Proxy = new WebProxy(proxy) { BypassProxyOnLocal = false } })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
    }
}
