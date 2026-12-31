using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Flash;
using Xunit;
using ZOrder = ConditioningControlPanel.Avalonia.Platform.OverlayZOrder;
using X11Overlay = ConditioningControlPanel.Avalonia.Platform.X11Overlay;

namespace CCP.Avalonia.Tests;

/// <summary>Lane h7: the shared stage keeps WPF 7.4.5's overlay order (table in handoff-1209/linux-parity/h7-stage-order.md).
/// WPF draws every flash, the pink tint, subliminal cards and ambient bubbles as layers of ONE compositor host per monitor
/// (CompositorLayers), pins that host directly under a playing mandatory video (OverlayService.cs:3246-3251, #497) unless a
/// Deeper band is live, and takes flash clicks through a hook where a bubble wins (FlashService.cs:2648-2720, #1416).</summary>
[Collection(RunsAloneCollection.Name)]
public sealed class StageOrderTests
{
    private static Bitmap Picture() => new(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/flash.png"));

    private static readonly PixelRect ScreenBounds = new(0, 0, 1280, 720);

    /// <summary>One headless screen, a capturing stage, the pink tint allowed, everything restored after.</summary>
    private static void WithStage(Action<Func<Window?>, global::Avalonia.Platform.Screen, Window> body)
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var s = CoreSettings.Current;
        var saved = (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashGlowEnabled, s.FlashGazePopEnabled, s.FlashGazeLingerEnabled,
            s.FlashMotionStyle, s.FlashClickable, s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.GentleVisuals, s.DualMonitorEnabled);
        var seams = (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.StackBelow, SharedOverlayHost.LiveVideos,
            SharedOverlayHost.ApplyInput, FlashOverlay.Present, ScreenList.QueryOverride, PinkFilterOverlay.SkipPlatformChecksForTests,
            CoreSession.IsEngineRunningProvider);
        Window? stage = null;
        var screen = MultiMonitorResultTests.MakeScreen(1.0, ScreenBounds, ScreenBounds, true);
        var host = new Window();
        try
        {
            (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashGlowEnabled, s.FlashGazePopEnabled, s.FlashGazeLingerEnabled,
                s.FlashMotionStyle, s.FlashClickable, s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.GentleVisuals, s.DualMonitorEnabled) =
                (true, false, false, false, false, FlashMotionStyle.Still, false, true, false, false, false);
            ScreenList.QueryOverride = _ => new[] { screen };
            SharedOverlayHost.Configure = (w, b) => { stage = w; w.Width = b.Width; w.Height = b.Height; return true; };
            SharedOverlayHost.Raise = _ => true;
            SharedOverlayHost.StackBelow = (_, _) => true;
            SharedOverlayHost.ApplyInput = (_, _, _) => true;
            FlashOverlay.Present = (_, _, _) => true;
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            CoreSession.IsEngineRunningProvider = () => true;
            host.Show();
            body(() => stage, screen, host);
        }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            SubliminalOverlay.CloseAll();
            PinkFilterOverlay.CloseAll();
            BubbleOverlay.Stop();
            host.Close();
            (s.UnifiedOverlayHost, s.FlashSolidMode, s.FlashGlowEnabled, s.FlashGazePopEnabled, s.FlashGazeLingerEnabled,
                s.FlashMotionStyle, s.FlashClickable, s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.GentleVisuals, s.DualMonitorEnabled) = saved;
            (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.StackBelow, SharedOverlayHost.LiveVideos,
                SharedOverlayHost.ApplyInput, FlashOverlay.Present, ScreenList.QueryOverride, PinkFilterOverlay.SkipPlatformChecksForTests,
                CoreSession.IsEngineRunningProvider) = seams;
        }
    }

    private static bool Flash(global::Avalonia.Platform.Screen screen, PixelRect rect, bool clickable) =>
        FlashOverlay.Show(Picture(), rect, "sample.png", screen, 0.8, TimeSpan.Zero, TimeSpan.FromSeconds(30), clickable,
            ambient: false, hydraGeneration: 0);

    private static string Name(Control c) => c switch
    {
        StageInputSlot => "flash",
        _ when FlashOverlay.Hosted.Any(h => ReferenceEquals(h.Root, c)) => "flash",
        _ when PinkFilterOverlay.HostedShown.Any(t => ReferenceEquals(t.Root, c)) => "tint",
        _ => c.ZIndex == CompositorLayers.Subliminal ? "subliminal" : $"z{c.ZIndex}",
    };

    // WPF CompositorLayers: Flash 30 < (tint under 35) < Subliminal 40 < Bubbles 45 < Spiral 60 < tint 70 < Whirlpool 72 < Fx 120.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_flash_kind_and_the_tint_share_one_stage_in_WPF_layer_order(bool tintUnder) => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) =>
        {
            var s = CoreSettings.Current;
            s.PinkFilterUnderEffects = tintUnder;
            s.FlashClickable = true;
            PinkFilterOverlay.Refresh(host);
            var tint = Assert.Single(PinkFilterOverlay.HostedShown);
            Assert.Empty(PinkFilterOverlay.Shown);   // no tint window of its own
            Assert.Equal(tintUnder ? CompositorLayers.PinkTintUnder : CompositorLayers.PinkTint, tint.Root.ZIndex);

            Assert.True(Flash(screen, new PixelRect(40, 40, 200, 150), clickable: false));    // plain
            Assert.True(Flash(screen, new PixelRect(300, 40, 200, 150), clickable: true));    // clickable
            s.FlashGlowEnabled = true;
            Assert.True(Flash(screen, new PixelRect(560, 40, 200, 150), clickable: false));   // glowing
            s.FlashGlowEnabled = false;
            s.FlashMotionStyle = FlashMotionStyle.DriftBounce;
            Assert.True(Flash(screen, new PixelRect(40, 300, 200, 150), clickable: false));   // moving
            s.FlashMotionStyle = FlashMotionStyle.Still;
            Assert.True(SubliminalOverlay.ShowHosted(ScreenBounds, "TEST", 0.8, TimeSpan.FromSeconds(30), (_, _) => { }));

            // No flash or tint window outside the stage: every flash window is a never-shown state bag.
            foreach (var (w, _) in FlashOverlay.Active)
            {
                Assert.True(w.Staged);
                Assert.False(((Window)w).IsVisible);
                Assert.Same(stage(), w.StageWindow);
            }
            Assert.Equal(4, FlashOverlay.Active.Count + FlashOverlay.Hosted.Count);   // a plain look may take the lighter item
            Assert.Contains(FlashOverlay.Active, a => a.Window.TakesClicks);

            var canvas = Assert.IsType<Grid>(stage()!.Content);
            var order = SharedOverlayHost.LayerOrder(canvas).Select(Name).ToArray();
            Assert.Equal(tintUnder
                ? new[] { "flash", "flash", "flash", "flash", "tint", "subliminal" }
                : new[] { "flash", "flash", "flash", "flash", "subliminal", "tint" }, order);
            // Only the clickable flash's slot takes the pointer inside the stage.
            Assert.Single(canvas.Children, c => c.IsHitTestVisible);
            Assert.Single(SharedOverlayHost.InputOf(stage()!));

            // Panic clears the stage at once (FlashOverlay.CloseAll is the flash leg of PanicSurfaces).
            FlashOverlay.CloseAll(final: false);
            Assert.Empty(FlashOverlay.Active);
            Assert.DoesNotContain(canvas.Children, c => c is StageInputSlot);
            Assert.Empty(SharedOverlayHost.InputOf(stage()!));
        }));

    // WPF OverlayService.cs:3246-3251 + 3382-3391: the host sits directly under a playing video; a live Deeper band puts it
    // above. FlashService.RaiseAllToFront (:342-375) never lifts the host over the video.
    [Fact]
    public void The_stage_with_its_flashes_and_tint_sits_under_a_video_and_over_it_only_in_a_Deeper_band() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) =>
        {
            var events = new List<string>();
            var video = new Window();
            try
            {
                CoreSettings.Current.FlashClickable = true;
                PinkFilterOverlay.Refresh(host);
                Assert.True(Flash(screen, new PixelRect(300, 40, 200, 150), clickable: true));
                var st = stage()!;
                SharedOverlayHost.Raise = w => { events.Add(ReferenceEquals(w, st) ? "raise stage" : "raise other"); return true; };
                SharedOverlayHost.StackBelow = (w, _) => { events.Add(ReferenceEquals(w, st) ? "stage under video" : "other under video"); return true; };
                video.Show();
                SharedOverlayHost.LiveVideos = () => new[] { video };

                SharedOverlayHost.ReassertVideoOrder();
                Assert.Equal(new[] { "stage under video" }, events.Distinct());
                events.Clear();
                var raised = new List<Window>();
                FlashOverlay.RaiseAll(raised.Add);
                Assert.Empty(raised);   // the staged flash's stage stays under the video

                SharedOverlayHost.BeginDeeperOverlayBand();
                try { Assert.Contains("raise stage", events); Assert.DoesNotContain("stage under video", events); }
                finally { SharedOverlayHost.EndDeeperOverlayBand(); }
                Assert.Equal("stage under video", events[^1]);

                SharedOverlayHost.LiveVideos = () => Array.Empty<Window>();
                raised.Clear();
                FlashOverlay.RaiseAll(raised.Add);
                Assert.Equal(new[] { st }, raised);   // no video: the stage is raised once, never a flash window
            }
            finally { video.Close(); SharedOverlayHost.ResetDeeperOverlayBands(); }
        }));

    // WPF FlashService.cs:2685-2688 (#1416): a press where a live bubble covers a clickable flash is the bubble's; a press on
    // the bare flash is the flash's. Both ride one stage here, whose input is the union of their rects.
    [Fact]
    public void A_bubble_over_a_clickable_flash_takes_the_press_and_the_bare_flash_takes_its_own() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) =>
        {
            var saved = (BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider);
            try
            {
                BubbleOverlay.SkipPlatformChecksForTests = true;
                CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
                CoreSettings.Current.FlashClickable = true;
                Assert.True(Flash(screen, new PixelRect(300, 200, 300, 200), clickable: true));
                var (w, _) = FlashOverlay.Active[^1];
                Assert.True(Flash(screen, new PixelRect(800, 200, 300, 200), clickable: true));
                var (bare, _) = FlashOverlay.Active[^1];
                var st = stage()!;
                Assert.Same(st, bare.StageWindow);
                var bareSlot = Assert.IsType<StageInputSlot>(bare.StageSlot);

                // A press on a bare clickable flash is the flash's: a right press pops it, and a popping flash stops taking clicks.
                st.MouseDown(new Point(950, 300), MouseButton.Right);
                st.MouseUp(new Point(950, 300), MouseButton.Right);
                Assert.False(bare.TakesClicks);
                Assert.False(bareSlot.IsHitTestVisible);

                BubbleOverlay.Start(host);
                var bw = Assert.Single(BubbleOverlay.OpenWindows);
                var bubble = new AmbientBubble { Screen = 0, X = 290, Y = 190, Size = 120, Clickable = true };
                BubbleOverlay.Field.Bubbles.Add(bubble);
                bw.Sync();
                Assert.Same(st, bw.StageWindow);   // one stage: bubbles at 45 over the flash at 30
                Assert.True(SharedOverlayHost.InputOf(st).Length > 1);   // the flash rect and the bubble rows

                Assert.True(BubbleOverlay.BubbleAt(new PixelPoint(350, 250)));
                Assert.False(BubbleOverlay.BubbleAt(new PixelPoint(560, 380)));
                // The field animates (ambient bubbles drift), so hold this one under the pointer as the press arrives.
                st.AddHandler(InputElement.PointerPressedEvent, (_, _) => (bubble.X, bubble.Y) = (290, 190),
                    global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
                st.MouseDown(new Point(350, 250), MouseButton.Right);
                Assert.True(w.TakesClicks);   // not popped: the bubble over it had the press
                st.MouseUp(new Point(350, 250), MouseButton.Right);
            }
            finally
            {
                BubbleOverlay.Stop();
                (BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider) = saved;
            }
        }));

    // WPF keeps a Chaos run's bubbles on their own ChaosBubbleHostOverlay, lifted over a playing video, while the host with
    // the tint stays under it (ChaosModeService.cs:760-776, OverlayService.cs:3297). Here the run's bubbles leave the stage.
    [Fact]
    public void A_chaos_run_keeps_the_tint_on_the_stage_and_its_bubbles_on_their_own_windows() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) =>
        {
            var saved = (BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider, CoreSettings.Current.ChaosPinOnTop);
            try
            {
                BubbleOverlay.SkipPlatformChecksForTests = true;
                CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
                CoreSettings.Current.ChaosPinOnTop = false;   // Free Desktop: the unified stage still stays in the topmost band
                PinkFilterOverlay.Refresh(host);
                ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
                Assert.True(ChaosRunHost.IsActive);
                Assert.Single(PinkFilterOverlay.HostedShown);
                Assert.Empty(PinkFilterOverlay.Shown);
                Assert.True(stage()!.Topmost);
                Assert.False(BubbleOverlay.OnDemandStageAllowed);
                BubbleOverlay.BeginChaos(host, _ => { });
                var bw = Assert.Single(BubbleOverlay.OpenWindows);
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 100, Y = 100, Size = 40, Clickable = true, Spec = new EffectBubbleSpec() });
                bw.Sync();
                Assert.Null(bw.StageWindow);
                Assert.False(bw.HostedOnDemand);
            }
            finally
            {
                ChaosRunHost.ForceShutdown();
                BubbleOverlay.EndChaos();
                (BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider, CoreSettings.Current.ChaosPinOnTop) = saved;
            }
        }));

    // Windows outside the stage keep WPF's slots against it: Lights Down's dim under every visible stage (KeepBelow +
    // the host's per-tick pin), the detached tube under the stage over her (#776), bouncing text above every layer.
    [Fact]
    public void Lights_down_the_tube_anchor_and_bouncing_text_are_slotted_against_the_stage() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) =>
        {
            Assert.Null(SharedOverlayHost.VisibleStageAt(new PixelPoint(10, 10)));
            Assert.True(Flash(screen, new PixelRect(40, 40, 200, 150), clickable: false));
            var st = stage()!;
            Assert.Same(st, SharedOverlayHost.VisibleStageAt(new PixelPoint(640, 360)));
            Assert.Null(SharedOverlayHost.VisibleStageAt(new PixelPoint(ScreenBounds.Right + 5, 10)));
            var above = new List<TopLevel>();
            SharedOverlayHost.AddVisibleStages(above);
            Assert.Equal(new TopLevel[] { st }, above);
            Assert.True(SharedOverlayHost.OwnWindowBand > CompositorLayers.Fx);
        }));

    // Proof stills (lane h7): four flashes of every kind and the pink tint on the one stage, composited with a mock
    // floating video in the native order the code asked for (StackBelow / Raise seams). Written to
    // C:/Projects/ccp-p9-proof/h7/ when C:/Projects exists.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Proof_still_flashes_and_tint_over_a_mock_video(bool deeperBand, bool tintUnder) => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) =>
        {
            var s = CoreSettings.Current;
            s.PinkFilterUnderEffects = tintUnder;
            s.PinkFilterOpacity = 30;
            s.FlashClickable = true;
            var video = MockVideo();
            try
            {
                PinkFilterOverlay.Refresh(host);
                Bitmap Art(string name) => new(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/" + name));
                bool Show(string art, PixelRect r, bool clickable) => FlashOverlay.Show(Art(art), r, art, screen, 0.9, TimeSpan.Zero,
                    TimeSpan.FromSeconds(30), clickable, ambient: false, hydraGeneration: 0);
                Assert.True(Show("flash.png", new PixelRect(60, 60, 320, 240), false));      // plain
                Assert.True(Show("fyp.png", new PixelRect(880, 60, 320, 240), true));        // clickable
                s.FlashGlowEnabled = true;
                Assert.True(Show("deeper.png", new PixelRect(80, 400, 320, 240), false));    // glowing
                s.FlashGlowEnabled = false;
                Assert.True(Show("bouncing_text.png", new PixelRect(860, 420, 320, 240), true));
                var st = stage()!;
                // Let the fades rise (real clock), then check every picture is on screen before the shot.
                var canvas = Assert.IsType<Grid>(st.Content);
                for (var until = DateTime.UtcNow.AddSeconds(2.5); DateTime.UtcNow < until;)
                {
                    System.Threading.Thread.Sleep(15);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }
                Assert.All(canvas.Children, c => Assert.True(c.Opacity > 0.05, $"{c.GetType().Name} z{c.ZIndex} still at {c.Opacity}"));

                // The order the code asks the platform for.
                var stageOverVideo = true;
                SharedOverlayHost.Raise = w => { if (ReferenceEquals(w, st)) stageOverVideo = true; return true; };
                SharedOverlayHost.StackBelow = (w, _) => { if (ReferenceEquals(w, st)) stageOverVideo = false; return true; };
                SharedOverlayHost.LiveVideos = () => new[] { video };
                if (deeperBand) SharedOverlayHost.BeginDeeperOverlayBand();
                try { SharedOverlayHost.ReassertVideoOrder(); }
                finally { if (deeperBand) SharedOverlayHost.EndDeeperOverlayBand(); }
                // EndDeeperOverlayBand re-seats under the video; the still shows the band's own order.
                if (deeperBand) stageOverVideo = true;
                Assert.Equal(deeperBand, stageOverVideo);

                var name = $"stage-{(deeperBand ? "deeper-band-over-video" : "under-video")}{(tintUnder ? "-tint-under" : "")}.png";
                SaveComposite(st, video, stageOverVideo, name);
            }
            finally { video.Close(); SharedOverlayHost.ResetDeeperOverlayBands(); }
        }));

    // ---- Lane s7: the Brain Drain pair against every other layer ----

    /// <summary>A drain on the one headless screen with every native call recorded (no frames unless the body sets a pump).</summary>
    private static void WithDrain(Action<List<string>> body)
    {
        var s = CoreSettings.Current;
        var saved = (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainKeepPicturesClear, s.BrainDrainMeltEnabled);
        var platform = (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage);
        var seams = (BrainDrainOverlay.Prepare, BrainDrainOverlay.PrepareInput, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
            BrainDrainOverlay.CreatePump, BrainDrainOverlay.Raise, BrainDrainOverlay.Below, BrainDrainOverlay.UnderVideo,
            BrainDrainOverlay.ReadBand, BrainDrainOverlay.OwnWindows, BrainDrainOverlay.Handle, BrainDrainOverlay.InvalidateFrame);
        var events = new List<string>();
        try
        {
            (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainKeepPicturesClear, s.BrainDrainMeltEnabled) = (true, 60, false, false);
            BrainDrainOverlay.CloseAll();
            BrainDrainOverlay.FramesAvailable = () => true;
            BrainDrainOverlay.Unmanage = (_, _) => true; // Headless windows have no native X11 handle.
            BrainDrainOverlay.Prepare = _ => true;
            BrainDrainOverlay.PrepareInput = _ => true;
            BrainDrainOverlay.Capture = (_, _) => true;
            BrainDrainOverlay.Alpha = (w, a) => w.Opacity = a;
            BrainDrainOverlay.Screens = _ => new[] { (ScreenBounds, 1.0, true) };
            BrainDrainOverlay.CreatePump = (_, _, _) => null;
            BrainDrainOverlay.InvalidateFrame = _ => { };
            BrainDrainOverlay.Raise = _ => events.Add("raise drain");
            BrainDrainOverlay.UnderVideo = (_, _) => { events.Add("drain under video"); return true; };
            BrainDrainOverlay.Below = (_, a) => events.Add(a is SharedOverlayStageWindow ? "drain under stage" : "drain under other");
            SharedOverlayHost.Raise = w => { events.Add(w is SharedOverlayStageWindow ? "raise stage" : "raise other"); return true; };
            SharedOverlayHost.StackBelow = (w, _) => { events.Add(w is SharedOverlayStageWindow ? "stage under video" : "other under video"); return true; };
            body(events);
        }
        finally
        {
            BrainDrainOverlay.CloseAll();
            (BrainDrainOverlay.FramesAvailable, BrainDrainOverlay.Unmanage) = platform;
            (s.BrainDrainEnabled, s.BrainDrainBlurStrength, s.BrainDrainKeepPicturesClear, s.BrainDrainMeltEnabled) = saved;
            (BrainDrainOverlay.Prepare, BrainDrainOverlay.PrepareInput, BrainDrainOverlay.Capture, BrainDrainOverlay.Alpha, BrainDrainOverlay.Screens,
                BrainDrainOverlay.CreatePump, BrainDrainOverlay.Raise, BrainDrainOverlay.Below, BrainDrainOverlay.UnderVideo,
                BrainDrainOverlay.ReadBand, BrainDrainOverlay.OwnWindows, BrainDrainOverlay.Handle, BrainDrainOverlay.InvalidateFrame) = seams;
        }
    }

    // WPF draws Brain Drain on the compositor's capture-excluded second surface, its own window per monitor
    // (CompositorEngine.cs:19-21, :510), and ReassertZOrder places it after the main host on every pass, forced every 5 s
    // (GetVisibleHostHandles :140-147, OverlayService.cs:950-957, 3248-3251): over the whole host, directly under a playing
    // video above the host, over both in a Deeper band; keep-clear sinks it under our windows last (:3307).
    [Fact]
    public void Brain_Drain_follows_every_stage_placement_so_it_sits_over_every_stage_layer() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) => WithDrain(events =>
        {
            var s = CoreSettings.Current;
            var video = new Window();
            try
            {
                BrainDrainOverlay.Start(host);
                var drain = Assert.Single(BrainDrainOverlay.Active);
                Assert.True(Flash(screen, new PixelRect(40, 40, 200, 150), clickable: false));
                var st = stage()!;
                Assert.Equal("raise drain", events[^1]);   // a fresh stage maps on top: the drain goes back over it

                events.Clear();
                SharedOverlayHost.RecoverPinnedStages();   // WPF's forced 5 s pass
                Assert.Equal(new[] { "raise stage", "raise drain" }, events);

                video.Show();
                SharedOverlayHost.LiveVideos = () => new[] { video };
                events.Clear();
                SharedOverlayHost.ReassertVideoOrder();
                Assert.Equal(new[] { "stage under video", "drain under video" }, events);   // video > drain > stage

                events.Clear();
                SharedOverlayHost.BeginDeeperOverlayBand();
                try { Assert.Equal(new[] { "raise stage", "raise drain" }, events); }   // band: drain > stage > video
                finally { SharedOverlayHost.EndDeeperOverlayBand(); }
                Assert.Equal(new[] { "stage under video", "drain under video" }, events.Skip(2));
                SharedOverlayHost.LiveVideos = () => Array.Empty<Window>();

                // Keep pictures clear: after the follow, the drain sinks under the lowest window of ours (the stage).
                BrainDrainOverlay.OwnWindows = () => new Window[] { st };
                BrainDrainOverlay.Handle = w => ReferenceEquals(w, drain) ? (IntPtr)1 : ReferenceEquals(w, st) ? (IntPtr)2 : IntPtr.Zero;
                BrainDrainOverlay.ReadBand = _ => new[] { new BrainDrainKeepClear.BandEntry((IntPtr)1, true, false), new BrainDrainKeepClear.BandEntry((IntPtr)2, true, false) };
                s.BrainDrainKeepPicturesClear = true;
                events.Clear();
                SharedOverlayHost.RecoverPinnedStages();
                Assert.Equal(new[] { "raise stage", "raise drain", "drain under stage" }, events);
                s.BrainDrainKeepPicturesClear = false;

                // The unified host off: WPF's legacy drain window sits under the attention layer, so it never follows.
                s.UnifiedOverlayHost = false;
                events.Clear();
                BrainDrainOverlay.FollowStage();
                Assert.Empty(events);
                s.UnifiedOverlayHost = true;

                // Panic: the drain goes at once and a later stage placement moves nothing of it.
                BrainDrainOverlay.CloseAll();
                Assert.Empty(BrainDrainOverlay.Active);
                events.Clear();
                SharedOverlayHost.RecoverPinnedStages();
                Assert.Equal(new[] { "raise stage" }, events);
            }
            finally { video.Close(); SharedOverlayHost.ResetDeeperOverlayBands(); }
        })));

    // X11 (seen on openbox at :87): a managed drain's raise only restacks it among managed frames, never over the
    // override-redirect stage, so the host goes override-redirect before it maps, as the stage does.
    [Fact]
    public void The_drain_host_is_unmanaged_before_it_maps_so_a_raise_can_take_it_over_the_stage() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) => WithDrain(events =>
        {
            var saved = BrainDrainOverlay.Unmanage;
            var seen = new List<(bool Visible, PixelRect Bounds)>();
            try
            {
                BrainDrainOverlay.Unmanage = (w, b) => { seen.Add((w.IsVisible, b)); return true; };
                BrainDrainOverlay.Start(host);
                Assert.Single(BrainDrainOverlay.Active);
                Assert.Equal(new[] { (false, ScreenBounds) }, seen);
                BrainDrainOverlay.CloseAll();

                BrainDrainOverlay.Unmanage = (_, _) => false;   // refused: no drain window is left half made
                BrainDrainOverlay.Start(host);
                Assert.Empty(BrainDrainOverlay.Active);
            }
            finally { BrainDrainOverlay.Unmanage = saved; }
        })));

    // WPF BubbleCountService.EffectsHoldWindowHandles (:86-108): with "pause effects during a round" the count windows
    // AND the answer card (BubbleCountResultWindow) are the anchors ReassertZOrder pins the spiral, tint, Brain Drain,
    // corner GIFs and the hosts under (OverlayService.cs:3186-3196). Once the count windows close the answer card still
    // holds them, and a stage raised meanwhile (a new flash, the 5 s pass) is seated under it, never over it.
    [Fact]
    public void Effects_stay_under_the_bubble_count_answer_card_while_a_round_holds_them() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) => WithDrain(events =>
        {
            var saved = (ZOrder.RoundHoldsEffects, ZOrder.RoundCountWindows, ZOrder.RoundAnswerCards, ZOrder.RaiseEffect,
                ZOrder.NeedsTopmostPin, X11Overlay.StackBelowRequestedForTests);
            Window count = new() { Width = 200, Height = 100 }, card = new() { Width = 200, Height = 100 };
            var cards = new List<Window>();
            var counts = new List<Window>();
            try
            {
                ZOrder.Stop();
                ZOrder.RoundHoldsEffects = () => true;
                ZOrder.RoundCountWindows = () => counts;
                ZOrder.RoundAnswerCards = () => cards;
                bool IsDrain(Window w) => BrainDrainOverlay.Active.Contains(w);
                ZOrder.RaiseEffect = w => events.Add(IsDrain(w) ? "tick raise drain" : "tick raise other");
                ZOrder.NeedsTopmostPin = _ => false;
                X11Overlay.StackBelowRequestedForTests = (w, a) =>
                    events.Add((IsDrain(w) ? "tick drain" : "tick other")
                        + (ReferenceEquals(a, card) ? " under card" : ReferenceEquals(a, count) ? " under count" : " under ?"));

                BrainDrainOverlay.Start(host);
                Assert.Single(BrainDrainOverlay.Active);
                Assert.True(Flash(screen, new PixelRect(40, 40, 200, 150), clickable: false));

                // The round: the count window up first.
                count.Show(); counts.Add(count);
                events.Clear();
                ZOrder.Tick();
                Assert.Contains("tick drain under count", events);
                Assert.Contains("stage under video", events);
                Assert.DoesNotContain("raise stage", events);

                // The count closes and the answer card is the only anchor.
                counts.Clear(); count.Close();
                card.Show(); cards.Add(card);
                events.Clear();
                ZOrder.Tick();
                Assert.Contains("tick drain under card", events);
                Assert.Contains("stage under video", events);
                Assert.Contains("drain under video", events);
                Assert.DoesNotContain("raise stage", events);
                Assert.DoesNotContain("raise drain", events);
                Assert.DoesNotContain("tick raise drain", events);

                // An effect raised while the card is up: a new flash re-seats the stage, then the 5 s pass runs.
                events.Clear();
                Assert.True(Flash(screen, new PixelRect(300, 200, 200, 150), clickable: false));
                SharedOverlayHost.RecoverPinnedStages();
                Assert.Contains("stage under video", events);
                Assert.Contains("drain under video", events);
                Assert.DoesNotContain("raise stage", events);
                Assert.DoesNotContain("raise drain", events);

                // The card closes: the effects go back on top (WPF :3396-3406), the stage and then the drain.
                cards.Clear(); card.Close();
                events.Clear();
                ZOrder.Tick();
                Assert.Contains("tick raise drain", events);
                Assert.Contains("raise stage", events);
                Assert.True(events.LastIndexOf("raise drain") > events.LastIndexOf("raise stage"));

                // The option off: an answer card anchors nothing.
                ZOrder.RoundHoldsEffects = () => false;
                var other = new Window { Width = 200, Height = 100 };
                other.Show(); cards.Add(other);
                events.Clear();
                ZOrder.Tick();
                Assert.DoesNotContain(events, e => e.Contains("under"));
                other.Close();
            }
            finally
            {
                ZOrder.Stop();
                (ZOrder.RoundHoldsEffects, ZOrder.RoundCountWindows, ZOrder.RoundAnswerCards, ZOrder.RaiseEffect,
                    ZOrder.NeedsTopmostPin, X11Overlay.StackBelowRequestedForTests) = saved;
                if (count.IsVisible) count.Close();
                if (card.IsVisible) card.Close();
            }
        })));

    // WPF ReassertZOrder (OverlayService.cs:3213-3244): legacy windows, then corner GIFs, then the hosts with the excluded
    // Brain Drain surface last; with the host off its legacy drain windows go before the corner GIFs.
    [Fact]
    public void The_reconciler_places_the_drain_after_the_corner_gifs_under_the_unified_host() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        Window tint = new(), spiral = new(), blur = new(), corner = new();
        Assert.Equal(new[] { tint, spiral, corner, blur },
            global::ConditioningControlPanel.Avalonia.Platform.OverlayZOrder.Effects(new[] { tint }, new[] { spiral }, new[] { blur }, new[] { corner }, unifiedHost: true));
        Assert.Equal(new[] { tint, spiral, blur, corner },
            global::ConditioningControlPanel.Avalonia.Platform.OverlayZOrder.Effects(new[] { tint }, new[] { spiral }, new[] { blur }, new[] { corner }, unifiedHost: false));
    });

    // WPF bouncing text is its own topmost window re-raised every 0.5 s (BouncingTextService.cs:365-372), so it stays over
    // the drain. Here it rides the stage at OwnWindowBand, which the drain now covers, so while a drain is up the words move
    // to their own windows, and back once it is gone, without restarting the run.
    [Fact]
    public void Bouncing_text_leaves_the_stage_for_its_own_windows_while_a_drain_is_up() => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) => WithDrain(events =>
        {
            var s = CoreSettings.Current;
            var saved = (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, s.BouncingTextAlwaysOnTop);
            try
            {
                (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, s.BouncingTextAlwaysOnTop) = (true, true, false);
                BouncingTextOverlay.Start(host);
                Assert.True(BouncingTextOverlay.OnStage);
                BouncingTextOverlay.Advance(0.016);
                var w = Assert.Single(BouncingTextOverlay.OpenWindows);
                Assert.Same(stage(), w.StageWindow);
                Assert.False(w.IsVisible);

                BrainDrainOverlay.Start(host);
                Assert.Single(BrainDrainOverlay.Active);
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.True(BouncingTextOverlay.IsRunning);
                Assert.False(BouncingTextOverlay.OnStage);
                Assert.Null(w.StageWindow);
                Assert.True(w.IsVisible);
                Assert.Same(w.Canvas, w.Content);
                Assert.Equal(SharedOverlayHost.OwnWindowBand, w.Canvas.ZIndex);

                BrainDrainOverlay.CloseAll();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.True(BouncingTextOverlay.OnStage);
                Assert.False(w.IsVisible);
                BouncingTextOverlay.Advance(0.016);
                Assert.NotNull(w.StageWindow);
            }
            finally
            {
                BouncingTextOverlay.Stop();
                (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, s.BouncingTextAlwaysOnTop) = saved;
            }
        })));

    private static void MockDesktop(SkiaSharp.SKCanvas c, int w, int h)
    {
        using var sky = SkiaSharp.SKShader.CreateLinearGradient(new SkiaSharp.SKPoint(0, 0), new SkiaSharp.SKPoint(w, h),
            new[] { new SkiaSharp.SKColor(0x2A, 0x24, 0x48), new SkiaSharp.SKColor(0x6B, 0x3A, 0x7A), new SkiaSharp.SKColor(0x1D, 0x5C, 0x78) },
            SkiaSharp.SKShaderTileMode.Clamp);
        using (var bg = new SkiaSharp.SKPaint { Shader = sky }) c.DrawRect(0, 0, w, h, bg);
        using var p = new SkiaSharp.SKPaint { IsAntialias = true };
        using var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.Default, 20);
        void Win(float x, float y, float ww, float hh, SkiaSharp.SKColor title)
        {
            p.Color = new SkiaSharp.SKColor(0xF4, 0xF1, 0xEA); c.DrawRoundRect(x, y, ww, hh, 8, 8, p);
            p.Color = title; c.DrawRoundRect(x, y, ww, 34, 8, 8, p); c.DrawRect(x, y + 20, ww, 14, p);
            p.Color = new SkiaSharp.SKColor(0x30, 0x30, 0x38);
            for (float ty = y + 66; ty < y + hh - 14; ty += 28) c.DrawText("a desktop app the drain blurs", x + 18, ty, font, p);
        }
        Win(60, 60, 560, 330, new SkiaSharp.SKColor(0xE8, 0x5C, 0x9C));
        Win(680, 120, 540, 300, new SkiaSharp.SKColor(0x4C, 0xA8, 0xE0));
        Win(240, 430, 640, 230, new SkiaSharp.SKColor(0x7C, 0xC8, 0x6C));
    }

    private static SkiaSharp.SKBitmap Sk(Bitmap bitmap)
    {
        using var ms = new System.IO.MemoryStream();
        bitmap.Save(ms);
        ms.Position = 0;
        return SkiaSharp.SKBitmap.Decode(ms);
    }

    // Proof stills (lane s7): a plain flash, a subliminal card, an ambient bubble, the spiral and the pink tint on the one
    // stage, the real drain (its pump blurring a mock desktop, which is all the capture sees since our overlays are left
    // out), and bouncing text, composited in the native order the code asked for. Default: the veil over the whole stage
    // and the words crisp over it (WPF's excluded surface after the host, BouncingTextService's 0.5 s raise). Keep pictures
    // clear: the veil under the stage. Written to C:/Projects/ccp-p9-proof/s7/ when C:/Projects exists.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Proof_still_brain_drain_against_the_stage(bool keepClear) => AvaloniaTestDispatcher.Run(() =>
        WithStage((stage, screen, host) => WithDrain(events =>
        {
            if (!System.IO.Directory.Exists("C:/Projects")) return;
            var s = CoreSettings.Current;
            var saved = (BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider, SpiralOverlay.SkipPlatformChecksForTests,
                BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests,
                s.SpiralEnabled, s.SpiralOpacity, s.PinkFilterOpacity, s.BouncingTextAlwaysOnTop, s.BrainDrainBlurStrength);
            const int W = 1280, H = 720, Ds = 4;
            try
            {
                (BubbleOverlay.SkipPlatformChecksForTests, SpiralOverlay.SkipPlatformChecksForTests,
                    BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests) = (true, true, true, true);
                CoreAudio.PlayOneShotProvider = (_, _, _, _, _) => { };
                (s.SpiralEnabled, s.SpiralOpacity, s.PinkFilterOpacity, s.BouncingTextAlwaysOnTop, s.BrainDrainBlurStrength) = (true, 30, 25, false, 70);

                using var desk = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(W, H, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque));
                using (var dc = new SkiaSharp.SKCanvas(desk)) MockDesktop(dc, W, H);
                using var small = desk.Resize(new SkiaSharp.SKImageInfo(W / Ds, H / Ds, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque),
                    SkiaSharp.SKFilterQuality.Medium);
                var smallBytes = small.Bytes;
                BrainDrainOverlay.CreatePump = (_, _, look) => new BrainDrainCapturePump(
                    () => new BrainDrainCapturePump.Frame(W / Ds, H / Ds, (byte[])smallBytes.Clone()), TimeSpan.FromMilliseconds(15), Ds, look.Melt);

                PinkFilterOverlay.Refresh(host);
                Bitmap Art(string name) => new(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/" + name));
                Assert.True(FlashOverlay.Show(Art("flash.png"), new PixelRect(90, 90, 380, 285), "flash.png", screen, 0.95, TimeSpan.Zero,
                    TimeSpan.FromSeconds(30), false, ambient: false, hydraGeneration: 0));
                // Run the fade-in steps at once; the 3 s first-frame guard and the fade-out (after the 30 s hold) never run.
                Assert.True(SubliminalOverlay.ShowHosted(ScreenBounds, "CARD UNDER", 0.9, TimeSpan.FromSeconds(30),
                    (a, d) => { if (d < TimeSpan.FromSeconds(2)) a(); }));
                BubbleOverlay.Start(host);
                var bw = Assert.Single(BubbleOverlay.OpenWindows);
                BubbleOverlay.Field.Bubbles.Add(new AmbientBubble { Screen = 0, X = 930, Y = 430, Size = 170, Clickable = true });
                bw.Sync();
                SpiralOverlay.Refresh(host);
                for (var until = DateTime.UtcNow.AddSeconds(30); !SpiralOverlay.IsShowing && DateTime.UtcNow < until;)
                {
                    System.Threading.Thread.Sleep(50);
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }
                Assert.True(SpiralOverlay.IsShowing, "the spiral decoded onto the stage");

                BrainDrainOverlay.Start(host);
                var drain = Assert.Single(BrainDrainOverlay.Active);
                BouncingTextOverlay.Start(host);
                Assert.False(BouncingTextOverlay.OnStage);   // a drain is up: the words have their own window
                var words = Assert.Single(BouncingTextOverlay.OpenWindows);
                var st = stage()!;
                for (var until = DateTime.UtcNow.AddSeconds(2.5); DateTime.UtcNow < until;)
                {
                    System.Threading.Thread.Sleep(15);
                    BouncingTextOverlay.Advance(0.015);
                    BrainDrainOverlay.PresentFrames();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                }
                var veil = Assert.IsType<UndertowCanvas>(drain.Content);
                Assert.NotNull(veil.FirstFrameByte());

                if (keepClear)
                {
                    BrainDrainOverlay.OwnWindows = () => new Window[] { st };
                    BrainDrainOverlay.Handle = w => ReferenceEquals(w, drain) ? (IntPtr)1 : ReferenceEquals(w, st) ? (IntPtr)2 : IntPtr.Zero;
                    BrainDrainOverlay.ReadBand = _ => new[] { new BrainDrainKeepClear.BandEntry((IntPtr)1, true, false), new BrainDrainKeepClear.BandEntry((IntPtr)2, true, false) };
                    s.BrainDrainKeepPicturesClear = true;
                }
                events.Clear();
                SharedOverlayHost.RecoverPinnedStages();   // the 5 s pass decides the order shown
                bool veilOverStage = !events.Contains("drain under stage") && events.LastIndexOf("raise drain") > events.LastIndexOf("raise stage");
                Assert.Equal(!keepClear, veilOverStage);

                using var surface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(W, H, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
                var c = surface.Canvas;
                c.DrawBitmap(desk, 0, 0);
                using var stageShot = Sk(Snapshot(st, new Size(W, H)));
                using var veilSurface = SkiaSharp.SKSurface.Create(new SkiaSharp.SKImageInfo(W, H, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Premul));
                veilSurface.Canvas.Clear(SkiaSharp.SKColors.Transparent);
                Assert.True(veil.Draw(veilSurface.Canvas));
                using var veilShot = veilSurface.Snapshot();
                using var veilPaint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White.WithAlpha((byte)Math.Round(drain.Opacity * 255)) };
                if (veilOverStage) { c.DrawBitmap(stageShot, 0, 0); c.DrawImage(veilShot, 0, 0, veilPaint); }
                else { c.DrawImage(veilShot, 0, 0, veilPaint); c.DrawBitmap(stageShot, 0, 0); }
                using var wordShot = Sk(Snapshot(words, new Size(W, H)));
                c.DrawBitmap(wordShot, 0, 0);
                using (var label = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White, IsAntialias = true })
                using (var back = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(0, 0, 0, 170) })
                using (var font = new SkiaSharp.SKFont(SkiaSharp.SKTypeface.Default, 17))
                {
                    c.DrawRect(0, H - 34, W, 34, back);
                    c.DrawText(keepClear
                        ? "Keep pictures clear: veil under the stage (flash, card, bubble, spiral, tint crisp), words crisp"
                        : "Default (WPF 7.4.5): veil over the whole stage (flash, card, bubble, spiral, tint), words crisp over it",
                        12, H - 11, font, label);
                }
                var dir = "C:/Projects/ccp-p9-proof/s7";
                System.IO.Directory.CreateDirectory(dir);
                using var png = surface.Snapshot().Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, keepClear ? "drain-keep-clear.png" : "drain-over-stage.png"), png.ToArray());
            }
            finally
            {
                BouncingTextOverlay.Stop();
                SpiralOverlay.CloseAll();
                BubbleOverlay.Stop();
                (BubbleOverlay.SkipPlatformChecksForTests, CoreAudio.PlayOneShotProvider, SpiralOverlay.SkipPlatformChecksForTests,
                    BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests,
                    s.SpiralEnabled, s.SpiralOpacity, s.PinkFilterOpacity, s.BouncingTextAlwaysOnTop, s.BrainDrainBlurStrength) = saved;
            }
        })));

    private static Window MockVideo()
    {
        var picture = new Bitmap(global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.Open("features/breakout.png"));
        var w = new Window
        {
            Width = 560, Height = 315, Position = new PixelPoint(360, 200), SystemDecorations = global::Avalonia.Controls.WindowDecorations.None,
            Background = global::Avalonia.Media.Brushes.Black,
            Content = new Grid
            {
                Children =
                {
                    new Image { Source = picture, Stretch = global::Avalonia.Media.Stretch.UniformToFill },
                    new Border
                    {
                        VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Bottom, Height = 34,
                        Background = new global::Avalonia.Media.SolidColorBrush(global::Avalonia.Media.Color.FromArgb(200, 0, 0, 0)),
                        Child = new TextBlock { Text = "MOCK MANDATORY VIDEO  0:12 / 0:30", Foreground = global::Avalonia.Media.Brushes.White,
                            Margin = new Thickness(12, 0), VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center, FontSize = 14 },
                    },
                },
            },
        };
        w.Show();
        return w;
    }

    private static Bitmap Snapshot(Visual v, Size size)
    {
        var rtb = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height), new Vector(96, 96));
        rtb.Render(v);
        return rtb;
    }

    private static void SaveComposite(Window stage, Window video, bool stageOverVideo, string name)
    {
        if (!System.IO.Directory.Exists("C:/Projects")) return;
        var dir = "C:/Projects/ccp-p9-proof/h7";
        System.IO.Directory.CreateDirectory(dir);
        var stageShot = Snapshot(stage, new Size(ScreenBounds.Width, ScreenBounds.Height));
        var videoShot = Snapshot(video, new Size(video.Width, video.Height));
        var desk = new global::Avalonia.Controls.Canvas
        {
            Width = ScreenBounds.Width, Height = ScreenBounds.Height,
            Background = new global::Avalonia.Media.LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new(global::Avalonia.Media.Color.Parse("#2b3a55"), 0), new(global::Avalonia.Media.Color.Parse("#11161f"), 1) },
            },
        };
        var stageImage = new Image { Source = stageShot, Width = ScreenBounds.Width, Height = ScreenBounds.Height };
        var videoImage = new Image { Source = videoShot, Width = video.Width, Height = video.Height };
        global::Avalonia.Controls.Canvas.SetLeft(videoImage, video.Position.X);
        global::Avalonia.Controls.Canvas.SetTop(videoImage, video.Position.Y);
        var label = new TextBlock
        {
            Text = stageOverVideo ? "Deeper band live: the stage (four flashes, pink tint) over the video" : "Video playing: the stage (four flashes, pink tint) directly under the video",
            Foreground = global::Avalonia.Media.Brushes.White, FontSize = 16, Margin = new Thickness(12, 690, 0, 0),
        };
        desk.Children.Add(new TextBlock { Text = "desktop", Foreground = global::Avalonia.Media.Brushes.Gray, FontSize = 40, Margin = new Thickness(520, 600, 0, 0) });
        if (stageOverVideo) { desk.Children.Add(videoImage); desk.Children.Add(stageImage); }
        else { desk.Children.Add(stageImage); desk.Children.Add(videoImage); }
        desk.Children.Add(label);
        var frame = new Window { Width = ScreenBounds.Width, Height = ScreenBounds.Height, Content = desk };
        frame.Show();
        try
        {
            using var shot = (RenderTargetBitmap)Snapshot(frame, new Size(ScreenBounds.Width, ScreenBounds.Height));
            shot.Save(System.IO.Path.Combine(dir, name));
        }
        finally { frame.Close(); }
    }
}
