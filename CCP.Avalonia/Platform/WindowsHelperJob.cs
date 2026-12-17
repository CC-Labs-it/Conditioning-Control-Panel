using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ConditioningControlPanel.Avalonia.Platform;

// One non-inheritable handle per OCR/transcode helper. Windows closes the handle even on a crash.
internal static class WindowsHelperJob
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Limits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, IntPtr name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref Limits limits, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    internal static IDisposable? Attach(Process process)
    {
        if (!OperatingSystem.IsWindows() || process.HasExited) return null;
        var job = CreateJobObject(IntPtr.Zero, IntPtr.Zero);
        var limits = new Limits { Flags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        try
        {
            if (job.IsInvalid || !SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<Limits>())
                || !AssignProcessToJobObject(job, process.SafeHandle))
            {
                var error = Marshal.GetLastWin32Error();
                if (!process.HasExited) throw new Win32Exception(error);
            }
            return job;
        }
        catch
        {
            job.Dispose();
            try { if (!process.HasExited) process.Kill(); } catch { }
            throw;
        }
    }
}
