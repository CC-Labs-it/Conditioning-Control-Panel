using System;
using System.Collections.Generic;
using System.Threading;
using Serilog;

namespace ConditioningControlPanel.Services.Chaos;

/// <summary>
/// The loop and run-end judgments of WPF <c>ChaosLessonHooks</c> (silk_touch, popup_notification,
/// extreme_tier), shared by both heads. WPF ChaosLessonHooks delegates here and keeps its
/// head-only trackers (cursor, channel hold, screen-busy); Avalonia ChaosRunHost calls it
/// directly. The treat-pop and screen-busy trackers (vibe_popping, chain_reaction, the_pull,
/// blindfold) are used by the Avalonia head only; WPF keeps its own copy. Every entry point
/// swallows its own exceptions: lesson glue must never hurt a run.
/// </summary>
public static class ChaosRunLessons
{
    private static bool _loopDirty;   // silk_touch: a detonation landed this loop
    private static int _loopDefuses;  // snap_field: snaps this loop
    private static DateTime? _channelStartUtc;
    private static double _channelFraction;
    private static long _busyUntilTicks; // blindfold: recent-payload window (ticks from the caller's clock)
    private static readonly Queue<DateTime> _vibePops = new();                      // vibe_popping window
    private static readonly List<(double X, double Y, DateTime T)> _bursts = new();  // chain_reaction
    private static (double X, double Y, DateTime T)? _cursorSample, _cursorSamplePrev; // the_pull

    // WPF ChaosLessonHooks.cs:20-48 tunables (physical px, seconds).
    private const double VIBE_WINDOW_SEC = 5.0;
    private const double CHAIN_BURST_LIFETIME_SEC = 0.40;
    private const double CHAIN_OVERLAP_RADIUS_PX = 170;
    private const int CHAIN_MAX_BURSTS = 64;
    private const double PULL_REST_MAX_PX = 3.0;
    private const double PULL_SAMPLE_MIN_AGE_SEC = 0.15;
    private const double PULL_SAMPLE_MAX_AGE_SEC = 0.60;
    private const double BUSY_FLASH_SEC = 1.5;
    private const double BUSY_SUBLIMINAL_SEC = 1.2;
    private const double BUSY_OVERLAY_SEC = 3.0;
    private const double BUSY_FREEZE_SEC = 3.0;
    private const double BUSY_TEXT_SEC = 3.0;
    private const double BUSY_VIDEO_SEC = 15.0;
    private const double BUSY_CASCADE_SEC = 8.0;

    /// <summary>last_breath: the channel must have STARTED with at most this much fuse left
    /// (the same brink signal "playing with fire" judges - DefuseJudgeFuseSec).</summary>
    public const double LAST_BREATH_BRINK_SEC = 0.8;

    /// <summary>Fresh descent: nothing leaks across runs.</summary>
    public static void OnRunStarted()
    {
        _loopDirty = false; _loopDefuses = 0; _channelStartUtc = null; _channelFraction = 0;
        Volatile.Write(ref _busyUntilTicks, 0);
        _vibePops.Clear(); _bursts.Clear(); _cursorSample = _cursorSamplePrev = null;
    }

