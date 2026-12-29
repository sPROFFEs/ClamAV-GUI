using System.Diagnostics;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Scanning;

internal static class ProcessScan
{
    public static async Task<ScanExecutionResult> RunAsync(IProcessRunner runner, IClamAvOutputParser parser,
        ScanBackendKind kind, string executable, string? workingDirectory, List<string> arguments,
        ScanRequest request, IProgress<ScanProgress>? progress, CancellationToken token)
    {
        foreach (var target in request.Targets)
            arguments.Add(Path.GetFullPath(target.Path));

        var stopwatch = Stopwatch.StartNew();
        var count = 0;
        var process = await runner.RunAsync(new ProcessRequest
        {
            FileName = executable,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            // Clean paths are streamed to the progress view. Only keep diagnostics,
            // detections and summary lines for the final parser.
            CaptureOutputLine = line => !line.EndsWith(": OK", StringComparison.Ordinal)
        }, onStdOutLine: line =>
        {
            if (parser.TryParseLine(line) is not { } parsed) return;
            count++;
            progress?.Report(new ScanProgress
            {
                CurrentFile = parsed.FilePath,
                ScannedFiles = count,
                StatusMessage = parsed.Status
            });
        }, cancellationToken: token).ConfigureAwait(false);

        var result = parser.Parse(process.StandardOutput, process.StandardError, process.ExitCode, kind, stopwatch.Elapsed);
        if (process.WasCancelled)
            return result with
            {
                Verdict = ScanVerdict.Cancelled,
                Statistics = (result.Statistics ?? new ScanStatistics()) with { ScannedFiles = count.ToString() }
            };
        return result;
    }
}
