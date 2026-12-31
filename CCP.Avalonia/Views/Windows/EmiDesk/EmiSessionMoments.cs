using System;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

/// <summary>
/// EMI Desk's session moments (MOMENTS 4.B), fired where WPF SessionEngine fires them: sessionStarted
/// and firstSessionEver (SessionEngine.cs:249-279), sessionCompleted and sessionAbandoned (:467-488),
/// sessionPaused (:523-525), sessionResumed (:614-616), sessionHalfway and sessionLastMinute (:689-706),
/// sessionPhaseChanged (:749-758), rampStepUp (:848-855) and sessionFeatureArrived (:885-896). The Core
/// runner raises the events; this subscriber owns the per-run latches and the payloads, so the bark
/// head's session subscriptions stay apart from it.
/// </summary>
internal sealed class EmiSessionMoments : IDisposable
{
    /// <summary>The desk's Fire (a seam: tests record the moments).</summary>
    internal static Action<string, object?> FireDesk = (moment, ctx) => EmiDeskService.Instance.Fire(moment, ctx);

    /// <summary>WPF App.Achievements.Progress.TotalSessionsStarted, read after the tracker's increment.</summary>
    internal static Func<int?> SessionsStartedEver = () => App.Achievements?.Progress?.TotalSessionsStarted;

    private readonly SessionRunner _runner;
    private int _rampStep;
    private bool _saidHalfway, _saidLastMinute;
    private bool _starting;

    private EmiSessionMoments(SessionRunner runner) => _runner = runner;

    /// <summary>Subscribe after the achievement tracker's own Started handler, so firstSessionEver reads the
    /// count this start already made (WPF reads it after TrackSessionStart).</summary>
    internal static EmiSessionMoments Attach(SessionRunner runner)
    {
        var watch = new EmiSessionMoments(runner);
        runner.Started += watch.OnStarted;
        runner.PhaseChanged += watch.OnPhaseChanged;
        runner.Beat += watch.OnBeat;
        runner.BubbleRampStep += watch.OnRampStep;
        runner.FeatureArrived += watch.OnFeatureArrived;
        runner.Paused += watch.OnPaused;
        runner.Resumed += watch.OnResumed;
        runner.Stopped += watch.OnStopped;
        return watch;
    }

    public void Dispose()
    {
        _runner.Started -= OnStarted;
        _runner.PhaseChanged -= OnPhaseChanged;
        _runner.Beat -= OnBeat;
        _runner.BubbleRampStep -= OnRampStep;
        _runner.FeatureArrived -= OnFeatureArrived;
        _runner.Paused -= OnPaused;
        _runner.Resumed -= OnResumed;
        _runner.Stopped -= OnStopped;
    }

    private static void Fire(string moment, object? ctx)
    {
        try { FireDesk(moment, ctx); }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] session moment {Moment} failed", moment); }
    }

    private void OnStarted()
    {
        // WPF SessionEngine.cs:249-252: reset the per-session latches, then announce.
        _rampStep = 0;
        _saidHalfway = _saidLastMinute = false;
        // The runner announces the first phase right after Started (WPF :307-311); WPF fires
        // sessionPhaseChanged only from the tick's transition check, never for that announcement.
        _starting = true;
        if (_runner.CurrentSession is not { } session) return;
        Fire("sessionStarted", new
        {
            target = session.Name?.ToLowerInvariant(),
            minutes = (int)session.DurationMinutes,
        });
        // WPF :274-279: fired behind sessionStarted on purpose; the moment's ever/1 limit does the rest.
        try { if (SessionsStartedEver() == 1) Fire("firstSessionEver", null); }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] firstSessionEver probe failed"); }
    }

    private void OnPhaseChanged(int index)
    {
        if (_starting) { _starting = false; return; }
        if (_runner.CurrentSession is not { } session || index < 0 || index >= session.Phases.Count) return;
        Fire("sessionPhaseChanged", new
        {
            target = session.Phases[index].Name?.ToLowerInvariant(),
            n = index + 1,
        });
    }

    private void OnBeat(TimeSpan elapsed)
    {
        _starting = false;
        if (_runner.CurrentSession is not { } session) return;
        // WPF :692-706: the two beats inside a run, each once, off the engine's own clock.
        double elapsedMinutes = elapsed.TotalMinutes;
        double totalMinutes = session.DurationMinutes;
        double leftMinutes = totalMinutes - elapsedMinutes;
        if (!_saidHalfway && elapsedMinutes >= totalMinutes / 2.0)
        {
            _saidHalfway = true;
            Fire("sessionHalfway", new { minutes = (int)Math.Round(leftMinutes) });
        }
        if (!_saidLastMinute && leftMinutes <= 1.0)
        {
            _saidLastMinute = true;
            Fire("sessionLastMinute", null);
        }
    }

    private void OnRampStep(int steps)
    {
        // WPF :851-855: the one genuine integer step in the ramp machinery, each new step once.
        if (steps <= _rampStep) return;
        _rampStep = steps;
        Fire("rampStepUp", new { n = steps });
    }

    // WPF :887-895: the name is already a human feature name ("lock cards"), so it needs no key mapping.
    private void OnFeatureArrived(string name, int startMinute) =>
        Fire("sessionFeatureArrived", new { target = name?.ToLowerInvariant(), n = startMinute });

    // WPF :525: the pause count, this pause included.
    private void OnPaused(int count) => Fire("sessionPaused", new { n = count });

    // WPF :615: the minutes left, rounded.
    private void OnResumed(TimeSpan _) =>
        Fire("sessionResumed", new { minutes = (int)Math.Round(_runner.Remaining.TotalMinutes) });

    private void OnStopped(ConditioningControlPanel.Models.Session session, bool completed)
    {
        _starting = false;
        int minutes = (int)_runner.StoppedElapsed.TotalMinutes;
        // WPF :467-488: THE branch that tells a finish from a walk-out; a walk-out is warm, never a scold.
        if (completed)
            Fire("sessionCompleted", new
            {
                target = session.Name?.ToLowerInvariant(),
                minutes,
                n = _runner.StoppedXpAward,
            });
        else
            Fire("sessionAbandoned", new { minutes });
    }
}

/// <summary>
/// EMI Desk's contentPackInstalled (WPF ContentPackService.cs:584-587 for a download, :678-680 for a local zip):
/// fired right behind PackDownloadCompleted, which the Core service raises at both of those points.
/// </summary>
internal static class EmiPackMoments
{
    internal static Action<string, object?> FireDesk = (moment, ctx) => EmiDeskService.Instance.Fire(moment, ctx);

    internal static void Attach(ConditioningControlPanel.Services.Packs.ContentPackService service) =>
        service.PackDownloadCompleted += OnInstalled;

    internal static void Detach(ConditioningControlPanel.Services.Packs.ContentPackService service) =>
        service.PackDownloadCompleted -= OnInstalled;

    private static void OnInstalled(object? sender, ConditioningControlPanel.Services.Packs.ContentPack pack)
    {
        // A bare library just became a full one, the beat the new-user wave is built around.
        try { FireDesk("contentPackInstalled", new { target = pack?.Name?.ToLowerInvariant() }); }
        catch (Exception ex) { Log.Debug(ex, "[EmiDesk] contentPackInstalled failed"); }
    }
}
