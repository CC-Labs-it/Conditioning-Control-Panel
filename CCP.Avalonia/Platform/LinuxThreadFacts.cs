using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// What a Linux hang report can say in place of a stack (<see cref="UiThreadStacks"/>): the kernel's own account of
/// this process's threads, read twice from /proc/self/task. The UI thread's state tells a wait on a lock (S, no CPU)
/// from a loop (R, one core) and from the disk or a driver (D), and the busiest threads name what ran meanwhile.
/// Thread names are the ones the code set; no address, path or argument is printed.
/// </summary>
internal static class LinuxThreadFacts
{
    internal const int SampleMs = 1000;
    private const int MaxBusy = 5;
    /// <summary>USER_HZ, the unit of utime and stime: 100 a second on every Linux architecture this app ships for.</summary>
    private const double TickMs = 10;

    /// <summary>Test seam: where the per-thread folders are.</summary>
    internal static string Root = "/proc/self/task";
    private static int _uiTid;

    /// <summary>On the UI thread, once: /proc/thread-self is the calling thread.</summary>
    internal static void RememberUiThread()
    {
        if (!OperatingSystem.IsLinux() || Volatile.Read(ref _uiTid) != 0) return;
        int tid = Environment.ProcessId;   // the first thread, where Main runs the dispatcher
        try
        {
            if (int.TryParse(Path.GetFileName(new FileInfo("/proc/thread-self").LinkTarget), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var own)) tid = own;
        }
        catch { }
        Volatile.Write(ref _uiTid, tid);
    }

    /// <summary>Takes <see cref="SampleMs"/> on the calling thread (the watchdog's). Never throws.</summary>
    internal static string Describe() => Describe(Volatile.Read(ref _uiTid), () => Thread.Sleep(SampleMs), SampleMs);

    internal static string Describe(int uiTid, Action wait, int sampleMs)
    {
        try
        {
            var before = Read();
            if (before.Count == 0) return "(thread states unavailable)";
            wait();
            var after = Read();

            var sb = new StringBuilder(512);
            sb.Append("threads over ").Append(sampleMs.ToString(CultureInfo.InvariantCulture))
              .AppendLine(" ms (R runs, S waits, D waits for the disk or a driver; CPU in % of one core):");
            if (after.TryGetValue(uiTid, out var ui))
                sb.Append("  UI thread ").Append(uiTid.ToString(CultureInfo.InvariantCulture)).Append(' ')
                  .Append(ui.State).Append(' ').Append(Cpu(uiTid, ui)).Append("% in=").Append(OneWord(uiTid, "wchan"))
                  .Append(" syscall=").AppendLine(OneWord(uiTid, "syscall"));
            else
                sb.AppendLine("  UI thread not found");
            foreach (var (tid, t) in after.Where(p => p.Key != uiTid).OrderByDescending(p => Cpu(p.Key, p.Value)).Take(MaxBusy))
                sb.Append("  ").Append(t.Name).Append(' ').Append(t.State).Append(' ').Append(Cpu(tid, t)).AppendLine("%");
            sb.Append("  ").Append(after.Count.ToString(CultureInfo.InvariantCulture)).Append(" threads in all");
            return sb.ToString();

            int Cpu(int tid, ThreadStat t) =>
                (int)Math.Round((t.Ticks - (before.TryGetValue(tid, out var b) ? b.Ticks : t.Ticks)) * TickMs * 100 / Math.Max(1, sampleMs));
        }
        catch (Exception ex) { return "(thread states unavailable: " + ex.GetType().Name + ")"; }
    }

    internal readonly record struct ThreadStat(string Name, char State, long Ticks);

    /// <summary>One /proc stat line: "pid (name) state ...", utime and stime being fields 14 and 15. The name may
    /// hold spaces and brackets, so the fields are counted from the last one.</summary>
    internal static ThreadStat? Parse(string line)
    {
        int open = line.IndexOf('('), close = line.LastIndexOf(')');
        if (open < 0 || close <= open) return null;
        var rest = line[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (rest.Length < 13
            || !long.TryParse(rest[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out var user)
            || !long.TryParse(rest[12], NumberStyles.Integer, CultureInfo.InvariantCulture, out var system)) return null;
        return new ThreadStat(line[(open + 1)..close], rest[0][0], user + system);
    }

    private static Dictionary<int, ThreadStat> Read()
    {
        var all = new Dictionary<int, ThreadStat>();
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            if (!int.TryParse(Path.GetFileName(dir), NumberStyles.None, CultureInfo.InvariantCulture, out var tid)) continue;
            try { if (Parse(File.ReadAllText(Path.Combine(dir, "stat"))) is { } stat) all[tid] = stat; }
            catch { }   // the thread ended between the listing and the read
        }
        return all;
    }

    /// <summary>The first word of a one-line file ("?" when the kernel keeps it): the syscall file goes on with addresses.</summary>
    private static string OneWord(int tid, string file)
    {
        try
        {
            var text = File.ReadAllText(Path.Combine(Root, tid.ToString(CultureInfo.InvariantCulture), file));
            return text.Split(' ', '\n') is [{ Length: > 0 } word, ..] ? word : "?";
        }
        catch { return "?"; }
    }
}
