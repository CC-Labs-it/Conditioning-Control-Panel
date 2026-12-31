using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls.Fx;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Looks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Compositor;
using ConditioningControlPanel.Services.Looks;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Super;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The worn word style on a subliminal card, as WPF 7.4.5: SubliminalService.ShowCompositorSubliminal
/// (SubliminalService.cs:741-777) hands Looks.WornWordStyle.Current and .Motion to Core's SubliminalLayer,
/// which draws any style but Classic letter by letter (SubliminalLayer.cs:189-268, :359-426), and a focus
/// request or a live video skips that path (:691-698). Stills: C:/Projects/ccp-p9-proof/s2/.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class SubliminalWornStyleTests
{
    private sealed class Env
    {
        internal readonly SettingsService Service = new();
        internal readonly List<Window> Stages = new(), Classic = new();
        internal readonly FakeFrames Frames = new();
        internal int Videos;
        internal (WordStyle, WordMotion) Look = (WordStyle.Classic, WordMotion.Full);
        internal readonly Window Owner = new();
        internal PixelRect Bounds;
    }

    private sealed class NoTimer : IDisposable { public void Dispose() { } }

    private static void With(Action<Env> body, int w = 300, int h = 200) => AvaloniaTestDispatcher.Run(() =>
    {
        SubliminalSilentHintTests.EnsureAvalonia();
        var bounds = new PixelRect(0, 0, w, h);
        var screen = (Screen)Activator.CreateInstance(typeof(PlatformScreen),
            new object[] { new PlatformHandle(IntPtr.Zero, "headless-test") })!;
        typeof(Screen).GetProperty(nameof(Screen.Scaling))!.SetValue(screen, 1.0);
        typeof(Screen).GetProperty(nameof(Screen.Bounds))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.WorkingArea))!.SetValue(screen, bounds);
        typeof(Screen).GetProperty(nameof(Screen.IsPrimary))!.SetValue(screen, true);
        var (configure, raise, provider, query) = (SharedOverlayHost.Configure, SharedOverlayHost.Raise, CoreSettings.ServiceProvider, ScreenList.QueryOverride);
        var (available, videos, classic, activate, stack, frame) = (SubliminalOverlay.IsAvailable, SubliminalOverlay.VideoWindowCount,
            SubliminalOverlay.ConfigureClassic, SubliminalOverlay.ActivateCard, SubliminalOverlay.StackOverVideo, SubliminalOverlayWindow.RequestFrame);
        var (look, clock, after) = (SubliminalOverlay.Look, StyledSubliminalCard.ClockFor, SubliminalOverlay.StyledAfter);
        var env = new Env { Bounds = bounds };
        try
        {
            CoreSettings.ServiceProvider = () => env.Service;
            var s = env.Service.Current;
            (s.SubliminalFont, s.DualMonitorEnabled, s.GlobalTargetMonitor, s.GentleVisuals, s.UnifiedOverlayHost) = ("Arial", false, -1, false, true);
            (s.SubliminalSolidMode, s.SubliminalStealsFocus, s.SubBackgroundTransparent) = (false, false, true);
            SharedOverlayHost.Configure = (win, _) => { env.Stages.Add(win); win.Width = w; win.Height = h; return true; };
            SharedOverlayHost.Raise = _ => true;
            ScreenList.QueryOverride = _ => new[] { screen };
            SubliminalOverlay.IsAvailable = () => true;
            SubliminalOverlay.VideoWindowCount = () => env.Videos;
            SubliminalOverlay.ConfigureClassic = (win, _) => { env.Classic.Add(win); win.Width = w; win.Height = h; return true; };
            SubliminalOverlay.ActivateCard = _ => { };
            SubliminalOverlay.StackOverVideo = _ => { };
            SubliminalOverlayWindow.RequestFrame = (_, _) => { };
            SubliminalOverlay.Look = () => env.Look;
            StyledSubliminalCard.ClockFor = _ => new FrameClock(env.Frames);
            SubliminalOverlay.StyledAfter = (_, _) => new NoTimer();
            env.Owner.Show();
            body(env);
        }
        finally
        {
            SubliminalOverlay.CloseAll();
            env.Owner.Close();
            (SharedOverlayHost.Configure, SharedOverlayHost.Raise, CoreSettings.ServiceProvider, ScreenList.QueryOverride) = (configure, raise, provider, query);
            (SubliminalOverlay.IsAvailable, SubliminalOverlay.VideoWindowCount, SubliminalOverlay.ConfigureClassic,
                SubliminalOverlay.ActivateCard, SubliminalOverlay.StackOverVideo, SubliminalOverlayWindow.RequestFrame) = (available, videos, classic, activate, stack, frame);
            (SubliminalOverlay.Look, StyledSubliminalCard.ClockFor, SubliminalOverlay.StyledAfter) = (look, clock, after);
        }
    });

    private static Grid StageCanvas(Env env) => Assert.IsType<Grid>(Assert.Single(env.Stages).Content);

    [Theory]
    [InlineData(WordStyle.Type)]
    [InlineData(WordStyle.Chalk)]
    [InlineData(WordStyle.Drift)]
    [InlineData(WordStyle.Echo)]
    [InlineData(WordStyle.Marquee)]
    public void A_worn_style_draws_through_Cores_layer_on_the_stage(WordStyle style) => With(env =>
    {
        env.Look = (style, WordMotion.Reduced);
        SubliminalOverlay.Show(env.Owner, "sink");
        Assert.Empty(env.Classic);
        var card = Assert.IsType<StyledSubliminalCard>(Assert.Single(StageCanvas(env).Children));
        Assert.Equal(CompositorLayers.Subliminal, card.ZIndex);   // WPF SubliminalLayer.ZIndex
        Assert.Equal((style, WordMotion.Reduced), (card.Style, card.Motion));
        Assert.Equal(1, env.Frames.Count);                          // stepped on the stage's frames
        Assert.Equal(1, SubliminalOverlay.ActiveCardCount);
        card.Step(0);
        card.Step(0.04);
        Assert.True(card.Layer.IsActive);
        Assert.NotEmpty(SubliminalOverlay.ActiveTextRects());       // the awareness OCR skips the styled word too
    });

    [Fact]
    public void Classic_keeps_the_outlined_card() => With(env =>
    {
        SubliminalOverlay.Show(env.Owner, "sink");
        var card = Assert.IsType<Grid>(Assert.Single(StageCanvas(env).Children));
        Assert.Equal(CompositorLayers.Subliminal, card.ZIndex);
        Assert.Empty(SubliminalOverlay.Styled);
    });

    // WPF SubliminalService.cs:691-698 + SubliminalOverVideo.UsesCompositorCard: a focus request or a live video
    // takes the card off the compositor, onto the classic window, which draws the plain outlined card.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Focus_or_a_video_sends_a_styled_card_to_the_classic_window(bool focus, bool video) => With(env =>
    {
        env.Look = (WordStyle.Echo, WordMotion.Full);
        env.Service.Current.SubliminalStealsFocus = focus;
        env.Videos = video ? 1 : 0;
        SubliminalOverlay.Show(env.Owner, "sink");
        Assert.Empty(env.Stages);
        Assert.Empty(SubliminalOverlay.Styled);
        var card = Assert.Single(env.Classic);
        Assert.Contains(Assert.IsType<Grid>(card.Content).Children.OfType<TextBlock>(), t => t.Text == "sink");
    });

    // WPF ShowHostedSubliminal (solid mode with the unified host off) builds the outlined card, never a style.
    [Fact]
    public void Solid_mode_without_the_unified_host_never_wears_the_style() => With(env =>
    {
        env.Look = (WordStyle.Chalk, WordMotion.Full);
        (env.Service.Current.UnifiedOverlayHost, env.Service.Current.SubliminalSolidMode) = (false, true);
        SubliminalOverlay.Show(env.Owner, "sink");
        var card = Assert.IsType<Grid>(Assert.Single(StageCanvas(env).Children));
        Assert.Equal(1200, card.ZIndex);
        Assert.Empty(SubliminalOverlay.Styled);
    });

    [Fact]
    public void A_style_put_on_shows_on_the_next_card() => With(env =>
    {
        env.Look = (WordStyle.Type, WordMotion.Full);
        SubliminalOverlay.Show(env.Owner, "one");
        var first = Assert.Single(SubliminalOverlay.Styled);
        env.Look = (WordStyle.Marquee, WordMotion.Full);
        SubliminalOverlay.Show(env.Owner, "two");
        var second = Assert.Single(SubliminalOverlay.Styled);
        Assert.NotSame(first, second);
        Assert.Equal(WordStyle.Marquee, second.Style);
        Assert.Same(second, Assert.Single(StageCanvas(env).Children));
        Assert.False(first.Layer.IsActive);   // the replaced card stopped with its clock
        Assert.Equal(1, env.Frames.Count);
        env.Look = (WordStyle.Classic, WordMotion.Full);
        SubliminalOverlay.Show(env.Owner, "three");
        Assert.Empty(SubliminalOverlay.Styled);
        Assert.IsType<Grid>(Assert.Single(StageCanvas(env).Children));
        Assert.Equal(0, env.Frames.Count);
    });

    // The default look is Core's WornWordStyle: the worn row, Still under Gentle visuals or motion Off, half under
    // Reduced (WornWordStyle.cs:36-49), and a new row is read once WornLooks.Changed names the word slot.
    [Fact]
    public void The_card_reads_the_worn_row_and_its_motion_live() => With(env =>
    {
        var (read, level) = (WornWordStyle.Read, SuperStepAside.LevelProvider);
        var row = "fx.word.drift";
        try
        {
            SubliminalOverlay.Look = () => (WornWordStyle.Current, WornWordStyle.Motion);
            WornWordStyle.Read = _ => row;
            WornLooks.Raise(WornLooks.Word);
            SuperStepAside.LevelProvider = () => MotionLevel.Reduced;
            SubliminalOverlay.Show(env.Owner, "sink");
            Assert.Equal((WordStyle.Drift, WordMotion.Reduced), (Assert.Single(SubliminalOverlay.Styled).Style, SubliminalOverlay.Styled[0].Motion));

            row = "fx.word.chalk";
            WornLooks.Raise(WornLooks.Word);
            SuperStepAside.LevelProvider = () => MotionLevel.Off;
            SubliminalOverlay.Show(env.Owner, "sink");
            Assert.Equal((WordStyle.Chalk, WordMotion.Still), (SubliminalOverlay.Styled[0].Style, SubliminalOverlay.Styled[0].Motion));

            SuperStepAside.LevelProvider = () => MotionLevel.Full;
            env.Service.Current.GentleVisuals = true;
            SubliminalOverlay.Show(env.Owner, "sink");
            Assert.Equal(WordMotion.Still, SubliminalOverlay.Styled[0].Motion);
        }
        finally
        {
            (WornWordStyle.Read, SuperStepAside.LevelProvider) = (read, level);
            WornLooks.Raise(WornLooks.Word);
        }
    });

    // WPF SubliminalService.cs:668-670: Gentle visuals lengthens both fades before the card is handed over; the
    // hold is unchanged. A 100 ms card with 50 ms fades is gone after 0.25 s; under Gentle visuals it is still up.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Gentle_visuals_lengthens_the_styled_cards_fades(bool gentle) => With(env =>
    {
        env.Look = (WordStyle.Type, WordMotion.Full);
        env.Service.Current.GentleVisuals = gentle;
        SubliminalOverlay.Show(env.Owner, "sink", durationMs: 100);
        var card = Assert.Single(SubliminalOverlay.Styled);
        card.Step(0);
        for (var i = 0; i < 5; i++) card.Step(0.05);
        Assert.Equal(gentle, card.Layer.IsActive);
        Assert.Equal(gentle ? 1 : 0, SubliminalOverlay.Styled.Count);
        if (!gentle) Assert.False(Assert.Single(env.Stages).IsVisible);   // the finished card freed its stage
    });

    // Panic (engine stop -> CloseAll, WPF TearDownSurfaces) and a stage closed under the card take it off at once.
    [Fact]
    public void Panic_and_a_closed_stage_take_the_styled_card_off_at_once() => With(env =>
    {
        env.Look = (WordStyle.Echo, WordMotion.Full);
        SubliminalOverlay.Show(env.Owner, "sink");
        var card = Assert.Single(SubliminalOverlay.Styled);
        SubliminalOverlay.CloseAll();
        Assert.Empty(SubliminalOverlay.Styled);
        Assert.False(card.Layer.IsActive);
        Assert.Equal(0, env.Frames.Count);
        Assert.Equal(0, SubliminalOverlay.ActiveCardCount);
        Assert.False(Assert.Single(env.Stages).IsVisible);

        SubliminalOverlay.Show(env.Owner, "sink");
        var again = Assert.Single(SubliminalOverlay.Styled);
        env.Stages[^1].Close();
        Assert.False(again.Layer.IsActive);
        Assert.Equal(0, env.Frames.Count);
    });

    /// <summary>Stills: each style mid-hold, WPF's draw (Core's SubliminalLayer straight onto a canvas, as the WPF
    /// compositor host renders it) on the left, this head's stage on the right.</summary>
    [Fact]
    public void Stills_of_the_styled_card_beside_wpfs_draw() => With(env =>
    {
        const int W = 960, H = 360;
        var outDir = "C:/Projects/ccp-p9-proof/s2";
        var write = Directory.Exists("C:/Projects");
        if (write) Directory.CreateDirectory(outDir);
        foreach (var style in new[] { WordStyle.Classic, WordStyle.Type, WordStyle.Chalk, WordStyle.Echo, WordStyle.Drift, WordStyle.Marquee })
        {
            SubliminalOverlay.CloseAll();
            env.Look = (style, WordMotion.Full);
            SubliminalOverlay.Show(env.Owner, "let go and sink", opacity: 90, durationMs: 4000);
            var stage = env.Stages[^1];
            var canvas = Assert.IsType<Grid>(stage.Content);
            var child = Assert.Single(canvas.Children);
            const double At = 1.2;
            if (child is StyledSubliminalCard card) { card.Step(0); for (var i = 0; i < 30; i++) card.Step(At / 30); }
            else child.Opacity = 0.9;   // the outlined card's envelope runs on dispatcher timers: show it at full hold
            stage.UpdateLayout();

            using var pair = new SKBitmap(W * 2, H);
            using (var c = new SKCanvas(pair))
            {
                c.Clear(new SKColor(29, 24, 38));
                // WPF: SubliminalService hands the card to Core's layer; CompositorEngine renders it per monitor.
                var wpf = new SubliminalLayer(() => { });
                var s = env.Service.Current;
                wpf.Flash(new[] { new SubliminalLayer.Placement(new SKRectI(0, 0, W, H), 1f) }, "let go and sink",
                    SKColors.Black, new SKColor(255, 0, 255), SKColors.White, true, 0.9, 4000, 50, 50,
                    SubliminalLayer.ResolveFace(s.SubliminalFont), style, WordMotion.Full);
                wpf.Update(TimeSpan.Zero);
                for (var i = 0; i < 30; i++) wpf.Update(TimeSpan.FromSeconds(At / 30));
                c.Save();
                c.ClipRect(new SKRect(0, 0, W, H));
                wpf.Render(c, new SKRectI(0, 0, W, H), 1, TimeSpan.Zero);
                c.Restore();

                using var rtb = new RenderTargetBitmap(new PixelSize(W, H), new Vector(96, 96));
                rtb.Render(stage);
                using var ms = new MemoryStream();
                rtb.Save(ms);
                ms.Position = 0;
                using var ours = SKBitmap.Decode(ms);
                c.DrawBitmap(ours, W, 0);
                using var label = new SKPaint { Color = new SKColor(255, 255, 255, 140), TextSize = 16, IsAntialias = true };
                c.DrawText($"{style}: WPF (Core SubliminalLayer)", 8, 20, label);
                c.DrawText($"{style}: Avalonia stage", W + 8, 20, label);
            }
            int lit = 0;
            for (var y = 0; y < H; y += 3)
                for (var x = W; x < W * 2; x += 3)
                    if (pair.GetPixel(x, y) is var p && (p.Red > 140 || p.Green > 140 || p.Blue > 140)) lit++;
            Assert.True(lit > 80, $"{style}: the stage drew {lit} lit samples");
            if (!write) continue;
            using var img = SKImage.FromBitmap(pair);
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes($"{outDir}/subliminal-{(int)style}-{style.ToString().ToLowerInvariant()}.png", png.ToArray());
        }
    }, 960, 360);
}
