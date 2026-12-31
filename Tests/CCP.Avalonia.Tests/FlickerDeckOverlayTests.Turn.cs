using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane h2 (look motion): the Deck card's turn as WPF 7.4.5 draws it (FlashLayer.cs:618-623 the perspective,
/// :747-749 the shade, :730-746 + :1078-1112 the motion-Off cross-fade, :641-664 the bubble delivery with a worn frame
/// growing in). Set CCP_TEST_EVIDENCE_DIR to write the start, middle and end stills of each motion.</summary>
public sealed partial class FlickerDeckOverlayTests
{
    /// <summary>A point of the card (relative to its centre) through the card's whole pose, with the perspective divide.</summary>
    private static Point Through(Matrix v, double x, double y)
    {
        double X = x * v.M11 + y * v.M21 + v.M31, Y = x * v.M12 + y * v.M22 + v.M32, Wt = x * v.M13 + y * v.M23 + v.M33;
        return new Point(X / Wt, Y / Wt);
    }

    /// <summary>The same point the way WPF's FlashLayer concatenates the canvas for a card (Skia, column vectors).</summary>
    private static SKPoint WpfThrough(FlickerPose p, double w, double h, double x, double y)
    {
        var m = SKMatrix.CreateTranslation(0, (float)(p.RiseFrac * h));
        m = m.PreConcat(SKMatrix.CreateRotation((float)p.WobbleRad));
        m = m.PreConcat(SKMatrix.CreateScale((float)p.Scale, (float)(p.Scale * p.SquashY)));
        var turn = SKMatrix.CreateIdentity();
        turn.ScaleX = (float)p.ScaleX;
        turn.Persp0 = (float)DeckTurn.PerspectiveTerm(p.TurnRad, w / 2.0, p.Persp);
        m = m.PreConcat(turn);
        return m.MapPoint((float)x, (float)y);
    }

    private static byte Red(uint argb) => (byte)(argb >> 16);
    private static byte Blue(uint argb) => (byte)argb;

    [Fact]
    public void The_turn_numbers_are_WPF_s()
    {
        // Core DeckTurn (shared with WPF): edge-on at the half, a light perspective, a shade at most 0.42, the Off fade.
        Assert.Equal(Math.PI / 2, DeckTurn.Angle(0.5), 9);
        Assert.Equal(-Math.PI / 2, DeckTurn.Angle(0.5000001), 4);
        Assert.Equal(0, DeckTurn.Angle(0), 9);
        Assert.Equal(DeckTurn.ShadeMax, DeckTurn.Shade(Math.PI / 2), 9);
        Assert.Equal(0.42, DeckTurn.ShadeMax);
        Assert.Equal(0.2 / 200, DeckTurn.PerspectiveTerm(Math.PI / 2, 200), 9);
        Assert.Equal(0.1 / 200, DeckTurn.PerspectiveTerm(Math.PI / 2, 200, 0.5), 9);   // Reduced halves it
        Assert.Equal(0.28, DeckTurn.FadeLength(false));
        Assert.Equal(0.5, DeckTurn.FadeLength(true));
        Assert.Equal(0.5, DeckTurn.FadeOut(0.14, false), 9);                          // smoothstep, half way
        Assert.Equal(1 - 0.6 * 0.6 * (3 - 1.2), DeckTurn.FadeOut(0.3, true), 9);
        Assert.Equal(0, DeckTurn.FadeOut(0.28, false));
        // The bubble delivery's corner: the face circle at 0, the card's own corner at 1.
        Assert.Equal(40, FlashOverlayWindow.EntranceRadius(80, 120, 12, 0));
        Assert.Equal(12, FlashOverlayWindow.EntranceRadius(400, 300, 12, 1));
        Assert.Equal(300 * 0.5 * 0.5 + 6, FlashOverlayWindow.EntranceRadius(400, 300, 12, 0.5), 9);
        Assert.Equal(new Rect(50, 0, 300, 300), FlashOverlayWindow.CoverSource(new Size(400, 300), new Size(100, 100)));
    }

