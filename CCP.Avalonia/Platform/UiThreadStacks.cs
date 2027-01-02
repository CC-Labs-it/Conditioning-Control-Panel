using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/UI/UiThreadStacks.cs: the UI thread's MANAGED STACK, captured in-process when the watchdog
/// declares a hang, and appended to hang_*.txt where the bug reporter carries it (ccp-bugs #1189 family).
///
/// <para>Same route as WPF on Windows: ClrMD's <c>DataTarget.CreateSnapshotAndAttach</c> takes a PSS
/// (copy-on-write) snapshot of this process and walks that, so live threads are never suspended; it runs on its
/// own thread under a hard budget, and the worker is abandoned rather than waited out. Same package and pin as
/// the WPF head (Microsoft.Diagnostics.Runtime 4.1.745802).</para>
///
/// <para>LINUX LIMIT: ClrMD's snapshot route is Windows only (PSS; its own docs throw PlatformNotSupported
/// elsewhere), and its other route, attaching with suspend, is a ptrace attach that a Linux process cannot make
/// on itself. So on Linux the report carries one line naming that and the thread states the kernel gives
/// (<see cref="LinuxThreadFacts"/>), and the rest of the report (the feature state, the last UI mark, the stall
/// times) is the same as on Windows.</para>
///
/// <para>Text differs from WPF in one clause only: WPF points the reader at the hang_*.dmp beside the report.
/// This head writes no minidump, so the pointer is left out rather than naming a file that is not there.</para>
/// </summary>
internal static class UiThreadStacks
{
    private const int MaxUiFrames = 64;
    private const int MaxOtherThreads = 12;
    private const int MaxOtherFrames = 8;

    internal const string LinuxUnavailable =
        "(stack capture unavailable on Linux: the in-process snapshot it needs exists on Windows only, and a Linux process cannot trace itself)";

    private static int _abandoned;

    /// <summary>Tests share one process; the once-per-session latch must not leak between them.</summary>
    internal static void ResetAbandonedLatchForTests() => Volatile.Write(ref _abandoned, 0);

    /// <summary>WPF CaptureWithBudget: never throws, always returns something printable.</summary>
    internal static string CaptureWithBudget(int uiManagedThreadId, int budgetMs)
    {
        if (OperatingSystem.IsMacOS()) return MacThreadFacts.Describe();
        if (!OperatingSystem.IsWindows()) return LinuxUnavailable + Environment.NewLine + LinuxThreadFacts.Describe();
        string result = "(stack capture produced nothing)";
        // One abandoned capture per process, ever: an abandoned worker still holds its snapshot.
        if (Volatile.Read(ref _abandoned) != 0)
            return "(stack capture skipped: an earlier capture this session ran out of budget and still holds its snapshot)";
        try
        {
            var done = new ManualResetEventSlim(false);
            var worker = new Thread(() =>
            {
                try { result = CaptureCore(uiManagedThreadId); }
                catch (Exception ex) { result = "(stack capture failed: " + ex.GetType().Name + ": " + ex.Message + ")"; }
                finally { try { done.Set(); } catch { } }
            })
            {
                IsBackground = true,
                Name = "UiHangStackCapture",
                Priority = ThreadPriority.BelowNormal,
            };
            worker.Start();

            // Never disposed: an abandoned worker may still Set() it.
            if (!done.Wait(budgetMs))
            {
                Volatile.Write(ref _abandoned, 1);
                return "(stack capture exceeded its "
                       + (budgetMs / 1000).ToString(CultureInfo.InvariantCulture)
                       + "s budget and was abandoned)";
            }
            return result;
        }
        catch (Exception ex)
        {
            return "(stack capture unavailable: " + ex.Message + ")";
        }
    }

    // NoInlining keeps every ClrMD type inside this method, so a missing assembly fails catchably above.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string CaptureCore(int uiManagedThreadId)
    {
        var sb = new StringBuilder(4096);

        using var target = Microsoft.Diagnostics.Runtime.DataTarget
            .CreateSnapshotAndAttach(Environment.ProcessId);

        var clr = target.ClrVersions.FirstOrDefault();
        if (clr == null) return "(no CLR found in the process snapshot)";

        using var runtime = clr.CreateRuntime();

        var threads = runtime.Threads;
        var ui = threads.FirstOrDefault(t => t.ManagedThreadId == uiManagedThreadId);
        if (ui == null)
        {
            sb.Append("(UI thread managed id ")
              .Append(uiManagedThreadId.ToString(CultureInfo.InvariantCulture))
              .Append(" not present in the snapshot; ")
              .Append(threads.Length.ToString(CultureInfo.InvariantCulture))
              .AppendLine(" managed threads seen)");
        }
        else
        {
            sb.Append("UI thread  managed=").Append(ui.ManagedThreadId.ToString(CultureInfo.InvariantCulture))
              .Append(" os=0x").AppendLine(ui.OSThreadId.ToString("x", CultureInfo.InvariantCulture));
            int frames = 0;
            foreach (var line in Frames(ui, MaxUiFrames))
            {
                sb.Append("  ").AppendLine(line);
                frames++;
            }
            if (frames == 0) sb.AppendLine("  (no managed frames - the thread is parked in native code)");
        }

        // The other end of a deadlock is on some OTHER thread.
        sb.AppendLine();
        sb.AppendLine("other managed threads (top frames):");
        int shown = 0;
        foreach (var t in threads)
        {
            if (shown >= MaxOtherThreads) break;
            if (t.ManagedThreadId == uiManagedThreadId) continue;
            var head = Frames(t, MaxOtherFrames).ToList();
            if (head.Count == 0) continue;
            shown++;
            sb.Append("  managed=").Append(t.ManagedThreadId.ToString(CultureInfo.InvariantCulture))
              .Append(" os=0x").AppendLine(t.OSThreadId.ToString("x", CultureInfo.InvariantCulture));
            foreach (var line in head) sb.Append("    ").AppendLine(line);
        }
        if (shown == 0) sb.AppendLine("  (none with managed frames)");

        return sb.ToString();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IEnumerable<string> Frames(Microsoft.Diagnostics.Runtime.ClrThread thread, int max)
    {
        var outp = new List<string>(max);
        try
        {
            foreach (var frame in thread.EnumerateStackTrace())
            {
                if (outp.Count >= max) { outp.Add("... (truncated)"); break; }
                string text;
                try { text = frame.Method?.Signature ?? frame.FrameName ?? "(unknown frame)"; }
                catch { text = "(frame unreadable)"; }
                outp.Add(text);
            }
        }
        catch (Exception ex)
        {
            outp.Add("(stack walk stopped: " + ex.GetType().Name + ")");
        }
        return outp;
    }
}
