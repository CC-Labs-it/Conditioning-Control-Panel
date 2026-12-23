using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Haptics.Core;
using ConditioningControlPanel.Services.Video.Browser;
using Xunit;
using FakeClock = CCP.Core.Tests.PopQuizSchedulerTests.FakeClock;

namespace CCP.Core.Tests;

// MandatoryVideoScheduler against WPF VideoService: ScheduleNext rate, 1.3 s pre-roll, Cleanup
// re-arms / ForceCleanup does not, watch credit, strict keys, and the CoreEngine start/stop.
[Collection(SessionStatics.Name)]
public sealed class MandatoryVideoSchedulerTests
{
    [Fact]
    public async System.Threading.Tasks.Task A_cold_library_pick_returns_before_the_walk_then_resumes_once()
    {
        var buffer = new VideoLibraryBuffer();
        var entered = new System.Threading.Tasks.TaskCompletionSource(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new System.Threading.Tasks.TaskCompletionSource(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new System.Threading.ManualResetEventSlim();
        buffer.Warm(() =>
        {
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            return new VideoLibraryBuffer.Snapshot(1, new[] { "local.mp4" });
        });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(buffer.WaitIfCold(() => resumed.SetResult()));
            Assert.Null(buffer.Take());
            Assert.False(resumed.Task.IsCompleted);
        }
        finally { release.Set(); }
        await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("local.mp4", Assert.Single(buffer.Take()!.Clips));
        buffer.Clear();
        Assert.Null(buffer.Take());
    }

    [Fact]
    public void RefreshCannotReplayACancelledPickOrCancelSomebodyElsesPick()
    {
        var saved = CoreDispatch.PostProvider;
        var posted = new Queue<Action>();
        var buffer = new VideoLibraryBuffer();
        using var release = new System.Threading.ManualResetEventSlim();
        try
        {
            CoreDispatch.PostProvider = posted.Enqueue;
            buffer.Warm(() =>
            {
                release.Wait(TimeSpan.FromSeconds(10));
                return new VideoLibraryBuffer.Snapshot(0, Array.Empty<string>());
            });
            var resumed = false;
            Assert.True(buffer.WaitIfCold(() => resumed = true, 12));
            buffer.Clear();
            buffer.CancelPending(13);
            Assert.True(buffer.HasPending);
            buffer.CancelPending();
            posted.Dequeue()();
            Assert.False(resumed);
            Assert.False(buffer.HasPending);
        }
        finally
        {
            CoreDispatch.PostProvider = saved;
            release.Set();
        }
    }

    private sealed class Host : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public readonly List<(string Path, bool Strict)> Shown = new();
        public bool Floating;
        public bool Lockdown;
        public bool IsFloating(bool strict) => Floating && !strict && !Lockdown;
        public Func<string, bool>? Route;
        public bool FloatingBrowserRoute(string path) => Route?.Invoke(path) ?? BrowserVideoGate.ShouldUseBrowser(path);
        public int FloatingTriggers;
        public bool TryFloatingTrigger(bool userInitiated) { FloatingTriggers++; return userInitiated; }
        public bool BubbleCountActive { get; set; }
        public int Closes, Freezes;
        public bool ThrowOnFreeze;
        public readonly List<bool> FreezeEnds = new();
        public void Freeze() { Freezes++; if (ThrowOnFreeze) throw new InvalidOperationException("Freeze probe"); }
        public void FinishFreeze(bool cancelled) { FreezeEnds.Add(cancelled); if (ThrowOnFreeze) throw new InvalidOperationException("Reset probe"); }
        public double Watched;
        public double DurationSeconds;
        public bool ThrowOnClose;
        public readonly List<bool> FlashesAtShow = new();
        public Action<string>? OnShow;
        public Action? PendingStart;
        public bool DeferStart;
        public void Show(string path, bool strict, Action started) { Show(path, strict); if (DeferStart) PendingStart = started; else started(); }
        public void Show(string path, bool strict)
        {
            FlashesAtShow.Add(CoreFlash.IsRunning);
            Shown.Add((path, strict));
            OnShow?.Invoke(path);
        }
        public double GetPrimaryDurationSeconds() => DurationSeconds;
        public double CloseAll() { Closes++; DurationSeconds = 0; if (ThrowOnClose) throw new InvalidOperationException(); return Watched; }
        public readonly List<AttentionVerdict> Messages = new();
        public Action? Then;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) { Messages.Add(verdict); Then = then; }
    }

    [Fact]
    public void CompletionAndForcedCleanupNotifyDifferentListeners() => With(20, false, () =>
    {
        var video = new MandatoryVideoScheduler(new Host(), new FakeClock(), () => Clips);
        int finished = 0, cancelled = 0;
        video.VideoFinished += _ => finished++;
        video.VideoCancelled += () => cancelled++;
        Assert.True(video.Trigger());
        video.End();
        Assert.Equal(1, finished);
        Assert.Equal(0, cancelled);
        Assert.True(video.Trigger());
        video.ForceCleanup();
        Assert.Equal(1, finished);
        Assert.Equal(1, cancelled);
    });

    [Fact]
    public void FailedStartCompletesWithItsOwnPath() => With(20, false, () =>
    {
        const string first = "/v/first.mp4", second = "/v/second.mp4";
        var clock = new FakeClock();
        var host = new Host();
        var video = new MandatoryVideoScheduler(host, clock, () => Clips);
        var finished = new List<string>();
        video.VideoFinished += finished.Add;
        try
        {
            Assert.True(video.Trigger(path: first));
            clock.Advance(MandatoryVideoScheduler.FreezeLead + MandatoryVideoScheduler.PreRoll);
            Assert.Equal(first, video.LastVideoPath);
            video.End();

            host.OnShow = _ => throw new InvalidOperationException("Playback setup failed");
            Assert.True(video.Trigger(path: second));
            clock.Advance(MandatoryVideoScheduler.FreezeLead + MandatoryVideoScheduler.PreRoll);
            Assert.False(video.IsPlaying);
            Assert.Equal(first, video.LastVideoPath);
            Assert.Equal(new[] { first, second }, finished);
        }
        finally { video.Stop(); }
    });

    [Fact]
    public void BrowserEligibleFloatingCompletionUsesTheExistingOrdinaryTitle()
    {
        var priorSettings = CoreSettings.ServiceProvider;
        var priorGate = BrowserVideoGate.EngineAccepts;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        BrowserVideoGate.EngineAccepts = (_, _) => true;
        settings.Current.BrowserVideoEngineEnabled = true;
        settings.Current.AudioOutputDeviceId = "";
        try
        {
            With(20, false, () =>
            {
                var clock = new FakeClock();
                var host = new Host { Floating = true };
                using var video = new MandatoryVideoScheduler(host, clock, () => Clips);
                var completionPaths = new List<string>();
                video.VideoFinished += completionPaths.Add;

                PlayToEnd("/v/floating.mp4");
                Assert.Empty(completionPaths);

                PlayToEnd("/v/native.mkv");
                PlayToEnd("/v/another-floating.mp4");
                Assert.Equal(new[] { "/v/native.mkv", "/v/native.mkv" }, completionPaths);

                host.Floating = false;
                PlayToEnd("/v/fullscreen.mp4");
                Assert.Equal("/v/fullscreen.mp4", completionPaths[^1]);

                void PlayToEnd(string path)
                {
                    Assert.True(video.Trigger(path: path));
                    clock.Advance(MandatoryVideoScheduler.FreezeLead + MandatoryVideoScheduler.PreRoll);
                    Assert.Equal(path, video.LastVideoPath);
                    video.End();
                }
            });
        }
        finally
        {
            CoreSettings.ServiceProvider = priorSettings;
            BrowserVideoGate.EngineAccepts = priorGate;
        }
    }

    [Fact]
    public void FailedCheckRaisesFinishedOnlyAfterMercyNotOnRetry() => With(20, false, () =>
    {
        var s = CoreSettings.Current;
        var old = (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails);
        var prior = CoreProgression.TrackAttentionCheckProvider;
        CoreProgression.TrackAttentionCheckProvider = _ => { };
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        int finished = 0;
        v.VideoFinished += _ => finished++;
        try
        {
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = (true, true, true, 2);
            Assert.True(v.Trigger()); clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn(); v.Ended();
            Assert.Equal(new[] { AttentionVerdict.Fail }, host.Messages);
            Assert.Equal(0, finished);   // WPF ShowMessage closes the clip without Cleanup's VideoEnded
            host.Then!(); clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.True(v.IsPlaying);
            Assert.Equal(0, finished);
            v.NoteSpawn(); v.Ended();
            Assert.Equal(AttentionVerdict.Mercy, host.Messages[^1]);
            Assert.Equal(0, finished);   // not while the mercy message is up
            host.Then!();
            Assert.Equal(1, finished);
        }
        finally
        {
            v.Stop();
            CoreProgression.TrackAttentionCheckProvider = prior;
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = old;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VideoAnnouncementPrecedesEveryClipAndStopCancelsThePendingClip(bool freeze) => With(20, false, () =>
    {
        var saved = CoreSubliminal.BambiFreezeProvider;
        var attention = CoreSettings.Current.AttentionChecksEnabled;
        CoreSubliminal.BambiFreezeProvider = freeze ? () => { } : null;
        CoreSettings.Current.AttentionChecksEnabled = false;
        var clock = new FakeClock(); var host = new Host();
        var video = new MandatoryVideoScheduler(host, clock, () => Clips);
        var announced = 0;
        video.VideoAboutToStart += () => announced++;
        try
        {
            Assert.True(video.Trigger());
            Assert.Equal(freeze ? 0 : 1, announced);
            if (freeze) clock.Advance(MandatoryVideoScheduler.FreezeLead);
            Assert.Equal(1, announced);
            clock.Advance(MandatoryVideoScheduler.PreRoll - TimeSpan.FromMilliseconds(1));
            Assert.Empty(host.Shown);
            clock.Advance(TimeSpan.FromMilliseconds(1));
            Assert.Single(host.Shown);
            video.End();
            Assert.True(video.Trigger());
            if (freeze) clock.Advance(MandatoryVideoScheduler.FreezeLead);
            Assert.Equal(2, announced);
            video.ForceCleanup();
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Single(host.Shown);
        }
        finally { video.ForceCleanup(); CoreSubliminal.BambiFreezeProvider = saved; CoreSettings.Current.AttentionChecksEnabled = attention; }
    });

    [Fact]
    public void StopDuringAnnouncementCannotRearmFrozenPreroll() => With(20, false, () =>
    {
        var saved = CoreSubliminal.BambiFreezeProvider;
        var attention = CoreSettings.Current.AttentionChecksEnabled;
        CoreSubliminal.BambiFreezeProvider = () => { };
        CoreSettings.Current.AttentionChecksEnabled = false;
        var clock = new FakeClock(); var host = new Host();
        var video = new MandatoryVideoScheduler(host, clock, () => Clips);
        video.VideoAboutToStart += video.ForceCleanup;
        try
        {
            Assert.True(video.Trigger());
            clock.Advance(MandatoryVideoScheduler.FreezeLead + MandatoryVideoScheduler.PreRoll);
            Assert.False(video.IsPlaying);
            Assert.Empty(host.Shown);
        }
        finally { video.ForceCleanup(); CoreSubliminal.BambiFreezeProvider = saved; CoreSettings.Current.AttentionChecksEnabled = attention; }
    });

    [Theory]
    [InlineData(true, false, false, 1)]
    [InlineData(false, false, false, 0)]
    [InlineData(true, true, false, 0)]
    [InlineData(true, false, true, 0)]
    public void Playing_trigger_only_reaches_floating_host(bool floating, bool strict, bool lockdown, int calls)
        => With(20, strict, () =>
    {
        var host = new Host { Floating = floating, Lockdown = lockdown };
        var video = new MandatoryVideoScheduler(host, new FakeClock(), () => Clips);
        try
        {
            Assert.True(video.Trigger());
            Assert.Equal(calls == 1, video.Trigger(userInitiated: true));
            Assert.Equal(calls, host.FloatingTriggers);
        }
        finally { video.ForceCleanup(); }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void Lockdown_only_strictness_expires_before_or_during_a_retry_message(bool duringMessage, bool replay, bool ownStrict)
        => With(60, ownStrict, () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.LockdownForceStrictLock);
        var previous = LockdownService.Current;
        using var hold = new LockdownService { RecoveryWriter = (_, _) => true };
        var clock = new FakeClock(); var host = new Host();
        using var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        try
        {
            LockdownService.Current = hold;
            (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.LockdownForceStrictLock) = (true, false, replay, true);
            hold.Activate(TimeSpan.FromMinutes(10));
            v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.True(Assert.Single(host.Shown).Strict);
            if (!duringMessage) hold.Deactivate();
            v.NoteSpawn(); v.Ended();
            if (duringMessage) { hold.Deactivate(); host.Then!(); }
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(ownStrict || replay ? 2 : 1, host.Shown.Count);
            if (ownStrict || replay) Assert.Equal(ownStrict, host.Shown[1].Strict);
            else Assert.False(v.IsPlaying);
        }
        finally
        {
            hold.Deactivate();
            LockdownService.Current = previous;
            (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.LockdownForceStrictLock) = saved;
        }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void Video_freeze_has_800ms_head_start_and_reset_on_cleanup(bool attention, bool forced, bool throwing)
    {
        var surface = CoreSubliminal.BambiFreezeProvider;
        var wasAttention = CoreSettings.Current.AttentionChecksEnabled;
        var clock = new FakeClock();
        var host = new Host { ThrowOnFreeze = throwing };
        var video = new MandatoryVideoScheduler(host, clock, () => Clips);
        CoreSubliminal.BambiFreezeProvider = () => { };   // a head with a Freeze surface
        CoreSettings.Current.AttentionChecksEnabled = attention;
        try
        {
            Assert.True(video.Trigger());
            Assert.Equal(attention ? 0 : 1, host.Freezes);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(attention ? 1 : 0, host.Shown.Count);
            clock.Advance(MandatoryVideoScheduler.FreezeLead);
            Assert.Single(host.Shown);
            if (forced) video.ForceCleanup(); else video.End();
            video.End();
            // The Freeze ends once: its Reset after a natural end, a cancel after a forced one.
            Assert.Equal(attention ? Array.Empty<bool>() : new[] { forced }, host.FreezeEnds);
        }
        finally
        {
            video.ForceCleanup();
            CoreSettings.Current.AttentionChecksEnabled = wasAttention;
            CoreSubliminal.BambiFreezeProvider = surface;
        }
    }

    /// <summary>c9 #2, WPF ContinueTriggerVideo (VideoService.cs:2553-2555) and PlaySpecificVideo (:2663): only
    /// attention checks that will really apply skip the Freeze, so a clip that floats (no checks) still gets it.</summary>
    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public void A_floating_clip_gets_its_freeze_with_attention_checks_on(bool startup, int freezes) => With(20, false, () =>
    {
        var s = CoreSettings.Current;
        var saved = (CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled, s.StartupVideoPath);
        CoreSubliminal.BambiFreezeProvider = () => { };
        s.AttentionChecksEnabled = true;
        s.StartupVideoPath = "/v/startup.mp4";
        var host = new Host { Floating = true, Route = _ => false };
        var video = new MandatoryVideoScheduler(host, new FakeClock(), () => Clips);
        try
        {
            Assert.True(startup ? video.TriggerStartup() : video.Trigger());
            Assert.Equal(freezes, host.Freezes);
            video.ForceCleanup();
            // Full screen with checks on: no Freeze, as before.
            host.Floating = false;
            Assert.True(startup ? video.TriggerStartup() : video.Trigger());
            Assert.Equal(freezes, host.Freezes);
        }
        finally { video.ForceCleanup(); (CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled, s.StartupVideoPath) = saved; }
    });

    /// <summary>c9 #3, WPF TryStartFloatingRun (VideoService.FloatingInstances.cs:176-219, called at :3137 before the
    /// pre-roll): a browser-route floating run opens at once; the LibVLC route keeps the ordinary 1.3 s pre-roll.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_browser_route_floating_run_skips_the_preroll(bool browser) => With(20, false, () =>
    {
        var s = CoreSettings.Current;
        var saved = (CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled);
        CoreSubliminal.BambiFreezeProvider = null;
        s.AttentionChecksEnabled = false;
        var clock = new FakeClock();
        var host = new Host { Floating = true, Route = _ => browser };
        var video = new MandatoryVideoScheduler(host, clock, () => Clips);
        var announced = 0;
        video.VideoAboutToStart += () => announced++;
        try
        {
            Assert.True(video.Trigger());
            Assert.Equal(1, announced);
            clock.Advance(TimeSpan.Zero);
            Assert.Equal(browser ? 1 : 0, host.Shown.Count);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Single(host.Shown);
            video.End();
            // Full screen always waits the pre-roll, whatever the route.
            host.Floating = false;
            Assert.True(video.Trigger());
            clock.Advance(TimeSpan.Zero);
            Assert.Single(host.Shown);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(2, host.Shown.Count);
        }
        finally { video.ForceCleanup(); (CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled) = saved; }
    });

    /// <summary>c9 #4, WPF PlayVideo prologue (VideoService.cs:3167): the attention clock starts at the pre-roll,
    /// not at the first frame; after a Freeze it starts when the pre-roll does (:2587-2630).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_attention_clock_starts_with_the_preroll(bool freeze) => With(20, false, () =>
    {
        var s = CoreSettings.Current;
        var saved = (CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled);
        CoreSubliminal.BambiFreezeProvider = freeze ? () => { } : null;
        s.AttentionChecksEnabled = false;
        var clock = new FakeClock(); var host = new Host();
        var video = new MandatoryVideoScheduler(host, clock, () => Clips);
        try
        {
            Assert.Equal(0, video.SecondsSincePreRoll);
            Assert.True(video.Trigger());
            if (freeze) { Assert.Equal(0, video.SecondsSincePreRoll); clock.Advance(MandatoryVideoScheduler.FreezeLead); }
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Single(host.Shown);
            Assert.Equal(MandatoryVideoScheduler.PreRoll.TotalSeconds, video.SecondsSincePreRoll, 3);
            video.End();
            Assert.Equal(0, video.SecondsSincePreRoll);
        }
        finally { video.ForceCleanup(); (CoreSubliminal.BambiFreezeProvider, s.AttentionChecksEnabled) = saved; }
    });

    private static void With(int perHour, bool strict, Action body)
    {
        var s = CoreSettings.Current;
        var (e, p, st, f) = (s.MandatoryVideosEnabled, s.VideosPerHour, s.StrictLockEnabled, s.FlashEnabled);
        (s.MandatoryVideosEnabled, s.VideosPerHour, s.StrictLockEnabled, s.FlashEnabled) = (true, perHour, strict, false);
        try { body(); }
        finally { (s.MandatoryVideosEnabled, s.VideosPerHour, s.StrictLockEnabled, s.FlashEnabled) = (e, p, st, f); }
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    public void Trigger_preserves_flashes_only_for_a_floating_video(bool floating, bool strict, bool stays)
        => With(20, strict, () =>
    {
        var s = CoreSettings.Current;
        s.FlashEnabled = true;
        var clock = new FakeClock(); var host = new Host { Floating = floating };
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        CoreFlash.Start();
        try
        {
            Assert.True(CoreFlash.IsRunning);
            Assert.True(v.Trigger()); // Test and scheduler share this prologue.
            Assert.Equal(stays, CoreFlash.IsRunning);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(stays, CoreFlash.IsRunning);
        }
        finally { v.ForceCleanup(); CoreFlash.Stop(); }
    });

    [Theory]
    [InlineData(true, false, 0)]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 1)]
    public void Bubbles_follow_presentation_at_show(bool floating, bool strict, int expected) => With(20, strict, () =>
    {
        var pause = CoreBubbles.PauseAction;
        var freeze = CoreSubliminal.BambiFreezeProvider;
        var pauses = 0;
        CoreBubbles.PauseAction = () => pauses++;
        CoreSubliminal.BambiFreezeProvider = null;
        var clock = new FakeClock();
        var video = new MandatoryVideoScheduler(new Host { Floating = floating }, clock, () => Clips);
        try
        {
            Assert.True(video.Trigger());
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(expected, pauses);
        }
        finally
        {
            video.ForceCleanup();
            CoreBubbles.PauseAction = pause;
            CoreSubliminal.BambiFreezeProvider = freeze;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Full_screen_decided_during_pre_roll_stops_flashes_before_show(bool lockStarts)
        => With(20, false, () =>
    {
        CoreSettings.Current.FlashEnabled = true;
        var clock = new FakeClock(); var host = new Host { Floating = true };
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        CoreFlash.Start();
        try
        {
            Assert.True(v.Trigger());
            Assert.True(CoreFlash.IsRunning);
            clock.Advance(MandatoryVideoScheduler.PreRoll / 2);
            if (lockStarts) host.Lockdown = true;
            else host.Floating = false;
            Assert.True(CoreFlash.IsRunning);
            clock.Advance(MandatoryVideoScheduler.PreRoll / 2);
            Assert.Single(host.Shown);
            Assert.False(Assert.Single(host.FlashesAtShow));
            Assert.False(CoreFlash.IsRunning);
        }
        finally { v.ForceCleanup(); CoreFlash.Stop(); }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    public void Replay_switch_keeps_failure_credit_and_strict_replay(bool strict, bool lockdown, bool replay) => With(6, strict, () =>
    {
        var s = CoreSettings.Current;
        var old = (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled);
        var checks = new List<bool>();
        var prior = CoreProgression.TrackAttentionCheckProvider;
        CoreProgression.TrackAttentionCheckProvider = checks.Add;
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        var priorLockdown = LockdownService.Current;
        var activeLockdown = new LockdownService();
        try
        {
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled) = (true, false, false);
            LockdownService.Current = lockdown ? activeLockdown : null;
            if (lockdown) activeLockdown.Activate(TimeSpan.FromMinutes(10));
            Assert.True(v.Trigger(strictOverride: strict)); clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(strict, v.IsStrict);
            v.NoteSpawn(); v.Ended();
            Assert.Equal(new[] { false }, checks);
            Assert.Equal(replay ? 1 : 0, host.Messages.Count);
            if (replay) host.Then!();
            Assert.Equal(replay, v.IsPlaying);
        }
        finally
        {
            v.Stop(); activeLockdown.Dispose(); LockdownService.Current = priorLockdown;
            CoreProgression.TrackAttentionCheckProvider = prior;
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled) = old;
        }
    });

    private static readonly string[] Clips = { "/v/a.mp4", "/v/b.mkv" };

    [Theory]
    [InlineData("end")]
    [InlineData("ended")]
    [InlineData("force")]
    [InlineData("stop")]
    [InlineData("retry")]
    public void VideoEnded_fires_once_after_the_clip_closes(string ending) => With(6, false, () =>
    {
        var attention = CoreSettings.Current.AttentionChecksEnabled;
        CoreSettings.Current.AttentionChecksEnabled = true;
        try
        {
            var host = new Host();
            var video = new MandatoryVideoScheduler(host, new FakeClock(), () => Clips);
            int ended = 0;
            video.VideoEnded += () =>
            {
                Assert.False(video.IsPlaying);
                Assert.Equal(1, host.Closes);
                ended++;
            };
            Assert.True(video.Trigger());
            if (ending == "retry") video.NoteSpawn();
            if (ending == "end") video.End();
            else if (ending is "ended" or "retry") video.Ended(); // natural end or an attention retry
            else if (ending == "force") video.ForceCleanup();
            else video.Stop();
            video.End(); video.ForceCleanup(); // idle cleanup must not notify twice
            Assert.Equal(1, ended);
        }
        finally { CoreSettings.Current.AttentionChecksEnabled = attention; }
    });

    [Fact]
    public void Idle_panic_contains_a_host_close_failure()
    {
        var host = new Host { ThrowOnClose = true };
        var v = new MandatoryVideoScheduler(host, new FakeClock(), () => Clips);
        Assert.Null(Record.Exception(v.ForceCleanup));
        Assert.Equal(1, host.Closes);
    }

    [Fact]
    public void Panic_after_natural_end_still_drops_the_hosts_fading_curtain() => With(6, false, () =>
    {
        var host = new Host();
        var v = new MandatoryVideoScheduler(host, new FakeClock(), () => Clips);
        Assert.True(v.Trigger());
        v.Ended();
        Assert.False(v.IsPlaying);
        var closed = host.Closes;
        v.ForceCleanup();
        Assert.Equal(closed + 1, host.Closes);
    });

    [Fact]
    public void Video_waits_for_the_whole_bubble_round_and_keeps_the_first_request() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { BubbleCountActive = true };
        var picks = 0;
        var v = new MandatoryVideoScheduler(host, clock, () => { picks++; return Clips; });
        try
        {
            Assert.True(v.Trigger(true, "/earned.mp4"));
            Assert.True(v.Trigger(false, "/duplicate.mp4"));
            clock.Advance(TimeSpan.FromMinutes(6)); // a long clip/strict retry still owns the screen
            Assert.False(v.IsPlaying);
            Assert.Empty(host.Shown);
            Assert.Equal(0, picks);
            host.BubbleCountActive = false;
            clock.Advance(BubbleCountScheduler.QueuePoll);
            Assert.True(v.IsPlaying);
            Assert.Empty(host.Shown);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            var shown = Assert.Single(host.Shown);
            Assert.Equal("/earned.mp4", shown.Path);
            Assert.True(shown.Strict);
        }
        finally { v.Stop(); }
    });

    [Fact]
    public void Duplicate_during_bubble_handoff_keeps_the_pending_clip_and_strictness() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { BubbleCountActive = true };
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        try
        {
            Assert.True(v.Trigger(true, "/first.mp4"));
            clock.Advance(TimeSpan.FromMilliseconds(500));
            host.BubbleCountActive = false;
            Assert.True(v.Trigger(false, "/duplicate.mp4")); // before the pending poll runs
            Assert.False(v.IsPlaying);
            clock.Advance(TimeSpan.FromMilliseconds(500));
            Assert.True(v.IsPlaying);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            var shown = Assert.Single(host.Shown);
            Assert.Equal("/first.mp4", shown.Path);
            Assert.True(shown.Strict);
        }
        finally { v.Stop(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deferred_library_failure_is_contained_and_only_scheduled_playback_rearms(bool scheduled) => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { BubbleCountActive = true };
        var picks = 0;
        var v = new MandatoryVideoScheduler(host, clock, () =>
        {
            if (++picks == 1) throw new System.IO.IOException("library unavailable");
            return Clips;
        });
        try
        {
            if (scheduled) { v.Start(); clock.Advance(TimeSpan.FromSeconds(722)); }
            else Assert.True(v.Trigger());
            host.BubbleCountActive = false;
            Assert.Null(Record.Exception(() => clock.Advance(BubbleCountScheduler.QueuePoll)));
            Assert.Equal(1, picks);
            Assert.False(v.IsPlaying);
            clock.Advance(TimeSpan.FromSeconds(724)); // next 480..720 s interval plus pre-roll
            if (scheduled)
            {
                Assert.Equal(2, picks);
                Assert.Single(host.Shown);
            }
            else
            {
                Assert.Equal(1, picks);
                Assert.Empty(host.Shown);
                Assert.True(v.Trigger()); // latch released: an explicit retry can still play
                clock.Advance(MandatoryVideoScheduler.PreRoll);
                Assert.Single(host.Shown);
            }
        }
        finally { v.Stop(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Waiting_video_is_cancelled_by_panic_or_stop(bool stop) => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { BubbleCountActive = true };
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        Assert.True(v.Trigger());
        if (stop) v.Stop(); else v.ForceCleanup();
        host.BubbleCountActive = false;
        clock.Advance(TimeSpan.FromHours(1));
        Assert.False(v.IsPlaying);
        Assert.Empty(host.Shown);
    });

    [Fact]
    public void Scheduled_video_waiting_for_bubbles_drops_if_the_card_is_switched_off() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { BubbleCountActive = true };
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        try
        {
            v.Start();
            clock.Advance(TimeSpan.FromSeconds(722));
            CoreSettings.Current.MandatoryVideosEnabled = false;
            host.BubbleCountActive = false;
            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.False(v.IsPlaying);
            Assert.Empty(host.Shown);
        }
        finally { v.Stop(); }
    });

    [Fact]
    public void ChaosSegmentIsBoundToItsTokenAndLeavesFifteenSeconds() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        int token = v.ClaimChaosVideoToken();
        v.ArmRandomSegment(token, 15);
        Assert.True(v.Trigger(userEarned: true, chaosToken: token));
        Assert.Equal(15, v.RandomSegmentSeconds);
        var random = new Random(41);
        for (int i = 0; i < 100; i++)
            Assert.InRange(ConditioningControlPanel.Services.Video.VideoLengthCapRules.StartOffsetMs(v.RandomSegmentSeconds, 120000, random), 0, 105000);
        v.CancelChaosVideo(token);
        Assert.True(v.Trigger(path: Clips[0]));
        Assert.Equal(0, v.RandomSegmentSeconds);
        v.ForceCleanup();
        host.BubbleCountActive = true; int notices = 0; var empty = new MandatoryVideoScheduler(host, clock, () => Array.Empty<string>()); empty.NoVideos += () => notices++;
        int nextToken = empty.ClaimChaosVideoToken(); Assert.True(empty.Trigger(userEarned: true, silentIfEmpty: true, chaosToken: nextToken));
        host.BubbleCountActive = false; clock.Advance(BubbleCountScheduler.QueuePoll); Assert.Equal(0, notices); empty.ForceCleanup();
    });
    [Theory]
    [InlineData("preroll")] [InlineData("cascade")] [InlineData("cascade-preroll")] [InlineData("bubble")] [InlineData("lock")]
    public void CancelledChaosRequestCannotPlayAfterADefer(string stage) => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { BubbleCountActive = stage == "bubble" };
        bool rain = stage is "cascade" or "cascade-preroll";
        Action? held = null;
        var v = new MandatoryVideoScheduler(host, clock, () => Clips)
        {
            CascadeIsRaining = () => rain,
            DeferTrigger = action => { if (stage != "lock") return false; held = action; return true; }
        };
        int token = v.ClaimChaosVideoToken();
        Assert.True(v.Trigger(userEarned: true, chaosToken: token));
        if (stage == "cascade-preroll")
        {
            rain = false; clock.Advance(TimeSpan.FromMilliseconds(250));
            Assert.True(v.IsPlaying);
        }
        v.CancelChaosVideo(token);
        rain = false; host.BubbleCountActive = false;
        v.DeferTrigger = null;
        held?.Invoke();
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(v.IsPlaying);
        Assert.Empty(host.Shown);
        v.ForceCleanup();
    });
    [Theory]
    [InlineData("cascade")] [InlineData("bubble")]
    public void CancelledChaosReleasesTheDeferredSlot(string stage) => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { BubbleCountActive = stage == "bubble" };
        bool rain = stage == "cascade";
        var v = new MandatoryVideoScheduler(host, clock, () => Clips) { CascadeIsRaining = () => rain };
        int token = v.ClaimChaosVideoToken();
        Assert.True(v.Trigger(userEarned: true, chaosToken: token));
        v.CancelChaosVideo(token);
        rain = false; host.BubbleCountActive = false;
        Assert.True(v.Trigger(path: Clips[1]));
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.Equal(Clips[1], Assert.Single(host.Shown).Path);
        v.ForceCleanup();
    });
    [Fact]
    public void CancellingOwnedTapeStopsItOnlyOnce() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        int token = v.ClaimChaosVideoToken();
        Assert.True(v.Trigger(userEarned: true, chaosToken: token));
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.Single(host.Shown);
        v.CancelChaosVideo(token);
        Assert.False(v.IsPlaying);
        Assert.Equal(1, host.Closes);
        Assert.True(v.Trigger(path: Clips[1]));
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        v.CancelChaosVideo(token);
        Assert.True(v.IsPlaying);
        Assert.Equal(1, host.Closes);
        v.ForceCleanup();
    });
    [Fact]
    public void CancellingChaosDoesNotCloseAnUnrelatedVideo() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); Action? held = null;
        var v = new MandatoryVideoScheduler(host, clock, () => Clips)
        { DeferTrigger = action => { held = action; return true; } };
        int token = v.ClaimChaosVideoToken();
        Assert.True(v.Trigger(userEarned: true, chaosToken: token));
        v.DeferTrigger = null;
        Assert.True(v.Trigger(path: Clips[0]));
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        v.CancelChaosVideo(token);
        held!();
        Assert.True(v.IsPlaying);
        Assert.Single(host.Shown);
        Assert.Equal(0, host.Closes);
        v.ForceCleanup();
    });
    [Fact]
    public void ForceCleanupInvalidatesChaosRequestHeldByAnotherSurface() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); Action? held = null;
        var v = new MandatoryVideoScheduler(host, clock, () => Clips)
        { DeferTrigger = action => { held = action; return true; } };
        int token = v.ClaimChaosVideoToken();
        Assert.True(v.Trigger(userEarned: true, chaosToken: token));
        v.ForceCleanup();
        v.DeferTrigger = null;
        held!();
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(host.Shown);
        Assert.False(v.IsPlaying);
    });

    [Fact]
    public void CascadeHoldsAndCoalescesEarnedClipThenReplaysWithOriginalStrictness() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); var rain = true;
        var v = new MandatoryVideoScheduler(host, clock, () => Clips) { CascadeIsRaining = () => rain };
        Assert.True(v.Trigger(true, Clips[0]));
        Assert.True(v.Trigger(false, Clips[1]));
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(v.IsPlaying);
        Assert.Empty(host.Shown);
        rain = false;
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.True(v.IsPlaying);
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.Equal((Clips[0], true), Assert.Single(host.Shown));
        v.Stop();
    });

    [Fact]
    public void ScheduledCascadeReplayRechecksFeatureEnabled() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); var rain = true;
        var v = new MandatoryVideoScheduler(host, clock, () => Clips) { CascadeIsRaining = () => rain };
        v.Start();
        v.Trigger(scheduled: true);
        CoreSettings.Current.MandatoryVideosEnabled = false;
        rain = false;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Empty(host.Shown);
        v.Stop();
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CascadeDeadlineDoesNotExtendAndCleanupCancelsPendingReplay(bool forceCleanup) => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); var rain = true;
        var v = new MandatoryVideoScheduler(host, clock, () => Clips) { CascadeIsRaining = () => rain };
        v.Trigger();
        clock.Advance(TimeSpan.FromSeconds(89));
        v.Trigger();
        clock.Advance(TimeSpan.FromSeconds(1));
        rain = false;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Empty(host.Shown);
        rain = true;
        v.Trigger();
        if (forceCleanup) v.ForceCleanup(); else v.Stop();
        rain = false;
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Empty(host.Shown);
        v.Trigger(); // a stopped deferred request cannot latch future earned triggers
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.Single(host.Shown);
        v.Stop();
    });

    [Theory]   // WPF ChaosGifCascadeOverlay.cs:173-182: a poll at the deadline replays when the rain has cleared
    [InlineData(false)]
    [InlineData(true)]
    public void CascadeClearingExactlyAtTheDeadlineStillReplays(bool clearAtDeadline) => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var deadline = clock.GetUtcNow() + TimeSpan.FromSeconds(90);
        var v = new MandatoryVideoScheduler(host, clock, () => Clips)
        { CascadeIsRaining = () => !clearAtDeadline || clock.GetUtcNow() < deadline };
        Assert.True(v.Trigger(path: Clips[0]));
        clock.Advance(TimeSpan.FromSeconds(90));
        Assert.Equal(clearAtDeadline, v.IsPlaying);
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.Equal(clearAtDeadline ? 1 : 0, host.Shown.Count);
        v.Stop();
    });

    [Fact]
    public void EmptyLibraryAfterCascadeRearmsSchedule() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); var rain = true; var probes = 0;
        IReadOnlyList<string> clips = Array.Empty<string>();
        var v = new MandatoryVideoScheduler(host, clock, () => clips) { CascadeIsRaining = () => { probes++; return rain; } };
        v.Start();
        for (var second = 0; second < 722 && probes == 0; second++)
            clock.Advance(TimeSpan.FromSeconds(1)); // wait for the real scheduler tick
        Assert.True(probes > 0);
        rain = false;
        clock.Advance(TimeSpan.FromMilliseconds(250)); // no library yet, must re-arm
        clips = Clips;
        clock.Advance(TimeSpan.FromSeconds(722));
        Assert.Single(host.Shown);
        v.Stop();
    });

    [Fact]
    public void StartupUsesConfiguredFileOrRandomAndEmptyLibraryStaysSilent() => With(6, true, () =>
    {
        var s = CoreSettings.Current;
        var oldPath = s.StartupVideoPath;
        var oldAttention = s.AttentionChecksEnabled; s.AttentionChecksEnabled = true;
        var file = System.IO.Path.GetTempFileName();
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        try
        {
            s.StartupVideoPath = file;
            Assert.True(v.TriggerStartup());
            clock.Advance(TimeSpan.FromSeconds(1.3));
            Assert.Equal((file, true), Assert.Single(host.Shown));
            v.ForceCleanup();
            System.IO.File.Delete(file);
            Assert.True(v.TriggerStartup());
            clock.Advance(TimeSpan.FromSeconds(1.3));
            Assert.Contains(host.Shown[1].Path, Clips);
            v.ForceCleanup();
            var empty = new MandatoryVideoScheduler(host, clock, () => Array.Empty<string>());
            int warnings = 0;
            empty.NoVideos += () => warnings++;
            Assert.False(empty.TriggerStartup());
            Assert.Equal(0, warnings);
            Assert.False(empty.Trigger()); // a later user action still gets its explanation
            Assert.Equal(1, warnings);
        }
        finally { v.ForceCleanup(); s.StartupVideoPath = oldPath; s.AttentionChecksEnabled = oldAttention; System.IO.File.Delete(file); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    // No (true, false) row: the attention retry picks its clip before the hold (WPF VideoService.cs:5964),
    // so a held verdict replay never reads the library again; only its probe can throw.
    [InlineData(true, true)]
    public void ThrowingCascadeReplayRecoversScheduleAndReleasesVerdictHold(bool verdictReplay, bool throwInProbe) => With(6, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var rain = !verdictReplay; var fail = false; var probes = 0; var resumed = 0;
        void MaybeThrow(bool probe)
        {
            if (!fail || probe != throwInProbe) return;
            fail = false;
            throw new System.UnauthorizedAccessException("unreadable video folder or failed cascade probe");
        }
        var v = new MandatoryVideoScheduler(host, clock, () => { MaybeThrow(false); return new[] { Clips[0] }; })
        {
            CascadeIsRaining = () => { probes++; MaybeThrow(true); return rain; }
        };
        var attention = CoreSettings.Current.AttentionChecksEnabled;
        var pause = CoreBubbles.PauseAction; var resume = CoreBubbles.ResumeAction;
        CoreSettings.Current.AttentionChecksEnabled = true;
        CoreBubbles.PauseAction = () => { };
        CoreBubbles.ResumeAction = () => resumed++;
        try
        {
            v.Start();
            if (verdictReplay)
            {
                v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);
                v.NoteSpawn(); v.Ended(); // failed attention check, with its bubbles still held
                rain = true;
                host.Then!();
            }
            else
            {
                // Consume the actual scheduled tick so an older timer cannot mask a lost re-arm.
                for (var second = 0; second < 722 && probes == 0; second++) clock.Advance(TimeSpan.FromSeconds(1));
                Assert.True(probes > 0);
            }
            Assert.Equal(0, resumed);
            fail = true;
            rain = false;
            Assert.Null(Record.Exception(() => clock.Advance(TimeSpan.FromMilliseconds(250))));
            Assert.False(v.IsPlaying);
            Assert.False(v.IsStrict);
            Assert.Equal(verdictReplay ? 1 : 0, resumed);
            clock.Advance(TimeSpan.FromSeconds(722));
            Assert.Equal(verdictReplay ? 2 : 1, host.Shown.Count);
        }
        finally
        {
            v.Stop();
            CoreSettings.Current.AttentionChecksEnabled = attention;
            CoreBubbles.PauseAction = pause; CoreBubbles.ResumeAction = resume;
        }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void StartupFreezeTimingAndCancellation(bool attention, bool cancel) => With(6, false, () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.AttentionChecksEnabled, s.StartupVideoPath);
        s.AttentionChecksEnabled = attention; s.StartupVideoPath = null;
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        try
        {
            Assert.True(v.TriggerStartup());
            Assert.Equal(attention ? 0 : 1, host.Freezes);
            clock.Advance(TimeSpan.FromMilliseconds(cancel ? 400 : (attention ? 0 : 800) + 1299));
            Assert.Empty(host.Shown);
            if (cancel) v.ForceCleanup();
            else { clock.Advance(TimeSpan.FromMilliseconds(1)); Assert.Single(host.Shown); v.End(); }
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(cancel ? 0 : 1, host.Shown.Count);
            Assert.Equal(attention ? Array.Empty<bool>() : new[] { cancel }, host.FreezeEnds);
        }
        finally { v.ForceCleanup(); (s.AttentionChecksEnabled, s.StartupVideoPath) = saved; }
    });

    [Fact]
    public void Rate_follows_videos_per_hour_with_the_pre_roll_and_End_rearms() => With(6, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        v.Start();
        clock.Advance(TimeSpan.FromSeconds(479));          // earliest: 600 s * 0.8
        Assert.False(v.IsPlaying);
        var waited = 479;
        while (!v.IsPlaying) { clock.Advance(TimeSpan.FromSeconds(1)); waited++; }
        Assert.InRange(waited, 480, 721);                   // latest: 600 s * 1.2
        Assert.Empty(host.Shown);                           // still in the 1.3 s pre-roll
        clock.Advance(TimeSpan.FromSeconds(1.3));
        Assert.Single(host.Shown);
        Assert.Contains(host.Shown[0].Path, Clips);
        Assert.False(host.Shown[0].Strict);

        clock.Advance(TimeSpan.FromHours(1));               // nothing is scheduled while one plays
        Assert.Single(host.Shown);
        v.End();                                            // natural end / Esc: next one is scheduled
        Assert.Equal(1, host.Closes);
        clock.Advance(TimeSpan.FromSeconds(722));
        Assert.Equal(2, host.Shown.Count);
        Assert.NotEqual(host.Shown[0].Path, host.Shown[1].Path);   // a shuffled queue, not a re-draw

        v.Stop();                                           // engine stop / panic: closes, no more
        Assert.Equal(2, host.Closes);
        clock.Advance(TimeSpan.FromHours(5));
        Assert.Equal(2, host.Shown.Count);
    });

    [Fact]   // WPF VideoStarted (VideoService.cs:3370): once the clip is on screen, not at the trigger
    public void VideoStarted_fires_when_the_clip_is_shown() => With(20, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); var started = 0; string? announced = null;
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        v.VideoStarted += () => { started++; announced = v.LastVideoPath; };
        Assert.True(v.Trigger());
        Assert.Equal(0, started);                           // still in the pre-roll
        clock.Advance(TimeSpan.FromSeconds(1.3));
        Assert.Single(host.Shown);
        Assert.Equal(1, started);
        Assert.Equal(host.Shown[0].Path, announced);        // what the media log records (WPF LastVideoPath)
        v.ForceCleanup();
    });

    [Fact]   // WPF TriggerVideo :2526 / Cleanup :7939: a Freeze 800 ms before the pre-roll, its Reset at the end
    public void Freeze_leads_the_video_and_its_reset_waits_for_the_end() => With(20, false, () =>
    {
        var s = CoreSettings.Current;
        var (att, surface) = (s.AttentionChecksEnabled, CoreSubliminal.BambiFreezeProvider);
        CoreSubliminal.BambiFreezeProvider = () => { };   // a head with a Freeze surface
        s.AttentionChecksEnabled = false;
        try
        {
            var clock = new FakeClock(); var host = new Host();
            var v = new MandatoryVideoScheduler(host, clock, () => Clips);
            Assert.True(v.Trigger());
            Assert.Equal(1, host.Freezes);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Empty(host.Shown);                        // the Freeze's 800 ms come first
            clock.Advance(MandatoryVideoScheduler.FreezeLead);
            Assert.Single(host.Shown);
            v.End();
            Assert.Equal(new[] { false }, host.FreezeEnds);  // natural end / Esc: the held Reset
            Assert.True(v.Trigger());
            v.ForceCleanup();                                // panic: the Reset is cancelled
            Assert.Equal(2, host.Freezes);
            Assert.Equal(new[] { false, true }, host.FreezeEnds);
            s.AttentionChecksEnabled = true;                 // targets to click: no Freeze, plain pre-roll
            Assert.True(v.Trigger());
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(2, host.Shown.Count);
            Assert.Equal(2, host.Freezes);
            v.ForceCleanup();
            Assert.Equal(2, host.FreezeEnds.Count);
        }
        finally
        {
            s.AttentionChecksEnabled = att;
            CoreSubliminal.BambiFreezeProvider = surface;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacedClipDoesNotAnnounceOrStartBeforeTheReplacementPreRoll(bool throwAfterReplace) => With(20, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips); var started = new List<string?>();
        v.VideoStarted += () => started.Add(v.LastVideoPath);
        host.OnShow = path =>
        {
            if (path != "/old.mp4") return;
            v.End(); Assert.True(v.Trigger(path: "/new.mp4"));
            if (throwAfterReplace) throw new InvalidOperationException("old host failed");
        };
        Assert.True(v.Trigger(path: "/old.mp4")); clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.True(v.IsPlaying); Assert.Null(v.LastVideoPath); Assert.Empty(started);
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.Equal(new[] { "/new.mp4" }, started); v.ForceCleanup();
    });

    [Fact]
    public void DeferredStartDoesNotAnnounceBeforeSuccessOrAfterCleanup() => With(20, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { DeferStart = true };
        var video = new MandatoryVideoScheduler(host, clock, () => Clips); var starts = 0;
        video.VideoStarted += () => starts++;
        Assert.True(video.Trigger(path: "/first.mp4")); clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.Null(video.LastVideoPath); Assert.Equal(0, starts);
        host.PendingStart!(); Assert.Equal("/first.mp4", video.LastVideoPath); Assert.Equal(1, starts);
        video.End(); Assert.True(video.Trigger(path: "/second.mp4")); clock.Advance(MandatoryVideoScheduler.PreRoll);
        var stale = host.PendingStart!; video.ForceCleanup(); stale();
        Assert.Equal("/first.mp4", video.LastVideoPath); Assert.Equal(1, starts);
    });

    [Fact]
    public void DeferredStartKeepsVideoHapticsAndScriptStoppedUntilReady() => With(20, false, () =>
    {
        using var h = new HapticService(new ConditioningControlPanel.Models.HapticSettings { VideoEnabled = true, VideoIntensity = 0.8, FunScriptEnabled = true });
        var old = CoreHaptics.Service; var oldPremium = CoreEntitlement.HasPremiumProvider;
        CoreHaptics.Service = h; CoreEntitlement.HasPremiumProvider = () => true;
        try
        {
            var seq = typeof(ConditioningControlPanel.Services.Haptics.FunScriptService).GetField("_loadSeq", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var before = (long)seq.GetValue(h.FunScript)!;
            var clock = new FakeClock(); var host = new Host { DeferStart = true };
            var video = new MandatoryVideoScheduler(host, clock, () => Clips);
            var starts = 0; video.VideoStarted += () => starts++;
            Assert.True(video.Trigger(path: "/first.mp4")); clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(0, h.GetLayer(HapticLayer.Video)); Assert.Equal(before, (long)seq.GetValue(h.FunScript)!);
            Assert.True(video.IsPlaying); Assert.Same(h, CoreHaptics.Service); Assert.True(h.Settings.VideoEnabled); Assert.True(h.Mixer.IsGateOpen);
            host.PendingStart!();
            Assert.Equal(1, starts); Assert.True(video.IsPlaying); Assert.Same(h, CoreHaptics.Service);
            Assert.True(h.GetLayer(HapticLayer.Video) > 0, "video background haptics did not start");
            Assert.True((long)seq.GetValue(h.FunScript)! > before, "video script did not start");
            video.ForceCleanup();
        }
        finally { CoreHaptics.Service = old; CoreEntitlement.HasPremiumProvider = oldPremium; }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StopDuringStartCallbacksDoesNotLeaveVideoHapticsOrStartAScript(bool stopOnVideoStarted) => With(20, false, () =>
    {
        using var h = new HapticService(new ConditioningControlPanel.Models.HapticSettings { VideoEnabled = true, VideoIntensity = 0.8, FunScriptEnabled = true });
        var old = CoreHaptics.Service; CoreHaptics.Service = h;
        try
        {
            var seq = typeof(ConditioningControlPanel.Services.Haptics.FunScriptService).GetField("_loadSeq", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var before = (long)seq.GetValue(h.FunScript)!;
            var clock = new FakeClock(); var v = new MandatoryVideoScheduler(new Host(), clock, () => Clips);
            if (stopOnVideoStarted) v.VideoStarted += v.End;
            else h.HapticTriggered += (_, m) => { if (m.StartsWith("Video Background")) v.End(); };
            Assert.True(v.Trigger()); clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.False(v.IsPlaying); Assert.Equal(0, h.GetLayer(HapticLayer.Video));
            Assert.Equal(before + 1, (long)seq.GetValue(h.FunScript)!); // stop only, no asynchronous script load
        }
        finally { CoreHaptics.Service = old; }
    });

    [Fact]
    public void ForceCleanup_does_not_rearm_and_cancels_a_pending_pre_roll() => With(20, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        Assert.True(v.Trigger());                           // the Test button: no schedule running
        Assert.True(v.IsStrict);                            // StrictLockEnabled at trigger time
        v.ForceCleanup();
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Empty(host.Shown);                           // the pre-roll died with its run
        Assert.False(v.IsPlaying);

        v.Start();                                          // 20/h: 144-216 s
        clock.Advance(TimeSpan.FromSeconds(217.3));
        Assert.Single(host.Shown);
        v.ForceCleanup();                                   // in-window panic key
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Single(host.Shown);                          // WPF ForceCleanup never re-arms
        v.Stop();
    });

    [Fact]
    public void Empty_library_starts_nothing_and_keeps_the_schedule_alive() => With(60, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Array.Empty<string>());
        v.Start();
        Assert.False(v.Trigger());
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Empty(host.Shown);
        Assert.True(v.IsRunning);
        v.Stop();
    });

    [Fact]
    public void Scrolller_clip_requires_a_cached_file_and_plays_that_file() => With(20, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        const string url = "https://cdn.scrolller.com/video.mp4";
        string? cached = null;
        v.CachedScrolllerPath = _ => cached;
        var enabled = ScrolllerPolicy.Enabled; var cap = ScrolllerPolicy.MaxClipShortSide;
        try
        {
            ScrolllerPolicy.Apply(true, null);
            Assert.True(v.Trigger(path: url));
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Contains(Assert.Single(host.Shown).Path, Clips);
            v.End();
            host.Shown.Clear();
            cached = "/cache/video.mp4";
            Assert.True(v.Trigger(path: url));
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(cached, Assert.Single(host.Shown).Path);
            v.End();
        }
        finally { ScrolllerPolicy.Apply(enabled, cap); }
    });

    [Fact]
    public void Scrolller_licence_is_rechecked_after_preroll() => With(20, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips)
            { CachedScrolllerPath = _ => "/cache/video.mp4" };
        var enabled = ScrolllerPolicy.Enabled; var cap = ScrolllerPolicy.MaxClipShortSide;
        try
        {
            ScrolllerPolicy.Apply(true, null);
            Assert.True(v.Trigger(path: "https://cdn.scrolller.com/video.mp4"));
            ScrolllerPolicy.Apply(false, null);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Empty(host.Shown);
            Assert.False(v.IsPlaying);
            Assert.True(v.Trigger(path: "https://cdn.scrolller.com/video.mp4"));
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Contains(Assert.Single(host.Shown).Path, Clips);
            v.End();
        }
        finally { ScrolllerPolicy.Apply(enabled, cap); }
    });

    [Fact]
    public void Uncached_Scrolller_with_empty_library_does_not_start() => With(20, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Array.Empty<string>())
            { CachedScrolllerPath = _ => null };
        Assert.False(v.Trigger(path: "https://cdn.scrolller.com/video.mp4"));
        clock.Advance(MandatoryVideoScheduler.PreRoll);
        Assert.False(v.IsPlaying);
        Assert.Empty(host.Shown);
    });

    [Fact]
    public void Attention_plan_fits_the_full_default_lifespan()
    {
        var times = MandatoryVideoScheduler.AttentionSpawnTimes(8, 30, new Random(1));
        Assert.NotEmpty(times);
        Assert.All(times, t => Assert.InRange(t, 3, 17));
        Assert.Empty(MandatoryVideoScheduler.AttentionSpawnTimes(8, 10, new Random(1)));
        Assert.Empty(MandatoryVideoScheduler.AttentionSpawnTimes(8, 30, new Random(1), 27));
    }

    [Fact]
    public void Attention_rules_match_WPF()
    {
        var r = new Random(1);
        var t = MandatoryVideoScheduler.AttentionSpawnTimes(8, 30, r);
        Assert.InRange(t.Count, 1, 8);
        Assert.True(t[0] >= 3);
        for (var i = 1; i < t.Count; i++) Assert.True(t[i] - t[i - 1] >= 3 - 1e-9, "3 s apart");
        Assert.Equal(3, MandatoryVideoScheduler.AttentionTargetCount(3, false, r));
        Assert.Equal(1, MandatoryVideoScheduler.AttentionTargetCount(0, false, r));
        Assert.InRange(MandatoryVideoScheduler.AttentionTargetCount(5, true, r), 1, 5);
        Assert.Equal(AttentionVerdict.None, MandatoryVideoScheduler.Evaluate(true, 0, 0, 0.5));
        Assert.Equal(AttentionVerdict.None, MandatoryVideoScheduler.Evaluate(false, 3, 0, 0.5));
        Assert.Equal(AttentionVerdict.Fail, MandatoryVideoScheduler.Evaluate(true, 3, 2, 0.5));
        Assert.Equal(AttentionVerdict.Pass, MandatoryVideoScheduler.Evaluate(true, 3, 3, 0.5));
        Assert.Equal(AttentionVerdict.Troll, MandatoryVideoScheduler.Evaluate(true, 3, 3, 0.05));
        Assert.Equal(250, MandatoryVideoScheduler.AttentionPassXp(0));
        Assert.Equal(350, MandatoryVideoScheduler.AttentionPassXp(2));
        Assert.Equal("GOOD\nGIRL", MandatoryVideoScheduler.FormatTriggerText("GOOD GIRL"));
        Assert.Equal("A B\nC D E", MandatoryVideoScheduler.FormatTriggerText("A B C D E"));
        Assert.True(MandatoryVideoScheduler.NeedsBlurFill(4 / 3.0, 16 / 9.0));
        Assert.False(MandatoryVideoScheduler.NeedsBlurFill(16 / 9.0, 16 / 9.0));
    }

    [Fact]
    public void A_missed_check_replays_a_fresh_strict_clip_until_mercy_and_a_catch_pays() => With(60, true, () =>
    {
        var s = CoreSettings.Current;
        var (a, m) = (s.AttentionChecksEnabled, s.MercySystemEnabled);
        (s.AttentionChecksEnabled, s.MercySystemEnabled) = (true, true);
        var xp = new List<double>(); var checks = new List<bool>();
        CoreProgression.AddXPProvider = (x, _) => xp.Add(x);
        CoreProgression.TrackAttentionCheckProvider = checks.Add;
        try
        {
            var clock = new FakeClock(); var host = new Host();
            var v = new MandatoryVideoScheduler(host, clock, () => Clips);
            var bubbles = new List<string>();   // WPF: bubbles held from the first clip until the run ends
            CoreBubbles.PauseAction = () => bubbles.Add("pause");
            CoreBubbles.ResumeAction = () => bubbles.Add("resume");
            v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(new[] { "pause" }, bubbles);
            for (var replay = 1; replay <= 2; replay++)
            {
                v.NoteSpawn(); v.NoteSpawn(); v.NoteHit();   // 1 of 2 caught
                v.Ended();
                Assert.False(v.IsPlaying);
                Assert.Equal(AttentionVerdict.Fail, host.Messages[^1]);
                Assert.Equal(replay, v.Penalties);
                host.Then!();                                // the 2 s message ends: a fresh clip, same strictness
                clock.Advance(MandatoryVideoScheduler.PreRoll);
                Assert.Equal(replay + 1, host.Shown.Count);
                Assert.True(host.Shown[^1].Strict);
                Assert.Equal(0, v.AttentionSpawned);
                Assert.DoesNotContain("resume", bubbles);    // not through the verdict or the replay
            }
            v.NoteSpawn(); v.Ended();                        // third miss: mercy, no replay
            Assert.Equal(AttentionVerdict.Mercy, host.Messages[^1]);
            host.Then!();
            Assert.Equal("resume", bubbles[^1]);
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(3, host.Shown.Count);
            Assert.Equal(0, v.Penalties);
            Assert.Equal(new[] { false, false, false }, checks);

            xp.Clear(); checks.Clear();
            for (var i = 0; i < 50 && host.Messages.Count == 3; i++)   // a catch pays, 1 in 10 is trolled
            {
                v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);
                v.NoteSpawn(); v.NoteHit(); v.Ended();
            }
            Assert.Contains(250.0, xp);
            Assert.Contains(15.0, xp);
            Assert.All(checks, Assert.True);

            v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);   // a stop during the message cancels the replay
            v.NoteSpawn(); v.Ended();
            var shown = host.Shown.Count;
            v.Stop(); host.Then!();
            clock.Advance(TimeSpan.FromHours(1));
            Assert.Equal(shown, host.Shown.Count);
        }
        finally
        {
            (s.AttentionChecksEnabled, s.MercySystemEnabled) = (a, m);
            CoreProgression.AddXPProvider = null;
            CoreProgression.TrackAttentionCheckProvider = null;
            CoreBubbles.PauseAction = CoreBubbles.ResumeAction = null;
        }
    });

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void Replay_switch_ends_ordinary_failures_but_preserves_strict_and_enabled_replays(bool strict, bool replay, bool lockdown) => With(60, strict, () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MandatoryVideoReplayAfterFailedCheck);
        var priorTracker = CoreProgression.TrackAttentionCheckProvider;
        var priorLockdown = LockdownService.Current;
        using var hold = new LockdownService();
        var checks = new List<bool>();
        CoreProgression.TrackAttentionCheckProvider = checks.Add;
        (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MandatoryVideoReplayAfterFailedCheck) = (true, false, replay);
        var clock = new FakeClock(); var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        try
        {
            LockdownService.Current = hold;
            if (lockdown) hold.Activate(TimeSpan.FromMinutes(10));
            v.Trigger(strictOverride: strict); clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn(); v.Ended();
            Assert.Equal(new[] { false }, checks); // the failure still reaches achievements/companion
            Assert.False(v.IsPlaying);
            Assert.Equal(1, host.Closes);
            if (strict || replay || lockdown)
            {
                Assert.Equal(new[] { AttentionVerdict.Fail }, host.Messages);
                host.Then!(); clock.Advance(MandatoryVideoScheduler.PreRoll);
                Assert.Equal(2, host.Shown.Count);
                Assert.Equal(strict, host.Shown[1].Strict);
            }
            else
            {
                Assert.Empty(host.Messages);
                Assert.Equal(0, v.Penalties);
                clock.Advance(TimeSpan.FromHours(1));
                Assert.Single(host.Shown);
            }
        }
        finally
        {
            (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MandatoryVideoReplayAfterFailedCheck) = saved;
            v.Stop();
            hold.Deactivate();
            LockdownService.Current = priorLockdown;
            CoreProgression.TrackAttentionCheckProvider = priorTracker;
        }
    });

    [Theory]   // review P2: a verdict replay held behind GIF rain must still run AfterEnd when dropped
    [InlineData(false)]
    [InlineData(true)]
    public void A_verdict_replay_dropped_behind_the_cascade_resumes_bubbles(bool forceCleanup) => With(60, true, () =>
    {
        var s = CoreSettings.Current;
        var a = s.AttentionChecksEnabled;
        s.AttentionChecksEnabled = true;
        var bubbles = new List<string>();
        CoreBubbles.PauseAction = () => bubbles.Add("pause");
        CoreBubbles.ResumeAction = () => bubbles.Add("resume");
        try
        {
            var clock = new FakeClock(); var host = new Host(); var rain = false;
            var v = new MandatoryVideoScheduler(host, clock, () => Clips) { CascadeIsRaining = () => rain };
            v.Start();
            v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn(); v.Ended();                        // missed: verdict message up
            rain = true;
            host.Then!();                                    // the replay is held behind the rain
            Assert.DoesNotContain("resume", bubbles);
            if (forceCleanup) v.ForceCleanup();
            else clock.Advance(TimeSpan.FromSeconds(91));   // the 90 s hold expires
            Assert.Equal("resume", bubbles[^1]);
            Assert.Single(host.Shown);
            v.Stop();
        }
        finally
        {
            s.AttentionChecksEnabled = a;
            CoreBubbles.PauseAction = CoreBubbles.ResumeAction = null;
        }
    });

    /// <summary>#1145: the Mercy picker moves the threshold (here 2 misses).</summary>
    [Fact]
    public void Mercy_comes_after_the_picked_number_of_misses() => With(60, true, () =>
    {
        var s = CoreSettings.Current;
        var (a, m, n) = (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MercyAfterFails);
        (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MercyAfterFails) = (true, true, 2);
        try
        {
            var clock = new FakeClock(); var host = new Host();
            var v = new MandatoryVideoScheduler(host, clock, () => Clips);
            v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn(); v.Ended();
            Assert.Equal(AttentionVerdict.Fail, host.Messages[^1]);
            host.Then!(); clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn(); v.Ended();                        // second miss: mercy
            Assert.Equal(AttentionVerdict.Mercy, host.Messages[^1]);
        }
        finally
        {
            (s.AttentionChecksEnabled, s.MercySystemEnabled, s.MercyAfterFails) = (a, m, n);
            CoreBubbles.PauseAction = CoreBubbles.ResumeAction = null;
        }
    });

    [Fact]
    public void A_new_clip_during_the_verdict_message_cancels_the_pending_replay() => With(60, false, () =>
    {
        var s = CoreSettings.Current;
        var (a, m) = (s.AttentionChecksEnabled, s.MercySystemEnabled);
        (s.AttentionChecksEnabled, s.MercySystemEnabled) = (true, true);
        try
        {
            var clock = new FakeClock(); var host = new Host();
            var v = new MandatoryVideoScheduler(host, clock, () => Clips);
            v.Trigger(); clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn(); v.Ended();                        // missed: the 2 s verdict message is up
            Assert.True(v.Trigger());                        // the Test button in that gap
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.Equal(2, host.Shown.Count);
            host.Then!();                                    // the message ends: its replay is stale
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Equal(2, host.Shown.Count);
            Assert.True(v.IsPlaying);
            Assert.Equal(1, v.Penalties);                    // a stale replay would have run AfterEnd (reset to 0)
        }
        finally { (s.AttentionChecksEnabled, s.MercySystemEnabled) = (a, m); }
    });

    [Fact]
    public void No_videos_is_raised_once_per_launch()
    {
        var v = new MandatoryVideoScheduler(new Host(), new FakeClock(), () => Array.Empty<string>());
        var n = 0;
        v.NoVideos += () => n++;
        Assert.False(v.Trigger(silentIfEmpty: true)); Assert.False(v.Trigger(silentIfEmpty: true));
        Assert.Equal(0, n);
        v.Trigger(); v.Trigger();
        Assert.Equal(1, n);
    }

    [Fact]
    public void Length_filter_keeps_long_slices_and_counts_what_it_emptied()
    {
        // WPF RefillVideoQueues' duration filter + #1352 funnel counts; a clip with no cached length is kept.
        var s = CoreSettings.Current;
        var (min, max) = (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds);
        var lengths = new Dictionary<string, double> { ["/v/short.mp4"] = 20, ["/v/mid.mp4"] = 90, ["/v/long.mp4"] = 400 };
        var files = new[] { "/v/short.mp4", "/v/mid.mp4", "/v/long.mp4", "/v/unparsed.mp4" };
        try
        {
            (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds) = (52, 170);
            var host = new Host();
            var v = new MandatoryVideoScheduler(host, new FakeClock(), () => files)
                { DurationOf = p => lengths.TryGetValue(p, out var d) ? d : null };
            var picks = new HashSet<string> { v.PickNext()!, v.PickNext()!, v.PickNext()! };
            Assert.Equal(new HashSet<string> { "/v/mid.mp4", "/v/long.mp4", "/v/unparsed.mp4" }, picks);
            Assert.Equal((4, 3), (v.LastFunnelEnabled, v.LastFunnelDuration));

            // The filter keeps none of the enabled clips: no pick, and the dialog can blame the filter.
            lengths["/v/unparsed.mp4"] = 30;
            (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds) = (500, 0);
            var w = new MandatoryVideoScheduler(host, new FakeClock(), () => files) { DurationOf = v.DurationOf };
            var raised = 0;
            w.NoVideos += () => raised++;
            Assert.False(w.Trigger());
            Assert.Equal(1, raised);
            Assert.True(NoVideosReason.LengthFilterEmptied(w.LastFunnelEnabled, w.LastFunnelDuration));
            Assert.Equal("8m 20s - ∞", NoVideosReason.FormatRange(s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds));

            (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds) = (0, 0);   // unset keeps everything
            Assert.Equal(4, MandatoryVideoScheduler.KeepByLength(files, 0, 0, v.DurationOf).Count);
        }
        finally { (s.VideoMinDurationSeconds, s.VideoMaxDurationSeconds) = (min, max); }
    }

    [Fact]
    public void Watch_credit_goes_to_progression_from_one_second()
    {
        var credited = new List<double>();
        CoreProgression.TrackVideoWatchedProvider = credited.Add;
        try
        {
            var host = new Host { Watched = 42.5 };
            var v = new MandatoryVideoScheduler(host, new FakeClock(), () => Clips);
            v.Trigger(); v.End();
            host.Watched = 0.5;
            v.Trigger(); v.ForceCleanup();
            Assert.Equal(new[] { 42.5 }, credited);
        }
        finally { CoreProgression.TrackVideoWatchedProvider = null; }
    }

    [Theory]
    [InlineData(true, "F12", false, VideoKeyAction.Swallow)]     // the panic key
    [InlineData(true, "F4", true, VideoKeyAction.Swallow)]       // Alt+F4
    [InlineData(true, "System", false, VideoKeyAction.Swallow)]
    [InlineData(true, "Escape", false, VideoKeyAction.None)]
    [InlineData(false, "Escape", false, VideoKeyAction.Dismiss)]
    [InlineData(false, "F12", false, VideoKeyAction.ForceStop)]
    [InlineData(false, "A", false, VideoKeyAction.None)]
    public void Strict_keys(bool strict, string key, bool alt, VideoKeyAction expected) =>
        Assert.Equal(expected, MandatoryVideoScheduler.KeyAction(strict, key, alt, panicEnabled: true, panicKey: "F12"));

    [Theory]
    [InlineData("Escape")]
    [InlineData("F12")]
    public void Strict_lockdown_swallows_keys_without_panic_listener(string key)
    {
        Assert.Equal(VideoKeyAction.Swallow, MandatoryVideoScheduler.KeyAction(true, key, false, false, "F12", false, lockdownActive: true));
        Assert.Null(MandatoryVideoScheduler.GraceKey(true, key, false, "F12", false, lockdownActive: true));
        Assert.Null(MandatoryVideoScheduler.GraceKey(true, key, true, "F12", true, lockdownActive: true));
    }

    // #1980: panic switched off by the user, listener fine -> strict holds, as WPF. The listener broken or never
    // registered -> the way out stays, whatever the setting says (#875).
    [Theory]
    [InlineData("Escape", true, VideoKeyAction.None)]
    [InlineData("F12", true, VideoKeyAction.Swallow)]
    [InlineData("Escape", false, VideoKeyAction.ForceStop)]
    [InlineData("F12", false, VideoKeyAction.ForceStop)]
    public void Strict_with_the_panic_key_switched_off_holds_unless_the_listener_is_broken(string key, bool listenerLive, VideoKeyAction expected)
    {
        Assert.Equal(expected, MandatoryVideoScheduler.KeyAction(true, key, false, panicEnabled: false, panicKey: "F12", panicListenerLive: listenerLive));
        Assert.Null(MandatoryVideoScheduler.GraceKey(true, key, false, "F12", listenerLive));
    }

    // #875: no live global panic listener -> strict must not trap; panic key and Esc force-stop.
    [Theory]
    [InlineData("F12", VideoKeyAction.ForceStop)]
    [InlineData("Escape", VideoKeyAction.ForceStop)]
    [InlineData("F4", VideoKeyAction.None)]
    public void Strict_without_a_live_panic_listener_falls_open(string key, VideoKeyAction expected) =>
        Assert.Equal(expected, MandatoryVideoScheduler.KeyAction(true, key, false, panicEnabled: true, panicKey: "F12", panicListenerLive: false));

    [Fact]
    public void Pure_rules_match_WPF()
    {
        Assert.Equal(60, MandatoryVideoScheduler.NextIntervalSeconds(100, 0));   // floored at 60 s
        Assert.Equal(3600 * 1.2, MandatoryVideoScheduler.NextIntervalSeconds(0, 1), 6);   // perHour < 1 is 1
        Assert.False(MandatoryVideoScheduler.ShouldFillSecondaryMonitors(1, true));
        Assert.True(MandatoryVideoScheduler.ShouldFillSecondaryMonitors(2, false));
        Assert.False(MandatoryVideoScheduler.ShouldFillSecondaryMonitors(3, false));
        Assert.Equal(25, MandatoryVideoScheduler.EffectiveVolume(50, 50));
        Assert.True(MandatoryVideoScheduler.IsSupportedVideoExtension("x/Clip.MP4"));
        Assert.False(MandatoryVideoScheduler.IsSupportedVideoExtension("x/clip.gif"));
    }

    [Fact]
    public void Engine_starts_and_stops_it_by_the_saved_flag() => With(6, false, () =>
    {
        var s = CoreSettings.Current;
        var host = new Host();
        CoreEngine.Video = new MandatoryVideoScheduler(host, new FakeClock(), () => Clips);
        try
        {
            CoreEngine.Start();
            Assert.True(CoreEngine.Video.IsRunning);
            CoreEngine.Video.Trigger();
            s.MandatoryVideosEnabled = false;
            CoreEngine.Reconcile();                         // WPF ReconcileRunningServices
            Assert.False(CoreEngine.Video.IsRunning);
            Assert.Equal(1, host.Closes);
            s.MandatoryVideosEnabled = true;
            CoreEngine.ApplyLive("video", true);
            Assert.True(CoreEngine.Video.IsRunning);
            CoreEngine.Stop();
            Assert.False(CoreEngine.Video.IsRunning);
        }
        finally { CoreEngine.Stop(); CoreEngine.Video = null; }
    });

    // WPF #735: one grace pause per clip, only while it plays; the same keystroke's second handler
    // is swallowed for 200 ms; the countdown rounds up.
    [Fact]
    public void GracePauseRules()
    {
        Assert.Equal(GraceDecision.Pause, MandatoryVideoScheduler.EvaluateGrace(true, false, false, false, double.MaxValue));
        Assert.Equal(GraceDecision.ConsumedDedup, MandatoryVideoScheduler.EvaluateGrace(true, false, true, true, 150));
        Assert.Equal(GraceDecision.FallThrough, MandatoryVideoScheduler.EvaluateGrace(true, false, true, false, 5000));   // press 2
        Assert.Equal(GraceDecision.FallThrough, MandatoryVideoScheduler.EvaluateGrace(true, false, false, true, 5000));   // spent
        Assert.Equal(GraceDecision.FallThrough, MandatoryVideoScheduler.EvaluateGrace(false, false, false, false, double.MaxValue));
        Assert.Equal(60, MandatoryVideoScheduler.GraceSecondsRemaining(0));
        Assert.Equal(59, MandatoryVideoScheduler.GraceSecondsRemaining(1.2));
        Assert.Equal(0, MandatoryVideoScheduler.GraceSecondsRemaining(61));

        // Which keys try it (WPF SetupStrictHandlers). Strict: Esc only, with a non-Esc panic key and
        // a live listener - the fall-open force-stop keeps Esc when nothing global can stop the clip.
        Assert.Equal(false, MandatoryVideoScheduler.GraceKey(true, "Escape", true, "F12"));
        Assert.Null(MandatoryVideoScheduler.GraceKey(true, "Escape", true, "F12", panicListenerLive: false));
        Assert.Null(MandatoryVideoScheduler.GraceKey(true, "Escape", true, "Escape"));
        Assert.Null(MandatoryVideoScheduler.GraceKey(true, "F12", true, "F12"));
        Assert.Equal(false, MandatoryVideoScheduler.GraceKey(false, "Escape", true, "F12"));
        Assert.Equal(true, MandatoryVideoScheduler.GraceKey(false, "Escape", true, "Escape"));
        Assert.Equal(true, MandatoryVideoScheduler.GraceKey(false, "F12", true, "F12"));
        Assert.Null(MandatoryVideoScheduler.GraceKey(false, "F12", false, "F12"));
    }

    // WPF vout watchdog (8 s), mid-play vout loss (5 s) - both replay once - and the safety timer
    // (+5 s), 600 s fallback and max-length cap on the clock from the first frame.
    [Fact]
    public void ClipGuards()
    {
        string? G(double show, double played, bool framed, double len, double sinceFrame, int max, bool video = true)
            => MandatoryVideoScheduler.Guard(show, played, framed, video, len, sinceFrame, max);
        Assert.Null(G(7.9, 0, false, 0, 0, 0));
        Assert.Equal("no frame", G(8, 0, false, 0, 0, 0));
        Assert.Null(G(30, 30, false, 0, 0, 0, video: false));            // audio-only plays out
        Assert.Null(G(40, 34.9, true, 30, 0, 0));                        // counts from the first frame
        Assert.Equal("overran", G(40, 35, true, 30, 0, 0));
        Assert.Null(G(700, 599, true, 0, 0, 0));
        Assert.Equal("overran", G(600, 600, true, 0, 0, 0));
        Assert.Equal("max length", G(25, 20, true, 30, 0, 20));
        Assert.Null(G(25, 19.9, true, 30, 0, 20));
        Assert.Equal("output lost", G(10, 10, true, 30, 5, 0));
        Assert.Null(G(10, 10, true, 30, 4.9, 0));
        Assert.True(MandatoryVideoScheduler.GuardHeals("no frame", false));
        Assert.True(MandatoryVideoScheduler.GuardHeals("output lost", false));
        Assert.False(MandatoryVideoScheduler.GuardHeals("output lost", true));
        Assert.False(MandatoryVideoScheduler.GuardHeals("max length", false));
    }

    [Fact]
    public void RemoteClipGuardWaitsTwentySecondsForTheFirstFrame()
    {
        string? G(double show, bool framed, double sinceFrame, bool remote) =>
            MandatoryVideoScheduler.Guard(show, 0, framed, true, 0, sinceFrame, 0, remote: remote);
        Assert.Null(G(7.99, false, 0, false));
        Assert.Equal("no frame", G(8, false, 0, false));
        Assert.Null(G(8, false, 0, true));
        Assert.Null(G(19.99, false, 0, true));
        Assert.Equal("no frame", G(20, false, 0, true));
    }

    [Fact]
    public void RemoteClipWithNoReportedVideoTrackStillTimesOut()
    {
        Assert.Null(MandatoryVideoScheduler.Guard(19.99, 0, false, false, 0, 0, 0, remote: true));
        Assert.Equal("no frame", MandatoryVideoScheduler.Guard(20, 0, false, false, 0, 0, 0, remote: true));
        Assert.Null(MandatoryVideoScheduler.Guard(20, 0, false, false, 0, 0, 0)); // local audio-only
    }

    [Fact]
    public void RemoteClipOutputFailuresEndWithoutReplay()
    {
        string? G(double show, bool framed, double sinceFrame, bool remote) =>
            MandatoryVideoScheduler.Guard(show, 0, framed, true, 0, sinceFrame, 0, remote: remote);
        Assert.Null(G(25, true, 4.99, true));
        Assert.Equal("output lost", G(25, true, 5, true));
        foreach (var why in new[] { "no frame", "output lost" })
        {
            Assert.True(MandatoryVideoScheduler.GuardHeals(why, false));
            Assert.False(MandatoryVideoScheduler.GuardHeals(why, false, remote: true));
            Assert.False(MandatoryVideoScheduler.GuardHeals(why, true));
        }
    }

    // WPF CompanionService.OnAttentionCheckFailed: only the Trainer's perk costs 25 XP, floored at 0.
    [Fact]
    public void TrainerPerkPaysForAFailedCheck()
    {
        var s = new ConditioningControlPanel.Models.AppSettings();
        var trainer = ConditioningControlPanel.Models.CompanionDefinition.AllCompanions
            .First(c => c.BonusType == ConditioningControlPanel.Models.CompanionBonusType.StrictModeBonus);
        s.ActiveCompanionId = (int)trainer.Id;
        s.ActiveCompanionProgress.CurrentXP = 30;
        Assert.True(ConditioningControlPanel.Services.Companion.CompanionPerks.ApplyAttentionFailPenalty(s));
        Assert.Equal(5, s.ActiveCompanionProgress.CurrentXP);
        Assert.True(ConditioningControlPanel.Services.Companion.CompanionPerks.ApplyAttentionFailPenalty(s));
        Assert.Equal(0, s.ActiveCompanionProgress.CurrentXP);
        var other = ConditioningControlPanel.Models.CompanionDefinition.AllCompanions
            .First(c => c.BonusType != ConditioningControlPanel.Models.CompanionBonusType.StrictModeBonus);
        s.ActiveCompanionId = (int)other.Id;
        s.ActiveCompanionProgress.CurrentXP = 30;
        Assert.False(ConditioningControlPanel.Services.Companion.CompanionPerks.ApplyAttentionFailPenalty(s));
        Assert.Equal(30, s.ActiveCompanionProgress.CurrentXP);
    }

    /// <summary>WPF VideoService.cs:5729 through CoreHaptics: a caught target pulses the toy.</summary>
    [Fact]
    public void Haptics_follow_the_target_hit_and_the_clip() => With(6, false, () =>
    {
        var haptics = new HapticService(new ConditioningControlPanel.Models.HapticSettings());
        var msgs = new List<string>();
        haptics.HapticTriggered += (_, m) => msgs.Add(m);
        var old = CoreHaptics.Service;
        CoreHaptics.Service = haptics;
        try
        {
            var clock = new FakeClock(); var host = new Host();
            var v = new MandatoryVideoScheduler(host, clock, () => Clips);
            v.NoteSpawn(); v.NoteHit();
            Assert.Contains(msgs, m => m.StartsWith("Target Hit"));
        }
        finally { CoreHaptics.Service = old; haptics.Dispose(); }
    });

    /// <summary>The AI's named clip (WPF PlaySpecificVideo(path, strict: false)) plays that clip, not a pick,
    /// and not strict even when Strict Lock is on.</summary>
    [Fact]
    public void TriggerWithAPathPlaysThatClipUnstrict() => With(6, strict: true, () =>
    {
        var host = new Host();
        var clock = new FakeClock();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        Assert.True(v.Trigger(strictOverride: false, path: "/ai/named.mp4"));
        clock.Advance(TimeSpan.FromSeconds(1.3));
        Assert.Equal(new[] { ("/ai/named.mp4", false) }, host.Shown);
        Assert.False(v.Trigger(path: "/ai/other.mp4"));      // one already playing
    });

    [Fact]   // WPF VideoService.cs:2948: an open browser media session skips the tick and retries in SkipRetrySeconds
    public void Browser_media_session_holds_the_scheduled_clip() => With(60, false, () =>
    {
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        try
        {
            media.OnMediaPlaying(0);
            var clock = new FakeClock(); var host = new Host();
            var v = new MandatoryVideoScheduler(host, clock, () => Clips);
            v.Start();
            clock.Advance(TimeSpan.FromHours(2));
            Assert.Empty(host.Shown);
            media.OnMediaStopped("ended");
            clock.Advance(TimeSpan.FromSeconds(MandatoryVideoScheduler.SkipRetrySeconds + 5));
            Assert.Single(host.Shown);
            v.Stop();
        }
        finally { media.OnMediaStopped("test"); }
    });

    [Fact]   // WPF VideoService :3007: a do-not-disturb app in front reschedules (SkipRetrySeconds), never drops
    public void Dnd_app_in_front_reschedules_the_scheduled_clip() => With(60, false, () =>
    {
        var s = CoreSettings.Current;
        var (list, on, provider) = (s.DndProcessList, s.DndSuppressVideos, ConditioningControlPanel.Services.UI.DndGuard.ForegroundProcess);
        var front = "mpv";
        try
        {
            s.DndProcessList = new List<string> { "mpv" };
            s.DndSuppressVideos = true;
            ConditioningControlPanel.Services.UI.DndGuard.ForegroundProcess = () => front;
            ConditioningControlPanel.Services.UI.DndGuard.ResetCacheForTests();
            var clock = new FakeClock(); var host = new Host();
            var v = new MandatoryVideoScheduler(host, clock, () => Clips);
            v.Start();
            clock.Advance(TimeSpan.FromHours(2));               // many ticks, every one skipped
            Assert.False(v.IsPlaying);
            front = "firefox";                                  // the user alt-tabs away
            ConditioningControlPanel.Services.UI.DndGuard.ResetCacheForTests();
            clock.Advance(TimeSpan.FromSeconds(MandatoryVideoScheduler.SkipRetrySeconds + 5));
            Assert.Single(host.Shown);
            v.Stop();
        }
        finally
        {
            (s.DndProcessList, s.DndSuppressVideos) = (list, on);
            ConditioningControlPanel.Services.UI.DndGuard.ForegroundProcess = provider;
            ConditioningControlPanel.Services.UI.DndGuard.ResetCacheForTests();
        }
    });

    [Fact]
    public void Finish_captures_primary_duration_before_CloseAll_and_falls_back_to_DurationOf() => With(20, false, () =>
    {
        var clock = new FakeClock();
        var host = new Host { Watched = 18.5, DurationSeconds = 60.0 };
        var v = new MandatoryVideoScheduler(host, clock, () => Clips)
        {
            DurationOf = p => p == Clips[0] ? 45.0 : null
        };
        var info = new List<(double Watched, double Duration)>();
        var compat = new List<double>();
        void OnInfo(double w, double d) => info.Add((w, d));
        void OnCompat(double w) => compat.Add(w);
        CoreProgression.VideoWatchInfoCredited += OnInfo;
        CoreProgression.VideoWatchCredited += OnCompat;
        try
        {
            // Host zeroes DurationSeconds inside CloseAll(); Finish() must read it beforehand.
            Assert.True(v.Trigger(path: Clips[0]));
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.End();
            Assert.Equal(new[] { (18.5, 60.0) }, info);
            Assert.Equal(new[] { 18.5 }, compat);

            // When host reports 0, DurationOf fallback for showingPath supplies duration.
            host.DurationSeconds = 0;
            host.Watched = 12.0;
            Assert.True(v.Trigger(path: Clips[0]));
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.End();
            Assert.Equal(new[] { (18.5, 60.0), (12.0, 45.0) }, info);
            Assert.Equal(new[] { 18.5, 12.0 }, compat);
        }
        finally
        {
            CoreProgression.VideoWatchInfoCredited -= OnInfo;
            CoreProgression.VideoWatchCredited -= OnCompat;
            v.Stop();
        }
    });

    [Fact]
    public void AttentionReplayPending_holds_across_non_mercy_replay_until_Started_and_clears_on_mercy() => With(20, false, () =>
    {
        var s = CoreSettings.Current;
        var old = (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails);
        var prior = CoreProgression.TrackAttentionCheckProvider;
        CoreProgression.TrackAttentionCheckProvider = _ => { };
        var clock = new FakeClock();
        var host = new Host();
        var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        var timeline = new List<string>();
        v.VideoStarted += () => timeline.Add($"started:pending={v.AttentionReplayPending}");
        v.VideoEnded += () => timeline.Add($"ended:pending={v.AttentionReplayPending}");
        v.VideoSequenceAborted += () => timeline.Add("aborted");
        try
        {
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = (true, true, true, 2);
            Assert.True(v.Trigger());
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.False(v.AttentionReplayPending);

            v.NoteSpawn();
            v.Ended();
            Assert.True(v.AttentionReplayPending);
            Assert.Equal(new[] { "started:pending=False", "ended:pending=True" }, timeline);

            // During the 2 s verdict message and replay pre-roll, AttentionReplayPending stays true.
            host.Then!();
            Assert.True(v.AttentionReplayPending);
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            Assert.False(v.AttentionReplayPending);
            Assert.Equal(new[] { "started:pending=False", "ended:pending=True", "started:pending=False" }, timeline);

            // Second fail triggers mercy: Ended() closes without AttentionReplayPending and never aborts.
            v.NoteSpawn();
            v.Ended();
            Assert.False(v.AttentionReplayPending);
            host.Then!();
            Assert.Equal(new[] { "started:pending=False", "ended:pending=True", "started:pending=False", "ended:pending=False" }, timeline);
        }
        finally
        {
            v.Stop();
            CoreProgression.TrackAttentionCheckProvider = prior;
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = old;
        }
    });

    [Theory]
    [InlineData("trigger-fail")]
    [InlineData("cascade-timeout")]
    [InlineData("force-during-message")]
    [InlineData("stop-during-message")]
    [InlineData("force-during-preroll")]
    public void AttentionReplayPending_aborts_cleanly_with_VideoSequenceAborted(string mode) => With(20, false, () =>
    {
        var s = CoreSettings.Current;
        var old = (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails);
        var prior = CoreProgression.TrackAttentionCheckProvider;
        CoreProgression.TrackAttentionCheckProvider = _ => { };
        var clock = new FakeClock();
        var host = new Host();
        var rain = false;
        var clipList = mode == "trigger-fail" ? new[] { "https://scrolller.com/fail-replay" } : Clips;
        var v = new MandatoryVideoScheduler(host, clock, () => clipList)
        {
            CascadeIsRaining = () => rain
        };
        if (mode == "trigger-fail") v.CachedScrolllerPath = _ => "/cached/first.mp4";
        int aborted = 0;
        v.VideoSequenceAborted += () => { Assert.False(v.AttentionReplayPending); aborted++; };
        try
        {
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = (true, true, true, 3);
            Assert.True(v.Trigger());
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn();
            v.Ended();
            Assert.True(v.AttentionReplayPending);
            Assert.Equal(0, aborted);

            switch (mode)
            {
                case "trigger-fail":
                    v.CachedScrolllerPath = _ => null;
                    host.Then!();
                    break;
                case "cascade-timeout":
                    rain = true;
                    host.Then!();
                    Assert.True(v.AttentionReplayPending);
                    Assert.Equal(0, aborted);
                    clock.Advance(TimeSpan.FromSeconds(91));
                    break;
                case "force-during-message":
                    v.ForceCleanup();
                    break;
                case "stop-during-message":
                    v.Stop();
                    break;
                case "force-during-preroll":
                    host.Then!();
                    Assert.True(v.AttentionReplayPending);
                    v.ForceCleanup();
                    break;
            }

            Assert.False(v.AttentionReplayPending);
            Assert.Equal(1, aborted);
            v.ForceCleanup();
            Assert.Equal(1, aborted);
        }
        finally
        {
            v.Stop();
            CoreProgression.TrackAttentionCheckProvider = prior;
            (s.AttentionChecksEnabled, s.MandatoryVideoReplayAfterFailedCheck, s.MercySystemEnabled, s.MercyAfterFails) = old;
        }
    });
}
