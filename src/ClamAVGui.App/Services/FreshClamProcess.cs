using System.Diagnostics;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Platform.Interfaces;
using ClamAVGui.Platform.Services;

namespace ClamAVGui.App.Services;

public sealed class FreshClamProcess(IProcessRunner runner, ProxyNetwork network, IPlatformService platform)
{
    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken token)
    {
        // Serialize GUI processes as well as calls in one GUI instance.
        var lockPath = Path.Combine(platform.UserDataDirectory, "freshclam.lock");
        using var updateLock = HoldLock(lockPath);
        var processes = Process.GetProcessesByName("freshclam");
        foreach (var process in processes) process.Dispose();
        if (processes.Length > 0)
            throw new InvalidOperationException("FreshClam is already running. Let the existing updater finish.");

        var proxy = await network.GetProxyAsync(token);
        if (proxy == null) return await runner.RunAsync(request, cancellationToken: token);

        var configuration = Directory.CreateTempSubdirectory("clamav-gui-freshclam-");
        try
        {
            var arguments = request.Arguments.ToList();
            var configIndex = arguments.IndexOf("--config-file");
            string[] lines = [];
            if (configIndex >= 0)
            {
                lines = await File.ReadAllLinesAsync(arguments[configIndex + 1], token);
                arguments.RemoveRange(configIndex, 2);
            }
            var config = Path.Combine(configuration.FullName, "freshclam.conf");
            var scheme = proxy.Scheme == "socks5" ? "socks5h" : proxy.Scheme;
            var host = new UriBuilder(proxy) { Scheme = scheme, Port = -1 }.Uri.GetLeftPart(UriPartial.Authority);
            var preserved = lines.Where(line => !line.TrimStart().StartsWith("HTTPProxy", StringComparison.OrdinalIgnoreCase)).ToList();
            if (lines.Length == 0) preserved.Add("DatabaseMirror database.clamav.net");
            preserved.Add($"HTTPProxyServer {host}");
            preserved.Add($"HTTPProxyPort {proxy.Port}");
            await File.WriteAllLinesAsync(config, preserved, token);
            arguments.AddRange(["--config-file", config, "--no-dns"]);

            var environment = new Dictionary<string, string>(request.EnvironmentVariables ?? new Dictionary<string, string>())
            {
                ["NO_PROXY"] = string.Empty,
                ["no_proxy"] = string.Empty
            };
            return await runner.RunAsync(request with { Arguments = arguments, EnvironmentVariables = environment },
                cancellationToken: token);
        }
        finally
        {
            configuration.Delete(recursive: true);
        }
    }

    private static FileStream HoldLock(string path)
    {
        try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new InvalidOperationException("Another GUI process is updating signatures.", ex); }
    }
}
