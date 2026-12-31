using System;
using System.Collections.Generic;
using System.IO;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Preview bug 40 follow-up (owner 2026-12-13, "Fail safe after 15 s"): a UI thread that stays silent for
/// 15 s during a Lockdown can no longer trap the player, because nothing inside the frozen app can end it (the exit
/// phrase box lives on that thread). The UI-hang watchdog's verdict drives it; it only ever ends things.</summary>
public class LockdownFailSafeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ccp-failsafe-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = new();
    private readonly List<Action> _posted = new();
    private bool _lockdown = true;
    private long _beat = 1000;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    /// <summary>Every seam recorded: the teardown, the posted recovery and the kill run inline, the 5 s wait is skipped.</summary>
    private LockdownFailSafe Safe(Action? duringWait = null) => new()
    {
        LockdownRunning = () => _lockdown,
        Exiting = () => false,
        Teardown = () => _log.Add("teardown"),
        PostRecovery = a => { _log.Add("posted"); _posted.Add(a); },
        EndLockdown = () => _log.Add("end lockdown"),
        StopEverything = () => _log.Add("stop everything"),
        RunOffThread = work => work(),
        Sleep = ms => { _log.Add("wait " + ms); duringWait?.Invoke(); },
        Kill = m => _log.Add("kill: " + m),
    };

    [Fact]
    public void Fifteen_seconds_of_silence_in_a_Lockdown_stops_everything_and_then_ends_the_process()
    {
        var safe = Safe();
        Assert.True(safe.OnHung(15_000, started: true, () => _beat));
        Assert.Equal(new[] { "teardown", "posted", "wait 5000", "kill: " + LockdownFailSafe.KillMessage }, _log);
        Assert.True(safe.Fired);
    }

    [Theory]
    [InlineData(14_999, true, true)]    // not yet 15 s
    [InlineData(15_000, false, true)]   // still starting up: the 120 s startup budget, and no Lockdown can run yet
    [InlineData(15_000, true, false)]   // no Lockdown: the hang report only, as before
    public void Nothing_happens_short_of_fifteen_seconds_in_a_running_Lockdown(long silence, bool started, bool lockdown)
    {
        _lockdown = lockdown;
        var safe = Safe();
        Assert.False(safe.OnHung(silence, started, () => _beat));
        Assert.Empty(_log);
        Assert.False(safe.Fired);
    }

    [Fact]
    public void A_thread_that_answers_inside_the_five_seconds_is_not_ended_and_its_Lockdown_ends_there()
    {
        var safe = Safe(duringWait: () => { _beat += 2000; });
        Assert.True(safe.OnHung(16_000, started: true, () => _beat));
        Assert.DoesNotContain(_log, l => l.StartsWith("kill"));
        // The thread is back: the posted recovery ends the Lockdown the ordinary way, then stops every surface.
        var recover = Assert.Single(_posted);
        recover();
        Assert.Equal(new[] { "teardown", "posted", "wait 5000", "end lockdown", "stop everything" }, _log);
    }

    [Fact]
    public void A_recovery_that_runs_inside_the_five_seconds_also_spares_the_process()
    {
        var safe = Safe(duringWait: () => _posted[0]());
        Assert.True(safe.OnHung(15_000, started: true, () => _beat));
        Assert.DoesNotContain(_log, l => l.StartsWith("kill"));
    }

    [Fact]
    public void It_fires_once_per_hang_and_again_only_after_the_thread_answered()
    {
        var safe = Safe();
        Assert.True(safe.OnHung(15_000, true, () => _beat));
        Assert.False(safe.OnHung(30_000, true, () => _beat));
        Assert.Single(_log, "teardown");
        safe.OnHealthy();
        Assert.True(safe.OnHung(15_000, true, () => _beat));
        Assert.Equal(2, _log.FindAll(l => l == "teardown").Count);
    }

    [Fact]
    public void The_watchdog_waits_for_the_full_fifteen_seconds_only_in_a_running_Lockdown()
    {
        var safe = Safe();
        Assert.True(safe.WantsFullSilence(13_000, started: true));
        Assert.False(safe.WantsFullSilence(15_000, started: true));
        Assert.False(safe.WantsFullSilence(13_000, started: false));
        _lockdown = false;
        Assert.False(safe.WantsFullSilence(13_000, started: true));
    }

    [Fact]
    public void The_hang_watchdog_verdict_drives_it_and_a_healthy_verdict_rearms_the_episode()
    {
        var safe = Safe();
        var dog = new UiHangWatchdog(_dir) { CaptureStacks = _ => "(stub stack)", FailSafe = safe };
        dog.Observe(12_000, started: true);   // a hang, but short of 15 s: the report only
        Assert.Empty(_log);
        dog.Observe(15_000, started: true);   // same episode, now 15 s: the fail-safe goes
        Assert.Contains("teardown", _log);
        Assert.Single(Directory.GetFiles(_dir, "hang_*.txt"));   // still one report for the episode
        dog.Observe(100, started: true);
        Assert.False(safe.Fired);
    }

    [Fact]
    public void The_shipped_recovery_ends_a_real_Lockdown_and_gives_the_panic_key_back()
    {
        var s = CoreSettings.Current;
        var old = (LockdownService.Current, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.PanicKeyEnabled, s.StrictLockEnabled);
        (s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.PanicKeyEnabled, s.StrictLockEnabled) = (true, true, true, false);
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            ld.Activate(TimeSpan.FromMinutes(30));
            Assert.False(s.PanicKeyEnabled);
            var safe = new LockdownFailSafe
            {
                Exiting = () => false,
                Teardown = () => { },
                PostRecovery = a => a(),
                StopEverything = () => { },
                RunOffThread = work => work(),
                Sleep = _ => { },
                Kill = _ => { },
            };
            Assert.True(safe.OnHung(15_000, started: true, () => 0));
            Assert.False(ld.IsActive);
            Assert.True(s.PanicKeyEnabled);
            Assert.False(s.StrictLockEnabled);
        }
        finally
        {
            ld.Deactivate();
            ld.Dispose();
            (LockdownService.Current, s.LockdownForceStrictLock, s.LockdownDisablePanicKey, s.PanicKeyEnabled, s.StrictLockEnabled) = old;
        }
    }
}