    [Fact]
    public Task The_card_turns_in_perspective_and_its_face_darkens_toward_the_edge_going_away() => OnUi((_, clock) =>
    {
        var (w, pad) = Card();
        var deck = w.Deck!;
        deck.BreakAt = 4;
        Tick(clock, 0.02);
        using (var rest = Still(w)) Evidence(rest, "deck-turn-1-start.png");
        Assert.Equal(0, w.DeckTurnMatrix.Matrix.M13);
        Assert.Equal(0, w.DeckLookFace!.DrewShade);

        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        for (var i = 0; i < 40 && !(deck.FlipT >= 0.08); i++) Tick(clock, 0.02);
        var p = FlickerDeck.Sample(deck, MotionLevel.Full);
        Assert.True(p.TurnRad > 0.3 && p.TurnRad < 1.2, $"mid-turn ({p.TurnRad})");
        Assert.Equal(DeckTurn.PerspectiveTerm(p.TurnRad, W / 2.0, p.Persp), w.DeckTurnMatrix.Matrix.M13, 9);
        Assert.True(w.DeckTurnMatrix.Matrix.M13 > 0, "the right edge is the far one while the face closes");
        // The whole pose maps the card's corners exactly where WPF's canvas does.
        var v = Pose(w).Value;
        foreach (var (x, y) in new[] { (-W / 2.0, -H / 2.0), (W / 2.0, -H / 2.0), (W / 2.0, H / 2.0), (-W / 2.0, H / 2.0), (0.0, 0.0) })
        {
            var a = Through(v, x, y);
            var e = WpfThrough(p, W, H, x, y);
            Assert.Equal(e.X, a.X, 0.05);
            Assert.Equal(e.Y, a.Y, 0.05);
        }
        // the near edge is taller than the far one
        var nearH = Through(v, -W / 2.0, H / 2.0).Y - Through(v, -W / 2.0, -H / 2.0).Y;
        var farH = Through(v, W / 2.0, H / 2.0).Y - Through(v, W / 2.0, -H / 2.0).Y;
        Assert.True(nearH > farH * 1.05, $"perspective ({nearH} vs {farH})");

        using (var mid = Still(w))
        {
            Evidence(mid, "deck-turn-2-middle.png");
            Assert.Equal(p.Shade, w.DeckLookFace.DrewShade, 9);
            Assert.Equal(DeckTurn.Shade(p.TurnRad), p.Shade, 9);
            var cx = pad + W / 2.0;
            var cy = pad + H / 2.0;
            var left = Through(v, -W / 2.0 * 0.7, 0);
            var right = Through(v, W / 2.0 * 0.7, 0);
            var nearRed = Red(PixelAt(mid, (int)(cx + left.X), (int)(cy + left.Y)));
            var farRed = Red(PixelAt(mid, (int)(cx + right.X), (int)(cy + right.Y)));
            Assert.True(nearRed < 255 && farRed < nearRed - 10, $"the far edge is the darker ({nearRed} near, {farRed} far)");
        }

        for (var i = 0; i < 60 && (deck.Busy || deck.FlipT >= 0); i++) Tick(clock, 0.02);
        Tick(clock, 0.02);
        using (var end = Still(w))
        {
            Evidence(end, "deck-turn-3-end.png");
            Assert.Equal(0, w.DeckLookFace.DrewShade);
            Assert.Equal(0, w.DeckTurnMatrix.Matrix.M13);
            Assert.Equal(255, Blue(PixelAt(end, pad + W / 2, pad + H / 2)));   // the new face, unshaded
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task With_motion_off_there_is_no_turn_and_the_old_face_cross_fades_out(bool gentle) => OnUi((s0, clock) =>
    {
        // GentleVisuals.On reads the settings SERVICE: give the run one, set as OnUi sets the fallback.
        var provider = ConditioningControlPanel.CoreSettings.ServiceProvider;
        var service = new ConditioningControlPanel.Services.SettingsService();
        ConditioningControlPanel.CoreSettings.ServiceProvider = () => service;
        try { OffFade(service.Current, clock, gentle); }
        finally { ConditioningControlPanel.CoreSettings.ServiceProvider = provider; }
    });

    private static void OffFade(AppSettings s, Clock clock, bool gentle)
    {
        (s.FlashShatterEnabled, s.FlashDraggable, s.CorruptionMode, s.FlashExitStyle) = (false, false, false, FlashExitStyle.None);
        (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Off, gentle);
        Assert.Equal(gentle, ConditioningControlPanel.Services.Safety.GentleVisuals.On);
        var (w, pad) = Card();
        var deck = w.Deck!;
        deck.BreakAt = 4;
        Tick(clock, 0.02);
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        Assert.NotNull(w.DeckPending);
        Tick(clock, 0.02);   // the swap, at once
        Assert.Equal("next.png", w.SourcePath);
        Assert.NotNull(w.DeckFadeFace);
        Assert.Equal(1, Scale(w).ScaleX);
        Assert.Equal(0, w.DeckTurnMatrix.Matrix.M13);
        var span = DeckTurn.FadeLength(gentle);
        var tag = gentle ? "gentle" : "plain";
        using (var start = Still(w))
        {
            Evidence(start, $"deck-off-fade-{tag}-1-start.png");
            Assert.Equal(1, w.DeckLookFace!.DrewOldFace, 9);
            Assert.Equal(255, Red(PixelAt(start, pad + W / 2, pad + H / 2)));   // all old face
        }
        Tick(clock, span / 2);
        using (var mid = Still(w))
        {
            Evidence(mid, $"deck-off-fade-{tag}-2-middle.png");
            Assert.Equal(DeckTurn.FadeOut(deck.SinceSwap, gentle), w.DeckLookFace.DrewOldFace, 9);
            Assert.InRange(w.DeckLookFace.DrewOldFace, 0.45, 0.55);
            var c = PixelAt(mid, pad + W / 2, pad + H / 2);
            Assert.InRange(Red(c), 100, 160);
            Assert.InRange(Blue(c), 100, 160);
            Assert.Equal(0, w.DeckLookFace.DrewShade);
        }
        if (gentle)
        {
            Tick(clock, 0.30 - span / 2);   // past the plain 0.28 s, still fading under Gentle visuals
            Assert.NotNull(w.DeckFadeFace);
        }
        Tick(clock, span);
        Assert.Null(w.DeckFadeFace);
        using (var end = Still(w))
        {
            Evidence(end, $"deck-off-fade-{tag}-3-end.png");
            Assert.Equal(0, w.DeckLookFace.DrewOldFace);
            Assert.Equal(255, Blue(PixelAt(end, pad + W / 2, pad + H / 2)));
        }
    }

    [Fact]
    public Task With_motion_off_the_spiral_back_and_the_picture_cross_fade_both_ways() => OnUi((s, clock) =>
    {
        s.MotionLevel = MotionLevel.Off;
        var oldPool = s.SubliminalPool;
        s.SubliminalPool = new Dictionary<string, bool> { ["Good Girls Obey"] = true };
        try
        {
            Wearing("{\"behind\":\"fx.behind.whisper\"}", _ => true, () =>
            {
                var (w, pad) = Card();
                var deck = w.Deck!;
                deck.BreakAt = 5;
                Tick(clock, 0.02);
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
                Assert.True(w.DeckBackNext);
                Tick(clock, 0.02);
                Assert.True(w.DeckOnBack);
                Assert.True(w.DeckFadeFromFront);
                using (var start = Still(w))
                {
                    Evidence(start, "deck-off-to-back-1-start.png");
                    Assert.True(w.DeckLookFace!.DrewBack);
                    Assert.Equal(1, w.DeckLookFace.DrewOldFace, 9);   // the picture over the back
                    Assert.Equal(0xFFFF0000u, PixelAt(start, pad + W / 2, pad + H / 2));
                }
                Tick(clock, DeckTurn.FadeSec / 2);
                using (var mid = Still(w))
                {
                    Evidence(mid, "deck-off-to-back-2-middle.png");
                    Assert.InRange(w.DeckLookFace.DrewOldFace, 0.45, 0.55);
                }
                Tick(clock, DeckTurn.FadeSec);
                Assert.False(w.DeckFadeFromFront);
                using (var end = Still(w))
                {
                    Evidence(end, "deck-off-to-back-3-end.png");
                    Assert.Equal(0, w.DeckLookFace.DrewOldFace);
                    Assert.NotEqual(0xFFFF0000u, PixelAt(end, pad + W / 2, pad + H / 2));   // the back alone
                }

                for (var i = 0; i < 10 && deck.Busy; i++) Tick(clock, 0.05);
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
                Assert.NotNull(w.DeckPending);
                Tick(clock, 0.02);
                Assert.False(w.DeckOnBack);
                Assert.True(w.DeckFadeFromBack);
                using (var start = Still(w))
                {
                    Evidence(start, "deck-off-from-back-1-start.png");
                    Assert.Equal(255, w.DeckLookFace.DrewFadedBack);   // the back over the new picture, no phrase
                }
                Tick(clock, DeckTurn.FadeSec / 2);
                using (var mid = Still(w))
                {
                    Evidence(mid, "deck-off-from-back-2-middle.png");
                    Assert.InRange(w.DeckLookFace.DrewFadedBack, 110, 145);
                }
                Tick(clock, DeckTurn.FadeSec);
                Assert.False(w.DeckFadeFromBack);
                using (var end = Still(w))
                {
                    Evidence(end, "deck-off-from-back-3-end.png");
                    Assert.Equal(0, w.DeckLookFace.DrewFadedBack);
                    Assert.Equal(255, Blue(PixelAt(end, pad + W / 2, pad + H / 2)));
                }
            });
        }
        finally { s.SubliminalPool = oldPool; }
    });

    [Fact]
    public Task A_bought_frame_grows_in_with_the_card_as_a_bubble_delivers_it() => OnUi((_, clock) =>
    {
        Wearing("{\"card\":\"fx.card.lace\"}", _ => true, () =>
        {
            var (w, pad) = Card();
            var m = FlashMotion.Create(FlashMotionStyle.Still, 400, 300, W, H, 0, 0, 1920, 1080, MotionLevel.Full, new Random(1));
            w.Delivery = new FlashOverlay.Delivered("lead.png", 300, 260, 80);
            w.SpawnedAt = clock.Now;
            var stills = new[] { (0.0, "1-start"), (0.04, "2-middle"), (0.09, "3-later"), (FlashOverlay.DeliverySeconds, "4-end") };
            foreach (var (t, name) in stills)
            {
                clock.Now = w.SpawnedAt + (long)(t * TimeSpan.TicksPerSecond);
                FlashOverlay.StepDelivery(w, m);
                w.UpdateLayout();
                var p = 1 - Math.Pow(1 - Math.Clamp(t / FlashOverlay.DeliverySeconds, 0, 1), 3);
                using var frame = Still(w);
                Evidence(frame, $"deck-delivery-lace-{name}.png");
                Assert.Equal(p, w.EntranceProgress, 9);
                if (p < 1)
                {
                    var (box, r) = w.EntranceBox();
                    Assert.Equal(FlashOverlayWindow.EntranceRadius(box.Width, box.Height, w.CornerRadiusDip, p), r, 9);
                    var clip = Assert.IsType<RectangleGeometry>(w.PictureClip);
                    Assert.Equal(r, clip.RadiusX, 9);
                    Assert.Equal((byte)Math.Clamp(255 * p, 0, 255), w.DeckLookFace!.DrewFrameAlpha);
                    Assert.NotNull(w.Delivery);
                    if (t == 0)
                    {
                        Assert.Equal(80, box.Width, 1);
                        Assert.Equal(0u, PixelAt(frame, pad + 1, pad + 1) >> 24);          // outside the bubble's circle
                        Assert.Equal(0xFFFF0000u, PixelAt(frame, pad + 40, pad + 40));     // the picture fills it
                        Assert.Equal(0, w.DeckLookFace.DrewFrameAlpha);
                    }
                }
                else
                {
                    Assert.Null(w.Delivery);
                    Assert.Equal(255, w.DeckLookFace!.DrewFrameAlpha);
                    Assert.Equal((float)DeckLooks.FrameBand(W, H), w.DeckLookFace.DrewBandPx);
                    Assert.NotEqual(0xFFFF0000u, PixelAt(frame, pad + 3, pad + H / 2));   // the band on the card's edge
                    Assert.Equal(0xFFFF0000u, PixelAt(frame, pad + W / 2, pad + H / 2));
                }
            }
        });
    });
}
