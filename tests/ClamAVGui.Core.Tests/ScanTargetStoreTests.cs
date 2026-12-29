using ClamAVGui.Core.Models;
using ClamAVGui.Core.Services;
using Xunit;

namespace ClamAVGui.Core.Tests;

public class ScanTargetStoreTests
{
    [Fact]
    public async Task TargetsSurviveRestartAndRemoval()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var store = new ScanTargetStore(directory.FullName);
            Assert.Empty(await store.LoadAsync());
            ScanTarget[] targets =
            [
                new() { Path = @"\\server\share", Type = ScanTargetType.Directory },
                new() { Path = @"C:\Users\Example\file.txt", Type = ScanTargetType.File }
            ];
            await store.SaveAsync(targets);
            var reopened = new ScanTargetStore(directory.FullName);
            Assert.Equal(targets, (await reopened.LoadAsync()).ToArray());
            await reopened.SaveAsync([targets[1]]);
            Assert.Equal(targets[1], Assert.Single(await store.LoadAsync()));
            await store.SaveAsync([]);
            Assert.Empty(await reopened.LoadAsync());
        }
        finally { directory.Delete(recursive: true); }
    }
}
