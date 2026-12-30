namespace ClamAVGui.Core.Services;

public static class LocalStoragePath
{
    // Some desktop pickers return a relative URI whose original text is
    // already a fully qualified filesystem path.
    public static string? Resolve(Uri? uri)
    {
        if (uri == null) return null;
        if (uri.IsAbsoluteUri)
        {
            if (!uri.IsFile) return null;
            var local = uri.LocalPath;
            return Path.IsPathFullyQualified(local) ? local : null;
        }

        var original = uri.OriginalString;
        return Path.IsPathFullyQualified(original) ? original : null;
    }
}