using System;
using System.Collections.Generic;
using System.IO;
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
    private const int PollMs = 2000;
    private static readonly string[] Names = { "WebKitWebProces", "WPEWebProcess" };   // comm is cut to 15 chars
    private static Timer? _timer;

    internal static Func<IEnumerable<int>> WebProcesses = OwnWebProcesses;
    internal static Func<int, long?> MemoryKb = ReadMemoryKb;
    internal static Action<int> Kill = pid => { try { System.Diagnostics.Process.GetProcessById(pid).Kill(); } catch (Exception ex) { Log.Debug("WebProcessMemoryGuard: kill {Pid} failed: {E}", pid, ex.Message); } };

    internal static void EnsureStarted()
    {
        if (!OperatingSystem.IsLinux()) return;
        lock (Names) _timer ??= new Timer(_ => Sweep(), null, PollMs, PollMs);
    }

    /// <summary>One pass; returns how many web processes it killed.</summary>
    internal static int Sweep()
    {
        int killed = 0;
        try
        {
            foreach (var pid in WebProcesses())
            {
                if (MemoryKb(pid) is not { } kb || kb <= LimitKb) continue;
                Log.Warning("WebProcessMemoryGuard: web process {Pid} uses {Mb} MB (limit {Limit} MB); killed it and its page closes",
                    pid, kb / 1024, LimitKb / 1024);
                Kill(pid);
                killed++;
            }
        }
        catch (Exception ex) { Log.Debug("WebProcessMemoryGuard: sweep failed: {E}", ex.Message); }
        return killed;
    }

    private static IEnumerable<int> OwnWebProcesses()
    {
        var pids = new List<int>();
        foreach (var task in Directory.EnumerateDirectories("/proc/self/task"))
        {
            string children;
            try { children = File.ReadAllText(Path.Combine(task, "children")); } catch { continue; }
            foreach (var s in children.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!int.TryParse(s, out var pid)) continue;
                try { if (Array.IndexOf(Names, File.ReadAllText($"/proc/{pid}/comm").Trim()) >= 0) pids.Add(pid); } catch { }
            }
        }
        return pids;
    }

    /// <summary>VmRSS plus VmSwap in kB: a runaway pushed into swap still counts.</summary>
    internal static long? ReadMemoryKb(int pid)
    {
        try { return ParseStatusKb(File.ReadAllLines($"/proc/{pid}/status")); } catch { return null; }
    }

    internal static long? ParseStatusKb(IEnumerable<string> status)
    {
        long? total = null;
        foreach (var line in status)
        {
            if (!line.StartsWith("VmRSS:", StringComparison.Ordinal) && !line.StartsWith("VmSwap:", StringComparison.Ordinal)) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && long.TryParse(parts[1], out var kb)) total = (total ?? 0) + kb;
        }
        return total;
    }
}
