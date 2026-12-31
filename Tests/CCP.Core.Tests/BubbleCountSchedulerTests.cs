using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using Xunit;
using FakeClock = CCP.Core.Tests.PopQuizSchedulerTests.FakeClock;

namespace CCP.Core.Tests;

// BubbleCountScheduler against WPF BubbleCountService: schedule rate, 800 ms lead-in, completion XP
// (duration-scaled, 3-minute cooldown), strict retry with mercy at 3, and panic via CoreEngine.Stop.
[Collection(SessionStatics.Name)]
public sealed class BubbleCountSchedulerTests
{
    private sealed class Host : IBubbleCountHost
    {
        public readonly List<(string Path, int Difficulty, bool Strict, Action<bool> Done)> Shown = new();
        public readonly List<(string Text, Action Then)> Messages = new();
        public int Closes, NoVideoNotices;
        public Action? Closing;
        public readonly List<bool> EffectsHolds = new();
        public void ShowNoVideos() => NoVideoNotices++;
        public void SetEffectsHold(bool hold) => EffectsHolds.Add(hold);
        public double LastVideoDurationSeconds { get; set; } = 60;
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete) => Shown.Add((path, difficulty, strict, onComplete));
        public bool CanPlay { get; set; } = true;
        public bool ThrowOnShow, SkipInShow;
        public Action? Skipped;
        public Action<double>? Duration;
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete, Action onSkipped)
        {
            Skipped = onSkipped;
            if (SkipInShow) onSkipped();
            if (ThrowOnShow) throw new InvalidOperationException("start failed");
            if (!SkipInShow) Show(path, difficulty, strict, onComplete);
        }
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete, Action onSkipped, Action<double> onDuration)
        {
            Duration = onDuration;
            Show(path, difficulty, strict, onComplete, onSkipped);
        }
        public void ShowMessage(string text, int ms, Action then) => Messages.Add((text, then));
        public void CloseAll() { Closes++; Closing?.Invoke(); }
        public bool Feed;
        public Func<bool>? FeedState;
        public bool FeedOwnsTheScreen => FeedState?.Invoke() ?? Feed;
        public bool Other;
        public bool OtherInteractionActive => Other;
    }

    private static void With(bool enabled, bool strict, bool mercy, Action body)
    {
        var s = CoreSettings.Current;
        var (e, f, st, m, d) = (s.BubbleCountEnabled, s.BubbleCountFrequency, s.BubbleCountStrictLock, s.MercySystemEnabled, s.BubbleCountDifficulty);
        (s.BubbleCountEnabled, s.BubbleCountFrequency, s.BubbleCountStrictLock, s.MercySystemEnabled, s.BubbleCountDifficulty) = (enabled, 6, strict, mercy, 2);
        var xp = new List<(double, string)>();
        var prevXp = CoreProgression.AddXPProvider;
        CoreProgression.AddXPProvider = (a, src) => xp.Add((a, src));
        try { body(); }
        finally
        {
            CoreProgression.AddXPProvider = prevXp;
            (s.BubbleCountEnabled, s.BubbleCountFrequency, s.BubbleCountStrictLock, s.MercySystemEnabled, s.BubbleCountDifficulty) = (e, f, st, m, d);
        }
    }

    private static readonly string[] Clips = { "/v/a.mp4", "/v/b.mkv" };

    private sealed class VideoHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1; public int FloatingUp => 0;
        public readonly List<(string Path, bool Strict)> Shown = new();
        public void Show(string path, bool strict) => Shown.Add((path, strict));
        public bool BubbleCountActive => CoreEngine.BubbleCount?.IsBusy == true; // as MandatoryVideoOverlay
        public double CloseAll() => 0;
        public bool HoldMessage;
        public Action? MessageThen;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then)
        {
            if (HoldMessage) MessageThen = then; else then();
        }
    }

    [Fact]
    public void Scheduled_video_waits_without_consuming_library_then_rearms() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { LastVideoDurationSeconds = 7200 };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var videoHost = new VideoHost(); var reads = 0;
        var v = new MandatoryVideoScheduler(videoHost, clock, () => { reads++; return Clips; });
        var previous = CoreEngine.BubbleCount;
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideosEnabled, s.VideosPerHour);
        (s.MandatoryVideosEnabled, s.VideosPerHour) = (true, 60);
        CoreEngine.BubbleCount = b;
        try
        {
            b.Trigger(forceTest: true);
            v.Start();
            clock.Advance(TimeSpan.FromHours(1));
            Assert.False(v.IsPlaying);
            Assert.Equal(0, reads);
            host.Shown[0].Done(true);
            clock.Advance(BubbleCountScheduler.QueuePoll + MandatoryVideoScheduler.PreRoll);
            Assert.Single(videoHost.Shown);
            Assert.Equal(1, reads);
            v.End();
            clock.Advance(TimeSpan.FromHours(1));
            Assert.Equal(2, videoHost.Shown.Count);
        }
        finally
        {
            v.Stop(); b.ForceCleanup(); CoreEngine.BubbleCount = previous;
            (s.MandatoryVideosEnabled, s.VideosPerHour) = saved;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deferred_video_selection_failure_recovers_without_latching(bool running) => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { LastVideoDurationSeconds = 7200 };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var videoHost = new VideoHost(); var reads = 0; var inaccessible = true;
        var v = new MandatoryVideoScheduler(videoHost, clock, () =>
        {
            reads++;
            if (inaccessible) throw new System.IO.IOException("Video folder unavailable");
            return Clips;
        });
        var previous = CoreEngine.BubbleCount;
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideosEnabled, s.VideosPerHour);
        (s.MandatoryVideosEnabled, s.VideosPerHour) = (true, 60);
        CoreEngine.BubbleCount = b;
        try
        {
            b.Trigger(forceTest: true);
            if (running) v.Start();
            else Assert.True(v.Trigger());
            clock.Advance(TimeSpan.FromHours(1));
            Assert.Equal(0, reads);
            host.Shown[0].Done(true);
            Assert.Null(Record.Exception(() => clock.Advance(BubbleCountScheduler.QueuePoll)));
            Assert.Equal(1, reads);
            Assert.False(v.IsPlaying);
            Assert.Empty(videoHost.Shown);
            inaccessible = false;
            clock.Advance(TimeSpan.FromHours(1));
            if (!running)
            {
                Assert.Empty(videoHost.Shown); // failed Test Now must not arm a stopped schedule
                Assert.Equal(1, reads);
                Assert.True(v.Trigger()); // the pending latch was released
                clock.Advance(MandatoryVideoScheduler.PreRoll);
            }
            Assert.Single(videoHost.Shown); // running schedule recovered without another trigger
            Assert.Equal(2, reads);
        }
        finally
        {
            v.Stop(); b.ForceCleanup(); CoreEngine.BubbleCount = previous;
            (s.MandatoryVideosEnabled, s.VideosPerHour) = saved;
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Video_wait_is_cancelled_by_stop_or_panic(bool stop) => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var b = new BubbleCountScheduler(new Host(), clock, () => Clips);
        var host = new VideoHost(); var v = new MandatoryVideoScheduler(host, clock, () => Clips);
        var previous = CoreEngine.BubbleCount;
        CoreEngine.BubbleCount = b;
        try
        {
            b.Trigger(forceTest: true);
            Assert.True(v.Trigger());
            if (stop) v.Stop(); else v.ForceCleanup();
            b.ForceCleanup();
            clock.Advance(TimeSpan.FromHours(1));
            Assert.Empty(host.Shown);
            Assert.False(v.IsPlaying);
            Assert.True(v.Trigger()); // cancelled latch must allow a later explicit request
        }
        finally { v.Stop(); b.ForceCleanup(); CoreEngine.BubbleCount = previous; }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Failed_deferred_attention_retry_finishes_the_run(bool throws, bool flash) => With(true, true, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var videoHost = new VideoHost { HoldMessage = true }; var unavailable = false;
        const string url = "https://cdn.scrolller.com/only.mp4";
        var v = new MandatoryVideoScheduler(videoHost, clock, () =>
        {
            if (unavailable && throws) throw new System.IO.IOException("Video folder unavailable");
            return unavailable ? Array.Empty<string>() : new[] { url };
        }) { CachedScrolllerPath = _ => unavailable ? null : "/cache/only.mp4" };
        var scrolller = (ScrolllerPolicy.Enabled, ScrolllerPolicy.MaxClipShortSide);
        ScrolllerPolicy.Apply(true, null);
        var previous = CoreEngine.BubbleCount;
        var oldRpc = CoreDiscord.ServiceProvider;
        using var rpc = new DiscordRichPresenceService();
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideosEnabled, s.AttentionChecksEnabled, s.FlashEnabled,
            s.BubbleCountPauseEffects, s.DiscordRichPresenceEnabled, s.MercyAfterFails);
        (s.MandatoryVideosEnabled, s.AttentionChecksEnabled, s.FlashEnabled,
            s.BubbleCountPauseEffects, s.DiscordRichPresenceEnabled, s.MercyAfterFails) = (true, true, flash, false, false, 3);
        CoreEngine.BubbleCount = b;
        CoreDiscord.ServiceProvider = () => rpc;
        try
        {
            v.Start();
            if (flash) CoreFlash.Start();
            Assert.True(v.Trigger(true));
            clock.Advance(MandatoryVideoScheduler.PreRoll);
            v.NoteSpawn(); v.Ended(); // missed target, verdict message still up
            Assert.Equal(1, v.Penalties);
            Assert.False(CoreFlash.IsRunning);
            b.Trigger(forceTest: true); // the game takes the screen inside the verdict gap
            clock.Advance(BubbleCountScheduler.LeadIn);
            videoHost.MessageThen!();
            unavailable = true;
            clock.Advance(BubbleCountScheduler.QueuePoll * 2); // marker must survive repeated polls
            Assert.Equal(1, v.Penalties);
            host.Shown[0].Done(true);
            Assert.Null(Record.Exception(() => clock.Advance(BubbleCountScheduler.QueuePoll)));
            Assert.Equal(0, v.Penalties);
            Assert.Equal(flash, CoreFlash.IsRunning);
            if (flash) Assert.Equal("Flash training", rpc.CurrentDetails);
            else Assert.Equal("Browsing", rpc.CurrentState);
            Assert.Single(videoHost.Shown);
            unavailable = false;
            clock.Advance(TimeSpan.FromHours(1));
            Assert.Equal(2, videoHost.Shown.Count); // AfterEnd also rearmed the schedule
            Assert.Equal(0, v.Penalties);
        }
        finally
        {
            v.Stop(); b.ForceCleanup(); CoreFlash.Stop();
            CoreEngine.BubbleCount = previous; CoreDiscord.ServiceProvider = oldRpc;
            ScrolllerPolicy.Apply(scrolller.Enabled, scrolller.MaxClipShortSide);
            (s.MandatoryVideosEnabled, s.AttentionChecksEnabled, s.FlashEnabled,
                s.BubbleCountPauseEffects, s.DiscordRichPresenceEnabled, s.MercyAfterFails) = saved;
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TerminalResultRaisesOnlyItsEvent(bool success) => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        using var game = new BubbleCountScheduler(host, clock, () => Clips);
        int wins = 0, losses = 0;
        game.GameCompleted += () => wins++; game.GameFailed += () => losses++;
        game.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        host.Shown[0].Done(success); host.Shown[0].Done(success);
        Assert.Equal(success ? 1 : 0, wins);
        Assert.Equal(success ? 0 : 1, losses);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StrictLossAnnouncesOnlyAtMercyOrMissingRetry(bool missingRetry) => With(true, true, true, () =>
    {
        var clock = new FakeClock(); var host = new Host(); int picks = 0;
        using var game = new BubbleCountScheduler(host, clock, () => missingRetry && picks++ > 0 ? Array.Empty<string>() : new[] { Clips[0] });
        var old = CoreSettings.Current.MercyAfterFails; CoreSettings.Current.MercyAfterFails = 2;
        int losses = 0; game.GameFailed += () => losses++;
        try
        {
            game.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
            host.Shown[0].Done(false); Assert.Equal(0, losses);
            host.Messages[0].Then();
            if (!missingRetry)
            {
                host.Shown[1].Done(false); Assert.Equal(0, losses);
                host.Messages[1].Then();
            }
            Assert.Equal(1, losses);
            host.Messages[^1].Then();
            Assert.Equal(1, losses);
        }
        finally { CoreSettings.Current.MercyAfterFails = old; }
    });

    [Theory]
    [InlineData("blocked")]
    [InlineData("skipped")]
    [InlineData("throw")]
    [InlineData("skip-then-throw")]
    [InlineData("library-throw")]
    public void RetryStartupFailureRaisesOneFinalLoss(string failure) => With(true, true, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); var picks = 0;
        using var game = new BubbleCountScheduler(host, clock, () =>
            failure == "library-throw" && picks++ > 0 ? throw new InvalidOperationException("library failed") : new[] { Clips[0] });
        int losses = 0; game.GameFailed += () => losses++;
        game.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        var first = host.Shown[0].Done; first(false);
        Assert.Equal(0, losses);
        host.CanPlay = failure != "blocked";
        host.ThrowOnShow = failure is "throw" or "skip-then-throw";
        host.SkipInShow = failure == "skip-then-throw";
        host.Messages[0].Then();
        if (failure == "skipped") host.Skipped!();
        Assert.False(game.IsBusy); Assert.Equal(1, losses);
        host.Messages[0].Then(); host.Skipped?.Invoke(); first(false);
        Assert.Equal(1, losses);
    });

    [Theory]
    [InlineData("blocked")]
    [InlineData("skipped")]
    [InlineData("throw")]
    [InlineData("skip-then-throw")]
    [InlineData("library-throw")]
    public void InitialStartupFailureIsSilent(string failure) => With(true, true, false, () =>
    {
        var clock = new FakeClock();
        var host = new Host { CanPlay = failure != "blocked", ThrowOnShow = failure is "throw" or "skip-then-throw", SkipInShow = failure == "skip-then-throw" };
        using var game = new BubbleCountScheduler(host, clock, () =>
            failure == "library-throw" ? throw new InvalidOperationException("library failed") : Clips);
        int losses = 0; game.GameFailed += () => losses++;
        game.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        if (failure == "skipped") host.Skipped!();
        Assert.False(game.IsBusy); Assert.Equal(0, losses);
        host.Skipped?.Invoke(); Assert.Equal(0, losses);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PanicDuringRetrySelectionStopsTheRound(bool empty) => With(true, true, false, () =>
    {
        var clock = new FakeClock(); var host = new Host(); int picks = 0;
        BubbleCountScheduler? game = null;
        game = new BubbleCountScheduler(host, clock, () =>
        {
            if (picks++ == 0) return new[] { Clips[0] };
            game!.ForceCleanup();
            return empty ? Array.Empty<string>() : new[] { Clips[0] };
        });
        using (game)
        {
            int losses = 0; game.GameFailed += () => losses++;
            game.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
            host.Shown[0].Done(false); host.Messages[0].Then();
            Assert.False(game.IsBusy); Assert.Equal(0, losses); Assert.Single(host.Shown);
        }
    });

    [Fact]
    public void PanicSuppressesLateRetrySkip() => With(true, true, false, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        using var game = new BubbleCountScheduler(host, clock, () => Clips);
        int losses = 0; game.GameFailed += () => losses++;
        game.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        host.Shown[0].Done(false); host.Messages[0].Then();
        var skipped = host.Skipped!;
        game.ForceCleanup(); skipped();
        Assert.False(game.IsBusy); Assert.Equal(0, losses);
    });

    [Fact]
    public void PanicIgnoresCompletionRaisedWhileClosingAStrictRound() => With(true, true, true, () =>
    {
        var clock = new FakeClock();
        var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Trigger(forceTest: true);
        clock.Advance(BubbleCountScheduler.LeadIn);
        var game = Assert.Single(host.Shown);
        bool? busyDuringClose = null;
        host.Closing = () => { busyDuringClose = b.IsBusy; game.Done(false); };
        b.ForceCleanup();
        Assert.False(busyDuringClose);
        Assert.False(b.IsBusy);
        Assert.Empty(host.Messages);
        clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Single(host.Shown);
    });

    [Fact]
    public void Stuck_game_expires_after_duration_and_buffer_without_xp() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { LastVideoDurationSeconds = 300 };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var xp = new List<double>(); CoreProgression.AddXPProvider = (amount, _) => xp.Add(amount);
        b.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        clock.Advance(TimeSpan.FromSeconds(449));
        Assert.True(b.IsBusy); Assert.Equal(0, host.Closes);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(b.IsBusy); Assert.Equal(1, host.Closes); Assert.Empty(xp);
        host.Shown[0].Done(true); Assert.Empty(xp);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Late_duration_extends_only_its_active_game(bool strict) => With(true, strict, false, () =>
    {
        var clock = new FakeClock(); var host = new Host { LastVideoDurationSeconds = 30 };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        var oldDuration = host.Duration!;
        clock.Advance(TimeSpan.FromSeconds(100)); oldDuration(600);
        clock.Advance(TimeSpan.FromSeconds(749)); Assert.True(b.IsBusy); Assert.Equal(0, host.Closes);
        clock.Advance(TimeSpan.FromSeconds(1)); Assert.False(b.IsBusy); Assert.Equal(1, host.Closes);
        b.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        oldDuration(600); // the previous game's late event cannot extend this round
        clock.Advance(TimeSpan.FromSeconds(300)); Assert.False(b.IsBusy); Assert.Equal(2, host.Closes);
    });

    [Fact]
    public void Strict_retry_rearms_ceiling() => With(true, true, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        clock.Advance(TimeSpan.FromSeconds(290)); host.Shown[0].Done(false);
        host.Messages[0].Then();
        clock.Advance(TimeSpan.FromSeconds(299)); Assert.True(b.IsBusy);
        clock.Advance(TimeSpan.FromSeconds(1)); Assert.False(b.IsBusy); Assert.Equal(1, host.Closes);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ended_round_cannot_expire_its_replacement(bool panic) => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        clock.Advance(TimeSpan.FromSeconds(290));
        if (panic) b.ForceCleanup(); else host.Shown[0].Done(true);
        b.Trigger(true); clock.Advance(BubbleCountScheduler.LeadIn);
        clock.Advance(TimeSpan.FromSeconds(11)); Assert.True(b.IsBusy);
        b.ForceCleanup();
    });

    [Fact]
    public void Rules_match_wpf()
    {
        Assert.Equal(360, BubbleCountScheduler.NextIntervalSeconds(100, 0.5));    // clamped to 10/h
        Assert.Equal(2880, BubbleCountScheduler.NextIntervalSeconds(1, 0));        // 3600 * 0.8
        Assert.Equal(100, BubbleCountScheduler.ScaleXpByDuration(100, 90));
        Assert.Equal(50, BubbleCountScheduler.ScaleXpByDuration(100, 30));
        Assert.Equal(10, BubbleCountScheduler.ScaleXpByDuration(100, 1));          // 10% floor
        Assert.Equal(5, BubbleCountScheduler.TargetBubbles(BubbleCountScheduler.Difficulty.Medium, 30, 0.5));
        Assert.Equal(16, BubbleCountScheduler.TargetBubbles(BubbleCountScheduler.Difficulty.Hard, 60, 0.5));
        Assert.Equal(3, BubbleCountScheduler.TargetBubbles(BubbleCountScheduler.Difficulty.Easy, 5, 0));  // min 3
    }

    [Fact]
    public void Schedule_lead_in_and_xp_cooldown() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { LastVideoDurationSeconds = 30 };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var xp = new List<double>();
        CoreProgression.AddXPProvider = (a, _) => xp.Add(a);
        var held = 0;
        CoreBubbles.PauseAction = () => held++;
        CoreBubbles.ResumeAction = () => held--;
        var freezes = 0;
        CoreSubliminal.BambiFreezeProvider = () => freezes++;
        b.Start();
        clock.Advance(TimeSpan.FromSeconds(479));              // 6/h: 480-720 s
        Assert.False(b.IsBusy);
        Assert.Equal(0, freezes);
        clock.Advance(TimeSpan.FromSeconds(242));
        Assert.True(b.IsBusy);
        Assert.Equal(1, freezes);                              // WPF :353: Bambi Freeze with the game
        clock.Advance(TimeSpan.FromSeconds(0.8));              // lead-in
        CoreSubliminal.BambiFreezeProvider = null;
        var game = Assert.Single(host.Shown);
        Assert.Equal(2, game.Difficulty);
        Assert.Equal(1, held);                                 // WPF PauseAndClear: ambient bubbles held
        game.Done(true);
        Assert.False(b.IsBusy);
        Assert.Equal(0, held);                                 // and resumed
        Assert.Equal(new[] { 50.0 }, xp);                      // 100 scaled by a 30 s clip

        b.Trigger(forceTest: true);
        clock.Advance(TimeSpan.FromSeconds(1));
        host.Shown[1].Done(true);
        Assert.Single(xp);                                     // inside the 3-minute cooldown
        CoreBubbles.PauseAction = CoreBubbles.ResumeAction = null;
    });

    [Fact]
    public void Strict_failure_retries_then_mercy_after_three() => With(true, true, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Trigger(forceTest: true);
        clock.Advance(TimeSpan.FromSeconds(1));
        for (int i = 0; i < 2; i++)
        {
            host.Shown[^1].Done(false);
            Assert.Equal("WRONG!\nWATCH AGAIN", host.Messages[^1].Text);
            host.Messages[^1].Then();
            Assert.True(host.Shown[^1].Strict);                // the rewatch is always strict
        }
        Assert.Equal(3, host.Shown.Count);
        host.Shown[^1].Done(false);
        Assert.Equal("BAMBI GETS MERCY", host.Messages[^1].Text);
        Assert.True(b.IsBusy);
        host.Messages[^1].Then();
        Assert.False(b.IsBusy);
        Assert.Equal(3, host.Shown.Count);
    });

    [Theory]
    [InlineData("clip")]
    [InlineData("retry")]
    [InlineData("mercy")]
    public void Old_callbacks_cannot_change_a_new_round_after_cleanup(string phase) => With(true, true, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var oldThreshold = CoreSettings.Current.MercyAfterFails;
        CoreSettings.Current.MercyAfterFails = 2;
        try
        {
            b.Trigger(forceTest: true);
            clock.Advance(TimeSpan.FromSeconds(1));
            Action stale;
            if (phase == "clip") stale = () => host.Shown[0].Done(false);
            else
            {
                host.Shown[0].Done(false);
                if (phase == "mercy")
                {
                    host.Messages[0].Then();
                    host.Shown[1].Done(false);
                }
                stale = host.Messages[^1].Then;
            }
            b.ForceCleanup();
            b.Trigger(forceTest: true);
            clock.Advance(TimeSpan.FromSeconds(1));
            var shown = host.Shown.Count;
            var messages = host.Messages.Count;
            stale();
            Assert.True(b.IsBusy);
            Assert.Equal(shown, host.Shown.Count);
            Assert.Equal(messages, host.Messages.Count);
        }
        finally { b.ForceCleanup(); CoreSettings.Current.MercyAfterFails = oldThreshold; }
    });

    /// <summary>#1145: the Mercy picker moves the threshold (here 2 wrong tries).</summary>
    [Fact]
    public void Mercy_comes_after_the_picked_number_of_fails() => With(true, true, true, () =>
    {
        var s = CoreSettings.Current;
        var saved = s.MercyAfterFails;
        s.MercyAfterFails = 2;
        try
        {
            var clock = new FakeClock(); var host = new Host();
            var b = new BubbleCountScheduler(host, clock, () => Clips);
            b.Trigger(forceTest: true);
            clock.Advance(TimeSpan.FromSeconds(1));
            host.Shown[^1].Done(false);
            Assert.Equal("WRONG!\nWATCH AGAIN", host.Messages[^1].Text);
            host.Messages[^1].Then();
            host.Shown[^1].Done(false);
            Assert.Equal("BAMBI GETS MERCY", host.Messages[^1].Text);
            Assert.Equal(2, host.Shown.Count);
        }
        finally { s.MercyAfterFails = saved; }
    });

    [Fact]
    public void Native_start_skip_releases_strict_game_without_retry() => With(true, true, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var scheduler = new BubbleCountScheduler(host, clock, () => Clips);
        scheduler.Trigger(forceTest: true);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(scheduler.IsBusy);
        host.Skipped!();
        Assert.False(scheduler.IsBusy);
        Assert.Empty(host.Messages);
        host.Shown[0].Done(false);
        Assert.Empty(host.Messages);
    });

    [Fact]
    public void Non_strict_failure_ends_and_disabled_drops_scheduled_games() => With(false, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Start();                                             // disabled: never runs
        Assert.False(b.IsRunning);
        b.Trigger(forceTest: true);                            // the Test button ignores the flag
        clock.Advance(TimeSpan.FromSeconds(1));
        host.Shown[0].Done(false);
        Assert.False(b.IsBusy);
        Assert.Empty(host.Messages);
    });

    [Fact]
    public void Panic_engine_stop_closes_the_game_and_a_late_answer_is_ignored() => With(true, true, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var prev = CoreEngine.BubbleCount;
        CoreEngine.BubbleCount = b;
        try
        {
            b.Trigger(forceTest: true);
            clock.Advance(TimeSpan.FromSeconds(1));
            CoreEngine.Stop();
            Assert.Equal(1, host.Closes);
            Assert.False(b.IsBusy);
            host.Shown[0].Done(false);                         // the closing window's own callback
            Assert.Empty(host.Messages);                       // no strict retry after panic

            b.Trigger(forceTest: true);                        // panic during the lead-in
            CoreEngine.Stop();
            clock.Advance(TimeSpan.FromSeconds(5));
            Assert.Single(host.Shown);
        }
        finally { CoreEngine.BubbleCount = prev; }
    });

    /// <summary>WPF TriggerGame :321: a game due over a video / lock card queues and plays once it
    /// ends; panic drops the queued game.</summary>
    [Fact]
    public void Game_waits_for_another_interaction_and_panic_drops_it() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Other = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Start();
        clock.Advance(TimeSpan.FromSeconds(721));              // scheduled game falls due
        Assert.True(b.IsQueued);
        Assert.False(b.IsBusy);
        clock.Advance(TimeSpan.FromSeconds(30));               // the video is still playing
        Assert.Empty(host.Shown);
        host.Other = false;                                    // the video ends
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(b.IsBusy);
        clock.Advance(BubbleCountScheduler.LeadIn);
        Assert.Single(host.Shown);
        host.Shown[0].Done(true);

        host.Other = true;
        b.Trigger(forceTest: true);
        Assert.True(b.IsQueued);
        b.ForceCleanup();                                      // panic
        host.Other = false;
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(b.IsQueued);
        Assert.Single(host.Shown);
        b.Stop();
    });

    /// <summary>WPF TriggerGame :260/:277: a queued game replayed after Stop, or after the card
    /// was switched off, is dropped.</summary>
    [Fact]
    public void Queued_game_drops_after_stop_or_card_off() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Other = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        b.Start();
        clock.Advance(TimeSpan.FromSeconds(721));
        Assert.True(b.IsQueued);
        b.Stop();
        host.Other = false;
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(b.IsBusy);
        Assert.Empty(host.Shown);

        host.Other = true;
        b.Start();
        clock.Advance(TimeSpan.FromSeconds(721));
        Assert.True(b.IsQueued);
        CoreSettings.Current.BubbleCountEnabled = false;       // the card toggle
        host.Other = false;
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.False(b.IsBusy);
        Assert.Empty(host.Shown);
        b.Stop();
    });

    [Fact]
    public void Empty_library_tells_once_per_launch_and_on_every_test() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Array.Empty<string>());
        try
        {
            b.Start();
            b.Trigger();
            clock.Advance(BubbleCountScheduler.LeadIn);
            Assert.False(b.IsBusy);
            Assert.Equal(1, host.NoVideoNotices);
            b.Trigger();
            clock.Advance(BubbleCountScheduler.LeadIn);
            Assert.Equal(1, host.NoVideoNotices);
            b.Stop();
            b.Start();
            b.Trigger();
            clock.Advance(BubbleCountScheduler.LeadIn);
            Assert.Equal(1, host.NoVideoNotices); // once per launch, not per engine start
            for (var i = 0; i < 2; i++)
            {
                b.Trigger(forceTest: true);
                clock.Advance(BubbleCountScheduler.LeadIn);
            }
            Assert.Equal(3, host.NoVideoNotices);
            Assert.Empty(host.Messages); // strict retry messages are not used for missing clips
            Assert.Empty(host.Shown);
        }
        finally { b.Stop(); b.ForceCleanup(); }
    });

    [Fact]
    public void Effects_hold_is_opt_in_latched_and_spans_strict_retries() => With(true, true, true, () =>
    {
        var s = CoreSettings.Current;
        var saved = s.BubbleCountPauseEffects;
        var flashWasRunning = CoreFlash.IsRunning;
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            CoreFlash.Start();
            s.BubbleCountPauseEffects = false;
            b.Trigger(forceTest: true);
            Assert.True(CoreFlash.IsRunning);
            Assert.Empty(host.EffectsHolds);
            b.ForceCleanup();

            s.BubbleCountPauseEffects = true;
            b.Trigger(forceTest: true);
            Assert.False(CoreFlash.IsRunning); // hold starts before the freeze lead-in
            Assert.Equal(new[] { true }, host.EffectsHolds);
            s.BubbleCountPauseEffects = false; // takes effect next round, never mid-round
            clock.Advance(BubbleCountScheduler.LeadIn);
            host.Shown[^1].Done(false);
            Assert.Equal(new[] { true }, host.EffectsHolds); // WRONG! WATCH AGAIN still holds
            host.Messages[^1].Then();
            host.Shown[^1].Done(true);
            Assert.Equal(new[] { true, false }, host.EffectsHolds);
            Assert.False(CoreFlash.IsRunning); // engine is stopped: Test Now must not start it
            b.ForceCleanup();
            Assert.Equal(2, host.EffectsHolds.Count); // release is idempotent
        }
        finally
        {
            b.ForceCleanup(); s.BubbleCountPauseEffects = saved;
            if (flashWasRunning) CoreFlash.Start(); else CoreFlash.Stop();
        }
    });

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    public void Flashes_resume_only_after_a_normal_end_if_previously_running_and_still_enabled(
        bool wasRunning, bool normalEnd, bool enabledAtEnd, bool resumes) => With(true, false, true, () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.BubbleCountPauseEffects, s.FlashEnabled, s.AudioOnlySession, s.TotalSessions);
        var oldStopped = CoreEngine.StoppedHook;
        var oldBubble = CoreEngine.BubbleCount;
        var flashWasRunning = CoreFlash.IsRunning;
        var clock = new FakeClock(); var host = new Host();
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            CoreEngine.StoppedHook = null;
            CoreEngine.BubbleCount = b;
            s.AudioOnlySession = true; // no ambient services are started in this test
            s.BubbleCountPauseEffects = s.FlashEnabled = true;
            CoreEngine.Start();
            if (wasRunning) CoreFlash.Start(); else CoreFlash.Stop();
            b.Trigger(forceTest: true);
            Assert.False(CoreFlash.IsRunning);
            clock.Advance(BubbleCountScheduler.LeadIn);
            s.FlashEnabled = enabledAtEnd;
            if (normalEnd) host.Shown[^1].Done(true);
            else b.ForceCleanup(); // engine still true here, as it is during CoreEngine.Stop
            Assert.Equal(resumes, CoreFlash.IsRunning);
            Assert.Equal(new[] { true, false }, host.EffectsHolds);
        }
        finally
        {
            CoreEngine.Stop();
            CoreEngine.StoppedHook = oldStopped;
            CoreEngine.BubbleCount = oldBubble;
            (s.BubbleCountPauseEffects, s.FlashEnabled, s.AudioOnlySession, s.TotalSessions) = saved;
            if (flashWasRunning) CoreFlash.Start(); else CoreFlash.Stop();
        }
    });


    [Fact]
    public void Feed_defer_coalesces_and_replays_after_the_feed_leaves() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Feed = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        var oldFreeze = CoreSubliminal.BambiFreezeProvider;
        var freezes = 0;
        CoreSubliminal.BambiFreezeProvider = () => freezes++;
        try
        {
            b.Start();
            b.Trigger(); b.Trigger();
            clock.Advance(TimeSpan.FromSeconds(89));
            Assert.False(b.IsBusy);
            Assert.Equal(0, freezes);
            host.Feed = false;
            clock.Advance(TimeSpan.FromMilliseconds(500));
            Assert.True(b.IsBusy);
            Assert.Equal(1, freezes);
            clock.Advance(BubbleCountScheduler.LeadIn);
            Assert.Single(host.Shown);
        }
        finally { b.Stop(); b.ForceCleanup(); CoreSubliminal.BambiFreezeProvider = oldFreeze; }
    });

    [Fact]
    public void Test_now_deferred_by_feed_survives_service_stop() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Feed = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            b.Start();
            b.Trigger(forceTest: true);
            b.Stop();
            host.Feed = false;
            clock.Advance(TimeSpan.FromMilliseconds(500) + BubbleCountScheduler.LeadIn);
            Assert.Single(host.Shown);
        }
        finally { b.ForceCleanup(); }
    });

    [Fact]
    public void Stop_releases_feed_latch_for_test_now_while_old_poll_survives() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Feed = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            b.Start(); b.Trigger(); // scheduled game parks first
            b.Stop();
            CoreSettings.Current.BubbleCountEnabled = false;
            b.Trigger(forceTest: true);
            clock.Advance(TimeSpan.FromMilliseconds(500)); // both polls remain while feed is visible
            host.Feed = false;
            clock.Advance(TimeSpan.FromMilliseconds(500) + BubbleCountScheduler.LeadIn);
            Assert.Single(host.Shown); // the old scheduled replay drops; Test Now plays
        }
        finally { b.ForceCleanup(); }
    });

    [Fact]
    public void Old_feed_poll_expiry_does_not_cancel_a_new_test_poll() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Feed = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            b.Start(); b.Trigger();
            clock.Advance(TimeSpan.FromSeconds(89));
            b.Stop(); b.Trigger(forceTest: true);
            clock.Advance(TimeSpan.FromSeconds(1)); // old poll expires, new poll still has time
            host.Feed = false;
            clock.Advance(TimeSpan.FromMilliseconds(500) + BubbleCountScheduler.LeadIn);
            Assert.Single(host.Shown);
        }
        finally { b.ForceCleanup(); }
    });

    [Fact]
    public void Force_cleanup_cancels_all_feed_polls_after_stop() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Feed = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            b.Trigger(forceTest: true); b.Stop(); b.Trigger(forceTest: true);
            b.ForceCleanup(); host.Feed = false;
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.Empty(host.Shown);
            Assert.False(b.IsBusy);
        }
        finally { b.ForceCleanup(); }
    });

    [Theory]
    [InlineData("expiry")]
    [InlineData("stop")]
    [InlineData("disabled")]
    [InlineData("panic")]
    public void Deferred_feed_game_drops_when_its_reason_expires(string reason) => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Feed = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            b.Start(); b.Trigger();
            Assert.False(b.IsBusy);
            if (reason == "expiry") clock.Advance(TimeSpan.FromSeconds(90));
            if (reason == "stop") b.Stop();
            if (reason == "disabled") CoreSettings.Current.BubbleCountEnabled = false;
            if (reason == "panic") b.ForceCleanup();
            host.Feed = false;
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.False(b.IsBusy);
            Assert.Empty(host.Shown);
            b.Trigger(forceTest: true); // none of these paths leaves the defer latch stuck
            clock.Advance(BubbleCountScheduler.LeadIn);
            Assert.Single(host.Shown);
        }
        finally { b.Stop(); b.ForceCleanup(); }
    });


    [Theory]
    [InlineData(0, 0, "bubblecount_no_videos")]
    [InlineData(2, 0, "bubblecount_no_videos_packs_off")]
    [InlineData(2, 1, "bubblecount_no_videos")]
    public void Empty_library_advice_accounts_for_inactive_packs(int installed, int active, string key) =>
        Assert.Equal(key, BubbleCountScheduler.NoVideosMessageKey(installed, active));

    [Fact]
    public void Feed_returning_during_replay_inherits_the_original_deadline() => With(true, false, true, () =>
    {
        var clock = new FakeClock(); var host = new Host { Feed = true };
        var b = new BubbleCountScheduler(host, clock, () => Clips);
        try
        {
            b.Start(); b.Trigger();
            clock.Advance(TimeSpan.FromSeconds(89));
            var reads = 0;
            host.FeedState = () => ++reads != 1; // clear at the poll; back by Trigger's recheck
            clock.Advance(TimeSpan.FromMilliseconds(500));
            Assert.False(b.IsBusy);
            clock.Advance(TimeSpan.FromMilliseconds(500)); // original 90 s ceiling, not 179.5 s
            host.FeedState = null; host.Feed = false;
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.False(b.IsBusy);
            Assert.Empty(host.Shown);
        }
        finally { b.Stop(); b.ForceCleanup(); }
    });

    // WPF BubbleCountService.RefillVideoLists (BubbleCountService.cs:877): six kinds only, though the mandatory video
    // deals .m4v, .ts and the rest too.
    [Fact]
    public void The_local_library_deals_only_wpfs_six_video_kinds()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-bc-lib-");
        var old = CorePaths.EffectiveAssetsProvider;
        try
        {
            var videos = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dir.FullName, "videos")).FullName;
            foreach (var n in new[] { "a.mp4", "b.WEBM", "c.avi", "d.mkv", "e.mov", "f.wmv", "g.m4v", "h.ts", "i.flv", "j.mpg" })
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(videos, n), new byte[] { 0 });
            CorePaths.EffectiveAssetsProvider = () => dir.FullName;
            Assert.Equal(10, MandatoryVideoScheduler.LocalLibrary().Count);
            var dealt = BubbleCountScheduler.LocalLibrary();
            Assert.Equal(new[] { "a.mp4", "b.WEBM", "c.avi", "d.mkv", "e.mov", "f.wmv" },
                dealt.Select(System.IO.Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal));
        }
        finally
        {
            CorePaths.EffectiveAssetsProvider = old;
            dir.Delete(true);
        }
    }
}
