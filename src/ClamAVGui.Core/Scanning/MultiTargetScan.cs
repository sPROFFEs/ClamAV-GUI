using System.Diagnostics;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Scanning;

// Each target gets its own scanner invocation. Limit parallelism to avoid
// overwhelming local disks, network shares, or the ClamAV engine.
internal static class MultiTargetScan
{
    private const int MaxParallelTargets = 4;

    private sealed class InlineProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => report(value);
    }

    public static async Task<ScanExecutionResult> RunAsync(
        IScanBackend backend, ScanRequest request, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var gate = new SemaphoreSlim(MaxParallelTargets);
        var clock = Stopwatch.StartNew();
        var counts = new int[request.Targets.Count];
        var progressLock = new object();

        async Task<ScanExecutionResult> RunTargetAsync(ScanTarget target, int index)
        {
            var acquired = false;
            try
            {
                await gate.WaitAsync(cancellationToken);
                acquired = true;
                var targetProgress = new InlineProgress(p =>
                {
                    lock (progressLock)
                    {
                        counts[index] = p.ScannedFiles;
                        progress?.Report(p with { ScannedFiles = counts.Sum() });
                    }
                });
                var result = await backend.ScanAsync(request with { Targets = [target] }, targetProgress, cancellationToken);
                if (result.Verdict == ScanVerdict.Error)
                {
                    var errors = result.Errors.Count > 0 ? result.Errors : [result.RawError.Length > 0
                        ? result.RawError : $"Scanner exited with code {result.ExitCode}."];
                    result = result with { Errors = errors.Select(e => $"{target.Path}: {e}").ToArray() };
                }
                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Cancelled, ExitCode = 2, Backend = backend.Kind
                };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Error, ExitCode = 2, Backend = backend.Kind,
                    Errors = [$"{target.Path}: {ex.Message}"]
                };
            }
            finally
            {
                if (acquired) gate.Release();
            }
        }

        var results = await Task.WhenAll(request.Targets.Select(RunTargetAsync));
        clock.Stop();
        var detections = results.SelectMany(r => r.Detections).DistinctBy(d => d.FilePath).ToList();
        var errors = results.SelectMany(r => r.Errors).ToList();
        var verdict = results.Any(r => r.Verdict == ScanVerdict.Cancelled) ? ScanVerdict.Cancelled
            : detections.Count > 0 || results.Any(r => r.Verdict == ScanVerdict.Infected) ? ScanVerdict.Infected
            : results.Any(r => r.Verdict == ScanVerdict.Error) ? ScanVerdict.Error : ScanVerdict.Clean;

        static long Count(string? value) => long.TryParse(value, out var count) ? count : 0;
        return new ScanExecutionResult
        {
            Verdict = verdict,
            ExitCode = verdict == ScanVerdict.Clean ? 0 : verdict == ScanVerdict.Infected ? 1 : 2,
            Backend = backend.Kind,
            Detections = detections,
            Errors = errors,
            Duration = clock.Elapsed,
            Statistics = new ScanStatistics
            {
                KnownViruses = results.Select(r => r.Statistics?.KnownViruses).FirstOrDefault(v => v != null) ?? "0",
                EngineVersion = results.Select(r => r.Statistics?.EngineVersion).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "",
                ScannedFiles = results.Sum(r => Count(r.Statistics?.ScannedFiles)).ToString(),
                ScannedDirectories = results.Sum(r => Count(r.Statistics?.ScannedDirectories)).ToString(),
                InfectedFiles = detections.Count.ToString(),
                TimeTaken = $"{clock.Elapsed.TotalSeconds:F2} sec"
            },
            RawOutput = string.Join(Environment.NewLine, results.Select(r => r.RawOutput)),
            RawError = string.Join(Environment.NewLine, results.Select(r => r.RawError))
        };
    }
}
