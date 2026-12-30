using ClamAVGui.Core.Exceptions;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClamAVGui.Core.Scanning;

public sealed class ScanCoordinator : IScanCoordinator
{
    private readonly SemaphoreSlim _gate;
    private readonly IClamAvScanner _scanner;
    private readonly ILogger<ScanCoordinator> _logger;
    private readonly IHistoryService? _history;
    private readonly IThreatEventSink? _eventSink;

    public ScanCoordinator(
        IClamAvScanner scanner,
        int maxConcurrency = 1,
        ILogger<ScanCoordinator>? logger = null,
        IHistoryService? history = null,
        IThreatEventSink? eventSink = null)
    {
        _scanner = scanner;
        _gate = new SemaphoreSlim(Math.Max(1, maxConcurrency), Math.Max(1, maxConcurrency));
        _logger = logger ?? NullLogger<ScanCoordinator>.Instance;
        _history = history;
        _eventSink = eventSink;
    }

    public async Task<ScanExecutionResult> QueueAsync(
        ScanRequest request,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Queuing scan request for {TargetCount} targets", request.Targets.Count);
        var started = DateTimeOffset.UtcNow;
        try
        {
            await _gate.WaitAsync(cancellationToken);
            ScanExecutionResult result;
            try
            {
                result = await _scanner.ScanAsync(request, progress, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
            var saveError = await RecordAsync(new ScanReport(started, DateTimeOffset.UtcNow, request.Origin, request.Targets,
                result.Verdict, result.Backend, result.Statistics, result.Detections, result.Errors));
            return result with { ReportSaveError = saveError };
        }
        catch (Exception ex)
        {
            var cancelled = ex is OperationCanceledException;
            await RecordAsync(new ScanReport(started, DateTimeOffset.UtcNow, request.Origin, request.Targets,
                cancelled ? ScanVerdict.Cancelled : ScanVerdict.Error, null, null, [],
                cancelled ? [] : [ex.Message]));
            throw;
        }
    }

    private async Task<string?> RecordAsync(ScanReport report)
    {
        string? error = null;
        try
        {
            if (_history != null) await _history.LogScanReportAsync(report);
        }
        catch (Exception ex)
        {
            error = $"Could not save scan report. {ex.Message}";
            _logger.LogError(ex, "Could not save scan report");
        }
        try
        {
            if (_eventSink != null && (report.Verdict == ScanVerdict.Infected || report.Detections.Count > 0))
                await _eventSink.WriteAsync(report);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not write the detection to the system event log");
        }
        return error;
    }
}

public sealed class ClamAvScanner : IClamAvScanner
{
    private readonly IEnumerable<IScanBackend> _backends;
    private readonly ISettingsService? _settingsService;
    private readonly ISystemMemoryProvider _memoryProvider;
    private readonly IQuarantineService? _quarantineService;
    private readonly ILogger<ClamAvScanner> _logger;

    public ClamAvScanner(
        IEnumerable<IScanBackend> backends,
        IQuarantineService? quarantineService = null,
        ILogger<ClamAvScanner>? logger = null,
        ISettingsService? settingsService = null,
        ISystemMemoryProvider? memoryProvider = null)
    {
        _backends = backends;
        _settingsService = settingsService;
        _memoryProvider = memoryProvider ?? new SystemMemoryProvider();
        _quarantineService = quarantineService;
        _logger = logger ?? NullLogger<ClamAvScanner>.Instance;
    }

    public async Task<ScanExecutionResult> ScanAsync(
        ScanRequest request,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (request.Targets.Count == 0)
        {
            throw new ArgumentException("Scan request contains no targets.", nameof(request));
        }
        if (request.Origin != ScanOrigin.Monitoring && request.Targets.Count > ScanLimits.MaxOnDemandTargets)
            throw new ArgumentException($"A scan can contain at most {ScanLimits.MaxOnDemandTargets} targets.", nameof(request));

        IScanBackend? selectedBackend = null;

        if (request.PreferredBackend.HasValue)
        {
            selectedBackend = _backends.FirstOrDefault(b => b.Kind == request.PreferredBackend.Value);
        }

        if (selectedBackend == null || !await selectedBackend.IsAvailableAsync(cancellationToken))
        {
            selectedBackend = null;
            // Default selection hierarchy: ClamScan (most capable for local full option set) -> ClamDScan -> ClamD
            foreach (var backend in _backends.OrderBy(b => b.Kind switch
            {
                ScanBackendKind.ClamScan => 1,
                ScanBackendKind.ClamDScan => 2,
                ScanBackendKind.ClamD => 3,
                _ => 4
            }))
            {
                if (await backend.IsAvailableAsync(cancellationToken))
                {
                    selectedBackend = backend;
                    break;
                }
            }
        }

        if (selectedBackend == null)
        {
            throw new ClamAvException(ClamAvErrorCode.ClamAvNotFound, "No available ClamAV scanner backend found.");
        }

        _logger.LogInformation("Starting scan with backend {BackendKind}", selectedBackend.Kind);
        var useVault = request.MoveToQuarantine && _quarantineService != null;
        var backendRequest = useVault ? request with { MoveToQuarantine = false } : request;
        ScanExecutionResult result;
        // Monitoring supplies a bounded batch of changed files. Process-backed
        // scanners accept multiple paths, so load signatures once per batch.
        // Keep per-target parallelism and progress for on-demand scans.
        var monitoringFiles = request.Origin == ScanOrigin.Monitoring &&
            request.Targets.All(target => target.Type == ScanTargetType.File);
        if (!monitoringFiles && (request.Targets.Count > 1 || (request.Origin != ScanOrigin.Monitoring && progress != null)))
        {
            var settings = _settingsService == null ? null : await _settingsService.LoadSettingsAsync(cancellationToken);
            var limit = ScanConcurrencyPolicy.GetMaxParallelTargets(
                _memoryProvider.GetTotalPhysicalBytes(), settings?.BypassScanMemoryLimit == true);
            _logger.LogInformation("Running scan with up to {MaxParallelTargets} concurrent targets", limit);
            result = await MultiTargetScan.RunAsync(selectedBackend, backendRequest, progress, cancellationToken, limit);
        }
        else
        {
            result = await selectedBackend.ScanAsync(backendRequest, progress, cancellationToken);
        }


        // All automatic moves go through the vault so files can be found, restored and expired.
        if (useVault && result.Verdict != ScanVerdict.Cancelled && result.Detections.Count > 0)
        {
            var errors = result.Errors.ToList();
            var moved = new HashSet<string>();
            foreach (var threat in result.Detections.DistinctBy(item => item.FilePath))
            {
                try
                {
                    if (!request.Targets.Any(target => ContainsFile(target, threat.FilePath)))
                        throw new IOException("Detection path does not match the scan targets.");
                    await _quarantineService!.QuarantineFileAsync(threat.FilePath, threat.ThreatName,
                        "Quarantined after automatic detection", cancellationToken);
                    moved.Add(threat.FilePath);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    result = result with { Verdict = ScanVerdict.Cancelled };
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Failed to quarantine infected file: {FilePath}", threat.FilePath);
                    errors.Add($"Could not quarantine '{threat.FilePath}': {ex.Message}");
                }
            }
            result = result with
            {
                Errors = errors,
                Detections = result.Detections.Select(item => item with { Quarantined = moved.Contains(item.FilePath) }).ToArray()
            };
        }

        return result;
    }

    private static bool ContainsFile(ScanTarget target, string file)
    {
        if (!Path.IsPathFullyQualified(file)) return false;
        var path = Path.GetFullPath(target.Path);
        if (target.Type == ScanTargetType.File)
            return Path.GetRelativePath(path, file) == ".";
        var relative = Path.GetRelativePath(path, file);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
