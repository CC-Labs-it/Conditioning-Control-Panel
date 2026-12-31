using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Video;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Parity lane M14: Scrolller credit outro card on mandatory video overlays (WPF
/// VideoService.Browser.cs:650-730, VideoService.FloatingInstances.cs:700-727, player.css:179-203).
/// </summary>
public sealed class MandatoryVideoCreditOutroTests
{
    private const string CachedClip = "/cache/credit-outro-test.mp4";

    [Fact]
    public Task CreditedClipShowsOutroNearEndWithAttributionHidesBadgeAndHoldsRemainingTime() => RunClip(
        sub: "gifs", durationMs: 20_000, body: ctx =>
    {
        var surface = Assert.Single(ctx.Overlay.Surfaces);
        var card = Assert.Single(ctx.Overlay.CreditOutros);
        var root = Assert.IsType<Panel>(surface.Window.Content);
        var badgeButton = Assert.Single(root.Children.OfType<Button>());
        var badge = Assert.IsType<ScrolllerCreditBadge>(badgeButton.Content);

        // Attribution fields and z-order (under attention layer, scrim always click-through).
        Assert.Equal("via", card.ViaLine.Text);
        Assert.Equal("Scrolller", card.MarkLine.Text);
        Assert.True(card.SubLine.IsVisible);
        Assert.Equal("r/gifs", card.SubLine.Text);
        Assert.Equal("scrolller.com/r/gifs", card.SiteLine.Text);
        Assert.Equal("via Scrolller r/gifs", AutomationProperties.GetName(card));
        Assert.True(root.Children.IndexOf(card) < root.Children.IndexOf(surface.Layer));
        Assert.False(card.Scrim.IsHitTestVisible);

        // Hidden during main playback; corner badge is visible.
        Assert.False(card.IsVisible);
        Assert.False(card.Shown);
        Assert.False(card.Card.IsHitTestVisible);
        Assert.True(badge.Shown);

        // At 15 s of a 20 s clip: still before the 2.5 s lead window.
        ctx.SetProgress(15_000);
        ctx.Overlay.GuardTick();
        Assert.False(ctx.Overlay.CreditOutroShown);
        Assert.False(card.IsVisible);

        // At 17.5 s (2.5 s left): outro card appears, corner badge hides.
        ctx.SetProgress(17_500);
        ctx.Overlay.GuardTick();
        Assert.True(ctx.Overlay.CreditOutroShown);
        Assert.True(card.IsVisible);
        Assert.True(card.Shown);
        Assert.Equal(TimeSpan.FromMilliseconds(MandatoryVideoOverlay.CreditOutroCard.FadeMs),
            Assert.IsType<global::Avalonia.Animation.DoubleTransition>(Assert.Single(card.Transitions!)).Duration);
        Assert.True(card.Card.IsHitTestVisible);
        Assert.Equal(TextDecorations.Underline, card.SiteLine.TextDecorations);
        Assert.Equal(new Cursor(StandardCursorType.Hand).ToString(), card.Card.Cursor?.ToString());
        Assert.False(badge.Shown);
        Assert.False(badgeButton.IsHitTestVisible);

        // Picture ends 1500 ms after card appeared: holds only the remaining 1000 ms.
        ctx.Clock.AdvanceMs(1500);
        ctx.Overlay.OnPrimaryPictureEnded();
        Assert.True(ctx.Overlay.CreditOutroHolding);
        Assert.True(ctx.Scheduler.IsPlaying);
        var hold = Assert.Single(ctx.OutroTimers);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), hold.Delay);

        // Hold completes -> clip finishes cleanly.
        hold.Fire();
        Dispatcher.UIThread.RunJobs();
        Assert.False(ctx.Scheduler.IsPlaying);
        Assert.False(ctx.Overlay.CreditOutroHolding);
        Assert.Empty(ctx.Overlay.CreditOutros);
        Assert.Empty(ctx.Overlay.Windows);
    });

    [Fact]
    public Task UnknownDurationCreditedClipHoldsFullOutroAfterEndAndOpensQueuedLinkOnce() => RunClip(
        sub: "test_sub", durationMs: 0, body: ctx =>
    {
        var card = Assert.Single(ctx.Overlay.CreditOutros);
        ctx.SetProgress(5000);
        ctx.Overlay.GuardTick();
        Assert.False(ctx.Overlay.CreditOutroShown);

        // Queue link before picture end -> tick appears on outro card too.
        ctx.Overlay.CreditPressed(ctx.Path);
        Assert.True(card.Tick.IsVisible);
        Assert.Empty(ctx.OpenedLinks);

        // Picture ends: queued link opens immediately, card shows for full 2500 ms, grace pause is refused.
        ctx.Overlay.OnPrimaryPictureEnded();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "https://scrolller.com/r/test_sub" }, ctx.OpenedLinks);
        Assert.True(ctx.Overlay.CreditOutroShown);
        Assert.True(ctx.Overlay.CreditOutroHolding);
        Assert.True(card.IsVisible);
        Assert.False(ctx.Overlay.TryGracePause(fromPanicKey: false));
        var hold = Assert.Single(ctx.OutroTimers);
        Assert.Equal(TimeSpan.FromMilliseconds(CreditOutroTimingRules.OutroMs), hold.Delay);

        // Duplicate press during hold never opens a second tab.
        ctx.Overlay.CreditPressed(ctx.Path);
        hold.Fire();
        Dispatcher.UIThread.RunJobs();
        Assert.Single(ctx.OpenedLinks);
        Assert.False(ctx.Scheduler.IsPlaying);
    });

    [Fact]
    public Task UncreditedLocalClipNeverCreatesOrShowsOutroAndEndsImmediately() => RunClip(
        sub: null, durationMs: 10_000, localPath: "/local/plain-clip.mp4", body: ctx =>
    {
        var surface = Assert.Single(ctx.Overlay.Surfaces);
        var root = Assert.IsType<Panel>(surface.Window.Content);
        Assert.Empty(ctx.Overlay.CreditOutros);
        Assert.Empty(root.Children.OfType<MandatoryVideoOverlay.CreditOutroCard>());

        ctx.SetProgress(9500);
        ctx.Overlay.GuardTick();
        Assert.False(ctx.Overlay.CreditOutroShown);

        ctx.Overlay.OnPrimaryPictureEnded();
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(ctx.OutroTimers);
        Assert.False(ctx.Overlay.CreditOutroHolding);
        Assert.False(ctx.Scheduler.IsPlaying);
    });

    [Fact]
    public Task StrictLockOfflineModeLockdownAndInvalidSubKeepOutroClickThroughAndRefuseUrls() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        // OfflineMode: attribution still shows, card is click-through, URL never opens.
        await RunClip(sub: "gifs", durationMs: 10_000, offlineMode: true, body: ctx =>
        {
            var card = Assert.Single(ctx.Overlay.CreditOutros);
            ctx.SetProgress(8000);
            ctx.Overlay.GuardTick();
            Assert.True(card.IsVisible);
            Assert.False(card.Clickable);
            Assert.False(card.Card.IsHitTestVisible);
            Assert.Null(card.Card.Cursor);
            Assert.Null(card.SiteLine.TextDecorations);
            ctx.Overlay.CreditPressed(ctx.Path);
            ctx.Overlay.OnPrimaryPictureEnded();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(ctx.OpenedLinks);
        });

        // Strict clip: attribution still shows, card is click-through, URL never opens.
        await RunClip(sub: "gifs", durationMs: 10_000, strict: true, body: ctx =>
        {
            var card = Assert.Single(ctx.Overlay.CreditOutros);
            ctx.SetProgress(8000);
            ctx.Overlay.GuardTick();
            Assert.True(card.IsVisible);
            Assert.False(card.Clickable);
            Assert.False(card.Card.IsHitTestVisible);
            ctx.Overlay.CreditPressed(ctx.Path);
            ctx.Overlay.OnPrimaryPictureEnded();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(ctx.OpenedLinks);
        });

        // Active Lockdown: card is click-through and refuses URL open.
        var prevLockdown = LockdownService.Current;
        var lockdown = LockdownService.Current = new LockdownService();
        try
        {
            lockdown.Activate(TimeSpan.FromMinutes(15));
            await RunClip(sub: "gifs", durationMs: 10_000, body: ctx =>
            {
                var card = Assert.Single(ctx.Overlay.CreditOutros);
                ctx.SetProgress(8000);
                ctx.Overlay.GuardTick();
                Assert.True(card.IsVisible);
                Assert.False(card.Clickable);
                Assert.False(card.Card.IsHitTestVisible);
                ctx.Overlay.CreditPressed(ctx.Path);
                ctx.Overlay.OnPrimaryPictureEnded();
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(ctx.OpenedLinks);
            });
        }
        finally
        {
            lockdown.Deactivate();
            LockdownService.Current = prevLockdown;
        }

        // Unsafe subreddit name in metadata: falls back to plain scrolller.com, non-clickable.
        await RunClip(sub: "../bad sub", durationMs: 10_000, body: ctx =>
        {
            var card = Assert.Single(ctx.Overlay.CreditOutros);
            Assert.False(card.SubLine.IsVisible);
            Assert.Equal("scrolller.com", card.SiteLine.Text);
            ctx.SetProgress(8000);
            ctx.Overlay.GuardTick();
            Assert.True(card.IsVisible);
            Assert.False(card.Clickable);
            Assert.False(card.Card.IsHitTestVisible);
            ctx.Overlay.CreditPressed(ctx.Path);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(ctx.OpenedLinks);
        });
    });

    [Fact]
    public Task PanicSixBlinkAndEarlyWindowCloseImmediatelyDisposeOutroTimerHideCardAndDropLink() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        // 1. Panic ("mandatory-video") during active outro hold disposes timer, hides card, drops link.
        await RunClip(sub: "gifs", durationMs: 0, useSharedInstance: true, body: ctx =>
        {
            var card = Assert.Single(ctx.Overlay.CreditOutros);
            ctx.Overlay.OnPrimaryPictureEnded();
            var hold = Assert.Single(ctx.OutroTimers);
            Assert.True(ctx.Overlay.CreditOutroHolding);
            Assert.True(card.IsVisible);

            // Click during hold queues link; Panic must drop it and dispose the timer.
            ctx.Overlay.CreditPressed(ctx.Path);
            Assert.True(card.Tick.IsVisible);

            PanicSurfaces.All.Single(s => s.Id == "mandatory-video").Stop(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(hold.Disposed);
            Assert.False(card.IsVisible);
            Assert.False(card.Shown);
            Assert.False(ctx.Overlay.CreditOutroHolding);
            Assert.False(ctx.Overlay.CreditOutroShown);
            Assert.Empty(ctx.Overlay.CreditOutros);
            Assert.Empty(ctx.Overlay.Windows);
            Assert.Empty(ctx.OpenedLinks);

            // Even if a stale callback fires after Panic, it is a no-op.
            hold.Fire();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(ctx.OpenedLinks);
            Assert.False(ctx.Scheduler.IsPlaying);
        });

        // 2. Six-Blink Stop ("engine" in BlinkStopIds) clears active outro cleanly.
        await RunClip(sub: "gifs", durationMs: 0, useSharedInstance: true, body: ctx =>
        {
            var prevVideo = CoreEngine.Video;
            CoreEngine.Video = ctx.Scheduler;
            try
            {
                var card = Assert.Single(ctx.Overlay.CreditOutros);
                ctx.Overlay.OnPrimaryPictureEnded();
                var hold = Assert.Single(ctx.OutroTimers);
                Assert.Contains("engine", MainShellWindow.BlinkStopIds);

                PanicSurfaces.All.Single(s => s.Id == "engine").Stop(null);
                Dispatcher.UIThread.RunJobs();

                Assert.True(hold.Disposed);
                Assert.False(card.IsVisible);
                Assert.False(ctx.Overlay.CreditOutroHolding);
                Assert.Empty(ctx.Overlay.Windows);
            }
            finally { CoreEngine.Video = prevVideo; }
        });

        // 3. Window.Close() during active outro hold cleanly disposes timer and hides card.
        await RunClip(sub: "gifs", durationMs: 0, body: ctx =>
        {
            var surface = Assert.Single(ctx.Overlay.Surfaces);
            var card = Assert.Single(ctx.Overlay.CreditOutros);
            ctx.Overlay.OnPrimaryPictureEnded();
            var hold = Assert.Single(ctx.OutroTimers);
            Assert.True(ctx.Overlay.CreditOutroHolding);

            surface.Window.Close();
            Dispatcher.UIThread.RunJobs();

            Assert.True(hold.Disposed);
            Assert.False(card.IsVisible);
            Assert.False(ctx.Overlay.CreditOutroHolding);
            Assert.False(ctx.Scheduler.IsPlaying);
            Assert.Empty(ctx.Overlay.Windows);
        });
    });

    [Fact]
    public Task FloatingCreditedClipShowsOutroNearEndAndClearsOnForceCleanup() => RunClip(
        sub: "floating_sub", durationMs: 12_000, floating: true, body: ctx =>
    {
        var card = Assert.Single(ctx.Overlay.CreditOutros);
        Assert.Equal("r/floating_sub", card.SubLine.Text);
        Assert.False(card.IsVisible);

        ctx.SetProgress(10_000);
        ctx.Overlay.GuardTick();
        Assert.True(card.IsVisible);
        Assert.True(ctx.Overlay.CreditOutroShown);

        // Picture ends after 500 ms -> holds remaining 2000 ms.
        ctx.Clock.AdvanceMs(500);
        ctx.Overlay.OnPrimaryPictureEnded();
        var hold = Assert.Single(ctx.OutroTimers);
        Assert.Equal(TimeSpan.FromMilliseconds(2000), hold.Delay);

        // ForceCleanup tears down immediately with zero leaked timers.
        ctx.Scheduler.ForceCleanup();
        Dispatcher.UIThread.RunJobs();
        Assert.True(hold.Disposed);
        Assert.False(card.IsVisible);
        Assert.Empty(ctx.Overlay.Windows);
    });

    [Fact]
    public Task JoinedFloatingInstanceShowsOutroNearEndAndDisposesTimerOnPanic() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
            s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals);
        var post = CoreDispatch.PostProvider;
        var url1 = $"https://v.scrolller.com/float1-{Guid.NewGuid():N}.mp4";
        var url2 = $"https://v.scrolller.com/float2-{Guid.NewGuid():N}.mp4";
        ScrolllerItemIndex.Remember(url1, new ScrolllerCacheMeta("clip", "sub_one"));
        ScrolllerItemIndex.Remember(url2, new ScrolllerCacheMeta("clip", "sub_two"));

        var decoders = new List<FakePlayback>();
        var timers = new List<FakeTimer>();
        var clock = new FakeClock();
        var overlay = new MandatoryVideoOverlay(() =>
        {
            var d = new FakePlayback { Length = 10_000 };
            decoders.Add(d);
            return d;
        })
        {
            Time = clock,
            ArmCreditOutroTimer = (fire, delay) => { var t = new FakeTimer(fire, delay); timers.Add(t); return t; },
        };
        var scheduler = new MandatoryVideoScheduler(overlay, clock, () => new[] { url1, url2 })
        {
            CachedScrolllerPath = u => u is not null && (u == url1 || u == url2) ? CachedClip : null,
        };
        overlay.Scheduler = scheduler;

        try
        {
            (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
                s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals) =
                (true, 3, false, 0, false, false, false, false);
            CoreDispatch.PostProvider = a => a();

            Assert.True(scheduler.Trigger(strictOverride: false, path: url1));
            clock.Fire();
            Assert.True(overlay.TryFloatingTrigger(userInitiated: true));
            var joined = Assert.Single(overlay.Floaters);
            Assert.NotNull(joined.OutroCard);
            Assert.False(joined.OutroCard!.IsVisible);

            // Advance joined instance into the last 2.5 s -> WatchInstance shows its outro card.
            var joinedDecoder = (FakePlayback)joined.Playback!;
            joinedDecoder.Time = 8000;
            overlay.WatchInstance(joined);
            Assert.True(joined.OutroShown);
            Assert.True(joined.OutroCard.IsVisible);

            // Picture ends 500 ms later -> holds remaining 2000 ms; Panic disposes its timer immediately.
            clock.AdvanceMs(500);
            overlay.OnFloatingPictureEnded(joined);
            var hold = Assert.Single(timers);
            Assert.Equal(TimeSpan.FromMilliseconds(2000), hold.Delay);
            Assert.True(joined.OutroHolding);

            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            Assert.True(hold.Disposed);
            Assert.True(joined.Closed);
            Assert.False(joined.OutroCard.IsVisible);
            Assert.Empty(overlay.Windows);
        }
        finally
        {
            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            CoreDispatch.PostProvider = post;
            (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
                s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals) = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PostCreditLinkAbortsOnInFlightPanicOrForceCleanupAndPreventsPrePostDoubleOpen() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        // 1. PanicCount incremented before the posted UI callback runs aborts the link open.
        await RunClip(sub: "gifs", durationMs: 0, body: ctx =>
        {
            ctx.Overlay.CreditPressed(ctx.Path);
            ctx.Overlay.OnPrimaryPictureEnded();
            PanicAftermath.ArmQuiet();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(ctx.OpenedLinks);
            }
            finally { PanicAftermath.EndQuiet(); }
        });

        // 2. ForceCleanup before the posted UI callback runs aborts the link open.
        await RunClip(sub: "gifs", durationMs: 0, body: ctx =>
        {
            ctx.Overlay.CreditPressed(ctx.Path);
            ctx.Overlay.OnPrimaryPictureEnded();
            ctx.Scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(ctx.OpenedLinks);
        });

        // 3. Direct CloseAll before a floating primary click's posted callback runs aborts it.
        await RunClip(sub: "gifs", durationMs: 10_000, floating: true, body: ctx =>
        {
            ctx.Overlay.CreditPressed(ctx.Path);
            ctx.Overlay.CloseAll();
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(ctx.OpenedLinks);
        });

        // 4. Double-click before the posted callback runs cannot re-queue or open a second tab.
        await RunClip(sub: "gifs", durationMs: 0, body: ctx =>
        {
            ctx.Overlay.CreditPressed(ctx.Path);
            ctx.Overlay.OnPrimaryPictureEnded();
            var hold = Assert.Single(ctx.OutroTimers);

            // Second press happens synchronously before the posted open executes.
            ctx.Overlay.CreditPressed(ctx.Path);
            hold.Fire();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { "https://scrolller.com/r/gifs" }, ctx.OpenedLinks);
        });
    });

    [Fact]
    public Task GracePauseRefusedWhenPrimaryRetiredAndRemainingFloatersHoldOutro() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
            s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals,
            s.PanicOverridesAll);
        var post = CoreDispatch.PostProvider;
        var localPrimary = "/local/primary-uncredited.mp4";
        var url2 = $"https://v.scrolller.com/float-grace-{Guid.NewGuid():N}.mp4";
        ScrolllerItemIndex.Remember(url2, new ScrolllerCacheMeta("clip", "sub_grace"));

        var timers = new List<FakeTimer>();
        var clock = new FakeClock();
        var overlay = new MandatoryVideoOverlay(() => new FakePlayback { Length = 10_000 })
        {
            Time = clock,
            ArmCreditOutroTimer = (fire, delay) => { var t = new FakeTimer(fire, delay); timers.Add(t); return t; },
        };
        var scheduler = new MandatoryVideoScheduler(overlay, clock, () => new[] { url2 })
        {
            CachedScrolllerPath = u => u == url2 ? CachedClip : null,
        };
        overlay.Scheduler = scheduler;

        try
        {
            (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
                s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals,
                s.PanicOverridesAll) =
                (true, 3, false, 0, false, false, false, false, false);
            CoreDispatch.PostProvider = a => a();

            Assert.True(scheduler.Trigger(strictOverride: false, path: localPrimary));
            clock.Fire();
            Assert.True(overlay.TryFloatingTrigger(userInitiated: true));
            var joined = Assert.Single(overlay.Floaters);

            // Retire primary so only the joined floating window remains.
            overlay.OnPrimaryPictureEnded();
            Assert.Empty(overlay.Surfaces);
            Assert.True(overlay.OnScreen);

            // Joined floater enters outro hold: every remaining surface is holding an outro.
            overlay.OnFloatingPictureEnded(joined);
            Assert.True(joined.OutroHolding);
            Assert.Single(timers);

            Assert.False(overlay.TryGracePause(fromPanicKey: false));
            Assert.False(overlay.TryGracePause(fromPanicKey: true));
            Assert.False(overlay.GracePaused);
        }
        finally
        {
            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            CoreDispatch.PostProvider = post;
            (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
                s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals,
                s.PanicOverridesAll) = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task MidClipLockdownBeforeControlsDisablesCreditLinksAndClearsQueuedTicks() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var prevLockdown = LockdownService.Current;
        var lockdown = LockdownService.Current = new LockdownService();
        try
        {
            await RunClip(sub: "gifs", durationMs: 20_000, body: ctx =>
            {
                var surface = Assert.Single(ctx.Overlay.Surfaces);
                var card = Assert.Single(ctx.Overlay.CreditOutros);
                var root = Assert.IsType<Panel>(surface.Window.Content);
                var badgeButton = Assert.Single(root.Children.OfType<Button>());
                var badge = Assert.IsType<ScrolllerCreditBadge>(badgeButton.Content);
                var badgeTick = Assert.IsType<IconGlyph>(Assert.IsType<StackPanel>(badge.Child).Children[1]);

                // Controls have not been shown yet (before ShowVideoControls runs).
                Assert.False(surface.Buttons.Row.IsVisible);
                Assert.True(badgeButton.IsHitTestVisible);

                // Queue the credit link before Lockdown starts.
                ctx.Overlay.CreditPressed(ctx.Path);
                Assert.True(badgeTick.IsVisible);
                Assert.True(card.Tick.IsVisible);

                // Mid-clip Lockdown must immediately disable links and clear queued state and ticks.
                lockdown.Activate(TimeSpan.FromMinutes(15));
                Dispatcher.UIThread.RunJobs();

                Assert.False(badgeButton.IsHitTestVisible);
                Assert.Null(badgeButton.Cursor);
                Assert.False(badgeTick.IsVisible);
                Assert.False(card.Clickable);
                Assert.False(card.Card.IsHitTestVisible);
                Assert.False(card.Tick.IsVisible);

                // Even if Lockdown ends before the clip finishes, the previously queued path stays cleared.
                lockdown.Deactivate();
                ctx.Overlay.OnPrimaryPictureEnded();
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(ctx.OpenedLinks);
            });
        }
        finally
        {
            lockdown.Deactivate();
            LockdownService.Current = prevLockdown;
        }
    });

    [Fact]
    public Task StaleCreditOutroTimerCallbackDoesNotClearReplacementClipTimer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var s = CoreSettings.Current;
        var saved = (s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled,
            s.MandatoryVideoFloating, s.OfflineMode, s.AttentionChecksEnabled, s.GentleVisuals);
        var post = CoreDispatch.PostProvider;
        var path1 = $"https://v.scrolller.com/stale1-{Guid.NewGuid():N}.mp4";
        var path2 = $"https://v.scrolller.com/stale2-{Guid.NewGuid():N}.mp4";
        ScrolllerItemIndex.Remember(path1, new ScrolllerCacheMeta("clip", "gifs"));
        ScrolllerItemIndex.Remember(path2, new ScrolllerCacheMeta("clip", "gifs"));

        var timers = new List<FakeTimer>();
        var clock = new FakeClock();
        var overlay = new MandatoryVideoOverlay(null)
        {
            Time = clock,
            RoutedPlaybackForTests = () => new FakePlayback { Length = 0 },
            ArmCreditOutroTimer = (fire, delay) => { var t = new FakeTimer(fire, delay); timers.Add(t); return t; },
        };
        var scheduler = new MandatoryVideoScheduler(overlay, clock, Array.Empty<string>)
        {
            CachedScrolllerPath = u => u == path1 || u == path2 ? CachedClip : null,
        };
        overlay.Scheduler = scheduler;

        try
        {
            (s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled,
                s.MandatoryVideoFloating, s.OfflineMode, s.AttentionChecksEnabled, s.GentleVisuals) =
                (0, false, false, false, false, false, false);
            CoreDispatch.PostProvider = a => a();

            Assert.True(scheduler.Trigger(strictOverride: false, path: path1));
            clock.Fire();
            overlay.OnPrimaryPictureEnded();
            var hold1 = Assert.Single(timers);

            // Clip 1 is replaced by clip 2, which starts its own outro hold timer.
            scheduler.ForceCleanup();
            Assert.True(hold1.Disposed);
            Assert.True(scheduler.Trigger(strictOverride: false, path: path2));
            clock.Fire();
            overlay.OnPrimaryPictureEnded();
            Assert.Equal(2, timers.Count);
            var hold2 = timers[1];
            Assert.False(hold2.Disposed);

            // Stale clip 1 callback fires: must NOT clear clip 2's live timer reference.
            hold1.Fire();
            Assert.True(scheduler.IsPlaying);
            Assert.True(overlay.CreditOutroHolding);
            Assert.False(hold2.Disposed);

            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            Assert.True(hold2.Disposed);
        }
        finally
        {
            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            CoreDispatch.PostProvider = post;
            (s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled,
                s.MandatoryVideoFloating, s.OfflineMode, s.AttentionChecksEnabled, s.GentleVisuals) = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task WatchInstanceMaxDurationCapClosesWithoutFlashingOutro() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var s = CoreSettings.Current;
        var saved = (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
            s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals);
        var post = CoreDispatch.PostProvider;
        var url1 = $"https://v.scrolller.com/cap1-{Guid.NewGuid():N}.mp4";
        var url2 = $"https://v.scrolller.com/cap2-{Guid.NewGuid():N}.mp4";
        ScrolllerItemIndex.Remember(url1, new ScrolllerCacheMeta("clip", "sub_one"));
        ScrolllerItemIndex.Remember(url2, new ScrolllerCacheMeta("clip", "sub_two"));

        var clock = new FakeClock();
        var overlay = new MandatoryVideoOverlay(() => new FakePlayback { Length = 60_000 }) { Time = clock };
        var scheduler = new MandatoryVideoScheduler(overlay, clock, () => new[] { url1, url2 })
        {
            CachedScrolllerPath = u => u == url1 || u == url2 ? CachedClip : null,
        };
        overlay.Scheduler = scheduler;

        try
        {
            (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
                s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals) =
                (true, 3, false, 10, false, false, false, false);
            CoreDispatch.PostProvider = a => a();

            Assert.True(scheduler.Trigger(strictOverride: false, path: url1));
            clock.Fire();
            Assert.True(overlay.TryFloatingTrigger(userInitiated: true));
            var joined = Assert.Single(overlay.Floaters);
            Assert.NotNull(joined.OutroCard);

            // Hitting the 10 s cap directly closes the instance without flashing the outro card.
            ((FakePlayback)joined.Playback!).Time = 10_000;
            overlay.WatchInstance(joined);
            Assert.True(joined.Closed);
            Assert.False(joined.OutroShown);
            Assert.False(joined.OutroCard!.IsVisible);
        }
        finally
        {
            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            CoreDispatch.PostProvider = post;
            (s.MandatoryVideoFloating, s.MandatoryVideoFloatingCount, s.MandatoryVideoFloatingTogether,
                s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled, s.OfflineMode, s.GentleVisuals) = saved;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task GentleVisualsLengthensOutroFadeAndGracePauseSubtractsFromHoldDuration() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var prevProvider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        settings.Current.GentleFadeSeconds = 1.5;
        CoreSettings.ServiceProvider = () => settings;
        try
        {
            await RunClip(sub: "gifs", durationMs: 20_000, gentleVisuals: true, body: ctx =>
            {
                var card = Assert.Single(ctx.Overlay.CreditOutros);
                ctx.SetProgress(17_500);
                ctx.Overlay.GuardTick();
                Assert.True(ctx.Overlay.CreditOutroShown);

                // GentleVisuals lengthens the 500 ms card fade to 1500 ms.
                var fadeDuration = Assert.IsType<global::Avalonia.Animation.DoubleTransition>(Assert.Single(card.Transitions!)).Duration;
                Assert.Equal(TimeSpan.FromMilliseconds(1500), fadeDuration);

                // 500 ms shown, then 5000 ms spent in grace pause, then 500 ms more shown = 1000 ms net shown -> 1500 ms hold left.
                ctx.Clock.AdvanceMs(500);
                Assert.True(ctx.Overlay.TryGracePause(fromPanicKey: false));
                ctx.Clock.AdvanceMs(5000);
                ctx.Overlay.ResumeFromGrace("resume button");
                ctx.Clock.AdvanceMs(500);

                ctx.Overlay.OnPrimaryPictureEnded();
                var hold = Assert.Single(ctx.OutroTimers);
                Assert.Equal(TimeSpan.FromMilliseconds(1500), hold.Delay);
            });
        }
        finally { CoreSettings.ServiceProvider = prevProvider; }
    });

    private sealed record RunContext(
        MandatoryVideoOverlay Overlay,
        MandatoryVideoScheduler Scheduler,
        FakePlayback Decoder,
        FakeClock Clock,
        List<string> OpenedLinks,
        List<FakeTimer> OutroTimers,
        string Path)
    {
        public void SetProgress(long positionMs, long? playedMs = null)
        {
            Overlay.FirstFrameMs = 0;
            Overlay.FrameTs = Stopwatch.GetTimestamp();
            Decoder.Time = positionMs;
            Overlay.PlayedSkew = (playedMs ?? positionMs) / 1000.0;
        }
    }

    private static Task RunClip(
        string? sub,
        long durationMs,
        Action<RunContext> body,
        string? localPath = null,
        bool strict = false,
        bool floating = false,
        bool offlineMode = false,
        bool gentleVisuals = false,
        bool useSharedInstance = false)
        => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var s = CoreSettings.Current;
        var saved = (s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled,
            s.MandatoryVideoFloating, s.OfflineMode, s.AttentionChecksEnabled, s.GentleVisuals);
        var post = CoreDispatch.PostProvider;
        var opener = MandatoryVideoOverlay.CreditOpener;
        var overlay = useSharedInstance ? MandatoryVideoOverlay.Instance : new MandatoryVideoOverlay(null);
        var prevScheduler = overlay.Scheduler;
        var prevRouted = overlay.RoutedPlaybackForTests;
        var prevTime = overlay.Time;
        var prevArm = overlay.ArmCreditOutroTimer;
        var prevLookup = overlay.CreditLookup;

        var path = localPath ?? $"https://v.scrolller.com/outro-{Guid.NewGuid():N}.mp4";
        if (localPath == null && sub != null)
            ScrolllerItemIndex.Remember(path, new ScrolllerCacheMeta("clip", sub));

        var opened = new List<string>();
        var outroTimers = new List<FakeTimer>();
        var clock = new FakeClock();
        var decoder = new FakePlayback { Length = durationMs };
        var scheduler = new MandatoryVideoScheduler(overlay, clock, Array.Empty<string>)
        {
            CachedScrolllerPath = u => u == path ? CachedClip : null,
        };

        try
        {
            (s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled,
                s.MandatoryVideoFloating, s.OfflineMode, s.AttentionChecksEnabled, s.GentleVisuals) =
                (0, false, false, floating, offlineMode, false, gentleVisuals);
            CoreDispatch.PostProvider = a => a();
            MandatoryVideoOverlay.CreditOpener = link => { opened.Add(link); return true; };
            overlay.Time = clock;
            overlay.RoutedPlaybackForTests = () => decoder;
            overlay.ArmCreditOutroTimer = (fire, delay) =>
            {
                var t = new FakeTimer(fire, delay);
                outroTimers.Add(t);
                return t;
            };
            overlay.Scheduler = scheduler;

            Assert.True(scheduler.Trigger(strictOverride: strict, path: path));
            clock.Fire();
            // The shared player waits asynchronously for the previous clip to stop.
            // Start the outro checks only once this clip has its own surface.
            if (useSharedInstance)
                for (int i = 0; i < 250 && overlay.Surfaces.Count == 0; i++)
                    await Task.Delay(10);
            Assert.Single(overlay.Surfaces);
            body(new RunContext(overlay, scheduler, decoder, clock, opened, outroTimers, path));
        }
        finally
        {
            scheduler.ForceCleanup();
            Dispatcher.UIThread.RunJobs();
            overlay.RoutedPlaybackForTests = prevRouted;
            overlay.Time = prevTime;
            overlay.ArmCreditOutroTimer = prevArm;
            overlay.CreditLookup = prevLookup;
            if (useSharedInstance) overlay.Scheduler = prevScheduler;
            MandatoryVideoOverlay.CreditOpener = opener;
            CoreDispatch.PostProvider = post;
            (s.VideoMaxDurationSeconds, s.VideoCutRandomStart, s.StrictLockEnabled,
                s.MandatoryVideoFloating, s.OfflineMode, s.AttentionChecksEnabled, s.GentleVisuals) = saved;
        }
    });

    private sealed class FakePlayback : IMandatoryPlayback
    {
        public long Time { get; set; }
        public long Length { get; set; }
        public bool IsPlaying => !Stopped;
        public bool IsSeekable => Length > 0;
        public bool HasVideo => true;
        public bool Stopped;
        public void SetPause(bool paused) { }
        public void Stop() => Stopped = true;
        public void Dispose() { }
    }

    private sealed class FakeTimer(Action fire, TimeSpan delay) : IDisposable
    {
        public TimeSpan Delay { get; } = delay;
        public bool Disposed { get; private set; }
        public void Fire() => fire();
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeClock : TimeProvider
    {
        private long _ms = 1000;
        private ManualTimer? _timer;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _ms;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddMilliseconds(_ms);
        public void AdvanceMs(long ms) => _ms += ms;
        public void Fire() => _timer!.Fire();
        public override ITimer CreateTimer(TimerCallback cb, object? state, TimeSpan due, TimeSpan period)
            => _timer = new ManualTimer(() => cb(state));

        private sealed class ManualTimer(Action fire) : ITimer
        {
            public void Fire() => fire();
            public bool Change(TimeSpan due, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => default;
        }
    }
}
