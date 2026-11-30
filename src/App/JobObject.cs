using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VideoTranslator.App;

/// <summary>
/// Puts this program into a Windows Job Object with "kill on close". Every engine it starts
/// belongs to the same job, so Windows ends them even if this program crashes or is killed.
/// </summary>
internal static class JobObject
{
    private static IntPtr _handle; // Held until the process exits; never close it earlier.

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong A, B, C, D, E, F; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    public static void ProtectChildren()
    {
        _handle = CreateJobObjectW(IntPtr.Zero, IntPtr.Zero);
        if (_handle == IntPtr.Zero) throw new Win32Exception();
        var info = new ExtendedLimits();
        info.Basic.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (!SetInformationJobObject(_handle, 9, ref info, Marshal.SizeOf<ExtendedLimits>())
            || !AssignProcessToJobObject(_handle, Process.GetCurrentProcess().Handle))
            throw new Win32Exception();
    }
}
