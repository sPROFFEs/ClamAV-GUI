using System.Globalization;
using System.Runtime.InteropServices;
using ClamAVGui.Core.Interfaces;

namespace ClamAVGui.Core.Services;

public sealed class SystemMemoryProvider : ISystemMemoryProvider
{
    public ulong? GetTotalPhysicalBytes()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Installed RAM includes memory reserved by hardware, so a
                // machine with 32 GiB installed still qualifies.
                if (GetPhysicallyInstalledSystemMemory(out var kb) && kb > 0 && kb <= ulong.MaxValue / 1024)
                    return kb * 1024;
                var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
                return GlobalMemoryStatusEx(ref status) && status.TotalPhysical > 0 ? status.TotalPhysical : null;
            }
            if (OperatingSystem.IsMacOS())
            {
                ulong bytes = 0;
                nuint size = sizeof(ulong);
                return SysctlByName("hw.memsize", out bytes, ref size, IntPtr.Zero, 0) == 0 && bytes > 0
                    ? bytes : null;
            }
            if (OperatingSystem.IsLinux())
            {
                foreach (var line in File.ReadLines("/proc/meminfo"))
                {
                    if (!line.StartsWith("MemTotal:", StringComparison.Ordinal)) continue;
                    var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (fields.Length >= 2 && ulong.TryParse(fields[1], NumberStyles.None,
                            CultureInfo.InvariantCulture, out var kb) && kb <= ulong.MaxValue / 1024)
                        return kb * 1024;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            DllNotFoundException or EntryPointNotFoundException or OverflowException)
        {
            // Unknown memory uses the conservative limit.
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile,
            TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "sysctlbyname", SetLastError = true)]
    private static extern int SysctlByName(string name, out ulong value, ref nuint size, IntPtr newValue, nuint newSize);
}