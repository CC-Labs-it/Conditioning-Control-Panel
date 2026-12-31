using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Linux only: kills any of this app's WebKit web processes whose memory (RSS plus swap) passes <see cref="LimitKb"/>.
/// A runaway Breakout page took one to 12 GB RSS plus 24 GB swap in 90 s (2026-12-07). WebKit then reports the
/// view's web process as terminated, so the page's own BrowserProcessFailed path runs (game windows close).
/// </summary>
internal static class WebProcessMemoryGuard
{
    // Normal pages stay well below: DtRH about 1.4 GB, Breakout with eight 1080p clips about 2.7 GB.
    internal const long LimitKb = 6L * 1024 * 1024;
    // Soft trim threshold: on large-RAM desktops WebKit's own pressure monitor stays quiet while decoded GIF frames
    // and idle ImageDecoder threads pile up past 3 GB, so ask WebKit to release caches early without killing the page.
    internal const long SoftLimitKb = 1280L * 1024;
    internal static TimeSpan SoftPressureCooldown = TimeSpan.FromSeconds(15);
    private const int PollMs = 2000;
    private const nint SysPidfdOpen = 434;         // __NR_pidfd_open (Linux unified >= 5.3)
    private const nint SysPidfdSendSignal = 424;   // __NR_pidfd_send_signal (Linux unified >= 5.1)
    private const int SigKill = 9;
    private const int Enosys = 38;
    private static readonly string[] Names = { "WebKitWebProces", "WPEWebProcess" };   // comm is cut to 15 chars
    private static readonly string[] JscLibraries = { "libjavascriptcoregtk-4.1.so.0", "libjavascriptcoregtk-4.0.so.18", "libWPEWebKit-2.0.so.1" };
    private static readonly object Gate = new();
    private static readonly ManualResetEventSlim Idle = new(true);
    private static Timer? _timer;
    private static int _activeWindows;
    private static int _inFlightCallbacks;
    private static int _sweeping;
    private static long _lastPressureTick = long.MinValue;
    private static readonly object PressureApiLock = new();
    private static bool _pressureApiProbed;
    private static SingletonFn? _pressureSingleton;
    private static TriggerPressureFn? _triggerPressure;
    private static IdleAddFn? _glibIdleAdd;
    private static readonly IdleFunc DispatchPressureCb = TriggerPressureOnGlib;

    internal static Func<IEnumerable<int>> WebProcesses = OwnWebProcesses;
    internal static Func<int, long?> MemoryKb = ReadMemoryKb;
    internal static Action<int> Kill = KillWebProcess;
    internal static Action NotifyPressure = NotifyWebKitMemoryPressure;
    internal static Func<long> NowMs = () => Environment.TickCount64;

    internal static int ActiveCount { get { lock (Gate) return _activeWindows; } }
    internal static bool IsRunning { get { lock (Gate) return _timer != null; } }

    internal static void Acquire()
    {
        lock (Gate)
        {
            _activeWindows++;
            if (_activeWindows == 1 && _timer == null && OperatingSystem.IsLinux())
            {
                Timer? created = null;
                created = new Timer(_ => OnTimerTick(created!), null, Timeout.Infinite, Timeout.Infinite);
                _timer = created;
                created.Change(PollMs, Timeout.Infinite);
            }
        }
    }

    internal static void Release()
    {
        Timer? toDispose = null;
        lock (Gate)
        {
            if (_activeWindows <= 0) return;
            if (--_activeWindows == 0)
            {
                toDispose = _timer;
                _timer = null;
            }
        }
        toDispose?.Dispose();
    }

    internal static void Stop()
    {
        Timer? toDispose;
        lock (Gate)
        {
            _activeWindows = 0;
            toDispose = _timer;
            _timer = null;
            _lastPressureTick = long.MinValue;
        }
        toDispose?.Dispose();
        Idle.Wait(TimeSpan.FromSeconds(5));
    }

    private static void OnTimerTick(Timer owner)
    {
        lock (Gate)
        {
            if (!ReferenceEquals(_timer, owner)) return;
            if (_inFlightCallbacks++ == 0) Idle.Reset();
        }
        try
        {
            Sweep();
        }
        finally
        {
            lock (Gate)
            {
                if (ReferenceEquals(_timer, owner))
                {
                    try { owner.Change(PollMs, Timeout.Infinite); }
                    catch (ObjectDisposedException) { }
                }
                if (--_inFlightCallbacks == 0) Idle.Set();
            }
        }
    }

