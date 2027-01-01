using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Drop;

/// Windows ends every process in it when it closes, also if Grim itself is ended.
public sealed class ProcessJob : IDisposable
{
    private readonly IntPtr _handle = CreateJobObject(IntPtr.Zero, null);

    public ProcessJob()
    {
        var limits = new ExtendedLimits { Basic = { LimitFlags = 0x2000 } };                 // KILL_ON_JOB_CLOSE
        if (!SetInformationJobObject(_handle, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())) Log.Warn("process", $"job limits: {Marshal.GetLastWin32Error()}");
    }

    public void Add(Process p)
    {
        if (!AssignProcessToJobObject(_handle, p.Handle)) Log.Warn("process", $"job: {Marshal.GetLastWin32Error()}");
    }

    public void Dispose() => CloseHandle(_handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
