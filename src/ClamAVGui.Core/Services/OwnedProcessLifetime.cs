using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClamAVGui.Core.Services;

/// <summary>Keeps a GUI-owned Windows child in a job that closes when the GUI exits.</summary>
public sealed class OwnedProcessLifetime : IDisposable
{
    private const uint KillOnJobClose = 0x00002000;
    private static readonly ConcurrentDictionary<int, byte> Tracked = new();
    private readonly SafeFileHandle? _job;
    private readonly int _pid;
    private int _disposed;

    private OwnedProcessLifetime(int pid, SafeFileHandle? job)
    {
        _pid = pid;
        _job = job;
        Tracked[pid] = 0;
    }

    public static bool IsTracked(int processId) => Tracked.ContainsKey(processId);

    public static OwnedProcessLifetime Attach(Process process)
    {
        var pid = process.Id;
        if (!OperatingSystem.IsWindows()) return new OwnedProcessLifetime(pid, null);

        SafeFileHandle? job = null;
        try
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var limits = new ExtendedLimits();
            limits.Basic.LimitFlags = KillOnJobClose;
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!AssignProcessToJobObject(job, process.SafeHandle))
            {
                var error = Marshal.GetLastWin32Error();
                if (process.HasExited)
                {
                    job.Dispose();
                    return new OwnedProcessLifetime(pid, null);
                }
                throw new Win32Exception(error);
            }
            return new OwnedProcessLifetime(pid, job);
        }
        catch (Exception ex)
        {
            job?.Dispose();
            // Do not leave a running child behind if Windows refuses job assignment.
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            throw new InvalidOperationException("Could not protect the child process with a Windows job object.", ex);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _job?.Dispose();
        Tracked.TryRemove(_pid, out _);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount;
        public ulong ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref ExtendedLimits limits, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
