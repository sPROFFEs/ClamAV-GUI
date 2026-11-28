using System.Text.RegularExpressions;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Services;

public static partial class ClamAvEngineVersion
{
    [GeneratedRegex(@"^ClamAV\s+(?<version>\d+\.\d+\.\d+)(?=[/\s]|$)", RegexOptions.Multiline)]
    private static partial Regex VersionLine();

    public static async Task<Version> ReadClamAvVersionAsync(this IProcessRunner runner, string scanner,
        CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var result = await runner.RunAsync(new ProcessRequest
        {
            FileName = scanner,
            Arguments = ["--version"],
            WorkingDirectory = Path.GetDirectoryName(scanner)
        }, cancellationToken: timeout.Token);

        cancellationToken.ThrowIfCancellationRequested();
        if (result.WasCancelled)
            throw new TimeoutException("clamscan --version did not respond within 15 seconds.");
        var match = VersionLine().Match(result.StandardOutput);
        if (result.ExitCode != 0 || !match.Success || !Version.TryParse(match.Groups["version"].Value, out var version))
        {
            var detail = result.StandardError.Trim();
            throw new InvalidOperationException($"clamscan --version could not report a valid engine version (exit {result.ExitCode}). {detail}".TrimEnd());
        }
        return version;
    }
}
