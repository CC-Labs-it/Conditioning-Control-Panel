using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Super Flicker Deck on the Avalonia flash windows. WPF: FlashService.cs:2726-2965,
/// FlashLayer.cs:516-646 and :929-1130; the rules are Core FlickerDeck/FlickerShatter.</summary>
public sealed partial class FlickerDeckOverlayTests
{
    private sealed class Clock : TimeProvider
    {
        public long Now = 1_000_000;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private const int W = 400, H = 300;

    private static Task OnUi(Action<AppSettings, Clock> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.FlashShatterEnabled, s.FlashDraggable, s.MotionLevel, s.GentleVisuals, s.CorruptionMode, s.FlashExitStyle);
        var savedUnified = s.UnifiedOverlayHost;
        s.UnifiedOverlayHost = true;
        var old = (FlashOverlay.Clock, FlashOverlay.DeckOn, FlashOverlay.DeckPicture, FlashOverlay.DeckDecode, FlashOverlay.Rng, PrizeOwnership.IsGranted,
            UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp);
        var (oldInput, oldAssets) = (FlashOverlay.DeckInput, CorePaths.EffectiveAssetsProvider);
        var clock = new Clock();
        FlashOverlay.Clock = clock;
        FlashOverlay.DeckOn = () => true;
        FlashOverlay.DeckPicture = (_, _) => Task.FromResult<(Bitmap, string)?>((Solid(0, 0, 255), "next.png"));
        FlashOverlay.Rng = new Random(73);
        PrizeOwnership.IsGranted = _ => false;
        UiMotionPreference.OsProbe = () => true;
        UiMotionPreference.CacheStamp = long.MinValue;
        (s.FlashShatterEnabled, s.FlashDraggable, s.MotionLevel, s.GentleVisuals, s.CorruptionMode, s.FlashExitStyle) =
            (false, false, MotionLevel.Full, false, false, FlashExitStyle.None);
        try { body(s, clock); }
        finally
        {
            FlashOverlay.CloseAll(final: false);
            (s.FlashShatterEnabled, s.FlashDraggable, s.MotionLevel, s.GentleVisuals, s.CorruptionMode, s.FlashExitStyle) = saved;
            s.UnifiedOverlayHost = savedUnified;
            (FlashOverlay.Clock, FlashOverlay.DeckOn, FlashOverlay.DeckPicture, FlashOverlay.DeckDecode, FlashOverlay.Rng, PrizeOwnership.IsGranted,
                UiMotionPreference.OsProbe, UiMotionPreference.CacheStamp) = old;
            (FlashOverlay.DeckInput, CorePaths.EffectiveAssetsProvider) = (oldInput, oldAssets);
        }
        return Task.CompletedTask;
    });

    private static WriteableBitmap Solid(byte r, byte g, byte b)
    {
        var bmp = new WriteableBitmap(new PixelSize(W, H), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = bmp.Lock();
        var row = new byte[W * 4];
        for (var i = 0; i < row.Length; i += 4) (row[i], row[i + 1], row[i + 2], row[i + 3]) = (b, g, r, 255);
        for (var y = 0; y < H; y++) System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
        return bmp;
    }

    /// <summary>A clickable flash spawned the way FlashOverlay.Spawn does it, then made a card.</summary>
    private static (FlashOverlayWindow Window, int Pad) Card(Bitmap? face = null)
    {
        var w = new FlashOverlayWindow(face ?? Solid(255, 0, 0), "first.png");
        w.MakeClickable(() => FlashOverlay.Pop(w), () => FlashOverlay.DeckPress(w));
        var rect = new PixelRect(400, 300, W, H);
        var pad = FlashOverlay.AttachDeck(w, rect, 1, clickable: true);
        Assert.True(pad > 0);
        (w.Width, w.Height, w.Position) = (W + 2 * pad, H + 2 * pad, new PixelPoint(400 - pad, 300 - pad));
        FlashOverlay.Active.Add((w, rect));
        w.Closed += (_, _) => FlashOverlay.Active.RemoveAll(e => e.Window == w);   // as FlashOverlay.Spawn does
        w.Show();
        w.UpdateLayout();
        return (w, pad);
    }

    private static TransformGroup Pose(FlashOverlayWindow w) => (TransformGroup)w.PictureTransform!;
    private static ScaleTransform Scale(FlashOverlayWindow w) => (ScaleTransform)Pose(w).Children[1];   // [0] is the turn's perspective (DeckTurnMatrix)
    private static RotateTransform Wobble(FlashOverlayWindow w) => (RotateTransform)Pose(w).Children[2];
    private static TranslateTransform Shift(FlashOverlayWindow w) => (TranslateTransform)Pose(w).Children[3];

    private static void Tick(Clock clock, double seconds)
    {
        clock.Now += (long)(seconds * TimeSpan.TicksPerSecond);
        FlashOverlay.DeckTick();
    }

    [Fact]
    public Task A_click_lifts_flips_edge_on_swaps_the_face_and_the_card_wobbles_after() => OnUi((_, clock) =>
    {
        var (w, _) = Card();
        var deck = w.Deck!;
        deck.BreakAt = 4;
        var first = w.Picture;
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        Assert.True(deck.Busy);
        Assert.NotNull(w.DeckPending);
        double minWidth = 1, maxRise = 0;
        var puff = false;
        for (var i = 0; i < 40; i++)
        {
            Tick(clock, 0.02);
            puff |= w.DeckSparkLayer != null;
            // WPF FlashLayer.DrawDeckPuff :1357: the puff's white dots are added light (the crack's dust is not).
            if (w.DeckSparkLayer is { Count: > 0 } layer) Assert.All(layer.Dots.ToArray(), d => Assert.True(d.Additive));
            minWidth = Math.Min(minWidth, Scale(w).ScaleX);
            maxRise = Math.Min(maxRise, Shift(w).Y);
        }
        Assert.True(minWidth < 0.2, $"never went edge-on ({minWidth})");
        Assert.True(maxRise < -10, $"never lifted ({maxRise})");
        Assert.False(deck.Busy);
        Assert.Equal(1, deck.Flips);
        Assert.NotSame(first, w.Picture);
        Assert.Equal("next.png", w.SourcePath);
        Assert.True(puff, "the swap puffs");
        var angles = Enumerable.Range(0, 10).Select(_ => { Tick(clock, 0.03); return Wobble(w).Angle; }).ToArray();
        // 7.3.1 owner note "far less wobble" (WobbleMaxRad 0.035): one flip of four sways a fraction of a degree.
        Assert.True(angles.Max() - angles.Min() > 0.05, "a flipped card should sway");
        Assert.True(FlashOverlay.DeckTickRunning);
    });

    /// <summary>ccp-bugs #1957: with Hydra on, a card that a break ring or the bouncing word knocks down breaks
    /// but spawns no children; only the player's own breaking click feeds the Hydra. Before, every knocked break
    /// spawned two cards the next ring knocked, and the chain never ended.</summary>
    [Fact]
    public Task A_knocked_card_that_breaks_feeds_no_hydra_but_a_clicked_one_does() => OnUi((s, _) =>
    {
        var oldMultiply = FlashOverlay.Multiply;
        var (oldLimit, oldClickable) = (s.HydraLimit, s.FlashClickable);
        var spawned = new System.Collections.Generic.List<int>();
        try
        {
            FlashOverlay.Multiply = (_, n, _, _) => spawned.Add(n);
            s.CorruptionMode = true;
            s.HydraLimit = 20;
            var (knocked, _) = Card();
            knocked.Deck!.BreakAt = 1;
            FlashOverlay.DeckPress(knocked, knocked: true);
            Assert.NotNull(knocked.DeckShatter);
            Assert.Empty(spawned);

            var (clicked, _) = Card();
            clicked.Deck!.BreakAt = 1;
            FlashOverlay.DeckPress(clicked);
            Assert.NotNull(clicked.DeckShatter);
            Assert.Equal(new[] { 2 }, spawned);
        }
        finally
        {
            FlashOverlay.Multiply = oldMultiply;
            (s.HydraLimit, s.FlashClickable) = (oldLimit, oldClickable);
        }
    });

    [Fact]
    public Task The_flip_before_last_cracks_the_face_and_the_breaking_click_shatters_into_forty_triangles() => OnUi((_, clock) =>
    {
        var (w, _) = Card();
        var deck = w.Deck!;
        deck.BreakAt = 3;
        deck.Flips = 2;
        Tick(clock, 0.01);
        Assert.True(w.CrackLine!.IsVisible);
        Assert.InRange(w.CrackLine.Opacity, 0.3, 0.34);   // 0.55 x 0.6: a hairline, not a drawing
        Assert.Equal(PenLineCap.Round, w.CrackLine.StrokeLineCap);   // WPF FlashLayer.cs:212 _ringPaint StrokeCap.Round
        var closed = false;
        w.Closed += (_, _) => closed = true;
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        Assert.Null(w.Deck);
        Assert.NotNull(w.DeckShatter);
        Assert.Contains(w, FlashOverlay.Exiting);
        Assert.DoesNotContain(FlashOverlay.Active, e => e.Window == w);
        Assert.False(w.IsHitTestVisible);
        var shards = w.DeckShards!.Children.OfType<Border>().ToArray();
        Assert.Equal(FlickerShatter.ShardCount, shards.Length);
        Assert.Equal(shards.Length, w.DeckShards.Children.Count);
        // WPF FlashLayer.cs:1409-1418: the white and pink sparks are added light over the shards.
        Assert.Equal(FlickerShatter.WhiteSparks + FlickerShatter.PinkSparks, w.DeckShardSparks!.Count);
        Assert.All(w.DeckShardSparks.Dots.ToArray(), d => Assert.True(d.Additive));
        clock.Now += TimeSpan.TicksPerSecond / 5;
        w.ExitFrame();
        Assert.Contains(shards, b => ((TranslateTransform)((TransformGroup)b.RenderTransform!).Children[1]).Y != 0);
        Assert.False(closed);
        clock.Now += TimeSpan.TicksPerSecond * 2;
        w.ExitFrame();
        Assert.True(closed);
        Assert.Empty(FlashOverlay.Exiting);
    });

    [Fact]
    public Task Motion_off_keeps_the_card_still_and_breaks_it_with_the_plain_cut() => OnUi((s, clock) =>
    {
        s.MotionLevel = MotionLevel.Off;
        var (w, _) = Card();
        var deck = w.Deck!;
        deck.BreakAt = 2;
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        for (var i = 0; i < 20; i++)
        {
            Tick(clock, 0.03);
            Assert.Equal(1, Scale(w).ScaleX);
            Assert.Equal(1, Scale(w).ScaleY);
            Assert.Equal(0, Wobble(w).Angle);
            Assert.Equal(0, Shift(w).Y);
        }
        Assert.Equal("next.png", w.SourcePath);   // the face still changes, in one cut
        Assert.Null(w.DeckSparkLayer);
        var closed = false;
        w.Closed += (_, _) => closed = true;
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        Assert.True(closed);
        Assert.Null(w.DeckShards);
    });

    [Fact]
    public Task Gentle_visuals_flip_at_reduced_motion_never_full() => OnUi((s, clock) =>
    {
        s.GentleVisuals = true;
        Assert.Equal(MotionLevel.Reduced, FlashOverlayWindow.DeckLevel);
        var (w, _) = Card();
        w.Deck!.BreakAt = 4;
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        var maxScale = 0.0;
        for (var i = 0; i < 40; i++) { Tick(clock, 0.02); maxScale = Math.Max(maxScale, Scale(w).ScaleY); }
        Assert.InRange(maxScale, 1.01, 1.06);   // half of the 10% lift
    });

    [Fact]
    public Task Panic_closes_cards_mid_flip_and_mid_break_within_one_tick() => OnUi((_, clock) =>
    {
        var (flipping, _) = Card();
        flipping.Deck!.BreakAt = 4;
        var (breaking, _) = Card();
        breaking.Deck!.BreakAt = 1;
        flipping.MouseDown(new Point(flipping.Width / 2, flipping.Height / 2), MouseButton.Left);
        Tick(clock, 0.1);
        breaking.MouseDown(new Point(breaking.Width / 2, breaking.Height / 2), MouseButton.Left);
        Assert.NotNull(breaking.DeckShatter);
        Assert.True(flipping.Deck.Busy);
        var closed = 0;
        flipping.Closed += (_, _) => closed++;
        breaking.Closed += (_, _) => closed++;
        ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All.Single(p => p.Id == "flash").Stop(null);
        Assert.Equal(2, closed);
        Assert.False(FlashOverlay.DeckTickRunning);
        Assert.Empty(FlashOverlay.Exiting);
        Assert.Empty(FlashOverlay.Active);
    });

    [Fact]
    public Task Switching_deck_off_leaves_flashes_plain_and_an_owned_shatter_keeps_the_deck() => OnUi((s, _) =>
    {
        var w = new FlashOverlayWindow(Solid(255, 0, 0));
        FlashOverlay.DeckOn = () => false;
        Assert.Equal(0, FlashOverlay.AttachDeck(w, new PixelRect(0, 0, W, H), 1, clickable: true));
        FlashOverlay.DeckOn = () => true;
        Assert.Equal(0, FlashOverlay.AttachDeck(w, new PixelRect(0, 0, W, H), 1, clickable: false));
        Assert.Null(w.Deck);
        // 7.3.1 (fix/73-v2-feedback): the Deck no longer stands down for an owned Shatter or Drag
        // (Core FlickerDeck.Applies ignores both); it breaks cards its own way.
        s.FlashShatterEnabled = true;
        PrizeOwnership.IsGranted = _ => true;
        Assert.NotEqual(0, FlashOverlay.AttachDeck(w, new PixelRect(0, 0, W, H), 1, clickable: true));
        Assert.NotNull(w.Deck);
        w.Close();
    });

    /// <summary>WPF FlashService.cs:2739-2743 passes window.UsesLayer, true only on the compositor path
    /// (:1702, :1769-1770; App.CompositorEnabled = the Unified overlay renderer switch), and window.PreviewV2:
    /// with the switch off, or for an authored Back Room burst, a clickable flash stays a plain pop-on-click flash.</summary>
    [Fact]
    public Task The_unified_renderer_switch_off_or_a_back_room_burst_leaves_the_flash_plain() => OnUi((s, _) =>
    {
        var w = new FlashOverlayWindow(Solid(255, 0, 0));
        s.UnifiedOverlayHost = false;
        Assert.False(UnifiedRenderer.On);
        Assert.Equal(0, FlashOverlay.AttachDeck(w, new PixelRect(0, 0, W, H), 1, clickable: true));
        Assert.Null(w.Deck);
        Assert.Null(w.DeckInputPx);
        s.UnifiedOverlayHost = true;
        w.PreviewV2 = true;
        Assert.Equal(0, FlashOverlay.AttachDeck(w, new PixelRect(0, 0, W, H), 1, clickable: true));
        Assert.Null(w.Deck);
        w.PreviewV2 = false;
        Assert.NotEqual(0, FlashOverlay.AttachDeck(w, new PixelRect(0, 0, W, H), 1, clickable: true));
        Assert.NotNull(w.Deck);
        w.Close();
    });

    [Fact]
    public Task A_render_shows_the_lifted_card_above_its_rest_and_hairline_cracks_on_the_face() => OnUi((_, clock) =>
    {
        var (w, pad) = Card();
        var deck = w.Deck!;
        deck.BreakAt = 4;
        int Red(WriteableBitmap f, int x, int y)
        {
            using var fb = f.Lock();
            var px = new byte[4];
            System.Runtime.InteropServices.Marshal.Copy(fb.Address + y * fb.RowBytes + x * 4, px, 0, 4);
            return f.Format == PixelFormat.Rgba8888 ? px[0] : px[2];
        }
        int NotRed(WriteableBitmap f)
        {
            using var fb = f.Lock();
            var n = 0;
            var px = new byte[4];
            for (var y = pad + 60; y < pad + H - 60; y++)
                for (var x = pad + 60; x < pad + W - 60; x++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(fb.Address + y * fb.RowBytes + x * 4, px, 0, 4);
                    if (px[1] > 30) n++;
                }
            return n;
        }
        var probeY = pad - 8;   // just above the resting picture, inside the grown margin
        var rest = w.CaptureRenderedFrame()!;
        Assert.True(Red(rest, pad + W / 2, probeY) < 40, "nothing above a resting card");
        Assert.Equal(0, NotRed(rest));
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        Tick(clock, 0.12);   // well into the lift, before the flip narrows the face
        var lifted = w.CaptureRenderedFrame()!;
        Assert.True(Red(lifted, pad + W / 2, probeY) > 200, "the lifted card rises over its resting edge");
        for (var i = 0; i < 40; i++) Tick(clock, 0.02);
        deck.Flips = 3;   // the flip before the break
        deck.SinceSwap = 99;
        Tick(clock, 0.001);
        Assert.True(NotRed(w.CaptureRenderedFrame()!) > 0, "the cracks draw on the face");
    });

    /// <summary>The cracked face on a real Scrolller picture, for the eye check (CCP_TEST_EVIDENCE_DIR only): hairlines
    /// with round ends (WPF FlashLayer.cs:212, :1339-1346).</summary>
    [Fact]
    public Task A_still_of_the_crack_on_a_real_picture() => OnUi((_, clock) =>
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } evidence) return;
        var stills = @"C:/tc-ad/pics/2026-11-26/stills";
        if (!Directory.Exists(stills)) return;
        var picks = Directory.GetFiles(stills, "*.jpg").Concat(Directory.GetFiles(stills, "*.png")).OrderBy(f => f, StringComparer.Ordinal).Take(2).ToArray();
        if (picks.Length < 2) return;
        Bitmap Fit(string path) { using var src = new Bitmap(path); return src.CreateScaledBitmap(new PixelSize(W, H)); }
        FlashOverlay.DeckPicture = (_, _) => Task.FromResult<(Bitmap, string)?>((Fit(picks[1]), "next.png"));
        var (w, _) = Card(Fit(picks[0]));
        w.Deck!.BreakAt = 4;
        w.Deck.Flips = 3;
        w.Deck.SinceSwap = 99;
        Tick(clock, 0.001);
        Directory.CreateDirectory(evidence);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(evidence, "deck-crack-real-picture.png"));
    });

    [Fact]
    public Task A_flip_to_an_animated_gif_plays_its_frames() => OnUi((s, clock) =>
    {
        var gif = FlashDecodeBudgetTests.WriteGif(40, 30, 3, _ => 5, out var dir);
        try
        {
            var images = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(dir, "images")).FullName;
            System.IO.File.Move(gif, System.IO.Path.Combine(images, "clip.gif"));
            CorePaths.EffectiveAssetsProvider = () => dir;
            FlashOverlay.DeckPicture = (w, local) => Task.FromResult(FlashOverlay.LoadDeckPicture(w, local).Result);   // the real draw, finished in place
            FlashOverlay.DeckDecode = (p, r) => Task.FromResult(FlashOverlay.DeckDecodeNow(p, r));   // a GIF kept by its path decodes on the click
            var (w, _) = Card();
            w.Deck!.BreakAt = 4;
            Assert.Null(w.GifFrameDelay);
            w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
            for (var i = 0; i < 40; i++) Tick(clock, 0.02);
            Assert.EndsWith("clip.gif", w.SourcePath);
            Assert.Equal(TimeSpan.FromMilliseconds(50), w.GifFrameDelay);   // WPF ApplyDeckSwap: frames and clock come along
            w.Close();
        }
        finally { System.IO.Directory.Delete(dir, true); }
    });

    [Fact]
    public Task Only_the_picture_takes_the_mouse_each_tick_never_the_grown_margin() => OnUi((_, clock) =>
    {
        var asked = new System.Collections.Generic.List<PixelRect>();
        FlashOverlay.DeckInput = (_, r) => { asked.Add(r[0]); return true; };
        var (w, pad) = Card();
        Tick(clock, 0.02);
        Assert.Equal(new PixelRect(pad, pad, W, H), Assert.Single(asked));
        w.ClearDeck();   // the switch went off: still a grown window
        Tick(clock, 0.02);
        Assert.Equal(2, asked.Count);
    });

    [Fact]
    public Task A_swinging_card_takes_the_mouse_over_its_swing_box_not_its_spawn_rect() => OnUi((_, clock) =>
    {
        var asked = new System.Collections.Generic.List<PixelRect>();
        FlashOverlay.DeckInput = (_, r) => { asked.Add(r[0]); return true; };
        var (w, pad) = Card();
        var m = FlashMotion.Create(FlashMotionStyle.Pendulum, 400, 300, W, H, 0, 0, 1920, 1080, MotionLevel.Full, new Random(5));
        m.AngleRad = 15 * Math.PI / 180;   // WPF FlashLayer reads the live item rect: the whole swing box
        (m.X, m.Y, m.W, m.H) = FlashMotion.HangingBounds(m.PivotX, m.PivotY, m.Rope, m.AngleRad, W, H);
        w.ApplyMotion(m);
        var box = new PixelRect(pad, pad, (int)Math.Ceiling(m.W), (int)Math.Ceiling(m.H));
        Assert.True(box.Width > W + 20 && box.Height > H + 20, $"not swung ({box})");
        Assert.Equal(box, w.DeckInputPx![0]);
        Tick(clock, 0.02);
        Assert.Equal(box, Assert.Single(asked));   // Windows polls the same rect
    });

    [Fact]
    public Task A_peeked_card_clicked_to_the_top_slides_home_under_a_still_pointer() => OnUi((_, clock) =>
    {
        var (under, _) = Card();
        under.Deck!.BreakAt = 4;
        Card();   // the same rect, drawn above: the first card is buried
        under.MouseMove(new Point(under.Width / 2, under.Height / 2));
        Assert.True(under.Deck.Hover, "a buried card under the pointer peeks");
        for (var i = 0; i < 20; i++) Tick(clock, 0.02);
        Assert.True(Math.Abs(Shift(under).X) + Math.Abs(Shift(under).Y) > 5, "never peeked");
        under.MouseDown(new Point(under.Width / 2, under.Height / 2), MouseButton.Left);
        // WPF FlashLayer.UpdateDeckHover (:839) runs every tick: once BringToFront puts it on top it is not buried.
        for (var i = 0; i < 60; i++) Tick(clock, 0.02);
        Assert.Same(under, FlashOverlay.Active[^1].Window);
        Assert.False(under.Deck.Hover);
        Assert.Equal(0, Shift(under).X, 3);
        Assert.Equal(0, Shift(under).Y, 3);
    });
}
