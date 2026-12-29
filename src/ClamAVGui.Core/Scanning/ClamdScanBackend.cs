using ClamAVGui.Core.Exceptions;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Scanning;

public sealed class ClamdScanBackend : IScanBackend
{
    private readonly IProcessRunner _processRunner;
    private readonly IClamAvOutputParser _outputParser;
    private readonly Func<Task<ClamAvInstallation?>> _installationProvider;

    public ScanBackendKind Kind => ScanBackendKind.ClamDScan;

    public ScanBackendCapabilities Capabilities => new()
    {
        SupportsHeuristics = false,
        SupportsEncryptedArchiveDetection = false,
        SupportsStreaming = false,
        SupportsPathScanning = true,
        SupportsCancellation = true
    };

    public ClamdScanBackend(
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
        return installation != null && !string.IsNullOrWhiteSpace(installation.ClamdScanPath) && File.Exists(installation.ClamdScanPath);
    }

    public async Task<ScanExecutionResult> ScanAsync(
        ScanRequest request,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var installation = await _installationProvider();
        if (installation == null || string.IsNullOrWhiteSpace(installation.ClamdScanPath) || !File.Exists(installation.ClamdScanPath))
        {
            throw new ClamAvException(ClamAvErrorCode.ClamAvNotFound, "clamdscan executable was not found on this system.");
        }

        var arguments = new List<string> { "--stdout", "--multiscan" };

        if (request.MoveToQuarantine && !string.IsNullOrWhiteSpace(request.QuarantineDirectory))
        {
            Directory.CreateDirectory(request.QuarantineDirectory);
            arguments.Add("--move");
            arguments.Add(request.QuarantineDirectory);
        }

        return await ProcessScan.RunAsync(_processRunner, _outputParser, Kind,
            installation.ClamdScanPath, installation.RootDirectory, arguments, request, progress, cancellationToken);
    }
}