    /// <summary>A treat or detonation payload fired: hold the screen busy for its estimated
    /// on-screen life, keeping the longest open window (WPF ChaosLessonHooks.cs:40-48, :239-257;
    /// Audio is not a screen effect).</summary>
    public static void OnPayloadFired(EffectBubblePayloadKind kind, DateTime now)
    {
        try
        {
            if (ChaosLessons.IsComplete("blindfold")) return;
            double sec = kind switch
            {
                EffectBubblePayloadKind.Flash => BUSY_FLASH_SEC,
                EffectBubblePayloadKind.Subliminal => BUSY_SUBLIMINAL_SEC,
                EffectBubblePayloadKind.Overlay => BUSY_OVERLAY_SEC,
                EffectBubblePayloadKind.BambiFreeze => BUSY_FREEZE_SEC,
                EffectBubblePayloadKind.BouncingText => BUSY_TEXT_SEC,
                EffectBubblePayloadKind.Video => BUSY_VIDEO_SEC,
                EffectBubblePayloadKind.GifCascade => BUSY_CASCADE_SEC,
                EffectBubblePayloadKind.HtLink => BUSY_CASCADE_SEC,
                _ => 0,
            };
            if (sec <= 0) return;
            long addTicks = (long)(sec * TimeSpan.TicksPerSecond);
            long until = now.Ticks >= DateTime.MaxValue.Ticks - addTicks ? DateTime.MaxValue.Ticks : now.Ticks + addTicks;
            long prev;
            do
            {
                prev = Volatile.Read(ref _busyUntilTicks);
                if (until <= prev) return;
            } while (Interlocked.CompareExchange(ref _busyUntilTicks, until, prev) != prev);
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.OnPayloadFired: {E}", ex.Message); }
    }

    /// <summary>Derived screen-busy flag (WPF ChaosLessonHooks.cs:261-265): the recent-payload
    /// window or a heavy effect the head sees still running.</summary>
    public static bool IsScreenBusy(DateTime now, bool heavyLive = false) =>
        now.Ticks < Volatile.Read(ref _busyUntilTicks) || heavyLive;

    /// <summary>A snap while the screen is busy teaches blindfold (WPF ChaosLessonHooks.cs:163, :261-265).</summary>
    public static void OnDefuseWhileBusy(DateTime now, bool heavyLive)
    {
        try
        {
            if (!ChaosLessons.IsComplete("blindfold") && IsScreenBusy(now, heavyLive))
                ChaosLessons.Tick("blindfold");
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.OnDefuseWhileBusy: {E}", ex.Message); }
    }

    /// <summary>An ordinary treat popped at (<paramref name="xPx"/>, <paramref name="yPx"/>) physical px
    /// with the desktop cursor at <paramref name="cursor"/> (WPF ChaosLessonHooks.cs:81-123):
    /// vibe_popping (treats in a 5 s window, high water), chain_reaction (one tick per glowing burst
    /// nearby) and the_pull (popped with the cursor at rest).</summary>
    public static void OnTreatPopped(DateTime now, double xPx, double yPx, Func<(int X, int Y)?> readCursor)
    {
        try
        {
            if (!ChaosLessons.IsComplete("vibe_popping"))
            {
                _vibePops.Enqueue(now);
                while (_vibePops.Count > 0 && (now - _vibePops.Peek()).TotalSeconds > VIBE_WINDOW_SEC) _vibePops.Dequeue();
                ChaosLessons.RaiseTo("vibe_popping", _vibePops.Count);
            }
            else _vibePops.Clear();

            if (!ChaosLessons.IsComplete("chain_reaction"))
            {
                int pairs = 0;
                for (int i = _bursts.Count - 1; i >= 0; i--)
                {
                    if ((now - _bursts[i].T).TotalSeconds > CHAIN_BURST_LIFETIME_SEC) { _bursts.RemoveAt(i); continue; }
                    double dx = _bursts[i].X - xPx, dy = _bursts[i].Y - yPx;
                    if (dx * dx + dy * dy <= CHAIN_OVERLAP_RADIUS_PX * CHAIN_OVERLAP_RADIUS_PX) pairs++;
                }
                if (pairs > 0) ChaosLessons.Tick("chain_reaction", pairs);
                if (_bursts.Count >= CHAIN_MAX_BURSTS) _bursts.RemoveAt(0);
                _bursts.Add((xPx, yPx, now));
            }
            else _bursts.Clear();

            if (!ChaosLessons.IsComplete("the_pull") && IsCursorAtRest(now, readCursor())) ChaosLessons.Tick("the_pull");
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.OnTreatPopped: {E}", ex.Message); }
    }

    /// <summary>Run-loop cursor sample for the_pull (WPF ChaosLessonHooks.cs:262-281, every 250 ms). The cursor is
    /// read only while the lesson is unlearned, and a failing read is swallowed, as WPF does.</summary>
    public static void SampleCursor(DateTime now, Func<(int X, int Y)?> readCursor)
    {
        try
        {
            if (ChaosLessons.IsComplete("the_pull") || readCursor() is not { } p) return;
            _cursorSamplePrev = _cursorSample;
            _cursorSample = (p.X, p.Y, now);
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.SampleCursor: {E}", ex.Message); }
    }

    /// <summary>WPF ChaosLessonHooks.cs:283-296: the newest sample old enough to witness movement decides.</summary>
    private static bool IsCursorAtRest(DateTime now, (int X, int Y)? cursor)
    {
        if (cursor is not { } cur) return false;
        foreach (var sample in new[] { _cursorSample, _cursorSamplePrev })
        {
            if (sample is not { } s) continue;
            double age = (now - s.T).TotalSeconds;
            if (age < PULL_SAMPLE_MIN_AGE_SEC || age > PULL_SAMPLE_MAX_AGE_SEC) continue;
            double dx = cur.X - s.X, dy = cur.Y - s.Y;
            return dx * dx + dy * dy <= PULL_REST_MAX_PX * PULL_REST_MAX_PX;
        }
        return false;
    }

    /// <summary>Start a focus-approved hold (WPF ChaosLessonHooks.cs:143).</summary>
    public static void OnChannelStarted(DateTime now) => _channelStartUtc = now;

    /// <summary>Bank a completed or broken hold, retaining fractions for slow_fuses.</summary>
    public static void OnChannelEnded(DateTime now)
    {
        try
        {
            if (_channelStartUtc == null) return;
            double seconds = Math.Clamp((now - _channelStartUtc.Value).TotalSeconds, 0, ChaosTuning.DEFUSE_HOLD_MS / 1000.0 + 0.25);
            _channelStartUtc = null;
            ChaosMeta.State.TotalChannelSeconds += seconds;
            if (ChaosLessons.IsComplete("slow_fuses")) return;
            _channelFraction += seconds;
            long whole = (long)Math.Floor(_channelFraction);
            if (whole > 0)
            {
                _channelFraction -= whole;
                ChaosLessons.Tick("slow_fuses", whole);
            }
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.OnChannelEnded: {E}", ex.Message); }
    }

    /// <summary>A defuse completed (WPF ChaosLessonHooks.OnDefuseCompleted): a channel started on
    /// the brink teaches last_breath; every snap raises this loop's snap_field count.</summary>
    public static void OnDefuseCompleted(double fuseSecLeft, bool viaChannel)
    {
        try
        {
            if (viaChannel && fuseSecLeft <= LAST_BREATH_BRINK_SEC) ChaosLessons.Tick("last_breath");
            _loopDefuses++;
            ChaosLessons.RaiseTo("snap_field", _loopDefuses);
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.OnDefuseCompleted: {E}", ex.Message); }
    }

    /// <summary>A detonation (or a touched Tease) landed: this loop is no longer clean.</summary>
    public static void OnDetonation() => _loopDirty = true;

    /// <summary>A loop (wave) finished: judge silk_touch, reset the per-loop flag.</summary>
    public static void OnLoopCompleted()
    {
        try
        {
            _loopDefuses = 0;
            if (!_loopDirty) ChaosLessons.Tick("silk_touch");
            _loopDirty = false;
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.OnLoopCompleted: {E}", ex.Message); }
    }

    /// <summary>The descent ended. <paramref name="ranFullCourse"/> = the clock ran out (a quit
    /// mid-fall doesn't teach end-of-run lessons or count its part-loop).</summary>
    public static void OnRunCompleted(int shieldsLeft, ChaosDifficulty difficulty, bool ranFullCourse)
    {
        try
        {
            if (!ranFullCourse) return;
            OnLoopCompleted();   // the final loop ends at the buzzer, not a wave transition
            if (shieldsLeft > 0) ChaosLessons.Tick("popup_notification");
            // extreme_tier asks for Relentless (Hard); an Inescapable (Extreme) clear counts too.
            if (difficulty >= ChaosDifficulty.Hard) ChaosLessons.Tick("extreme_tier");
        }
        catch (Exception ex) { Log.Debug("ChaosRunLessons.OnRunCompleted: {E}", ex.Message); }
    }
}
