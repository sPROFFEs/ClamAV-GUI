using System.Diagnostics;
using ClamAVGui.Core.Services;
using Xunit;

namespace ClamAVGui.Core.Tests;

public sealed class OwnedProcessLifetimeTests
{
    [Fact]
    public async Task ClosingWindowsJobStopsOnlyTheAttachedChild()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var child = Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 60" }
        }) ?? throw new InvalidOperationException("Could not start test child.");
        try
        {
            using var lifetime = OwnedProcessLifetime.Attach(child);
            Assert.True(OwnedProcessLifetime.IsTracked(child.Id));
            Assert.False(OwnedProcessLifetime.IsTracked(Environment.ProcessId));
            lifetime.Dispose();
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(OwnedProcessLifetime.IsTracked(child.Id));
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }
}
