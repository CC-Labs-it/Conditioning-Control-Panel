using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ConditioningControlPanel.Services.Diagnostics;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/Diagnostics/StopTrace.cs: freeze-hunt breadcrumbs for the stop paths (ccp-bugs #1747 #1748 #1760
/// #1721). A <c>stop:begin</c> trace line before the first step, <see cref="Mark"/> after each step, and on
/// <see cref="Finish"/> a <c>stop:end</c> line, then the time to the first rendered frame and to dispatcher idle;
/// a stop of at least <see cref="SlowMs"/> also writes one line naming every step's milliseconds, to the log and
/// the trace. Seeds Core's <see cref="CoreStopTrace.BeginProvider"/> as WPF App.xaml.cs:341 does. UI thread only.
/// </summary>
internal sealed class StopTrace : IStopTrace
{
    public const long SlowMs = 1000;

    private readonly string _path;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly List<(string Step, long Ms)> _steps = new();
    private long _lastMark;

    private StopTrace(string path)
    {
        _path = path;
        try { VideoDiag.Log("STOP", BeginLine(path, CoreEngine.IsRunning, OpenWindowCount(), StallFacts.PrivateMb())); }
        catch { }
    }

    /// <summary>Start timing one stop path ("engine stop", "panic stop-all", "lockdown end").</summary>
    public static StopTrace Begin(string path) => new(path);

    public void Mark(string step)
    {
        var now = _clock.ElapsedMilliseconds;
        _steps.Add((step, now - _lastMark));
        _lastMark = now;
    }

    public string? Finish()
    {
        try
        {
            long total = _clock.ElapsedMilliseconds;
            try { VideoDiag.Log("STOP", EndLine(_path, total, StallFacts.PrivateMb())); } catch { }
            WatchFirstFrame();
            var line = Line(_path, total, _steps);
            if (line == null) return null;
            try { Serilog.Log.Warning("{Line}", line); } catch { }
            try { VideoDiag.Log("STOP", line); } catch { }
            return line;
        }
        catch { return null; }
    }

    public static string BeginLine(string path, bool engineRunning, int windows, long privMb)
        => string.Create(CultureInfo.InvariantCulture,
            $"stop:begin source={path} engine={(engineRunning ? "on" : "off")} windows={(windows >= 0 ? windows.ToString(CultureInfo.InvariantCulture) : "?")} privMB={(privMb >= 0 ? privMb.ToString(CultureInfo.InvariantCulture) : "?")}");

    public static string EndLine(string path, long totalMs, long privMb)
        => string.Create(CultureInfo.InvariantCulture,
            $"stop:end source={path} took {totalMs}ms privMB={(privMb >= 0 ? privMb.ToString(CultureInfo.InvariantCulture) : "?")}");

    private static int OpenWindowCount()
    {
        try
        {
            return Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d && Dispatcher.UIThread.CheckAccess()
                ? d.Windows.Count : -1;
        }
        catch { return -1; }
    }

    /// <summary>WPF: one CompositionTarget.Rendering names a render stall after the stop, one Background post a
    /// queued-callback stall. Here the shell's next animation frame stands in for the render pass.</summary>
    private void WatchFirstFrame()
    {
        try
        {
            if (!Dispatcher.UIThread.CheckAccess() || App.IsExiting) return;
            var clock = Stopwatch.StartNew();
            var path = _path;
            Views.Windows.MainShellWindow.Current?.RequestAnimationFrame(_ =>
            {
                try { VideoDiag.Log("STOP", string.Create(CultureInfo.InvariantCulture, $"{path}: first frame after stop in {clock.ElapsedMilliseconds}ms")); } catch { }
            });
            Dispatcher.UIThread.Post(() =>
            {
                try { VideoDiag.Log("STOP", string.Create(CultureInfo.InvariantCulture, $"{path}: dispatcher idle after stop in {clock.ElapsedMilliseconds}ms")); } catch { }
            }, DispatcherPriority.Background);
        }
        catch { }
    }

    /// <summary>The line, or null under <see cref="SlowMs"/>. Steps in run order, steps under 1 ms left out,
    /// the slowest step named first, and "after=" for time past the last mark.</summary>
    public static string? Line(string path, long totalMs, IReadOnlyList<(string Step, long Ms)> steps)
    {
        if (totalMs < SlowMs) return null;
        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append("[StopTrace] ").Append(path).Append(" took ").Append(totalMs.ToString(ci)).Append(" ms");
        if (steps.Count > 0)
        {
            var slowest = steps.OrderByDescending(s => s.Ms).First();
            sb.Append("; slowest ").Append(slowest.Step).Append(' ').Append(slowest.Ms.ToString(ci));
            sb.Append("; steps");
            foreach (var (step, ms) in steps)
                if (ms >= 1) sb.Append(' ').Append(step).Append('=').Append(ms.ToString(ci));
            long untracked = totalMs - steps.Sum(s => s.Ms);
            if (untracked > 0) sb.Append(" after=").Append(untracked.ToString(ci));
        }
        return sb.ToString();
    }
}
