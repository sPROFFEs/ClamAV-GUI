using ClamAVGui.Core.Exceptions;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Scanning;

public sealed class ClamScanBackend : IScanBackend
{
    private readonly IProcessRunner _processRunner;
    private readonly IClamAvOutputParser _outputParser;
    private readonly Func<Task<ClamAvInstallation?>> _installationProvider;

    public ScanBackendKind Kind => ScanBackendKind.ClamScan;

    public ScanBackendCapabilities Capabilities => new()
    {
        SupportsHeuristics = true,
        SupportsEncryptedArchiveDetection = true,
        SupportsStreaming = false,
        SupportsPathScanning = true,
        SupportsCancellation = true
    };

    public ClamScanBackend(
        IProcessRunner processRunner,
        IClamAvOutputParser outputParser,
        Func<Task<ClamAvInstallation?>> installationProvider)
    {
        _processRunner = processRunner;
        _outputParser = outputParser;
        _installationProvider = installationProvider;
    }

    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
    {
        var installation = await _installationProvider();
        return installation != null && File.Exists(installation.ClamScanPath);
    }

    public async Task<ScanExecutionResult> ScanAsync(
        ScanRequest request,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var installation = await _installationProvider();
        if (installation == null || !File.Exists(installation.ClamScanPath))
        {
            throw new ClamAvException(ClamAvErrorCode.ClamAvNotFound, "clamscan executable was not found on this system.");
        }

        var arguments = new List<string> { "--stdout" };

        if (installation.UsesCustomDatabaseDirectory ||
            (!string.IsNullOrWhiteSpace(installation.DatabaseDirectory) && Directory.Exists(installation.DatabaseDirectory)))
        {
            if (!Directory.Exists(installation.DatabaseDirectory))
            {
                throw new ClamAvException(ClamAvErrorCode.DatabaseMissing,
                    $"The configured signature database directory was not found: {installation.DatabaseDirectory}");
            }
            arguments.Add("--database");
            arguments.Add(installation.DatabaseDirectory!);
        }

        if (request.Profile.Recursive)
        {
            arguments.Add("-r");
        }

        arguments.Add(request.Profile.HeuristicAlerts ? "--heuristic-alerts=yes" : "--heuristic-alerts=no");
        if (request.Profile.ScanEncryptedArchives) arguments.Add("--alert-encrypted=yes");
        if (request.Profile.LeaveTemps) arguments.Add("--leave-temps=yes");
        if (request.Profile.DetectPua) arguments.Add("--detect-pua=yes");
        if (!request.Profile.ScanArchives) arguments.Add("--scan-archive=no");
        if (!request.Profile.ScanMail) arguments.Add("--scan-mail=no");
        if (!request.Profile.ScanPdf) arguments.Add("--scan-pdf=no");
        if (!request.Profile.ScanOle2) arguments.Add("--scan-ole2=no");
        if (!request.Profile.ScanHtml) arguments.Add("--scan-html=no");

        if (request.MoveToQuarantine && !string.IsNullOrWhiteSpace(request.QuarantineDirectory))
        {
            Directory.CreateDirectory(request.QuarantineDirectory);
            arguments.Add("--move");
            arguments.Add(request.QuarantineDirectory);
        }

        return await ProcessScan.RunAsync(_processRunner, _outputParser, Kind,
            installation.ClamScanPath, installation.RootDirectory, arguments, request, progress, cancellationToken);
    }
}
