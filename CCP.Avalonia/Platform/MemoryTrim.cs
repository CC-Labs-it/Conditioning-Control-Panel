using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Platform
{
    /// <summary>
    /// Native allocator bounds, Skia CPU cache limits, and lifecycle memory trims.
    /// Reclaims native and LOH pages after heavy scenes (engine stop, panic, video end, web games).
    /// </summary>
    internal static class MemoryTrim
    {
        internal const long CpuResourceCacheBytes = 64L * 1024 * 1024;
        private const long MinIntervalMs = 2000;

        // glibc mallopt options (malloc.h)
        private const int MArenaMax = -8;
        private const int ArenaMax = 2;

        private static int _configured;
        private static long _lastTrimTick = long.MinValue;

        internal static bool BypassDebounceForTests;

        /// <summary>Optional observers notified during a trim; arg is true when compacting LOH.</summary>
        internal static event Action<bool>? Trimming;

        [DllImport("libc", EntryPoint = "mallopt")]
        private static extern int Mallopt(int param, int value);

        [DllImport("libc", EntryPoint = "malloc_trim")]
        private static extern int MallocTrim(UIntPtr pad);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

        /// <summary>Bounds glibc arenas/thresholds on Linux and caps Skia's CPU resource cache. Idempotent.</summary>
        internal static void ConfigureStartup()
        {
            if (Interlocked.Exchange(ref _configured, 1) != 0) return;

            if (OperatingSystem.IsLinux())
            {
                try
                {
                    Mallopt(MArenaMax, ArenaMax);
                }
                catch (Exception ex)
                {
                    Log.Debug("[MemoryTrim] mallopt skipped: {E}", ex.Message);
                }
            }

            try
            {
                if (SKGraphics.GetResourceCacheTotalByteLimit() > CpuResourceCacheBytes)
                    SKGraphics.SetResourceCacheTotalByteLimit(CpuResourceCacheBytes);
            }
            catch (Exception ex)
            {
                Log.Debug("[MemoryTrim] SKGraphics cache limit skipped: {E}", ex.Message);
            }
        }

        /// <summary>
        /// Purges transient caches, Skia caches, and returns freed native heap pages to the OS.
        /// Debounced to avoid back-to-back trims during panic chains.
        /// </summary>
        internal static void Trim(string reason, bool compactLoh = false)
        {
            var now = Environment.TickCount64;
            if (!BypassDebounceForTests)
            {
                var prev = Interlocked.Read(ref _lastTrimTick);
                if (prev != long.MinValue && now - prev < MinIntervalMs) return;
                if (Interlocked.CompareExchange(ref _lastTrimTick, now, prev) != prev) return;
            }
            else
            {
                Interlocked.Exchange(ref _lastTrimTick, now);
            }

            if (Trimming is { } handlers)
            {
                foreach (Action<bool> handler in handlers.GetInvocationList())
                {
                    try { handler(compactLoh); }
                    catch (Exception ex) { Log.Debug("[MemoryTrim] trim subscriber failed: {E}", ex.Message); }
                }
            }

            try { SKGraphics.PurgeAllCaches(); }
            catch (Exception ex) { Log.Debug("[MemoryTrim] SKGraphics purge skipped: {E}", ex.Message); }

            if (compactLoh)
            {
                try
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: true);
                }
                catch (Exception ex)
                {
                    Log.Debug("[MemoryTrim] GC compact skipped: {E}", ex.Message);
                }
            }

            if (OperatingSystem.IsLinux())
            {
                try { MallocTrim(UIntPtr.Zero); }
                catch (Exception ex) { Log.Debug("[MemoryTrim] malloc_trim skipped: {E}", ex.Message); }
            }
            else if (OperatingSystem.IsWindows())
            {
                try
                {
                    using var proc = Process.GetCurrentProcess();
                    SetProcessWorkingSetSize(proc.Handle, (IntPtr)(-1), (IntPtr)(-1));
                }
                catch (Exception ex)
                {
                    Log.Debug("[MemoryTrim] working set trim skipped: {E}", ex.Message);
                }
            }

            Log.Debug("[MemoryTrim] {Reason} (compactLoh={Compact})", reason, compactLoh);
        }
    }
}
