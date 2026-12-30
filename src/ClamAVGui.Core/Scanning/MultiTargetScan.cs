using System.Diagnostics;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Scanning;

internal static class MultiTargetScan
{

    private sealed class InlineProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => report(value);
    }

    public static async Task<ScanExecutionResult> RunAsync(
        IScanBackend backend, ScanRequest request, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken, int maxParallelTargets)
    {
        var limit = Math.Clamp(maxParallelTargets, 1, ScanLimits.MaxOnDemandTargets);
        using var gate = new SemaphoreSlim(limit, limit);
        var clock = Stopwatch.StartNew();
        var counts = new int[request.Targets.Count];
        var infected = new int[request.Targets.Count];
        var totals = request.Targets.Select(t => t.Type == ScanTargetType.File ? (int?)1 : null).ToArray();
        var progressLock = new object();

        // Directory totals are estimates because the contents can change during a scan.
        // If enumeration fails, let the scanner proceed with an unknown total.
        static int? CountFiles(ScanTarget target, bool recursive, CancellationToken token)
        {
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = recursive,
                    IgnoreInaccessible = false,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                var count = 0;
                foreach (var _ in Directory.EnumerateFiles(target.Path, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    if (count == int.MaxValue) return null;
                    count++;
                }
                return count;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return null;
            }
        }

        void ReportTarget(int index, ScanTargetState state, ScanProgress? file = null)
        {
            lock (progressLock)
            {
                if (file != null)
                {
                    counts[index] = file.ScannedFiles;
                    if (file.StatusMessage.EndsWith("FOUND", StringComparison.OrdinalIgnoreCase)) infected[index]++;
                    if (file.TotalFiles is > 0) totals[index] = file.TotalFiles;
                }
                progress?.Report((file ?? new ScanProgress()) with
                {
                    ScannedFiles = counts.Sum(),
                    Target = new ScanTargetProgress(request.Targets[index].Path, state,
                        counts[index], infected[index], totals[index])
                });
            }
        }

        for (var i = 0; i < request.Targets.Count; i++) ReportTarget(i, ScanTargetState.Queued);

        async Task<ScanExecutionResult> RunTargetAsync(ScanTarget target, int index)
        {
            var acquired = false;
            ScanExecutionResult result;
            try
            {
                await gate.WaitAsync(cancellationToken);
                acquired = true;
                if (target.Type == ScanTargetType.Directory)
                {
                    ReportTarget(index, ScanTargetState.Counting);
                    totals[index] = await Task.Run(() => CountFiles(target, request.Profile.Recursive, cancellationToken), cancellationToken);
                }
                ReportTarget(index, ScanTargetState.Starting);
                var targetProgress = new InlineProgress(p => ReportTarget(index, ScanTargetState.Scanning, p));
                result = await backend.ScanAsync(request with { Targets = [target] }, targetProgress, cancellationToken);
                if (result.Verdict == ScanVerdict.Error)
                {
                    var errors = result.Errors.Count > 0 ? result.Errors : [result.RawError.Length > 0
                        ? result.RawError : $"Scanner exited with code {result.ExitCode}."];
                    result = result with { Errors = errors.Select(e => $"{target.Path}: {e}").ToArray() };
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                result = new ScanExecutionResult { Verdict = ScanVerdict.Cancelled, ExitCode = 2, Backend = backend.Kind };
            }
            catch (Exception ex)
            {
                result = new ScanExecutionResult
                {
                    Verdict = ScanVerdict.Error, ExitCode = 2, Backend = backend.Kind,
                    Errors = [$"{target.Path}: {ex.Message}"]
                };
            }
            finally
            {
                if (acquired) gate.Release();
            }

            lock (progressLock)
            {
                if (int.TryParse(result.Statistics?.ScannedFiles, out var count))
                    counts[index] = Math.Max(counts[index], count);
                infected[index] = Math.Max(infected[index], result.Detections.Count);
            }
            ReportTarget(index, result.Verdict switch
            {
                ScanVerdict.Cancelled => ScanTargetState.Cancelled,
                ScanVerdict.Error => ScanTargetState.Failed,
                _ => ScanTargetState.Completed
            });
            return result;
        }

        var results = await Task.WhenAll(request.Targets.Select(RunTargetAsync));
        clock.Stop();
        if (results.Length == 1) return results[0];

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
