using ClamAVGui.Core.Models;

namespace ClamAVGui.Core.Scanning;

public static class ScanConcurrencyPolicy
{
    public const ulong HighMemoryThresholdBytes = 32UL * 1024 * 1024 * 1024;
    public const int StandardParallelTargets = 4;
    public const int HighMemoryParallelTargets = ScanLimits.MaxOnDemandTargets;

    public static int GetMaxParallelTargets(ulong? totalPhysicalBytes, bool bypassMemoryLimit) =>
        bypassMemoryLimit || totalPhysicalBytes >= HighMemoryThresholdBytes
            ? HighMemoryParallelTargets : StandardParallelTargets;
}