using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Views.Overlays;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/UI/HangContext.cs: the "what was the app doing?" half of a hang report. A passive, lock-free
/// record of which features are live and what the app last did, cheap enough for ordinary code paths and
/// safe to READ from the watchdog thread while the UI thread is wedged.
///
/// THREADING CONTRACT (as WPF): <see cref="Note"/> / <see cref="Enter"/> / <see cref="Leave"/> are
/// enqueue-only (an interlocked increment and an array store, or one ConcurrentDictionary write), never block,
/// never touch the disk or a control. <see cref="Describe"/> runs on the watchdog thread and reads only plain
/// values off already-built services, each probe in its own try, so one torn-down service costs one line.
///
/// One line differs by platform and not by choice: <c>op=</c>. WPF names the dispatcher operation the UI
/// thread is inside through <c>Dispatcher.Hooks</c> (UiOpTracker); Avalonia's dispatcher exposes no operation
/// hooks, so this head prints WPF's own answer for an untracked dispatcher, "(untracked)" (UiOpTracker.cs:134).
/// The stack block the watchdog appends (<see cref="UiThreadStacks"/>) names the operation's frames instead.
/// </summary>
internal static class HangContext
{
    private const int RingSize = 24;

    private static readonly string?[] _ring = new string[RingSize];
    private static int _ringNext = -1;

    // WPF HangContext.cs:50-63: process start from the OS, not from this type's lazy static init.
    private static readonly long _startTick = ResolveStartTick();

    private static long ResolveStartTick()
    {
        try
        {
            using var p = System.Diagnostics.Process.GetCurrentProcess();
            var upMs = (DateTime.Now - p.StartTime).TotalMilliseconds;
            if (upMs >= 0 && upMs < TimeSpan.FromDays(30).TotalMilliseconds)
                return Environment.TickCount64 - (long)upMs;
        }
        catch { }
        return Environment.TickCount64;
    }

    private static readonly ConcurrentDictionary<string, long> _active = new(StringComparer.Ordinal);

    /// <summary>WPF UiOpTracker.Describe with no dispatcher hooks installed.</summary>
    internal const string UntrackedOp = "(untracked)";

    internal static long UptimeMs => Environment.TickCount64 - _startTick;

    /// <summary>Seeds Core's door (<see cref="ConditioningControlPanel.Services.Diagnostics.CoreHangContext"/>) so the shared session
    /// runner marks its session here, at the place WPF's SessionEngine does.</summary>
    internal static void SeedCore()
    {
        ConditioningControlPanel.Services.Diagnostics.CoreHangContext.EnterHandler = Enter;
        ConditioningControlPanel.Services.Diagnostics.CoreHangContext.LeaveHandler = Leave;
    }

    private static int _shellWatched;

