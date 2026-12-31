using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

[Collection(RunsAloneCollection.Name)]
public sealed class SubliminalSolidHostTests
{
    [Fact]
    public void Hosted_card_fades_holds_and_retires() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var configure = SharedOverlayHost.Configure;
        var settingsProvider = ConditioningControlPanel.CoreSettings.ServiceProvider;
        ConditioningControlPanel.CoreSettings.ServiceProvider = null;
        Window? stage = null;
        SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 300; w.Height = 200; return true; };
        var requestFrame = SubliminalOverlayWindow.RequestFrame;
        SubliminalOverlayWindow.RequestFrame = (_, frame) => frame(TimeSpan.Zero); // the envelope starts on the first frame
        var scheduled = new List<(TimeSpan At, Action Fire)>();
        void Advance(TimeSpan at)
        {
            foreach (var item in scheduled.Where(item => item.At <= at).OrderBy(item => item.At).ToArray())
            {
                scheduled.Remove(item);
                item.Fire();
            }
        }
        try
        {
            var hold = TimeSpan.FromMilliseconds(500);
            var fade = SubliminalOverlayWindow.FadeDuration;
            Assert.Equal(TimeSpan.FromMilliseconds(50), fade);
            var steps = Math.Max(3, (int)Math.Ceiling(fade.TotalMilliseconds / 17));
            Assert.True(SubliminalOverlay.ShowHosted(new PixelRect(0, 0, 300, 200), "TEST", 0.8, hold,
                (fire, at) => scheduled.Add((at, fire))));
            var canvas = Assert.IsType<Grid>(stage!.Content);
            var card = Assert.Single(canvas.Children);
            Assert.Equal(0, card.Opacity);
            Advance(fade / steps);
            Assert.Equal(0.8 / steps, card.Opacity, 3);
            Advance(fade);
            Assert.Equal(0.8, card.Opacity, 3);
            Advance(fade + hold);
            Assert.Same(card, Assert.Single(canvas.Children));
            Assert.Equal(0.8, card.Opacity, 3);
            Advance(fade + hold + fade / steps);
            Assert.Equal(0.8 * (1 - 1.0 / steps), card.Opacity, 3);
            Advance(fade + hold + fade);
            Assert.Empty(canvas.Children);
        }
        finally
        {
            SubliminalOverlay.CloseAll();
            SharedOverlayHost.Configure = configure;
            SubliminalOverlayWindow.RequestFrame = requestFrame;
            ConditioningControlPanel.CoreSettings.ServiceProvider = settingsProvider;
        }
    });

    [Fact]
    public Task Hosted_card_uses_dispatcher_timers() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var configure = SharedOverlayHost.Configure;
        Window? stage = null;
        SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 300; w.Height = 200; return true; };
        try
        {
            Assert.True(SubliminalOverlay.ShowHosted(new PixelRect(0, 0, 300, 200), "TEST", 0.8, TimeSpan.FromMilliseconds(500)));
            var canvas = Assert.IsType<Grid>(stage!.Content);
            var card = Assert.Single(canvas.Children);
            Assert.Equal(0, card.Opacity);
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            card.PropertyChanged += (_, args) =>
            {
                if (args.Property == Visual.OpacityProperty && Math.Abs(card.Opacity - 0.8) < 0.0001)
                    reached.TrySetResult();
            };
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await LifecycleTestPump.UntilAsync(() => !canvas.Children.Contains(card), "Hosted card did not retire.");
            Assert.Empty(canvas.Children);
        }
        finally { SubliminalOverlay.CloseAll(); SharedOverlayHost.Configure = configure; }
    });

    [Fact]
    public void Host_is_passive_and_closes_on_release() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var configure = SharedOverlayHost.Configure;
        Window? stage = null;
        SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 300; w.Height = 200; return true; };
        try
        {
            var lease = SharedOverlayHost.Acquire(new PixelRect(0, 0, 300, 200))!;
            Assert.EndsWith(".Overlays", stage!.GetType().Namespace); // PanicCheck must count the live stage.
            Assert.False(stage.ShowActivated);
            Assert.False(stage.IsHitTestVisible);
            Assert.True(stage.IsVisible);
            lease.Dispose(); lease.Dispose();
            Assert.False(stage.IsVisible);
        }
        finally { SharedOverlayHost.Configure = configure; }
    });

    // WPF SubliminalService: solid mode uses the shared stage; focus requests and a live mandatory video
    // keep the classic cards. Show itself exits headless (no X11), so the decision it calls is pinned here.
    [Theory]
    [InlineData(true, false, 0, true)]
    [InlineData(false, false, 0, false)]
    [InlineData(true, true, 0, false)]
    [InlineData(true, false, 1, false)]
    public void Show_routes_solid_mode_to_the_shared_stage_only_without_focus_or_video(bool solid, bool focus, int videos, bool hosted) =>
        Assert.Equal(hosted, SubliminalOverlay.UseSolidHost(solid, focus, videos));

    [Fact]
    public void Hosted_card_is_removed_by_stop_and_native_failure_allows_fallback() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var configure = SharedOverlayHost.Configure;
        Window? stage = null;
        var bounds = new PixelRect(0, 0, 300, 200);
        var raise = SharedOverlayHost.Raise; var raised = new List<Window>();
        SharedOverlayHost.Raise = w => { raised.Add(w); return true; };
        SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 300; w.Height = 200; return true; };
        try
        {
            Assert.True(SubliminalOverlay.ShowHosted(bounds, "TEST", 0.8, TimeSpan.FromSeconds(1)));
            var canvas = Assert.IsType<Grid>(stage!.Content);
            Assert.Single(canvas.Children);
            var first = stage; var other = new Window(); other.Show(); raised.Clear();
            Assert.True(SubliminalOverlay.ShowHosted(bounds, "AGAIN", 0.8, TimeSpan.FromSeconds(1)));
            Assert.Same(first, Assert.Single(raised));
            other.Close();
            SubliminalOverlay.CloseAll(); // existing engine/panic surface owns the host lease
            Assert.Empty(canvas.Children);
            Assert.False(stage.IsVisible);
            SharedOverlayHost.Configure = (_, _) => false;
            Assert.False(SubliminalOverlay.ShowHosted(bounds, "TEST", 0.8, TimeSpan.FromSeconds(1)));
        }
        finally { SubliminalOverlay.CloseAll(); SharedOverlayHost.Configure = configure; SharedOverlayHost.Raise = raise; }
    });
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Pinned_chaos_restacks_hosted_card_like_wpf(bool videoRestack, bool unified) => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var configure = SharedOverlayHost.Configure;
        var raise = SharedOverlayHost.Raise;
        var bubbles = ChaosRunHost.RaiseBubbles;
        var overlayRaise = ChaosRunHost.RaiseOverlayWindow;
        var (videos, stackBelow) = (SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow);
        var video = new Window();
        var flash = new FlashOverlayWindow();
        var spawning = typeof(ChaosRunHost).GetField("_spawning", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldSpawning = spawning.GetValue(null);
        var pin = ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop;
        var oldUnified = ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost;
        var order = new List<string>();
        SharedOverlayHost.Configure = (w, _) => { w.Width = 300; w.Height = 200; return true; };
        SharedOverlayHost.Raise = _ => { order.Add("card"); return true; };
        ChaosRunHost.RaiseBubbles = () => order.Add("bubbles");
        ChaosRunHost.RaiseOverlayWindow = w => { if (ReferenceEquals(w, flash)) order.Add("flash"); };
        try
        {
            flash.Show(); FlashOverlay.Active.Add((flash, new PixelRect(0, 0, 100, 100)));
            Assert.True(SubliminalOverlay.ShowHosted(new PixelRect(0, 0, 300, 200), "TEST", 0.8, TimeSpan.FromSeconds(1), (_, _) => { }));
            order.Clear();
            spawning.SetValue(null, true);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = true;
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost = unified;
            if (videoRestack)
            {
                video.Show();
                SharedOverlayHost.LiveVideos = () => new[] { video };
                SharedOverlayHost.StackBelow = (_, _) => { order.Add("below video"); return true; };
                ChaosRunHost.RaiseGameLayerAboveVideo();
                Assert.Equal(unified ? new[] { "bubbles", "flash" } : new[] { "card", "bubbles", "flash" }, order);
            }
            else
            {
                ChaosRunHost.KeepChromeTopmost();
                Assert.Equal(new[] { "bubbles", "flash" }, order);
            }
        }
        finally
        {
            SubliminalOverlay.CloseAll();
            FlashOverlay.Active.RemoveAll(x => ReferenceEquals(x.Window, flash)); flash.Close();
            ChaosRunHost.RaiseOverlayWindow = overlayRaise;
            SharedOverlayHost.Configure = configure;
            SharedOverlayHost.Raise = raise;
            (SharedOverlayHost.LiveVideos, SharedOverlayHost.StackBelow) = (videos, stackBelow);
            video.Close();
            ChaosRunHost.RaiseBubbles = bubbles;
            spawning.SetValue(null, oldSpawning);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = pin;
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost = oldUnified;
        }
    });

    // RaiseLive runs only over a playing video (ChaosRunHost.RaiseGameLayerAboveVideo). WPF raises just the
    // legacy host (ChaosModeService.cs:755) and pins the tint below the video (OverlayService.cs:3250-3297);
    // RefreshPinkFilterOrder is compositor-only. So an "over" tint must not be raised here.
    [Fact]
    public void Raising_live_stages_over_a_video_leaves_the_tint_below_it() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var s = ConditioningControlPanel.CoreSettings.Current;
        var saved = (s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.UnifiedOverlayHost);
        var (configure, raise, videos) = (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.LiveVideos);
        var (tintRaise, skip, query) = (PinkFilterOverlay.RaiseWindow, PinkFilterOverlay.SkipPlatformChecksForTests,
            ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride);
        var order = new List<string>();
        var host = new Window();
        var video = new Window();
        try
        {
            SharedOverlayHost.Configure = (w, _) => { w.Width = 300; w.Height = 200; return true; };
            SharedOverlayHost.Raise = _ => { order.Add("card"); return true; };
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            PinkFilterOverlay.RaiseWindow = _ => { order.Add("tint"); return true; };
            var screen = MultiMonitorResultTests.MakeScreen(1.0, new PixelRect(0, 0, 1920, 1080), new PixelRect(0, 0, 1920, 1080), true);
            ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => new[] { screen };
            (s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.UnifiedOverlayHost) = (true, false, false);
            host.Show();
            PinkFilterOverlay.Refresh(host);
            Assert.Single(PinkFilterOverlay.Shown);
            Assert.True(SubliminalOverlay.ShowHosted(new PixelRect(0, 0, 300, 200), "TEST", 0.8, TimeSpan.FromSeconds(1), (_, _) => { }));
            order.Clear();
            SharedOverlayHost.LiveVideos = () => new[] { video };

            SharedOverlayHost.RaiseLive();

            Assert.Equal(new[] { "card" }, order);
        }
        finally
        {
            SubliminalOverlay.CloseAll();
            PinkFilterOverlay.CloseAll();
            host.Close();
            (s.PinkFilterEnabled, s.PinkFilterUnderEffects, s.UnifiedOverlayHost) = saved;
            (SharedOverlayHost.Configure, SharedOverlayHost.Raise, SharedOverlayHost.LiveVideos) = (configure, raise, videos);
            (PinkFilterOverlay.RaiseWindow, PinkFilterOverlay.SkipPlatformChecksForTests,
                ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride) = (tintRaise, skip, query);
        }
    });

    // WPF ChaosWindowZ.cs:41-52, ChaosBubbleHostOverlay.cs:183: pin-off chaos run demotes the stage.
    [Fact]
    public void Free_desktop_chaos_run_keeps_the_stage_out_of_the_topmost_band() => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var configure = SharedOverlayHost.Configure;
        var raise = SharedOverlayHost.Raise;
        var active = typeof(ChaosRunHost).GetField("_active", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var oldActive = active.GetValue(null);
        var pin = ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop;
        Window? stage = null; var raised = 0;
        SharedOverlayHost.Configure = (w, _) => { stage = w; w.Width = 300; w.Height = 200; return true; };
        SharedOverlayHost.Raise = _ => { raised++; return true; };
        var unified = ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost;
        try
        {
            active.SetValue(null, true);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = false;
            // Legacy solid mode: the stage is WPF's ChaosBubbleHostOverlay (ChaosWindowZ demotes it in Free Desktop).
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost = false;
            var lease = SharedOverlayHost.Acquire(new PixelRect(0, 0, 300, 200))!;
            Assert.False(stage!.Topmost);
            lease.Raise();
            Assert.Equal(0, raised);
            lease.Dispose();
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = true;
            lease = SharedOverlayHost.Acquire(new PixelRect(0, 0, 300, 200))!;
            Assert.True(stage!.Topmost);
            lease.Raise();
            Assert.Equal(1, raised);
            lease.Dispose();
            // Unified: WPF's compositor host is never demoted by a Free Desktop run.
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = false;
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost = true;
            lease = SharedOverlayHost.Acquire(new PixelRect(0, 0, 300, 200))!;
            Assert.True(stage!.Topmost);
            lease.Dispose();
        }
        finally
        {
            active.SetValue(null, oldActive);
            ConditioningControlPanel.CoreSettings.Current.ChaosPinOnTop = pin;
            ConditioningControlPanel.CoreSettings.Current.UnifiedOverlayHost = unified;
            SharedOverlayHost.Configure = configure;
            SharedOverlayHost.Raise = raise;
        }
    });
}
