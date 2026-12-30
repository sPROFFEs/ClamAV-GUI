namespace ClamAVGui.Core.Interfaces;

public interface ISystemMemoryProvider
{
    ulong? GetTotalPhysicalBytes();
}