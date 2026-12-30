namespace ClamAVGui.Core.Models;

public enum ScheduledScanFrequency { Daily, Weekly }

public static class ScheduledScanPlan
{
    public static IReadOnlyList<string> GetPaths(ApplicationSettings settings) =>
        settings.ScheduledScanPaths is { Count: > 0 } ? settings.ScheduledScanPaths :
        !string.IsNullOrWhiteSpace(settings.ScheduledScanPath) ? [settings.ScheduledScanPath] : [];

    // Do not require network shares to be online when saving a schedule.
    public static string[] NormalizePaths(IEnumerable<string> paths)
    {
        var normalized = paths.Select(p => p.Trim().Trim('"')).Where(p => p.Length > 0)
            .Select(p => Path.IsPathFullyQualified(p) && p.IndexOfAny(['\r', '\n', '"']) < 0
                ? Path.GetFullPath(p) : throw new ArgumentException($"Use an absolute folder or network path: {p}"))
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        if (normalized.Length is < 1 or > ScanLimits.MaxOnDemandTargets)
            throw new ArgumentException($"Choose between 1 and {ScanLimits.MaxOnDemandTargets} targets.");
        return normalized;
    }
}