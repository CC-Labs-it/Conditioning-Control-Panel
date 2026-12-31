using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// A press on a Scrawl word is eaten and slams it, as WPF 7.4.5: BouncingTextService.OnScrawlDown
/// (BouncingTextService.cs:678-693) returns true through ScrawlRules.MaySwallow, whose ProbeClickTarget keeps
/// every click a CCP window of ours would get (a click-through one of ours does not count), and TickScrawl's
/// hit boxes are 8 DIP round each word, none with Slam off or while a video hides the words. Windows takes it in
/// the low-level hook; Linux through the words' input region on the window that draws them.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ScrawlSwallowTests
{
    private sealed class Env
    {
        internal Func<int, int, bool>? Hook;
        internal readonly List<PixelRect> Own = new();
        internal readonly List<Window> Stages = new();
        internal readonly Dictionary<Window, PixelRect[]> Classic = new();
        internal (bool Ours, bool ClickThrough) Target = (false, false);
        internal int Probes;
        internal AppSettings S = null!;
        internal BouncingTextEngine.Logo Word = null!;
        internal int CX, CY;
    }

    private sealed class NoListener : IDisposable { public void Dispose() { } }

    private static Task With(bool region, bool hosted, Action<Env> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var provider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        var saved = (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, BouncingTextOverlay.ScrawlOn,
            BouncingTextOverlay.ProbeClickTarget, BouncingTextOverlay.RaiseAll, BouncingTextOverlay.CornerHit, ScreenList.QueryOverride,
            BouncingTextOverlay.ScrawlListen, BouncingTextOverlay.ScrawlListenWhenTesting, BouncingTextOverlay.ScrawlTakesInputByRegion,
            BouncingTextOverlay.OwnInputRegions, BouncingTextOverlayWindow.ApplyClassicInput);
        var stage = (SharedOverlayHost.Configure, SharedOverlayHost.ApplyInput, SharedOverlayHost.Raise);
        var env = new Env();
        var host = new Window();
        try
        {
            SuperStageHost.Stop();
            var s = env.S = service.Current;
            s.BouncingTextEnabled = true;
            (s.MotionLevel, s.GentleVisuals, s.LockdownPhotosafe, s.MovingEffectsPop, s.ScrawlSlam) = (MotionLevel.Full, false, false, false, 100);
            (s.UnifiedOverlayHost, s.BouncingTextAlwaysOnTop) = (hosted, false);
            CoreSettings.ServiceProvider = () => service;
            ScreenList.QueryOverride = _ => new[] { ScrawlOverlayTests.Screen() };
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            BouncingTextOverlay.ScrawlOn = () => true;
            BouncingTextOverlay.ProbeClickTarget = (_, _) => { env.Probes++; return env.Target; };
            BouncingTextOverlay.RaiseAll = () => { };
            BouncingTextOverlay.CornerHit = () => { };
            BouncingTextOverlay.ScrawlListenWhenTesting = true;
            BouncingTextOverlay.ScrawlListen = down => { env.Hook = down; return new NoListener(); };
            BouncingTextOverlay.ScrawlTakesInputByRegion = region;
            BouncingTextOverlay.OwnInputRegions = () => env.Own;
            BouncingTextOverlayWindow.ApplyClassicInput = (w, rects, n) => { env.Classic[w] = rects.Take(n).ToArray(); return true; };
            if (hosted)
            {
                SharedOverlayHost.Configure = (w, _) => { env.Stages.Add(w); w.Width = 1920; w.Height = 1080; return true; };
                SharedOverlayHost.ApplyInput = (_, _, _) => true;
                SharedOverlayHost.Raise = _ => true;
            }
            host.Show();
            BouncingTextOverlay.Start(host);
            Assert.True(BouncingTextOverlay.IsRunning);
            Assert.NotNull(BouncingTextOverlay.Scrawl);
            var logos = BouncingTextOverlay.Engine.Logos;
            for (var i = 0; i < logos.Count; i++) (logos[i].PosX, logos[i].PosY, logos[i].VelX, logos[i].VelY) = (1500 - i * 300, 900, 0, 0);
            env.Word = logos[0];
            (env.Word.PosX, env.Word.PosY) = (400, 300);
            BouncingTextOverlay.Advance(0.016);
            (env.CX, env.CY) = ((int)(env.Word.PosX + env.Word.TextWidth / 2), (int)(env.Word.PosY + env.Word.TextHeight / 2));
            body(env);
        }
        finally
        {
            BouncingTextOverlay.Stop();
            SuperStageHost.Stop();
            host.Close();
            (BouncingTextOverlay.SkipPlatformChecksForTests, BouncingTextOverlay.ManualFramesForTests, BouncingTextOverlay.ScrawlOn,
                BouncingTextOverlay.ProbeClickTarget, BouncingTextOverlay.RaiseAll, BouncingTextOverlay.CornerHit, ScreenList.QueryOverride,
                BouncingTextOverlay.ScrawlListen, BouncingTextOverlay.ScrawlListenWhenTesting, BouncingTextOverlay.ScrawlTakesInputByRegion,
                BouncingTextOverlay.OwnInputRegions, BouncingTextOverlayWindow.ApplyClassicInput) = saved;
            (SharedOverlayHost.Configure, SharedOverlayHost.ApplyInput, SharedOverlayHost.Raise) = stage;
            CoreSettings.ServiceProvider = provider;
        }
        return Task.CompletedTask;
    });

    private static void Unslam(Env env) => (env.Word.SlamT, env.Word.SlamLanded) = (-1, false);

    // WPF OnScrawlDown + ScrawlRules.MaySwallow(onWord, ours, clickThrough) = onWord && !(ours && !clickThrough).
    [Fact]
    public Task The_hook_eats_a_press_on_a_word_unless_a_ccp_window_would_get_it() => With(region: false, hosted: false, env =>
    {
        var hook = Assert.IsType<Func<int, int, bool>>(env.Hook);

        env.Target = (false, false);   // another app under the word
        Assert.True(hook(env.CX, env.CY));
        Assert.Equal(-1, env.Word.SlamT);   // the slam is posted, as WPF's BeginInvoke(BeginSlam)
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, env.Word.SlamT);
        Unslam(env);

        env.Target = (true, false);    // CCP's own window (panel, Lockdown, a lock card, the panic button)
        Assert.False(hook(env.CX, env.CY));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(-1, env.Word.SlamT);

        env.Target = (true, true);     // a click-through window of ours (an overlay) is not an input surface
        Assert.True(hook(env.CX, env.CY));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, env.Word.SlamT);
        Unslam(env);
    });

    [Fact]
    public Task Only_the_words_box_padded_8_takes_the_press() => With(region: false, hosted: false, env =>
    {
        var hook = env.Hook!;
        var l = env.Word;
        int y = env.CY;
        env.Probes = 0;
        Assert.False(hook((int)(l.PosX + l.TextWidth + 10), y));   // past the pad
        Assert.False(hook((int)(l.PosX - 10), y));
        Assert.False(hook(env.CX, (int)(l.PosY - 10)));
        Assert.Equal(0, env.Probes);                                 // no word, no window probe (WPF probes after the hit)
        Assert.True(hook((int)(l.PosX - 7), y));                     // inside the pad
        Assert.True(hook((int)(l.PosX + l.TextWidth + 7), y));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, l.SlamT);

        // A word mid-slam keeps its box: the press is eaten and the slam runs on (WPF BeginSlam returns).
        l.SlamT = 0.1;
        Assert.True(hook(env.CX, env.CY));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0.1, l.SlamT, 6);
    });

    [Fact]
    public Task Nothing_is_eaten_with_slam_off_while_a_video_hides_the_words_or_after_panic() => With(region: false, hosted: false, env =>
    {
        var hook = env.Hook!;
        env.S.ScrawlSlam = 0;
        Assert.False(hook(env.CX, env.CY));
        env.S.ScrawlSlam = 100;

        BouncingTextOverlay.PauseForVideo(true);
        Assert.True(BouncingTextOverlay.IsPaused);
        Assert.False(hook(env.CX, env.CY));
        BouncingTextOverlay.PauseForVideo(false);
        Assert.True(hook(env.CX, env.CY));
        Unslam(env);

        Assert.Single(PanicSurfaces.All, s => s.Id == "bouncing-text").Stop(null);
        Assert.False(hook(env.CX, env.CY));
        Assert.False(BouncingTextOverlay.ScrawlPressed(env.CX, env.CY));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(-1, env.Word.SlamT);
    });

    // Linux, classic window: the words' boxes are its input region, less where CCP's own windows take the mouse.
    [Fact]
    public Task Linux_classic_window_takes_the_words_boxes_less_ccps_own_windows() => With(region: true, hosted: false, env =>
    {
        var (win, rects) = Assert.Single(env.Classic);
        var l = env.Word;
        var box = new PixelRect((int)Math.Floor(l.PosX - 8), (int)Math.Floor(l.PosY - 8),
            (int)Math.Ceiling(l.PosX + l.TextWidth + 8) - (int)Math.Floor(l.PosX - 8), (int)Math.Ceiling(l.PosY + l.TextHeight + 8) - (int)Math.Floor(l.PosY - 8));
        Assert.Contains(box, rects);
        Assert.True(win.IsHitTestVisible);
        Assert.DoesNotContain(rects, r => r.Contains(new PixelPoint(100, 100)));   // nowhere else

        // The panel over the word's left half keeps its clicks there; the right half is still the word's.
        var panel = new PixelRect(box.X, box.Y - 20, box.Width / 2, box.Height + 40);
        env.Own.Add(panel);
        BouncingTextOverlay.Advance(0.016);
        rects = env.Classic[win];
        Assert.DoesNotContain(rects, r => r.Intersects(panel));
        Assert.Contains(rects, r => r.Contains(new PixelPoint(box.Right - 2, box.Y + box.Height / 2)));
        env.Own.Clear();

        Assert.True(BouncingTextOverlay.ScrawlPressed(env.CX, env.CY));
        Assert.Equal(0, l.SlamT);
        Assert.False(BouncingTextOverlay.ScrawlPressed((int)(l.PosX + l.TextWidth + 30), env.CY));

        env.S.ScrawlSlam = 0;              // Slam off: no boxes
        BouncingTextOverlay.Advance(0.016);
        Assert.Empty(env.Classic[win]);
        Assert.False(win.IsHitTestVisible);
        env.S.ScrawlSlam = 100;
        BouncingTextOverlay.Advance(0.016);
        Assert.NotEmpty(env.Classic[win]);

        BouncingTextOverlay.PauseForVideo(true);   // hidden words cannot be slammed
        Assert.Empty(env.Classic[win]);
        BouncingTextOverlay.PauseForVideo(false);
        BouncingTextOverlay.Advance(0.016);
        Assert.NotEmpty(env.Classic[win]);

        BouncingTextOverlay.Stop();
        Assert.Empty(env.Classic[win]);
    });

    // Linux, unified host: the words join the stage's per-owner input union; a press there slams the word, a
    // press a clickable flash's slot takes is the flash's, and a press beside the word is nobody's.
    [Fact]
    public Task Linux_stage_takes_the_press_over_the_word_and_leaves_flashes_their_own() => With(region: true, hosted: true, env =>
    {
        var stage = Assert.Single(env.Stages);
        var l = env.Word;
        var input = SharedOverlayHost.InputOf(stage);
        Assert.Contains(input, r => r.Contains(new PixelPoint(env.CX, env.CY)));
        Assert.True(stage.IsHitTestVisible);

        stage.MouseDown(new Point(env.CX, env.CY), MouseButton.Left);
        stage.MouseUp(new Point(env.CX, env.CY), MouseButton.Left);
        Assert.Equal(0, l.SlamT);
        Unslam(env);

        var canvas = Assert.IsType<Grid>(stage.Content);
        var slot = new StageInputSlot { Background = Brushes.Transparent, IsHitTestVisible = true, ZIndex = 30 };
        canvas.Children.Add(slot);
        stage.UpdateLayout();
        stage.MouseDown(new Point(env.CX, env.CY), MouseButton.Left);
        stage.MouseUp(new Point(env.CX, env.CY), MouseButton.Left);
        Assert.Equal(-1, l.SlamT);
        canvas.Children.Remove(slot);
        stage.UpdateLayout();

        stage.MouseDown(new Point(l.PosX + l.TextWidth + 40, env.CY), MouseButton.Left);
        stage.MouseUp(new Point(l.PosX + l.TextWidth + 40, env.CY), MouseButton.Left);
        Assert.Equal(-1, l.SlamT);

        stage.MouseDown(new Point(env.CX, env.CY), MouseButton.Right);   // WPF LeftDown only
        stage.MouseUp(new Point(env.CX, env.CY), MouseButton.Right);
        Assert.Equal(-1, l.SlamT);

        BouncingTextOverlay.PauseForVideo(true);
        Assert.DoesNotContain(SharedOverlayHost.InputOf(stage), r => r.Contains(new PixelPoint(env.CX, env.CY)));
        BouncingTextOverlay.PauseForVideo(false);
        BouncingTextOverlay.Advance(0.016);
        var again = Assert.Single(env.Stages.Where(w => w.IsVisible));
        Assert.Contains(SharedOverlayHost.InputOf(again), r => r.Contains(new PixelPoint(env.CX, env.CY)));

        Assert.Single(PanicSurfaces.All, s => s.Id == "bouncing-text").Stop(null);
        Assert.Empty(SharedOverlayHost.InputOf(again));
    });

    [Fact]
    public void Rect_difference_leaves_the_cut_out_and_keeps_the_rest()
    {
        var boxes = new[] { new PixelRect(0, 0, 100, 50) };
        var scratch = new PixelRect[4];
        var n = BouncingTextOverlay.Subtract(ref boxes, 1, new PixelRect(40, 10, 20, 20), ref scratch);
        var parts = boxes.Take(n).ToArray();
        Assert.Equal(4, n);
        Assert.Equal(100 * 50 - 20 * 20, parts.Sum(r => r.Width * r.Height));
        Assert.DoesNotContain(parts, r => r.Intersects(new PixelRect(40, 10, 20, 20)));
        n = BouncingTextOverlay.Subtract(ref boxes, n, new PixelRect(-10, -10, 200, 200), ref scratch);
        Assert.Equal(0, n);
    }
}
