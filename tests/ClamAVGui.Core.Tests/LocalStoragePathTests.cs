using ClamAVGui.Core.Services;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class LocalStoragePathTests
{
    [Fact]
    public void AcceptsAbsoluteFileUrisAndFilesystemPathsReturnedAsRelativeUris()
    {
        var path = Path.Combine(Path.GetTempPath(), "folder with spaces");
        Assert.Equal(path, LocalStoragePath.Resolve(new Uri(path, UriKind.Relative)));
        var fileUri = new Uri(path, UriKind.Absolute);
        Assert.True(fileUri.IsFile);
        Assert.Equal(fileUri.LocalPath, LocalStoragePath.Resolve(fileUri));
    }

    [Fact]
    public void RejectsNonFilesystemAndUnresolvedRelativeUris()
    {
        Assert.Null(LocalStoragePath.Resolve(null));
        Assert.Null(LocalStoragePath.Resolve(new Uri("https://example.com/folder")));
        Assert.Null(LocalStoragePath.Resolve(new Uri("relative/folder", UriKind.Relative)));
    }

    [Fact]
    public void AcceptsWindowsNetworkPaths()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string path = @"\\server\share\folder with spaces";
        Assert.Equal(path, LocalStoragePath.Resolve(new Uri(path, UriKind.Relative)));
        Assert.Equal(path, LocalStoragePath.Resolve(new Uri("file://server/share/folder%20with%20spaces")));
    }
}