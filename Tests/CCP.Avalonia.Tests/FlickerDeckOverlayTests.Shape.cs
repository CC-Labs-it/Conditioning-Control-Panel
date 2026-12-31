using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane h2 (look motion): a Deck card takes each new picture's shape as WPF 7.4.5 does (FlashLayer.Reshape
/// :1135-1163 and the eased draw :581-595, Core DeckCardFit): the same area at the new aspect, about the same centre, on
/// its monitor; the click box moves at once and the card eases from the old shape over the opening half of the flip, or
/// over the cross-fade with motion Off. Set CCP_TEST_EVIDENCE_DIR to write the start, middle and end stills.</summary>
public sealed partial class FlickerDeckOverlayTests
{
    private static WriteableBitmap Solid(byte r, byte g, byte b, int width, int height)
    {
        var bmp = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = bmp.Lock();
        var row = new byte[width * 4];
        for (var i = 0; i < row.Length; i += 4) (row[i], row[i + 1], row[i + 2], row[i + 3]) = (b, g, r, 255);
        for (var y = 0; y < height; y++) System.Runtime.InteropServices.Marshal.Copy(row, 0, fb.Address + y * fb.RowBytes, row.Length);
        return bmp;
    }

    /// <summary>A card at (400, 300) 400 x 300 on a 1920 x 1080 monitor whose next picture is a blue 300 x 400 (3:4).</summary>
    private static (FlashOverlayWindow Window, int Pad) TallNext()
    {
        FlashOverlay.DeckPicture = (_, _) => Task.FromResult<(Bitmap, string)?>((Solid(0, 0, 255, 300, 400), "next.png"));
        var (w, pad) = Card();
        w.DeckBounds = new PixelRect(0, 0, 1920, 1080);
        w.Deck!.BreakAt = 6;
        return (w, pad);
    }

    private static readonly CardBox Wide = new(400, 300, 400, 300);
    private static readonly CardBox Tall = new(450, 250, 300, 400);   // same area, 3:4, same centre (600, 450)

    private static void AssertBox(CardBox expected, CardBox actual, double tol = 1e-6)
    {
        Assert.Equal(expected.X, actual.X, tol);
        Assert.Equal(expected.Y, actual.Y, tol);
        Assert.Equal(expected.W, actual.W, tol);
        Assert.Equal(expected.H, actual.H, tol);
    }