    /// <summary>One pass; returns how many web processes it killed.</summary>
    internal static int Sweep()
    {
        if (Interlocked.Exchange(ref _sweeping, 1) != 0) return 0;
        int killed = 0;
        long peakSoftKb = 0;
        int peakSoftPid = 0;
        try
        {
            foreach (var pid in WebProcesses())
            {
                if (MemoryKb(pid) is not { } kb) continue;
                if (kb > LimitKb)
                {
                    Log.Warning("WebProcessMemoryGuard: web process {Pid} uses {Mb} MB (limit {Limit} MB); killing it so its page closes",
                        pid, kb / 1024, LimitKb / 1024);
                    Kill(pid);
                    killed++;
                }
                else if (kb > SoftLimitKb && kb > peakSoftKb)
                {
                    peakSoftKb = kb;
                    peakSoftPid = pid;
                }
            }
            if (peakSoftKb > 0)
            {
                var now = NowMs();
                var cooldownMs = (long)SoftPressureCooldown.TotalMilliseconds;
                bool shouldTrigger = false;
                lock (Gate)
                {
                    if (_lastPressureTick == long.MinValue || now - _lastPressureTick >= cooldownMs)
                    {
                        _lastPressureTick = now;
                        shouldTrigger = true;
                    }
                }
                if (shouldTrigger)
                {
                    Log.Information("WebProcessMemoryGuard: web process {Pid} uses {Mb} MB (soft limit {Soft} MB); requesting WebKit cache purge",
                        peakSoftPid, peakSoftKb / 1024, SoftLimitKb / 1024);
                    NotifyPressure();
                }
            }
        }
        catch (Exception ex) { Log.Debug("WebProcessMemoryGuard: sweep failed: {E}", ex.Message); }
        finally { Interlocked.Exchange(ref _sweeping, 0); }
        return killed;
    }

    private static IEnumerable<int> OwnWebProcesses()
    {
        var pids = new HashSet<int>();
        foreach (var task in Directory.EnumerateDirectories("/proc/self/task"))
        {
            string children;
            try { children = File.ReadAllText(Path.Combine(task, "children")); } catch { continue; }
            foreach (var s in children.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (int.TryParse(s, out var pid) && pid > 0) pids.Add(pid);
        }
        return pids;
    }

    /// <summary>VmRSS plus VmSwap in kB for a live WebKit child of this process: a runaway pushed into swap still counts.</summary>
    internal static long? ReadMemoryKb(int pid)
    {
        if (pid <= 0) return null;
        try { return ParseStatusKb(File.ReadAllLines($"/proc/{pid}/status"), Environment.ProcessId); } catch { return null; }
    }

    internal static long? ParseStatusKb(IEnumerable<string> status, int expectedParentPid)
    {
        bool nameOk = false;
        bool ppidOk = false;
        bool dead = false;
        long? total = null;
        foreach (var line in status)
        {
            if (line.StartsWith("Name:", StringComparison.Ordinal))
            {
                var name = line.AsSpan(5).TrimStart("\t ");
                nameOk = false;
                foreach (var n in Names)
                    if (name.SequenceEqual(n)) { nameOk = true; break; }
            }
            else if (line.StartsWith("State:", StringComparison.Ordinal))
            {
                var state = line.AsSpan(6).TrimStart();
                dead = state.Length > 0 && (state[0] == 'Z' || state[0] == 'X');
            }
            else if (line.StartsWith("PPid:", StringComparison.Ordinal))
            {
                ppidOk = int.TryParse(line.AsSpan(5).Trim(), out var ppid) && ppid == expectedParentPid;
            }
            else if (line.StartsWith("VmRSS:", StringComparison.Ordinal) || line.StartsWith("VmSwap:", StringComparison.Ordinal))
            {
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && long.TryParse(parts[1], out var kb)) total = (total ?? 0) + kb;
            }
        }
        return nameOk && ppidOk && !dead ? total : null;
    }

    private static bool SupportsUnifiedPidfdSyscall =>
        RuntimeInformation.ProcessArchitecture is Architecture.X64 or Architecture.Arm64 or Architecture.X86 or Architecture.Arm or Architecture.RiscV64;

