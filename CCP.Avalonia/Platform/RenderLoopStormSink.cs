using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Logging;
using Avalonia.Threading;
using Avalonia.OpenGL;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// Wraps Avalonia's log sink so a GL failure in the render loop is reported, not spammed. When the GPU runs out of
/// video memory, glXMakeContextCurrent fails (X error BadAlloc) on the large overlay windows, and Avalonia 12.2.1
/// throws and logs that OpenGlException on every render tick (DefaultRenderLoop.TimerTick, ~430 a second on the
/// owner's PC, 2026-12-07). Its first full stack goes through once; after that one Serilog warning a minute at most
/// counts them and names the way out (CCP_X11_RENDERING=software, or free video memory). Everything else passes.
/// </summary>
internal sealed class RenderLoopStormSink : ILogSink
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly ILogSink? _inner;
    private readonly Func<Serilog.ILogger> _log;
    private readonly Func<TimeSpan> _now;
    private readonly Func<string> _surfaces;
    private readonly Action<Action> _post;
    private readonly object _gate = new();
    private bool _seen;
    private TimeSpan _lastWarn;
    private long _suppressed;

    /// <param name="surfaces">Describes the open windows (sizes in pixels): Avalonia does not say which surface failed.</param>
    /// <param name="post">Runs the warning where <paramref name="surfaces"/> may read windows (the UI thread); this sink is called on the render thread.</param>
    internal RenderLoopStormSink(ILogSink? inner, Func<Serilog.ILogger> log, Func<TimeSpan> now, Func<string> surfaces, Action<Action> post)
        => (_inner, _log, _now, _surfaces, _post) = (inner, log, now, surfaces, post);

    public bool IsEnabled(LogEventLevel level, string area) => _inner?.IsEnabled(level, area) == true;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        => _inner?.Log(level, area, source, messageTemplate);

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        if (!IsRenderLoopGlFailure(messageTemplate, propertyValues, out var ex))
        {
            _inner?.Log(level, area, source, messageTemplate, propertyValues);
            return;
        }
        long count;
        bool first;
        lock (_gate)
        {
            var now = _now();
            first = !_seen;
            if (!first && now - _lastWarn < Interval) { _suppressed++; return; }
            _seen = true;
            _lastWarn = now;
            count = _suppressed + 1;
            _suppressed = 0;
        }
        if (first) _inner?.Log(level, area, source, messageTemplate, propertyValues);   // the cause, once, with its stack
        var error = ex.Message.Trim();
        _post(() => _log().Warning("Render loop: {Error} ({Count} time(s) since the last report). The GPU could not give a window its " +
            "drawing surface, most likely because video memory is full; until that changes those windows do not update " +
            "and the app lags. Free video memory, or start CCP with CCP_X11_RENDERING=software. Open windows: {Surfaces}",
            error, count, Describe()));
    }

    /// <summary>Wraps the sink LogToTrace just set. The warning goes to Serilog from the UI thread.</summary>
    internal static void Install() => Logger.Sink = new RenderLoopStormSink(Logger.Sink, () => Serilog.Log.Logger,
        () => TimeSpan.FromMilliseconds(Environment.TickCount64), OpenWindows, a => Dispatcher.UIThread.Post(a));

    /// <summary>The open windows' sizes in device pixels, largest first, e.g. "3328x1872 x5, 2145x1294".</summary>
    internal static string OpenWindows()
    {
        var windows = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows;
        if (windows == null || windows.Count == 0) return "none";
        return string.Join(", ", windows
            .Select(w => new PixelSize((int)Math.Round(w.ClientSize.Width * w.RenderScaling), (int)Math.Round(w.ClientSize.Height * w.RenderScaling)))
            .GroupBy(s => s)
            .OrderByDescending(g => (long)g.Key.Width * g.Key.Height)
            .Select(g => g.Count() > 1 ? $"{g.Key.Width}x{g.Key.Height} x{g.Count()}" : $"{g.Key.Width}x{g.Key.Height}"));
    }

    private string Describe()
    {
        try { return _surfaces(); }
        catch (Exception e) { return "unknown (" + e.Message + ")"; }
    }

    private static bool IsRenderLoopGlFailure(string template, object?[] values, out OpenGlException ex)
    {
        ex = null!;
        if (!template.StartsWith("Exception in render loop", StringComparison.Ordinal) || values.Length == 0) return false;
        if (values[0] is not OpenGlException gl) return false;
        ex = gl;
        return true;
    }
}
