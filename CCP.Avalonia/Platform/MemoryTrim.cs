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
        private static long _lastWorkingSetTick = long.MinValue;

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

        // Startup and video completion return to a live panel. Evicting its code and bitmaps
        // blocks the UI and forces the next frames to fault those pages back in.
        internal static bool ClaimWorkingSetTrim(string reason, ref long last, long now) =>
            reason is not ("startup-finish" or "video-end") && Claim(ref last, now);

        private static bool Claim(ref long last, long now)
        {
            if (BypassDebounceForTests) { Interlocked.Exchange(ref last, now); return true; }
            var prev = Interlocked.Read(ref last);
            return (prev == long.MinValue || now - prev >= MinIntervalMs)
                && Interlocked.CompareExchange(ref last, now, prev) == prev;
        }

        /// <summary>
        /// Purges transient caches, Skia caches, and returns freed native heap pages to the OS.
        /// Debounced to avoid back-to-back trims during panic chains.
        /// </summary>
        internal static void Trim(string reason, bool compactLoh = false)
        {
            var now = Environment.TickCount64;
            // Closing the video is also the first step of engine stop and panic. A cache
            // purge there must not consume the cooldown for reclaiming the working set.
            var purge = Claim(ref _lastTrimTick, now);
            var empty = OperatingSystem.IsWindows() && ClaimWorkingSetTrim(reason, ref _lastWorkingSetTick, now);
            if (!purge && !empty) return;
            if (purge) PurgeCaches(compactLoh);
            if (empty)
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

        private static void PurgeCaches(bool compactLoh)
        {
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
                    // No compacting: true. It makes this call wait for a running background collection, retrying for minutes on the UI thread.
                    GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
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
        }
    }
}
