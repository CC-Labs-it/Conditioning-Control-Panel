using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// The freeze the hang watchdog cannot see (ccp-bugs #1918): the windows stop drawing while the UI thread still
/// answers, so sound goes on, a click still works and no hang is ever logged. Every tenth second the watchdog's beat
/// asks for one frame; ten seconds without it, with the beat still running, is written down once with what the app
/// was doing, and so is the frame that ends it. It only reports.
/// </summary>
internal sealed class DrawingWatch
{
    internal const int StalledMs = 10_000;
    /// <summary>Beats (2 s each) between two asked frames.</summary>
    internal const int BeatsPerFrame = 5;

    private readonly Func<long> _clock;
    private readonly Func<Action, bool> _requestFrame;
    private readonly Action<string> _log;
    private long _askedAt = -1;
    private int _beats;
    private bool _told;

    internal DrawingWatch() : this(WatchdogClock.AwakeMs, RequestMainWindowFrame, Report) { }

    internal DrawingWatch(Func<long> clock, Func<Action, bool> requestFrame, Action<string> log) =>
        (_clock, _requestFrame, _log) = (clock, requestFrame, log);

    /// <summary>UI thread, from <see cref="UiHangWatchdog.Beat"/>.</summary>
    internal void Beat()
    {
        if (_askedAt < 0)
        {
            if (++_beats % BeatsPerFrame != 0) return;
            _askedAt = _clock();
            if (!_requestFrame(OnFrame)) _askedAt = -1;   // hidden or minimised: nothing is owed
            return;
        }
        long silent = _clock() - _askedAt;
        if (_told || silent < StalledMs) return;
        _told = true;
        _log(string.Create(CultureInfo.InvariantCulture,
            $"drawing stopped: no frame for {silent / 1000}s while the UI thread still answers; {HangContext.DescribeCompact()}"));
    }

    private void OnFrame()
    {
        long waited = _clock() - _askedAt;
        _askedAt = -1;
        if (!_told) return;
        _told = false;
        _log(string.Create(CultureInfo.InvariantCulture, $"drawing resumed after {waited / 1000}s"));
    }

    private static bool RequestMainWindowFrame(Action frame)
    {
        if ((global::Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow
                is not { IsVisible: true, PlatformImpl: not null } window
            || window.WindowState == WindowState.Minimized) return false;
        window.RequestAnimationFrame(_ => frame());
        return true;
    }

    private static void Report(string line)
    {
        Serilog.Log.Error("[WATCHDOG] {Line}", line);
        VideoDiag.Log("WATCHDOG", line);
    }
}
