using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

// Read only this process and the main thread. A hang report never suspends threads,
// attaches a debugger or waits for another dispatcher callback.
internal static class MacThreadFacts
{
    internal const string Unavailable =
        "(managed stack capture unavailable on macOS: the in-process snapshot requires Windows)";

    private const string SystemLibrary = "/usr/lib/libSystem.B.dylib";
    private const int ThreadBasicInfo = 3;
    private const int ProcPidTaskInfo = 4;
    private static uint _uiPort;

    [DllImport(SystemLibrary, EntryPoint = "pthread_self")]
    private static extern nint PthreadSelf();

    // Borrowed from pthread, unlike the send right returned by mach_thread_self().
    [DllImport(SystemLibrary, EntryPoint = "pthread_mach_thread_np")]
    private static extern uint PthreadMachThread(nint thread);

    [DllImport(SystemLibrary, EntryPoint = "thread_info")]
    private static extern int ThreadInfo(uint port, int flavor, out BasicInfo info, ref uint count);

    [DllImport("/usr/lib/libproc.dylib", EntryPoint = "proc_pidinfo")]
    private static extern int ProcessInfo(int pid, int flavor, ulong arg, out TaskInfo info, int bytes);

    // Darwin mach/thread_info.h: thread_basic_info has ten integer_t words.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct BasicInfo
    {
        [FieldOffset(16)] internal int CpuUsage;
        [FieldOffset(24)] internal int RunState;
        [FieldOffset(32)] internal int SuspendCount;
    }

    // Darwin sys/proc_info.h: proc_taskinfo starts with six uint64_t and ends with twelve int32_t.
    [StructLayout(LayoutKind.Explicit, Size = 96)]
    private struct TaskInfo
    {
        [FieldOffset(84)] internal int ThreadCount;
        [FieldOffset(88)] internal int Running;
    }

    internal static uint CurrentThreadPort()
    {
        if (!OperatingSystem.IsMacOS()) return 0;
        try { return PthreadMachThread(PthreadSelf()); }
        catch { return 0; }
    }

    internal static void RememberUiThread() => Volatile.Write(ref _uiPort, CurrentThreadPort());

    internal static string Describe() => Describe(Volatile.Read(ref _uiPort));

    internal static string Describe(uint port)
    {
        var ui = "UI thread state unavailable";
        var totals = "thread counts unavailable";
        if (OperatingSystem.IsMacOS())
        {
            try
            {
                uint count = 10;
                if (port != 0 && ThreadInfo(port, ThreadBasicInfo, out var info, ref count) == 0 && count == 10)
                    ui = Format(info.RunState, info.CpuUsage, info.SuspendCount);
            }
            catch { }
            try
            {
                int bytes = Marshal.SizeOf<TaskInfo>();
                if (ProcessInfo(Environment.ProcessId, ProcPidTaskInfo, 0, out var task, bytes) == bytes &&
                    task.ThreadCount > 0 && task.Running >= 0 && task.Running <= task.ThreadCount)
                    totals = string.Create(CultureInfo.InvariantCulture,
                        $"{task.ThreadCount} threads in all, {task.Running} running");
            }
            catch { }
        }
        return Unavailable + Environment.NewLine + ui + Environment.NewLine + totals;
    }

    internal static string Format(int state, int usage, int suspended)
    {
        var label = state switch
        {
            1 => "running", 2 => "stopped", 3 => "waiting", 4 => "uninterruptible", 5 => "halted", _ => "unknown"
        };
        // TH_USAGE_SCALE is 1000. This is the scheduler's recent estimate, not lifetime CPU.
        var cpu = usage >= 0 ? (usage / 10.0).ToString("F1", CultureInfo.InvariantCulture) + "%" : "?";
        return string.Create(CultureInfo.InvariantCulture,
            $"UI thread {label}, recent CPU={cpu} of one core, suspend count={suspended}");
    }
}
