using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Regression tests for unified single-stage overlays, on-demand per-monitor stage leases,
/// and the crash/error fixes from the candidate 1207 Linux run.</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class OnDemandOverlayStageTests
{
    private const string TinyGif =
        "R0lGODlhBAAEAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAAwAAACwAAAAABAAEAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEA/wAAAAAAAAAAAAAICQABCBxIsCCAgAAh+QQBAwABACwAAAAABAAEAIEAAP8AAAAAAAAAAAAICQABCBxIsCCAgAA7";

    private static global::Avalonia.Platform.Screen MakeScreen(int x, int y, int w, int h, bool primary) =>
        MultiMonitorResultTests.MakeScreen(1.0, new PixelRect(x, y, w, h), new PixelRect(x, y, w, h), primary);

    [Fact]
    public Task PinkFilter_Spiral_Whirlpool_and_Subliminal_share_one_stage_per_monitor_in_compositor_order() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var dir = Directory.CreateTempSubdirectory("ccp-unified-stage-");
        var gif = Path.Combine(dir.FullName, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, CoreSession.IsEngineRunningProvider,
            CoreEntitlement.HasPremiumProvider, PinkFilterOverlay.SkipPlatformChecksForTests, SpiralOverlay.SkipPlatformChecksForTests);
        var stages = new List<Window>();
        var host = new Window();
        try
        {
            SteamOverlay.Seed();
            WhirlpoolOverlay.Seed();
            SharedOverlayHost.Configure = (w, b) => { stages.Add(w); w.Width = b.Width; w.Height = b.Height; return true; };
            var sc = MakeScreen(0, 0, 800, 600, true);
            ScreenList.QueryOverride = _ => new[] { sc };
            CoreSession.IsEngineRunningProvider = () => true;
            CoreEntitlement.HasPremiumProvider = () => true;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            SpiralOverlay.SkipPlatformChecksForTests = true;
            (s.UnifiedOverlayHost, s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, s.GentleVisuals) =
                (true, true, false, true, gif, false, false);
            host.Show();

            PinkFilterOverlay.Refresh(host);
            SpiralOverlay.Refresh(host);
            while (SpiralOverlay.Decoding is { IsCompleted: false } d) await d;
            Assert.True(SubliminalOverlay.ShowHosted(sc.Bounds, "ONE STAGE", 0.8, TimeSpan.FromSeconds(5), (_, _) => { }));

            // All overlays share ONE stage window (zero separate TintOverlayWindow or SpiralOverlayWindow).
            var stage = Assert.Single(stages);
            Assert.Empty(PinkFilterOverlay.Shown);
            Assert.Empty(SpiralOverlay.Shown);
            Assert.Single(PinkFilterOverlay.HostedShown);
            Assert.True(WhirlpoolOverlay.On);
            var canvas = Assert.IsType<Grid>(stage.Content);
            var zIndices = canvas.Children.Select(c => c.ZIndex).ToArray();
            Assert.Contains(CompositorLayers.Subliminal, zIndices);
            Assert.Contains(CompositorLayers.Spiral, zIndices);
            Assert.Contains(CompositorLayers.PinkTint, zIndices);
            Assert.Contains(CompositorLayers.Whirlpool, zIndices);

            // Flipping PinkFilterUnderEffects updates ZIndex in place with zero extra windows.
            s.PinkFilterUnderEffects = true;
            PinkFilterOverlay.SyncOrder();
            Assert.Equal(CompositorLayers.PinkTintUnder, PinkFilterOverlay.HostedShown[0].Root.ZIndex);
            Assert.Single(stages);

            // Steam swaps onto the hosted pink layer cleanly without opening another window.
            SuperStageHost.SteamSurface(true);
            Assert.NotNull(PinkFilterOverlay.HostedShown[0].Steam);
            Assert.Single(stages);

            // Closing all overlays closes the single stage.
            SubliminalOverlay.CloseAll();
            SpiralOverlay.CloseAll();
            PinkFilterOverlay.CloseAll();
            Assert.False(stage.IsVisible);
        }
        finally
        {
            SuperStageHost.Stop();
            SubliminalOverlay.CloseAll();
            SpiralOverlay.CloseAll();
            PinkFilterOverlay.CloseAll();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, CoreSession.IsEngineRunningProvider,
                CoreEntitlement.HasPremiumProvider, PinkFilterOverlay.SkipPlatformChecksForTests, SpiralOverlay.SkipPlatformChecksForTests) = saved;
            CoreSettings.ServiceProvider = provider;
            dir.Delete(true);
        }
    });

    // WPF AchievementService:226-238: the tint earns minutes from show to hide, on the shared stage or its own window.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PinkFilter_minutes_run_exactly_while_the_tint_is_shown(bool unified) => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var dir = Directory.CreateTempSubdirectory("ccp-pink-minutes-");
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, CoreSession.IsEngineRunningProvider, PinkFilterOverlay.SkipPlatformChecksForTests);
        var host = new Window();
        try
        {
            SharedOverlayHost.Configure = (_, _) => true;
            ScreenList.QueryOverride = _ => new[] { MakeScreen(0, 0, 800, 600, true) };
            CoreSession.IsEngineRunningProvider = () => true;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            host.Show();
            PinkFilterOverlay.CloseAll();
            (s.UnifiedOverlayHost, s.PinkFilterEnabled, s.GentleVisuals) = (unified, true, true);

            PinkFilterOverlay.Refresh(host);
            Assert.Equal(unified ? (1, 0) : (0, 1), (PinkFilterOverlay.HostedShown.Count, PinkFilterOverlay.Shown.Count));
            Assert.True(PinkFilterOverlay.QuestMinutes.TickRunning);

            s.PinkFilterEnabled = false;
            PinkFilterOverlay.Refresh(host);   // gentle fade-out: still painting, no longer earning
            Assert.Equal(unified ? 1 : 0, PinkFilterOverlay.HostedShown.Count);
            Assert.False(PinkFilterOverlay.QuestMinutes.TickRunning);

            s.PinkFilterEnabled = true;
            PinkFilterOverlay.Refresh(host);   // shown again mid-fade
            Assert.True(PinkFilterOverlay.QuestMinutes.TickRunning);

            PinkFilterOverlay.CloseAll();
            Assert.False(PinkFilterOverlay.QuestMinutes.TickRunning);
        }
        finally
        {
            PinkFilterOverlay.CloseAll();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, CoreSession.IsEngineRunningProvider, PinkFilterOverlay.SkipPlatformChecksForTests) = saved;
            CoreSettings.ServiceProvider = provider;
            settings.TrySaveImmediate(suppressCloudBackup: true);
            dir.Delete(true);
        }
    });

    [Fact]
    public void Subliminal_releases_its_stage_lease_when_card_finishes_even_while_service_runs() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var (configure, requestFrame, showProvider) = (SharedOverlayHost.Configure, SubliminalOverlayWindow.RequestFrame, CoreSubliminal.ShowProvider);
        Window? stage = null;
        var scheduled = new List<(TimeSpan At, Action Fire)>();
        try
        {
            SharedOverlayHost.Configure = (w, b) => { stage = w; w.Width = b.Width; w.Height = b.Height; return true; };
            SubliminalOverlayWindow.RequestFrame = (_, frame) => frame(TimeSpan.Zero);
            CoreSubliminal.ShowProvider = _ => { };
            CoreSubliminal.Start();
            Assert.True(CoreSubliminal.IsRunning);
            var hold = TimeSpan.FromMilliseconds(200);

            Assert.True(SubliminalOverlay.ShowHosted(new PixelRect(0, 0, 400, 300), "FLASH", 0.8, hold, (fire, at) => scheduled.Add((at, fire))));
            Assert.True(stage!.IsVisible);

            foreach (var item in scheduled.OrderBy(x => x.At).ToArray()) item.Fire();
            Assert.False(stage.IsVisible); // freed during idle gap while CoreSubliminal is still running
        }
        finally
        {
            CoreSubliminal.Stop();
            SubliminalOverlay.CloseAll();
            (SharedOverlayHost.Configure, SubliminalOverlayWindow.RequestFrame, CoreSubliminal.ShowProvider) = (configure, requestFrame, showProvider);
        }
    });

    [Fact]
    public void BouncingText_leases_only_monitors_with_visible_logo_and_releases_on_pause() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests);
        var stages = new Dictionary<PixelRect, Window>();
        var host = new Window();
        try
        {
            var left = MakeScreen(0, 0, 1000, 800, true);
            var right = MakeScreen(2000, 0, 1000, 800, false);
            ScreenList.QueryOverride = _ => new[] { left, right };
            SharedOverlayHost.Configure = (w, b) => { stages[b] = w; w.Width = b.Width; w.Height = b.Height; return true; };
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.BouncingTextSecondText, s.BouncingTextAlwaysOnTop) = (true, true, false, false);
            host.Show();

            BouncingTextOverlay.Start(host, new[] { "HI" });
            var logo = Assert.Single(BouncingTextOverlay.Engine.Logos);
            logo.PosX = 100; logo.PosY = 100;
            BouncingTextOverlay.Advance(0.016);
            Assert.True(stages.TryGetValue(left.Bounds, out var leftStage) && leftStage.IsVisible);
            Assert.True(!stages.TryGetValue(right.Bounds, out var rightStage) || !rightStage.IsVisible);

            // Move logo to right monitor -> left stage releases, right stage acquires.
            logo.PosX = 2400; logo.PosY = 300;
            BouncingTextOverlay.Advance(0.016);
            Assert.False(leftStage.IsVisible);
            Assert.True(stages.TryGetValue(right.Bounds, out rightStage) && rightStage.IsVisible);

            // Pausing for video releases all stages immediately.
            BouncingTextOverlay.PauseForVideo(true);
            Assert.False(rightStage.IsVisible);
        }
        finally
        {
            BouncingTextOverlay.Stop();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    [Fact]
    public void BouncingText_classic_path_places_every_monitor_copy_at_start() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests);
        var host = new Window();
        try
        {
            // Far apart: the logo is near one screen only, so the other copy is only placed by the width-0 move.
            ScreenList.QueryOverride = _ => new[] { MakeScreen(0, 0, 1000, 800, true), MakeScreen(5000, 0, 1000, 800, false) };
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.BouncingTextSecondText) = (false, true, false);
            host.Show();

            BouncingTextOverlay.Start(host, new[] { "HI" });
            var windows = BtWindows();
            Assert.Equal(2, windows.Count);
            foreach (var w in windows)
            {
                Assert.False(w.HostedOnDemand);
                // Unplaced = Canvas.Left unset (NaN), which draws the word frozen at the screen's top-left.
                Assert.False(double.IsNaN(Canvas.GetLeft(w.Canvas.Children[0])));
            }
        }
        finally
        {
            BouncingTextOverlay.Stop();
            host.Close();
            (ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    // WPF BouncingTextService.cs:444-469: Show Over Videos text has its own windows; the shared stage (spiral,
    // tint, cards) stays under a mandatory video, so a hosted copy's 0.5 s re-assert goes through the lease's Seat.
    [Fact]
    public void BouncingText_show_over_videos_keeps_classic_windows_and_a_hosted_raise_stays_under_the_video() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests);
        var seams = (SharedOverlayHost.Raise, SharedOverlayHost.StackBelow, SharedOverlayHost.LiveVideos);
        var stages = new List<Window>();
        var host = new Window();
        var video = new Window();
        try
        {
            var sc = MakeScreen(0, 0, 1000, 800, true);
            ScreenList.QueryOverride = _ => new[] { sc };
            SharedOverlayHost.Configure = (w, b) => { stages.Add(w); w.Width = b.Width; w.Height = b.Height; return true; };
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.BouncingTextSecondText, s.BouncingTextAlwaysOnTop) = (true, false, false, true);
            host.Show();

            BouncingTextOverlay.Start(host, new[] { "HI" });
            BouncingTextOverlay.Advance(0.016);
            Assert.False(Assert.Single(BtWindows()).HostedOnDemand);
            Assert.Empty(stages);

            // Switching Show Over Videos off mid-run rebuilds onto the shared stage.
            s.BouncingTextAlwaysOnTop = false;
            BouncingTextOverlay.Refresh();
            Assert.True(Assert.Single(BtWindows()).HostedOnDemand);
            BouncingTextOverlay.Advance(0.016);
            var stage = Assert.Single(stages);
            Assert.True(stage.IsVisible);

            var raised = new List<Window>();
            var stacked = new List<Window>();
            SharedOverlayHost.Raise = w => { raised.Add(w); return true; };
            SharedOverlayHost.StackBelow = (w, _) => { stacked.Add(w); return true; };
            SharedOverlayHost.LiveVideos = () => new[] { video };
            BouncingTextOverlay.RaiseAll();
            Assert.Contains(stage, stacked);
            Assert.Empty(raised);
        }
        finally
        {
            BouncingTextOverlay.Stop();
            host.Close();
            video.Close();
            (SharedOverlayHost.Raise, SharedOverlayHost.StackBelow, SharedOverlayHost.LiveVideos) = seams;
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    // Panic goes through Stop: a stage the run holds at that moment is freed, not only one paused for a video.
    [Fact]
    public void BouncingText_Stop_frees_a_live_stage_lease() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests);
        var stages = new List<Window>();
        var host = new Window();
        try
        {
            ScreenList.QueryOverride = _ => new[] { MakeScreen(0, 0, 1000, 800, true) };
            SharedOverlayHost.Configure = (w, b) => { stages.Add(w); w.Width = b.Width; w.Height = b.Height; return true; };
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.BouncingTextSecondText, s.BouncingTextAlwaysOnTop) = (true, false, false, false);
            host.Show();

            BouncingTextOverlay.Start(host, new[] { "HI" });
            BouncingTextOverlay.Advance(0.016);
            var stage = Assert.Single(stages);
            Assert.True(stage.IsVisible);
            BouncingTextOverlay.Stop();
            Assert.False(stage.IsVisible);
        }
        finally
        {
            BouncingTextOverlay.Stop();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    // WPF ChaosBubbleHostOverlay.cs:230: bubble input never activates. A Free Desktop chaos stage on X11 is
    // WM-managed, so bubbles keep the classic override-redirect input window there; pinned, they use the stage.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Chaos_bubbles_keep_their_own_window_off_the_stage(bool pin) => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider);
        var stages = new List<Window>();
        var host = new Window();
        try
        {
            ScreenList.QueryOverride = _ => new[] { MakeScreen(0, 0, 800, 600, true) };
            SharedOverlayHost.Configure = (w, b) => { stages.Add(w); w.Width = b.Width; w.Height = b.Height; return true; };
            BubbleOverlay.SkipPlatformChecksForTests = true;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.ChaosPinOnTop) = (true, false, pin);
            host.Show();

            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            Assert.True(ChaosRunHost.IsActive);
            BubbleOverlay.BeginChaos(host, _ => { });
            var w = Assert.Single(BubbleOverlay.OpenWindows);
            // WPF ChaosBubbleHostOverlay: a run's bubbles have their own window, lifted over a video while the compositor
            // host (tint, spiral) stays under it, pinned or not (lane h7, handoff-1209/linux-parity/h7-stage-order.md).
            Assert.False(w.HostedOnDemand);
            Assert.True(w.IsVisible);
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 40, Clickable = true, Spec = new EffectBubbleSpec() });
            w.Sync();
            Assert.True(w.InputRectCount > 0);
            Assert.Null(w.StageWindow);
            Assert.Empty(stages);
            Assert.True(w.IsVisible);
        }
        finally
        {
            ChaosRunHost.ForceShutdown();
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    // Legacy solid mode only: a stage born in a Free Desktop run on X11 is WM-managed (SharedOverlayHost.Place). The unified
    // stage is WPF's compositor host, which ChaosWindowZ never demotes, so it is born topmost and serves bubbles after the run.
    [Fact]
    public void A_unified_stage_born_in_a_Free_Desktop_run_stays_topmost_and_takes_bubble_input_after_the_run() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider);
        var stages = new List<Window>();
        var host = new Window();
        SharedOverlayHost.Lease? other = null;
        try
        {
            var sc = MakeScreen(0, 0, 800, 600, true);
            ScreenList.QueryOverride = _ => new[] { sc };
            SharedOverlayHost.Configure = (w, b) => { stages.Add(w); w.Width = b.Width; w.Height = b.Height; return true; };
            BubbleOverlay.SkipPlatformChecksForTests = true;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.ChaosPinOnTop) = (true, false, false);
            host.Show();

            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            Assert.True(ChaosRunHost.IsActive);
            other = SharedOverlayHost.Acquire(sc.Bounds);   // e.g. a tint or bouncing text started mid-run
            Assert.NotNull(other);
            var stage = Assert.Single(stages);
            ChaosRunHost.ForceShutdown();
            Assert.False(ChaosRunHost.IsActive);
            Assert.True(stage.IsVisible);

            BubbleOverlay.Start(host);
            var w = Assert.Single(BubbleOverlay.OpenWindows);
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 40, Clickable = true, Spec = new EffectBubbleSpec() });
            w.Sync();
            Assert.True(w.InputRectCount > 0);
            // Under the unified host the stage is WPF's compositor host, born topmost even in a Free Desktop run, so ambient
            // bubbles after the run ride it on every system.
            Assert.True(stage.Topmost);
            var hosted = true;
            Assert.Equal(hosted, w.HostedOnDemand);
            Assert.Equal(!hosted, w.IsVisible);
            Assert.Equal(hosted, stage.IsHitTestVisible);
            Assert.Single(stages);
        }
        finally
        {
            BubbleOverlay.Stop();
            other?.Dispose();
            ChaosRunHost.ForceShutdown();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    // A pinned Chaos run raises bubble stages over a mandatory video (BubbleOverlay.RaiseAll skips Seat). WPF lifts
    // only the bubbles (ChaosModeService.cs:776), so the tint must not ride a raised stage during a run.
    [Fact]
    public void Pinned_chaos_run_never_lifts_the_tint_above_a_mandatory_video() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider,
            CoreSession.IsEngineRunningProvider, PinkFilterOverlay.SkipPlatformChecksForTests, SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow,
            SharedOverlayHost.Raise, ChaosRunHost.RaiseOverlayWindow, ChaosRunHost.RaiseChromeWindow);
        var spawning = typeof(ChaosRunHost).GetField("_spawning", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldSpawning = spawning.GetValue(null);
        var raised = new List<Window>();
        var host = new Window();
        var video = new Window();
        try
        {
            var sc = MakeScreen(0, 0, 800, 600, true);
            ScreenList.QueryOverride = _ => new[] { sc };
            SharedOverlayHost.Configure = (w, b) => { w.Width = b.Width; w.Height = b.Height; return true; };
            SharedOverlayHost.Raise = w => { raised.Add(w); return true; };
            SharedOverlayHost.StackBelow = (_, _) => true;
            ChaosRunHost.RaiseOverlayWindow = raised.Add;
            ChaosRunHost.RaiseChromeWindow = _ => { };
            BubbleOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            CoreSession.IsEngineRunningProvider = () => true;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.ChaosPinOnTop, s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.GentleVisuals) =
                (true, false, true, true, false, false);
            host.Show();

            PinkFilterOverlay.Refresh(host);
            Assert.Single(PinkFilterOverlay.HostedShown);   // outside a run the tint rides the stage
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            Assert.True(ChaosRunHost.IsActive);
            BubbleOverlay.BeginChaos(host, _ => { });
            var w = Assert.Single(BubbleOverlay.OpenWindows);
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 40, Clickable = true, Spec = new EffectBubbleSpec() });
            w.Sync();
            Assert.Null(w.StageWindow);   // the run's bubbles keep their own window (WPF ChaosBubbleHostOverlay)

            video.Show();
            SharedOverlayHost.LiveVideos = () => new[] { video };
            spawning.SetValue(null, true);
            raised.Clear();
            ChaosRunHost.RaiseGameLayerAboveVideo();
            Assert.Contains(w, raised);
            foreach (var tint in PinkFilterOverlay.Shown) Assert.DoesNotContain(tint, raised);
            foreach (var h in PinkFilterOverlay.HostedShown) Assert.DoesNotContain(TopLevel.GetTopLevel(h.Lease.Canvas) as Window, raised);
            Assert.True(PinkFilterOverlay.IsShowing);

            spawning.SetValue(null, oldSpawning);
            ChaosRunHost.ForceShutdown();
            Assert.Single(PinkFilterOverlay.HostedShown);   // the run ended: back on the stage
            Assert.Empty(PinkFilterOverlay.Shown);
        }
        finally
        {
            spawning.SetValue(null, oldSpawning);
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            ChaosRunHost.ForceShutdown();
            PinkFilterOverlay.CloseAll();
            video.Close();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider,
                CoreSession.IsEngineRunningProvider, PinkFilterOverlay.SkipPlatformChecksForTests, SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow,
                SharedOverlayHost.Raise, ChaosRunHost.RaiseOverlayWindow, ChaosRunHost.RaiseChromeWindow) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    // Same lift as the tint: the GIF spiral and its Whirlpool (Vortex on) would ride the stage a pinned run raises.
    // WPF pins the spiral and compositor hosts under a playing video (OverlayService.cs:3290-3330).
    [Fact]
    public Task Pinned_chaos_run_never_lifts_the_spiral_or_whirlpool_above_a_mandatory_video() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var dir = Directory.CreateTempSubdirectory("ccp-pinned-spiral-");
        var gif = Path.Combine(dir.FullName, "tiny.gif");
        File.WriteAllBytes(gif, Convert.FromBase64String(TinyGif));
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider,
            CoreSession.IsEngineRunningProvider, CoreEntitlement.HasPremiumProvider, SpiralOverlay.SkipPlatformChecksForTests, PinkFilterOverlay.RaiseWindow,
            SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow, SharedOverlayHost.Raise, ChaosRunHost.RaiseOverlayWindow, ChaosRunHost.RaiseChromeWindow);
        var spawning = typeof(ChaosRunHost).GetField("_spawning", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldSpawning = spawning.GetValue(null);
        var raised = new List<Window>();
        var host = new Window();
        var video = new Window();
        try
        {
            SteamOverlay.Seed();
            WhirlpoolOverlay.Seed();
            var sc = MakeScreen(0, 0, 800, 600, true);
            ScreenList.QueryOverride = _ => new[] { sc };
            SharedOverlayHost.Configure = (w, b) => { w.Width = b.Width; w.Height = b.Height; return true; };
            SharedOverlayHost.Raise = w => { raised.Add(w); return true; };
            SharedOverlayHost.StackBelow = (_, _) => true;
            ChaosRunHost.RaiseOverlayWindow = raised.Add;
            ChaosRunHost.RaiseChromeWindow = _ => { };
            PinkFilterOverlay.RaiseWindow = _ => true;
            BubbleOverlay.SkipPlatformChecksForTests = true;
            SpiralOverlay.SkipPlatformChecksForTests = true;
            CoreSession.IsEngineRunningProvider = () => true;
            CoreEntitlement.HasPremiumProvider = () => true;   // Vortex on: the Whirlpool rides the spiral
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.ChaosPinOnTop, s.PinkFilterEnabled, s.GentleVisuals, s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize) =
                (true, false, true, false, false, true, gif, false);
            host.Show();

            SpiralOverlay.Refresh(host);
            while (SpiralOverlay.Decoding is { IsCompleted: false } d) await d;
            Assert.True(WhirlpoolOverlay.On);
            Assert.Single(SpiralOverlay.HostedPools);   // outside a run the spiral and its pool ride the stage

            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            Assert.True(ChaosRunHost.IsActive);
            BubbleOverlay.BeginChaos(host, _ => { });
            var w = Assert.Single(BubbleOverlay.OpenWindows);
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 40, Clickable = true, Spec = new EffectBubbleSpec() });
            w.Sync();
            Assert.Null(w.StageWindow);   // the run's bubbles keep their own window (WPF ChaosBubbleHostOverlay)

            video.Show();
            SharedOverlayHost.LiveVideos = () => new[] { video };
            spawning.SetValue(null, true);
            raised.Clear();
            ChaosRunHost.RaiseGameLayerAboveVideo();
            Assert.Contains(w, raised);
            foreach (var pool in SpiralOverlay.HostedPools) Assert.DoesNotContain(TopLevel.GetTopLevel(pool) as Window, raised);
            foreach (var spiral in SpiralOverlay.Shown) Assert.DoesNotContain(spiral, raised);
            Assert.Single(SpiralOverlay.HostedPools);   // the Whirlpool stays on the stage, under the video, as WPF's SpiralLayer
            Assert.Empty(SpiralOverlay.Shown);

            spawning.SetValue(null, oldSpawning);
            ChaosRunHost.ForceShutdown();
            Assert.Single(SpiralOverlay.HostedPools);   // the run ended: back on the stage
            Assert.Empty(SpiralOverlay.Shown);
        }
        finally
        {
            spawning.SetValue(null, oldSpawning);
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            ChaosRunHost.ForceShutdown();
            SuperStageHost.Stop();
            SpiralOverlay.CloseAll();
            video.Close();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider,
                CoreSession.IsEngineRunningProvider, CoreEntitlement.HasPremiumProvider, SpiralOverlay.SkipPlatformChecksForTests, PinkFilterOverlay.RaiseWindow,
                SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow, SharedOverlayHost.Raise, ChaosRunHost.RaiseOverlayWindow, ChaosRunHost.RaiseChromeWindow) = saved;
            CoreSettings.ServiceProvider = provider;
            dir.Delete(true);
        }
    });

    // A frame the old run requested on the stage or host is still pending after a rebuild: it must not
    // keep a second frame chain going next to the new run's.
    [Fact]
    public void Hosted_frame_callbacks_of_a_stopped_run_do_not_drive_the_next_run() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests,
            BouncingTextOverlay.ManualFramesForTests, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider);
        var host = new Window();
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        object? Get(Type t, string name) => t.GetField(name, flags)!.GetValue(null);
        var late = TimeSpan.FromHours(5);
        try
        {
            ScreenList.QueryOverride = _ => new[] { MakeScreen(0, 0, 1000, 800, true) };
            SharedOverlayHost.Configure = (w, b) => { w.Width = b.Width; w.Height = b.Height; return true; };
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = false;
            BubbleOverlay.SkipPlatformChecksForTests = true;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.BouncingTextSecondText, s.BouncingTextAlwaysOnTop) = (true, false, false, false);
            host.Show();

            BouncingTextOverlay.Start(host, new[] { "HI" });
            var oldText = Assert.IsAssignableFrom<Action<TimeSpan>>(Get(typeof(BouncingTextOverlay), "_hostedFrameCallback"));
            BouncingTextOverlay.Restart();
            Assert.NotSame(oldText, Get(typeof(BouncingTextOverlay), "_hostedFrameCallback"));
            oldText(late);
            Assert.NotEqual((TimeSpan?)late, (TimeSpan?)Get(typeof(BouncingTextOverlay), "_last"));

            BubbleOverlay.Start(host);
            var oldBubbles = Assert.IsAssignableFrom<Action<TimeSpan>>(Get(typeof(BubbleOverlay), "_hostedFrameCallback"));
            BubbleOverlay.Stop();
            BubbleOverlay.Start(host);
            Assert.NotSame(oldBubbles, Get(typeof(BubbleOverlay), "_hostedFrameCallback"));
            oldBubbles(late);
            Assert.NotEqual((TimeSpan?)late, (TimeSpan?)Get(typeof(BubbleOverlay), "_lastStep"));
        }
        finally
        {
            BouncingTextOverlay.Stop();
            BubbleOverlay.Stop();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BouncingTextOverlay.SkipPlatformChecksForTests,
                BouncingTextOverlay.ManualFramesForTests, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    private static List<BouncingTextOverlayWindow> BtWindows() =>
        ((System.Collections.IList)typeof(BouncingTextOverlay).GetField("Windows", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!)
            .Cast<BouncingTextOverlayWindow>().ToList();

    [Fact]
    public void Bubbles_on_demand_stage_only_opens_on_monitors_with_bubbles_and_closes_when_empty() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider);
        var stages = new Dictionary<PixelRect, Window>();
        var host = new Window();
        try
        {
            var left = MakeScreen(0, 0, 800, 600, true);
            var right = MakeScreen(800, 0, 800, 600, false);
            ScreenList.QueryOverride = _ => new[] { left, right };
            SharedOverlayHost.Configure = (w, b) => { stages[b] = w; w.Width = b.Width; w.Height = b.Height; return true; };
            BubbleOverlay.SkipPlatformChecksForTests = true;
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            (s.UnifiedOverlayHost, s.DualMonitorEnabled) = (true, true);
            host.Show();

            BubbleOverlay.Start(host);
            // Only ONE monitor received the initial spawned bubble; the other monitor has no stage window at all.
            var liveStages = stages.Values.Where(w => w.IsVisible).ToArray();
            Assert.Single(liveStages);
            Assert.All(BubbleOverlay.OpenWindows, w => Assert.False(w.IsVisible));

            // Clicking the bubble on the stage pops it directly without a separate BubbleOverlayWindow.
            var b = Assert.Single(BubbleOverlay.Field.Bubbles);
            b.Y = 300;
            foreach (var w in BubbleOverlay.OpenWindows) w.Sync();
            var ownerWin = BubbleOverlay.OpenWindows[b.Screen];
            var stage = liveStages[0];
            var localX = b.CenterX - ownerWin.Bounds.X;
            stage.MouseDown(new Point(localX, b.CenterY), MouseButton.Left);
            Assert.True(b.Popping);

            // Clearing the bubble releases the stage immediately.
            BubbleOverlay.Field.Bubbles.Clear();
            foreach (var w in BubbleOverlay.OpenWindows) w.Sync();
            Assert.False(stage.IsVisible);
        }
        finally
        {
            BubbleOverlay.Stop();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider) = saved;
            CoreSettings.ServiceProvider = provider;
        }
    });

    [Fact]
    public void BubbleOverlay_refuses_to_show_fallback_window_when_stage_and_click_through_are_refused() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-refusal-");
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests,
            BubbleOverlay.ConfigureWindowForTests, CoreAudio.PlayOneShotProvider);
        var sc = MakeScreen(0, 0, 800, 600, true);
        var host = new Window();
        var standalone = new BubbleOverlayWindow(0, sc.Bounds, 1) { HostedOnDemand = true };
        try
        {
            ScreenList.QueryOverride = _ => new[] { sc };
            CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
            (s.UnifiedOverlayHost, s.DualMonitorEnabled, s.ChaosPinOnTop) = (true, false, true);
            host.Show();

            // 1. Direct fallback in Sync: stage refused and real headless platform refuses SetInputRects/SetOverrideRedirect.
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 40, Clickable = true });
            SharedOverlayHost.Configure = (_, _) => false;
            BubbleOverlay.SkipPlatformChecksForTests = false;
            BubbleOverlay.ConfigureWindowForTests = null;
            Assert.False(standalone.Sync());
            Assert.False(standalone.IsVisible);

            // 2. Start path: even with UnifiedOverlayHost on, platform click-through refusal stops Start cleanly.
            BubbleOverlay.Field.Bubbles.Clear();
            BubbleOverlay.SkipPlatformChecksForTests = true;
            BubbleOverlay.ConfigureWindowForTests = (_, _, _, _, _) => false;
            SharedOverlayHost.Configure = (_, _) => false;
            BubbleOverlay.Start(host);
            Assert.False(BubbleOverlay.IsRunning);
            Assert.Equal(0, BubbleOverlay.WindowCount);

            // 3. Mid-run fallback: started on-demand, then both the stage and classic click-through are refused.
            BubbleOverlay.ConfigureWindowForTests = (_, _, _, _, _) => true;
            SharedOverlayHost.Configure = (w, b) => { w.Width = b.Width; w.Height = b.Height; return true; };
            BubbleOverlay.BeginChaos(host, _ => { });
            var open = Assert.Single(BubbleOverlay.OpenWindows);
            Assert.True(open.HostedOnDemand);
            Assert.False(open.IsVisible);

            SharedOverlayHost.Configure = (_, _) => false;
            BubbleOverlay.SkipPlatformChecksForTests = false;
            BubbleOverlay.ConfigureWindowForTests = null;
            var (sa, sb) = ChaosBubbleVariants.BuildBoundPair(1);
            BubbleOverlay.SpawnBoundPair(sa, sb);
            BubbleOverlay.TriggerPlayerRipple(new Point(-5000, -5000), 10, 500);
            var hoveredLive = new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 40, Clickable = true, Spec = new EffectBubbleSpec { IsLive = true } };
            BubbleOverlay.Field.Bubbles.Add(hoveredLive);
            BubbleOverlay.SetHover(0, 120, 120);
            BubbleOverlay.PointerHold(true, 120, 120);
            Assert.Equal(1, BubbleOverlay.BoundPairCount);
            Assert.Equal(1, BubbleOverlay.PlayerRippleCount);
            Assert.True(BubbleOverlay.Field.Held);
            Assert.True(BubbleOverlay.CursorOnLive);

            BubbleOverlay.OnFrame(TimeSpan.FromSeconds(1));
            Assert.False(open.IsVisible);
            Assert.Equal(0, BubbleOverlay.WindowCount);
            Assert.True(BubbleOverlay.IsChaosActive);
            Assert.Equal(0, BubbleOverlay.BoundPairCount);
            Assert.Equal(0, BubbleOverlay.PlayerRippleCount);
            Assert.False(BubbleOverlay.Field.Held);
            Assert.True(double.IsPositiveInfinity(BubbleOverlay.Field.CursorX));
            Assert.True(double.IsPositiveInfinity(BubbleOverlay.Field.CursorY));
            BubbleOverlay.Field.Bubbles.Add(hoveredLive);
            Assert.False(BubbleOverlay.CursorOnLive);
        }
        finally
        {
            BubbleOverlay.EndChaos();
            BubbleOverlay.Stop();
            BubbleOverlay.Field.Bubbles.Clear();
            standalone.Close();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, BubbleOverlay.SkipPlatformChecksForTests,
                BubbleOverlay.ConfigureWindowForTests, CoreAudio.PlayOneShotProvider) = saved;
            CoreSettings.ServiceProvider = provider;
            settings.TrySaveImmediate(suppressCloudBackup: true);
            dir.Delete(true);
        }
    });

    [Fact]
    public void PinkFilterOverlay_RefreshForChaosRun_swallows_refresh_exception_during_chaos_cleanup() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var dir = Directory.CreateTempSubdirectory("ccp-pink-chaos-cleanup-");
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService(Path.Combine(dir.FullName, "settings.json"));
        CoreSettings.ServiceProvider = () => settings;
        var s = settings.Current;
        var saved = (SharedOverlayHost.Configure, ScreenList.QueryOverride, CoreSession.IsEngineRunningProvider,
            PinkFilterOverlay.SkipPlatformChecksForTests);
        var host = new Window();
        try
        {
            var sc = MakeScreen(0, 0, 800, 600, true);
            ScreenList.QueryOverride = _ => new[] { sc };
            SharedOverlayHost.Configure = (w, b) => { w.Width = b.Width; w.Height = b.Height; return true; };
            CoreSession.IsEngineRunningProvider = () => true;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            (s.UnifiedOverlayHost, s.PinkFilterEnabled, s.GentleVisuals) = (true, true, false);
            host.Show();

            PinkFilterOverlay.Refresh(host);
            Assert.True(PinkFilterOverlay.IsShowing);

            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            ChaosRunHost.Overlay!.FinishCountdown();
            ChaosRunHost.StopTimerForTests();
            Assert.True(ChaosRunHost.IsActive);
            Assert.True(ChaosRunHost.IsDescending);

            ScreenList.QueryOverride = _ => throw new InvalidOperationException("screen query failed");
            var ex = Record.Exception(() => ChaosRunHost.ForceShutdown());
            Assert.Null(ex);
            Assert.False(ChaosRunHost.IsActive);
            Assert.False(ChaosRunHost.IsDescending);
        }
        finally
        {
            ScreenList.QueryOverride = saved.QueryOverride;
            ChaosRunHost.ForceShutdown();
            PinkFilterOverlay.CloseAll();
            host.Close();
            (SharedOverlayHost.Configure, ScreenList.QueryOverride, CoreSession.IsEngineRunningProvider,
                PinkFilterOverlay.SkipPlatformChecksForTests) = saved;
            CoreSettings.ServiceProvider = provider;
            settings.TrySaveImmediate(suppressCloudBackup: true);
            dir.Delete(true);
        }
    });

    [Fact]
    public void WinterHats_Dress_and_BrainDrain_preflight_and_InviteTicket_wobble_never_throw() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        // 1. Code-only Window has no NameScope: WinterHats.Dress must not throw.
        var bare = new Window { Width = 100, Height = 100 };
        try { WinterHats.Dress(bare); }
        finally { bare.Close(); }

        // 2. BrainDrainOverlay preflight skips creating/opening windows when compositor blur is unavailable.
        var oldCanBlur = BrainDrainOverlay.CanUseDesktopBlur;
        var oldScreens = BrainDrainOverlay.Screens;
        var oldRunning = CoreSession.IsEngineRunningProvider;
        var provider = CoreSettings.ServiceProvider;
        var settings = new SettingsService();
        var owner = new Window();
        try
        {
            BrainDrainOverlay.CloseAll();
            CoreSession.IsEngineRunningProvider = () => true;
            CoreSettings.ServiceProvider = () => settings;
            CoreSettings.Current.BrainDrainEnabled = true;
            CoreSettings.Current.BrainDrainBlurStrength = 50;
            BrainDrainOverlay.CanUseDesktopBlur = () => false;
            BrainDrainOverlay.Screens = _ => new[] { (new PixelRect(0, 0, 800, 600), 1.0, true) };
            BrainDrainOverlay.Start(owner);
            Assert.Empty(BrainDrainOverlay.Active);
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            owner.Close();
            BrainDrainOverlay.CanUseDesktopBlur = oldCanBlur;
            BrainDrainOverlay.Screens = oldScreens;
            CoreSession.IsEngineRunningProvider = oldRunning;
            CoreSettings.ServiceProvider = provider;
        }

        // 3. InviteTicket wobble uses BeatLoop instead of Animation.RunAsync(RotateTransform).
        var shell = new MainShellWindow { Width = 1200, Height = 800 };
        try
        {
            shell.Show();
            if (shell.FindControl<Button>("BtnInviteTicket") is { } ticket)
            {
                ticket.IsVisible = true;
                var ex = Record.Exception(() => shell.WobbleInviteTicket());
                Assert.Null(ex);
            }
        }
        finally
        {
            shell.Close();
        }
    });

    [Fact]
    public void SteamDraw_caches_image_for_DrawCached_and_UserLookupResult_handles_null_bools()
    {
        // 1. SteamDraw builds an immutable SKImage and DrawCached blits the same pixels without re-synthesis.
        using var draw = new ConditioningControlPanel.Services.Super.Draw.SteamDraw();
        Assert.False(draw.HasCachedImage);
        var field = new ConditioningControlPanel.SuperCore.SteamField(320, 180);
        for (int i = 0; i < field.Fog.Length; i++) field.Fog[i] = 0.8f;
        var bounds = new SkiaSharp.SKRect(0, 0, 160, 90);
        using var bmp1 = new SkiaSharp.SKBitmap(160, 90, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        using var bmp2 = new SkiaSharp.SKBitmap(160, 90, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul);
        using (var c1 = new SkiaSharp.SKCanvas(bmp1))
            draw.Draw(c1, bounds, field, new SkiaSharp.SKColor(0xFF, 0x69, 0xB4), 0.7, Array.Empty<string>(), null, null, 1.25);
        Assert.True(draw.HasCachedImage);
        using (var c2 = new SkiaSharp.SKCanvas(bmp2))
            draw.DrawCached(c2, bounds);
        Assert.Equal(bmp1.GetPixel(80, 45), bmp2.GetPixel(80, 45));
        Assert.True(bmp2.GetPixel(80, 45).Alpha > 0);

        // 2. UserLookupResult ignores null server fields for non-nullable bool/int properties.
        const string json = """{"display_name":"test","is_online":null,"is_patreon":null,"is_whitelisted":null,"is_staff":null,"patreon_tier":null,"is_season0_og":null}""";
        var lookup = Newtonsoft.Json.JsonConvert.DeserializeObject<ConditioningControlPanel.Services.UserLookupResult>(json);
        Assert.NotNull(lookup);
        Assert.False(lookup!.IsOnline);
        Assert.False(lookup.IsPatreon);
        Assert.Equal(0, lookup.PatreonTier);
    }
}
