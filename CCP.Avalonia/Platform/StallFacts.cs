using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace ConditioningControlPanel.Avalonia.Platform;

// WPF Services/Diagnostics/StallFacts.cs, whole. Two forced differences: the stuck dispatcher op is "?" because
// Avalonia's Dispatcher exposes no OperationStarted/Completed hooks (WPF UiOpTracker reads them), and on Linux
// the machine memory comes from /proc/meminfo (CommitLimit, Committed_AS, MemAvailable) where WPF calls
// GlobalMemoryStatusEx.

/// <summary>GC counts per generation and the total GC pause, taken at one moment.</summary>
internal readonly record struct GcMark(int Gen0, int Gen1, int Gen2, long PauseMs)
{
    public static GcMark Now()
    {
        try
        {
            return new GcMark(GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2),
                (long)GC.GetTotalPauseDuration().TotalMilliseconds);
        }
        catch { return default; }
    }
}

/// <summary>Machine-wide memory: load percent and the commit the process can still get.</summary>
internal readonly record struct MemFacts(uint LoadPct, ulong CommitLimitBytes, ulong CommitAvailBytes, ulong PhysAvailBytes);

internal static class StallFacts
{
    /// <summary>A 1 s heartbeat sleep that took longer than this means the whole process stalled.</summary>
    public const long LateMs = 2500;

    public static bool IsLate(long sleptMs) => sleptMs > LateMs;

    public static string LateLine(long sleptMs, long expectedMs)
        => string.Create(CultureInfo.InvariantCulture,
            $"heartbeat thread late by {sleptMs - expectedMs}ms (slept {sleptMs}ms for {expectedMs}ms) - the whole process stalled");

    /// <summary>" | op=... gc0+.. gc1+.. gc2+.. gcPause+..ms privMB=.. sys load ..% commit avail ../.. MB phys avail .. MB".</summary>
    public static string Line(string? op, GcMark since, GcMark now, long privMb, MemFacts? mem)
    {
        var ci = CultureInfo.InvariantCulture;
        var s = string.Create(ci,
            $" | op={(string.IsNullOrEmpty(op) ? "?" : op)} gc0+{now.Gen0 - since.Gen0} gc1+{now.Gen1 - since.Gen1} gc2+{now.Gen2 - since.Gen2} gcPause+{Math.Max(0, now.PauseMs - since.PauseMs)}ms privMB={(privMb >= 0 ? privMb.ToString(ci) : "?")}");
        if (mem is { } m)
            s += string.Create(ci,
                $" sys load {m.LoadPct}% commit avail {m.CommitAvailBytes / Mb}/{m.CommitLimitBytes / Mb} MB phys avail {m.PhysAvailBytes / Mb} MB");
        return s;
    }

    /// <summary>The live facts since <paramref name="since"/>. Safe on any thread.</summary>
    public static string Now(GcMark since) => OperatingSystem.IsMacOS()
        ? Line("?", since, GcMark.Now(), -1, null) + " " + MacPerf.MemoryLine()
        : Line("?", since, GcMark.Now(), PrivateMb(), ReadMemory());

    public static long PrivateMb()
    {
        try { using var p = Process.GetCurrentProcess(); return p.PrivateMemorySize64 / (long)Mb; }
        catch { return -1; }
    }

    public static MemFacts? ReadMemory()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var st = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
                if (!GlobalMemoryStatusEx(ref st)) return null;
                return new MemFacts(st.dwMemoryLoad, st.ullTotalPageFile, st.ullAvailPageFile, st.ullAvailPhys);
            }
            if (OperatingSystem.IsLinux()) return FromMeminfo(File.ReadAllLines("/proc/meminfo"));
            return null;
        }
        catch { return null; }
    }

    /// <summary>/proc/meminfo in kB: load = 1 - MemAvailable/MemTotal, commit avail = CommitLimit - Committed_AS.</summary>
    internal static MemFacts? FromMeminfo(string[] lines)
    {
        ulong total = 0, avail = 0, limit = 0, committed = 0;
        foreach (var line in lines)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || !ulong.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb)) continue;
            switch (parts[0])
            {
                case "MemTotal:": total = kb * 1024; break;
                case "MemAvailable:": avail = kb * 1024; break;
                case "CommitLimit:": limit = kb * 1024; break;
                case "Committed_AS:": committed = kb * 1024; break;
            }
        }
        if (total == 0) return null;
        var load = (uint)Math.Round(100.0 * (total - Math.Min(avail, total)) / total);
        return new MemFacts(load, limit, limit > committed ? limit - committed : 0, avail);
    }

    private const ulong Mb = 1024 * 1024;

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