    [Fact]
    public void The_reshape_numbers_are_WPF_s()
    {
        // The ease's span: the opening half of the flip, or the Off cross-fade (longer under Gentle visuals).
        Assert.Equal(0.15, FlickerDeck.FlipSec / 2, 9);
        Assert.Equal(0.28, DeckTurn.FadeLength(false));
        Assert.Equal(0.5, DeckTurn.FadeLength(true));
        // WPF's item rect carries a 12 px glow inset: 400 x 300 picture -> 300 x 400, the glow kept, the centre kept.
        var bounds = new CardBox(0, 0, 1920, 1080);
        AssertBox(new CardBox(438, 238, 324, 424), DeckCardFit.Refit(new CardBox(388, 288, 424, 324), 12, 0.75, bounds));
        // ... kept on its monitor: a 3:1 picture at the right edge is pushed back in (1920 - 624).
        AssertBox(new CardBox(1296, 350, 624, 224), DeckCardFit.Refit(new CardBox(1500, 300, 424, 324), 12, 3, bounds));
        // ... and inside 90% of it: a 1:10 picture stops at 1080 x 0.9 - 24 = 948 tall.
        var thin = DeckCardFit.Refit(new CardBox(388, 288, 424, 324), 12, 0.1, bounds);
        Assert.Equal(948 + 24, thin.H, 9);
        Assert.Equal(94.8 + 24, thin.W, 9);
        // ... never a side under 50; no monitor known keeps the centre whatever it is.
        Assert.Equal(DeckCardFit.MinSide, DeckCardFit.Reshape(400, 300, 0.01).W, 9);
        AssertBox(new CardBox(-150, 250, 300, 400), DeckCardFit.Refit(new CardBox(-200, 300, 400, 300), 0, 0.75, default));
        // The draw eases size and centre together on a smoothstep.
        AssertBox(new CardBox(425, 275, 350, 350), DeckCardFit.Between(Wide, Tall, 0.5));
        var q = 0.25 * 0.25 * (3 - 0.5);
        AssertBox(new CardBox(600 - (400 - 100 * q) / 2, 450 - (300 + 100 * q) / 2, 400 - 100 * q, 300 + 100 * q), DeckCardFit.Between(Wide, Tall, 0.25));
        Assert.Equal(0.5, DeckCardFit.Progress(0.075, 0.15), 9);
        Assert.Equal(1, DeckCardFit.Progress(1, 0));
        // This head's room round the card, as AttachDeck sizes it.
        Assert.Equal(132, FlashOverlayWindow.DeckRoomPx(400, 300));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task With_motion_off_a_tall_picture_reshapes_a_wide_card_over_the_cross_fade(bool gentle) => OnUi((_, clock) =>
    {
        var provider = ConditioningControlPanel.CoreSettings.ServiceProvider;
        var service = new ConditioningControlPanel.Services.SettingsService();
        ConditioningControlPanel.CoreSettings.ServiceProvider = () => service;
        try { Wearing("{\"card\":\"fx.card.lace\"}", _ => true, () => OffReshape(service.Current, clock, gentle)); }
        finally { ConditioningControlPanel.CoreSettings.ServiceProvider = provider; }
    });

    private static void OffReshape(AppSettings s, Clock clock, bool gentle)
    {
        (s.FlashShatterEnabled, s.FlashDraggable, s.CorruptionMode, s.FlashExitStyle) = (false, false, false, FlashExitStyle.None);
        (s.MotionLevel, s.GentleVisuals) = (MotionLevel.Off, gentle);
        var (w, attachPad) = TallNext();
        // Recreate both ways a wide face receives a fixed image clip at spawn (#1936).
        w.ApplyCorners(rounded: !gentle, owned: true, glow: gentle, width: 400, height: 300);
        Tick(clock, 0.02);
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        Tick(clock, 0.02);   // Off: the swap, at once
        Assert.Equal("next.png", w.SourcePath);
        var tag = gentle ? "gentle" : "plain";
        var span = DeckTurn.FadeLength(gentle);
        Assert.Equal(span, w.DeckShapeSpan);
        AssertBox(Wide, w.DeckShapeFrom!.Value);

        // The click box is the new shape at once: list rect, window, input.
        Assert.Equal(new PixelRect(450, 250, 300, 400), FlashOverlay.Active.Find(e => e.Window == w).Rect);
        var pad = w.GlowPadPx;
        Assert.Equal(FlashOverlayWindow.DeckRoomPx(300, 400) + 50, pad);   // room for the 400-wide old shape while it eases
        Assert.True(pad > attachPad);
        Assert.Equal(new PixelPoint(450 - pad, 250 - pad), w.Position);
        Assert.Equal(300 + 2 * pad, w.Width);
        Assert.Equal(400 + 2 * pad, w.Height);
        Assert.Equal(new PixelRect(pad, pad, 300, 400), w.DeckInputPx![0]);

        // Start: the old wide shape, the old face over the new one.
        w.UpdateLayout();
        AssertBox(Wide, w.DeckShapeDrawn);
        using (var start = Still(w))
        {
            Evidence(start, $"deck-reshape-off-{tag}-1-start.png");
            Assert.Equal(new Size(400, 300), w.DeckLookBox().Fit.Size);
            var oldBand = (int)Math.Ceiling(DeckLooks.FrameBand(400, 300));
            Assert.Equal(0xFFFF0000u, PixelAt(start, pad - 50 + oldBand + 6, pad + 200));   // the old face, out past the new card's side
            Assert.Equal(0u, PixelAt(start, pad + 150, pad + 25) >> 24);       // above the old shape: nothing yet
            Assert.Equal((float)DeckLooks.FrameBand(400, 300), w.DeckLookFace!.DrewBandPx);
        }

        // Middle: half way in size and centre, the face cropped to fill it (no bars), the frame on the eased shape.
        Tick(clock, span / 2 - 0.02);
        Tick(clock, 0.02);
        w.UpdateLayout();
        Assert.Equal(span / 2, w.Deck!.SinceSwap, 9);
        AssertBox(new CardBox(425, 275, 350, 350), w.DeckShapeDrawn);
        using (var mid = Still(w))
        {
            Evidence(mid, $"deck-reshape-off-{tag}-2-middle.png");
            Assert.Equal(new Size(350, 350), w.DeckLookBox().Fit.Size);
            Assert.Equal((float)DeckLooks.FrameBand(350, 350), w.DeckLookFace!.DrewBandPx);
            var band = (int)Math.Ceiling(DeckLooks.FrameBand(350, 350));
            var c = PixelAt(mid, pad - 25 + band + 6, pad + 200);   // inside the eased card's left edge, outside the new picture's
            Assert.InRange(Red(c), 100, 160);    // the old face half gone ...
            Assert.InRange(Blue(c), 100, 160);   // ... over the new one, which fills the card edge to edge
            Assert.Equal(0u, PixelAt(mid, pad - 40, pad + 200) >> 24);
        }

        // End: the new shape, at rest, the new face filling it.
        Tick(clock, span);
        w.UpdateLayout();
        Assert.Null(w.DeckShapeFrom);
        AssertBox(Tall, w.DeckShapeDrawn);
        using (var end = Still(w))
        {
            Evidence(end, $"deck-reshape-off-{tag}-3-end.png");
            Assert.Equal(new Size(300, 400), w.DeckLookBox().Fit.Size);
            Assert.Equal((float)DeckLooks.FrameBand(300, 400), w.DeckLookFace!.DrewBandPx);
            var band = (int)Math.Ceiling(DeckLooks.FrameBand(300, 400));
            Assert.Equal(0xFF0000FFu, PixelAt(end, pad + band + 6, pad + 200));
            Assert.Equal(0xFF0000FFu, PixelAt(end, pad + 150, pad + band + 6));
            Assert.Equal(0xFF0000FFu, PixelAt(end, pad + 150, pad + 370)); // beyond the first face's 300 px clip
            Assert.Equal(0u, PixelAt(end, pad - 30, pad + 200) >> 24);
        }
    }

    [Fact]
    public Task A_tall_picture_reshapes_the_card_over_the_opening_half_of_the_flip() => OnUi((_, clock) =>
    {
        Wearing("{\"card\":\"fx.card.lace\"}", _ => true, () =>
        {
            var (w, _) = TallNext();
            var deck = w.Deck!;
            Tick(clock, 0.02);
            w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
            for (var i = 0; i < 60 && w.SourcePath != "next.png"; i++) Tick(clock, 0.02);
            Assert.Equal("next.png", w.SourcePath);
            Assert.Equal(0, deck.SinceSwap);
            Assert.Equal(FlickerDeck.FlipSec / 2, w.DeckShapeSpan);
            AssertBox(Wide, w.DeckShapeFrom!.Value);
            Assert.Equal(new PixelRect(450, 250, 300, 400), FlashOverlay.Active.Find(e => e.Window == w).Rect);
            var frames = new[] { (0.03, "1-start"), (0.075, "2-middle") };
            foreach (var (at, name) in frames)
            {
                Tick(clock, at - deck.SinceSwap);
                w.UpdateLayout();
                AssertBox(DeckCardFit.Between(Wide, Tall, DeckCardFit.Progress(deck.SinceSwap, 0.15)), w.DeckShapeDrawn);
                using var still = Still(w);
                Evidence(still, $"deck-reshape-full-{name}.png");
                var fit = w.DeckLookBox().Fit;
                Assert.Equal(w.DeckShapeDrawn.W, fit.Width, 0.5);   // layout lands on whole pixels
                Assert.Equal(w.DeckShapeDrawn.H, fit.Height, 0.5);
                Assert.Equal((float)DeckLooks.FrameBand(fit.Width, fit.Height), w.DeckLookFace!.DrewBandPx);
            }
            Tick(clock, 0.15 - deck.SinceSwap);
            Assert.Null(w.DeckShapeFrom);
            for (var i = 0; i < 60 && deck.Busy; i++) Tick(clock, 0.02);
            w.UpdateLayout();
            AssertBox(Tall, w.DeckShapeDrawn);
            using var end = Still(w);
            Evidence(end, "deck-reshape-full-3-end.png");
            var pad = w.GlowPadPx;
            Assert.Equal(new Size(300, 400), w.DeckLookBox().Fit.Size);
            Assert.Equal(0xFF0000FFu, PixelAt(end, pad + 150, pad + 200));
            Assert.Equal(0xFF0000FFu, PixelAt(end, pad + (int)Math.Ceiling(DeckLooks.FrameBand(300, 400)) + 6, pad + 200));
        });
    });

    [Fact]
    public Task A_drifting_card_reshapes_about_its_own_centre_and_a_hanging_one_changes_its_media_only() => OnUi((s, clock) =>
    {
        s.MotionLevel = MotionLevel.Off;
        foreach (var style in new[] { FlashMotionStyle.DriftBounce, FlashMotionStyle.Pendulum })
        {
            var (w, _) = TallNext();
            var m = FlashMotion.Create(style, 400, 300, W, H, 0, 0, 1920, 1080, MotionLevel.Full, new Random(3));
            var entry = ((global::Avalonia.Controls.Window)w, m);
            FlashOverlay.Drifting.Add(entry);
            try
            {
                var i = FlashOverlay.Active.FindIndex(e => e.Window == w);
                var live = new PixelRect((int)Math.Round(m.X), (int)Math.Round(m.Y), (int)Math.Ceiling(m.W), (int)Math.Ceiling(m.H));
                FlashOverlay.Active[i] = (w, live);   // as the drift tick keeps it
                var (cx, cy, boxW, boxH) = (m.X + m.W / 2, m.Y + m.H / 2, m.W, m.H);
                Tick(clock, 0.02);
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
                Tick(clock, 0.02);
                Assert.Equal("next.png", w.SourcePath);
                // WPF Reshape: the fit runs on the live click box (a hanging card's is its swing box).
                var to = DeckCardFit.Refit(new CardBox(live.X, live.Y, live.Width, live.Height), 0, 0.75, new CardBox(0, 0, 1920, 1080));
                Assert.Equal(to.W, m.MediaW, 9);
                Assert.Equal(to.H, m.MediaH, 9);
                if (style == FlashMotionStyle.Pendulum)
                {
                    Assert.Equal((boxW, boxH), (m.W, m.H));   // the swing box follows on the next motion step
                    var k = DeckCardFit.Progress(w.Deck!.SinceSwap, w.DeckShapeSpan);
                    var eased = DeckCardFit.Between(new CardBox(0, 0, live.Width, live.Height), new CardBox(0, 0, to.W, to.H), k);
                    Assert.Equal(eased.W, w.DeckShapeDrawn.W, 6);
                    Assert.Equal(eased.H, w.DeckShapeDrawn.H, 6);
                }
                else
                {
                    Assert.Equal((to.W, to.H), (m.W, m.H));
                    Assert.Equal(cx, m.X + m.W / 2, 9);
                    Assert.Equal(cy, m.Y + m.H / 2, 9);
                    var r = FlashOverlay.Active[i].Rect;
                    Assert.Equal(new PixelRect((int)Math.Round(m.X), (int)Math.Round(m.Y), (int)Math.Ceiling(m.W), (int)Math.Ceiling(m.H)), r);
                    // A moving card eases about its own (the path's) centre.
                    Assert.Equal(r.X + r.Width / 2.0, w.DeckShapeDrawn.Cx, 6);
                    Assert.Equal(r.Y + r.Height / 2.0, w.DeckShapeDrawn.Cy, 6);
                    Assert.Equal(live.Width, w.DeckShapeDrawn.W, 6);   // k = 0 at the swap
                }
            }
            finally { FlashOverlay.Drifting.Remove(entry); w.Close(); }
        }
    });

    [Fact]
    public Task A_turn_to_the_spiral_back_ends_the_reshape_and_the_card_keeps_its_new_shape() => OnUi((s, clock) =>
    {
        s.MotionLevel = MotionLevel.Off;
        var oldPool = s.SubliminalPool;
        s.SubliminalPool = new Dictionary<string, bool> { ["Good Girls Obey"] = true };
        try
        {
            Wearing("{\"behind\":\"fx.behind.whisper\"}", _ => true, () =>
            {
                var (w, _) = TallNext();
                Tick(clock, 0.02);
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);   // to the back (no reshape)
                Tick(clock, 0.02);
                Assert.True(w.DeckOnBack);
                Assert.Null(w.DeckShapeFrom);
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);   // to the tall picture
                Tick(clock, 0.02);
                Assert.Equal("next.png", w.SourcePath);
                Assert.NotNull(w.DeckShapeFrom);
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);   // straight back to the spiral
                Tick(clock, 0.02);
                Assert.True(w.DeckOnBack);
                Assert.Null(w.DeckShapeFrom);   // WPF FlashLayer.cs:1086
                w.UpdateLayout();
                AssertBox(Tall, w.DeckShapeDrawn);
                Assert.Equal(new Size(300, 400), w.DeckLookBox().Fit.Size);
            });
        }
        finally { s.SubliminalPool = oldPool; }
    });

    [Fact]
    public Task A_delivered_card_lands_with_its_face_filling_it_and_a_plain_flash_stays_letterboxed() => OnUi((_, clock) =>
    {
        var (w, _) = Card();
        var m = FlashMotion.Create(FlashMotionStyle.Still, 400, 300, W, H, 0, 0, 1920, 1080, MotionLevel.Full, new Random(1));
        w.Delivery = new FlashOverlay.Delivered("lead.png", 300, 260, 80);
        w.SpawnedAt = clock.Now;
        FlashOverlay.StepDelivery(w, m);
        Assert.True(w.EntranceProgress < 1);
        clock.Now = w.SpawnedAt + (long)(FlashOverlay.DeliverySeconds * TimeSpan.TicksPerSecond);
        FlashOverlay.StepDelivery(w, m);
        Assert.Equal(1, w.EntranceProgress);
        Assert.Equal(global::Avalonia.Media.Stretch.UniformToFill, w.PictureStretch);
        w.ClearDeck();
        Assert.Equal(global::Avalonia.Media.Stretch.Uniform, w.PictureStretch);
    });
}