    private static void KillWebProcess(int pid)
    {
        if (pid <= 0) return;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                if (SupportsUnifiedPidfdSyscall)
                {
                    nint fd = PidfdOpen(SysPidfdOpen, pid, 0);
                    if (fd >= 0)
                    {
                        int pidfd = (int)fd;
                        try
                        {
                            // Single /proc/{pid}/status check while pidfd pins the process against PID reuse.
                            if (ReadMemoryKb(pid) is not { } kb || kb <= LimitKb) return;
                            if (PidfdSendSignal(SysPidfdSendSignal, pidfd, SigKill, IntPtr.Zero, 0) >= 0) return;
                            int sendErrno = Marshal.GetLastPInvokeError();
                            if (sendErrno != Enosys)
                            {
                                Log.Debug("WebProcessMemoryGuard: pidfd_send_signal {Pid} failed: errno {Errno}", pid, sendErrno);
                                return;
                            }
                        }
                        finally { CloseFd(pidfd); }
                    }
                    else
                    {
                        int openErrno = Marshal.GetLastPInvokeError();
                        if (openErrno != Enosys)
                        {
                            Log.Debug("WebProcessMemoryGuard: pidfd_open {Pid} failed: errno {Errno}", pid, openErrno);
                            return;
                        }
                        if (ReadMemoryKb(pid) is not { } fallbackKb || fallbackKb <= LimitKb) return;
                    }
                }
                else
                {
                    if (ReadMemoryKb(pid) is not { } fallbackKb || fallbackKb <= LimitKb) return;
                }
            }
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            process.Kill();
        }
        catch (Exception ex) { Log.Debug("WebProcessMemoryGuard: kill {Pid} failed: {E}", pid, ex.Message); }
    }

    // shortcut: uses WTF::MemoryPressureHandler mangled C++ exports in the UI process (clears UI-side WebBackForwardCache,
    // WebProcessCache, and ViewSnapshot; does NOT message WebKitWebProcess directly, and animated-GIF leaks are prevented in M4).
    // Avoids calling webkit_web_context_clear_cache every 15 s (that only wipes NetworkProcess HTTP/disk cache and causes refetch churn).
    private static void NotifyWebKitMemoryPressure()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            IdleAddFn? idleAdd;
            lock (PressureApiLock)
            {
                if (!_pressureApiProbed)
                {
                    IntPtr jsc = IntPtr.Zero;
                    foreach (var name in JscLibraries)
                        if ((jsc = ScrolllerWebKitFilter.LoadedLibrary(name)) != IntPtr.Zero) break;
                    var glib = ScrolllerWebKitFilter.LoadedLibrary("libglib-2.0.so.0");
                    if (jsc == IntPtr.Zero || glib == IntPtr.Zero)
                    {
                        if (jsc != IntPtr.Zero) NativeLibrary.Free(jsc);
                        if (glib != IntPtr.Zero) NativeLibrary.Free(glib);
                        return;
                    }
                    _pressureApiProbed = true;
                    if (NativeLibrary.TryGetExport(jsc, "_ZN3WTF21MemoryPressureHandler9singletonEv", out var sPtr)
                        && NativeLibrary.TryGetExport(jsc, "_ZN3WTF21MemoryPressureHandler26triggerMemoryPressureEventEb", out var tPtr)
                        && NativeLibrary.TryGetExport(glib, "g_idle_add", out var iPtr))
                    {
                        _pressureSingleton = Marshal.GetDelegateForFunctionPointer<SingletonFn>(sPtr);
                        _triggerPressure = Marshal.GetDelegateForFunctionPointer<TriggerPressureFn>(tPtr);
                        _glibIdleAdd = Marshal.GetDelegateForFunctionPointer<IdleAddFn>(iPtr);
                    }
                    else
                    {
                        NativeLibrary.Free(jsc);
                        NativeLibrary.Free(glib);
                    }
                }
                idleAdd = _glibIdleAdd;
            }
            idleAdd?.Invoke(DispatchPressureCb, IntPtr.Zero);
        }
        catch (Exception ex) { Log.Debug("WebProcessMemoryGuard: pressure trigger skipped: {E}", ex.Message); }
    }

    private static int TriggerPressureOnGlib(IntPtr _)
    {
        try
        {
            SingletonFn? singleton;
            TriggerPressureFn? trigger;
            lock (PressureApiLock) { singleton = _pressureSingleton; trigger = _triggerPressure; }
            if (singleton is not null && trigger is not null)
            {
                var handler = singleton();
                if (handler != IntPtr.Zero) trigger(handler, 1);   // Critical::Yes: purge caches + idle decoders without killing
            }
        }
        catch (Exception ex) { Log.Debug("WebProcessMemoryGuard: pressure callback failed: {E}", ex.Message); }
        return 0;   // G_SOURCE_REMOVE: run once
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr SingletonFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void TriggerPressureFn(IntPtr handler, byte isCritical);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int IdleFunc(IntPtr data);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint IdleAddFn(IdleFunc fn, IntPtr data);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint PidfdOpen(nint number, int pid, uint flags);

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)]
    private static extern nint PidfdSendSignal(nint number, int pidfd, int sig, IntPtr info, uint flags);

    [DllImport("libc", EntryPoint = "close")]
    private static extern int CloseFd(int fd);
}