    /// <summary>Outside a session almost nothing marked a stage, so a freeze there named none (ccp-bugs #1918, #1979).
    /// From here on every window that takes the focus and every press leaves a breadcrumb: the names the code gave
    /// them, never a title or a text. The windows that do not take the focus (flashes, bubbles, overlays) are left
    /// out: they would push everything else off the ring.</summary>
    internal static void WatchShell()
    {
        if (Interlocked.Exchange(ref _shellWatched, 1) != 0) return;
        Window.WindowOpenedEvent.AddClassHandler<Window>((w, _) => { if (w.ShowActivated) Note("open " + w.GetType().Name); });
        Window.WindowClosedEvent.AddClassHandler<Window>((w, _) => { if (w.ShowActivated) Note("close " + w.GetType().Name); });
        InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((top, e) => Note(DescribePress(top, e.Source)),
            RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>"press BtnReportBug in MainShellWindow": the nearest control with a name of its own (a template part
    /// names nothing), or the type that was hit.</summary>
    internal static string DescribePress(TopLevel top, object? source)
    {
        string what = source?.GetType().Name ?? "?";
        var at = source as Visual;
        for (int up = 0; at != null && up < 24; up++, at = at.GetVisualParent())
            if (at is Control { TemplatedParent: null, Name: { Length: > 0 } name }) { what = name; break; }
        return string.Concat("press ", what, " in ", top.GetType().Name);
    }

    /// <summary>Record one breadcrumb. Not for per-frame paths (use <see cref="VideoDiag.UiScope"/> there).</summary>
    internal static void Note(string what)
    {
        try
        {
            if (string.IsNullOrEmpty(what)) return;
            int slot = (int)((uint)Interlocked.Increment(ref _ringNext) % RingSize);
            _ring[slot] = string.Concat(
                DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), " ", what);
        }
        catch { }
    }

    /// <summary>Mark a feature as live. Idempotent; the first Enter wins the timestamp.</summary>
    internal static void Enter(string feature)
    {
        try
        {
            if (string.IsNullOrEmpty(feature)) return;
            _active.TryAdd(feature, Environment.TickCount64);
            Note("+ " + feature);
        }
        catch { }
    }

    /// <summary>Mark a feature as no longer live. Safe without a matching Enter.</summary>
    internal static void Leave(string feature)
    {
        try
        {
            if (string.IsNullOrEmpty(feature)) return;
            if (_active.TryRemove(feature, out _)) Note("- " + feature);
        }
        catch { }
    }

    /// <summary><c>using (HangContext.Scope("lockCard.show"))</c>: Enter now, Leave on dispose.</summary>
    internal static FeatureScope Scope(string feature) => new(feature);

    internal readonly struct FeatureScope : IDisposable
    {
        private readonly string _feature;
        internal FeatureScope(string feature) { _feature = feature; Enter(feature); }
        public void Dispose() => Leave(_feature);
    }

    /// <summary>WPF HangContext.Describe: the full state block of a hang report. Multi-line; never throws.</summary>
    internal static string Describe()
    {
        var sb = new StringBuilder(1024);
        try
        {
            sb.Append("uptime=").Append((UptimeMs / 1000.0).ToString("F0", CultureInfo.InvariantCulture)).AppendLine("s");
            sb.Append("op=").AppendLine(UntrackedOp);
            sb.Append("lastUiMark=").AppendLine(Safe(() => VideoDiag.UiMarkDescription));
            sb.Append("uiStallMs=").AppendLine(Safe(() => VideoDiag.UiStallMs.ToString(CultureInfo.InvariantCulture)));
            sb.Append("uiInputStallMs=").AppendLine(Safe(() => VideoDiag.UiInputStallMs.ToString(CultureInfo.InvariantCulture)));
            sb.AppendLine("state:");
            foreach (var line in DescribeServices()) sb.Append("  ").AppendLine(line);
            sb.Append("activeFeatures: ").AppendLine(DescribeActive());
            sb.AppendLine("recent:");
            foreach (var crumb in RecentBreadcrumbs()) sb.Append("  ").AppendLine(crumb);
        }
        catch (Exception ex)
        {
            try { sb.AppendLine("(hang context failed: " + ex.Message + ")"); } catch { }
        }
        return sb.ToString();
    }

    /// <summary>WPF HangContext.DescribeCompact: the one-line form for the [WATCHDOG] log line.</summary>
    internal static string DescribeCompact()
    {
        try
        {
            return string.Concat(
                "uptime=", (UptimeMs / 1000).ToString(CultureInfo.InvariantCulture), "s",
                " op=", UntrackedOp,
                " active=[", DescribeActive(), "]",
                " last=", LastBreadcrumb());
        }
        catch { return "(unavailable)"; }
    }

    private static string DescribeActive()
    {
        try
        {
            if (_active.IsEmpty) return "(none)";
            var sb = new StringBuilder();
            long now = Environment.TickCount64;
            foreach (var kv in _active)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(kv.Key).Append('(').Append((now - kv.Value) / 1000).Append("s)");
                if (sb.Length > 600) { sb.Append(", ..."); break; }
            }
            return sb.ToString();
        }
        catch { return "(unavailable)"; }
    }

    internal static string LastBreadcrumb()
    {
        try
        {
            int next = Volatile.Read(ref _ringNext);
            if (next < 0) return "(none)";
            return _ring[(int)((uint)next % RingSize)] ?? "(none)";
        }
        catch { return "(unavailable)"; }
    }

    private static string[] RecentBreadcrumbs()
    {
        try
        {
            int next = Volatile.Read(ref _ringNext);
            if (next < 0) return new[] { "(none)" };
            int count = Math.Min(RingSize, next + 1);
            var outp = new string[count];
            for (int i = 0; i < count; i++)
            {
                int idx = (int)((uint)(next - (count - 1 - i)) % RingSize);
                outp[i] = _ring[idx] ?? "(?)";
            }
            return outp;
        }
        catch { return new[] { "(unavailable)" }; }
    }

    /// <summary>
    /// WPF HangContext.DescribeServices (:226-256), line for line, each read from this head's twin:
    /// the session runner, the program service, the shared lock-card schedule, the corner-GIF overlay
    /// (its standalone slots for <c>cornerGifWindows=</c>, its session slot for <c>sessionCornerGif=</c>),
    /// and the render flags the bug report header also prints.
    /// </summary>
    internal static string[] DescribeServices()
    {
        var lines = new System.Collections.Generic.List<string>(8);

        lines.Add("sessionRunning=" + Safe(() => CoreSession.IsSessionRunning.ToString()));
        lines.Add("program=" + Safe(() =>
        {
            var enrollment = App.Programs?.ActiveEnrollment;
            if (enrollment == null) return "(none enrolled)";
            return string.Concat(enrollment.ProgramId, " day=", enrollment.CurrentDay.ToString(CultureInfo.InvariantCulture));
        }));
        lines.Add("lockCardRunning=" + Safe(() => ConditioningControlPanel.Services.LockCardScheduler.Instance.IsRunning.ToString()));
        lines.Add("cornerGifWindows=" + Safe(() => CornerGifOverlay.ActiveWindowCount));
        lines.Add("sessionCornerGif=" + Safe(() => CornerGifOverlay.DescribeSessionCornerGif(CoreSession.IsSessionRunning)));
        // WPF prints "(off)" only before its engine is built; this head's shared overlay host is static and
        // always exists, so the engine half of the line is always "on" (RenderLabels remarks).
        lines.Add("compositor=on");
        lines.Add("renderer=" + Safe(() => RenderLabels.Renderer(RenderLabels.CompositorEnabled)));
        lines.Add("autoPerformance=" + Safe(() => RenderLabels.OnOff(RenderLabels.AutoPerformance)));

        return lines.ToArray();
    }

    private static string Safe(Func<string> probe)
    {
        try { return probe() ?? "(null)"; }
        catch (Exception ex) { return "(probe failed: " + ex.GetType().Name + ")"; }
    }

    /// <summary>Tests share one process: forget every feature and breadcrumb.</summary>
    internal static void ResetForTests()
    {
        _active.Clear();
        for (int i = 0; i < RingSize; i++) _ring[i] = null;
        Volatile.Write(ref _ringNext, -1);
    }
}
