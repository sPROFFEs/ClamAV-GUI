using System.Reflection;
using System.Runtime.InteropServices;

namespace ClamAVGui.App.Services;

internal static class CrashLog
{
    private static readonly object Gate = new();

    public static void Install()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write("Unhandled exception", e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
            Write("Unobserved task exception", e.Exception);
    }

    public static void Write(string source, object? exception)
    {
        try
        {
            var portableRoot = Environment.GetEnvironmentVariable("CLAMAV_GUI_PORTABLE_ROOT");
            var root = !string.IsNullOrWhiteSpace(portableRoot)
                ? Path.GetFullPath(portableRoot)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClamAVGui");
            var directory = Path.Combine(root, "Logs");
            var version = typeof(CrashLog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            var entry = $"[{DateTimeOffset.UtcNow:O}] {source}{Environment.NewLine}" +
                $"Version: {version}; Runtime: {RuntimeInformation.FrameworkDescription}{Environment.NewLine}" +
                $"{exception}{Environment.NewLine}{Environment.NewLine}";
            lock (Gate)
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "crash.log"), entry);
            }
        }
        catch
        {
            // Logging must never hide the original exception.
        }
    }
}
