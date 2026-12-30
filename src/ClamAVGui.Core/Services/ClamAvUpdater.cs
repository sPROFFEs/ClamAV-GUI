using System.Text;
using ClamAVGui.Core.Exceptions;
using ClamAVGui.Core.Interfaces;
using ClamAVGui.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ClamAVGui.Core.Services;

public sealed class ClamAvUpdater : IClamAvUpdater
{
    private readonly IProcessRunner _processRunner;
    private readonly IClamAvOutputParser _outputParser;
    private readonly Func<Task<ClamAvInstallation?>> _installationProvider;
    private readonly Func<ClamAvInstallation, bool, CancellationToken, Task<UpdateResult?>>? _systemUpdate;
    private readonly Func<ProcessRequest, CancellationToken, Task<ProcessResult>> _runFreshClam;
    private readonly SemaphoreSlim _updateLock = new(1, 1);
    private readonly ILogger<ClamAvUpdater> _logger;

    public ClamAvUpdater(
        IProcessRunner processRunner,
        IClamAvOutputParser outputParser,
        Func<Task<ClamAvInstallation?>> installationProvider,
        ILogger<ClamAvUpdater>? logger = null,
        Func<ClamAvInstallation, bool, CancellationToken, Task<UpdateResult?>>? systemUpdate = null,
        Func<ProcessRequest, CancellationToken, Task<ProcessResult>>? runFreshClam = null)
    {
        _processRunner = processRunner;
        _outputParser = outputParser;
        _installationProvider = installationProvider;
        _systemUpdate = systemUpdate;
        _runFreshClam = runFreshClam ?? ((request, token) => _processRunner.RunAsync(request, cancellationToken: token));
        _logger = logger ?? NullLogger<ClamAvUpdater>.Instance;
    }

    public async Task<UpdateResult> UpdateDefinitionsAsync(
        string? configFilePath = null,
        CancellationToken cancellationToken = default,
        bool unattended = false)
    {
        if (!await _updateLock.WaitAsync(0, cancellationToken))
        {
            throw new InvalidOperationException("A definition update is already in progress.");
        }

        DirectoryInfo? temporaryConfiguration = null;
        try
        {
            var installation = await _installationProvider();
            if (installation?.UsesCustomDatabaseDirectory == true && configFilePath == null)
            {
                return new UpdateResult
                {
                    Success = false,
                    Output = string.Empty,
                    Error = $"The custom signature folder is managed manually: {installation.DatabaseDirectory}. Copy your updated definitions there or clear the folder in Settings to use FreshClam.",
                    ExitCode = -1
                };
            }
            if (installation == null || string.IsNullOrWhiteSpace(installation.FreshClamPath) || !File.Exists(installation.FreshClamPath))
            {
                throw new ClamAvException(ClamAvErrorCode.ClamAvNotFound, "freshclam executable was not found on this system.");
            }

            if (configFilePath == null && _systemUpdate != null)
            {
                var systemResult = await _systemUpdate(installation, unattended, cancellationToken);
                if (systemResult != null) return systemResult;
            }

            var arguments = new List<string> { "--stdout" };
            var configFile = configFilePath ?? (installation.ConfigDirectory != null ? Path.Combine(installation.ConfigDirectory, "freshclam.conf") : null);

            if (configFilePath != null && !File.Exists(configFilePath))
                throw new FileNotFoundException("The specified FreshClam configuration was not found.", configFilePath);

            if (string.IsNullOrWhiteSpace(configFile) || !File.Exists(configFile))
            {
                // Portable engines may have no installed configuration. Use the
                // scanner's database without modifying the engine directory.
                var database = installation.DatabaseDirectory;
                if (string.IsNullOrWhiteSpace(database) || !Path.IsPathFullyQualified(database) ||
                    database.IndexOfAny(['\r', '\n', '"']) >= 0 || !Directory.Exists(database))
                    throw new IOException($"FreshClam needs an existing absolute signature directory. Check the engine settings: {database}");

                temporaryConfiguration = Directory.CreateTempSubdirectory("clamav-gui-update-");
                configFile = Path.Combine(temporaryConfiguration.FullName, "freshclam.conf");
                var content = $"DatabaseDirectory \"{database}\"{Environment.NewLine}DatabaseMirror database.clamav.net{Environment.NewLine}";
                await File.WriteAllTextAsync(configFile, content, new UTF8Encoding(false), cancellationToken);
            }
            arguments.Add("--config-file");
            arguments.Add(configFile);
            var request = new ProcessRequest
            {
                FileName = installation.FreshClamPath,
                Arguments = arguments,
                WorkingDirectory = installation.RootDirectory
            };

            _logger.LogInformation("Starting freshclam definitions update...");
            var processResult = await _runFreshClam(request, cancellationToken);

            return _outputParser.ParseUpdateOutput(
                processResult.StandardOutput,
                processResult.StandardError,
                processResult.ExitCode,
                processResult.WasCancelled);
        }
        finally
        {
            try { temporaryConfiguration?.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { _logger.LogWarning(ex, "Could not remove temporary FreshClam configuration"); }
            finally { _updateLock.Release(); }
        }
    }
}
