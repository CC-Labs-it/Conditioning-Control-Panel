using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Services.Flash;
using ConditioningControlPanel.Services.PrizeCounter;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Prizes.AccountLooks;
using ConditioningControlPanel.SuperCore;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row prize-worn-looks: the bought Deck looks on this head (WPF FlashLayer.cs:413, 660, 719-783, 1069-1240 and
/// FlashService DeckPress :2854; tests ported from WPF DeckCardShotTests). A look shows only when the account owns it and
/// wears it (the account look store answers <see cref="WornLooks"/>, as for the bubble skins). Set
/// CCP_TEST_EVIDENCE_DIR to write the stills.</summary>
public sealed partial class FlickerDeckOverlayTests
{
    /// <summary>Wear <paramref name="equip"/> through the account look store, owning only <paramref name="owned"/>.</summary>
    private static void Wearing(string equip, Func<string, bool> owned, Action body)
    {
        var (oldSource, oldProvider) = (WornLooks.Source, PrizeCounterRelay.LooksProvider);
        var store = new AccountLookStore(() => "acct-g2", owned);
        try
        {
            store.Wire();
            ((IShopLookSink)store).FromCounter("acct-g2", JObject.Parse("{\"ok\":true,\"equip\":" + equip + "}"), null);
            DeckLookChoice.Forget();
            body();
        }
        finally
        {
            store.Unwire();
            (WornLooks.Source, PrizeCounterRelay.LooksProvider) = (oldSource, oldProvider);
            WornLooks.Raise(WornLooks.Card);
            WornLooks.Raise(WornLooks.Behind);
            DeckLookChoice.Forget();
        }
    }

    private static WriteableBitmap Still(FlashOverlayWindow w)
    {
        w.InvalidateVisual();
        w.DeckLookFace!.InvalidateVisual();
        w.DeckLookSparks!.InvalidateVisual();
        return w.CaptureRenderedFrame()!;
    }

    private static void Evidence(WriteableBitmap frame, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        frame.Save(Path.Combine(dir, name));
    }

    private static uint PixelAt(WriteableBitmap frame, int x, int y)
    {
        // 0xAARRGGBB whatever the capture's byte order
        using var fb = frame.Lock();
        var px = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(fb.Address + y * fb.RowBytes + x * 4);
        if (fb.Format != global::Avalonia.Platform.PixelFormat.Rgba8888) return px;
        return (px & 0xFF00FF00u) | ((px & 0xFFu) << 16) | ((px >> 16) & 0xFFu);
    }

    [Fact]
    public Task The_free_row_draws_no_frame_and_a_press_fetches_a_picture_as_before() => OnUi((_, clock) =>
    {
        DeckLookChoice.Forget();
        var (w, _) = Card();
        Tick(clock, 0.02);
        Assert.Equal(DeckBack.Plain, DeckLookChoice.Back);
        Assert.False(DeckLookChoice.Whisper);
        using (Still(w)) { }
        Assert.Equal(0f, w.DeckLookFace!.DrewBandPx);
        w.Deck!.BreakAt = 4;
        w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
        Assert.False(w.DeckBackNext);
        Assert.NotNull(w.DeckPending);   // the picture fetch, exactly as before
    });

    [Fact]
    public Task An_owned_and_worn_frame_draws_round_the_card_and_an_unowned_one_never_does() => OnUi((_, clock) =>
    {
        Wearing("{\"card\":\"fx.card.lace\"}", id => id == "cos.fx.card.lace", () =>
        {
            Assert.Equal(DeckBack.Lace, DeckLookChoice.Back);
            var (w, pad) = Card();
            Tick(clock, 0.02);
            using var frame = Still(w);
            Assert.Equal((float)DeckLooks.FrameBand(W, H), w.DeckLookFace!.DrewBandPx);
            // the band sits on the picture's own edge (red there before), the middle stays the picture
            Assert.NotEqual(0xFFFF0000u, PixelAt(frame, pad + 3, pad + H / 2));
            Assert.Equal(0xFFFF0000u, PixelAt(frame, pad + W / 2, pad + H / 2));
        });
        Wearing("{\"card\":\"fx.card.lace\"}", _ => false, () =>
        {
            Assert.Equal(DeckBack.Plain, DeckLookChoice.Back);   // worn but not owned: the free row
            var (w, pad) = Card();
            Tick(clock, 0.02);
            using var frame = Still(w);
            Assert.Equal(0f, w.DeckLookFace!.DrewBandPx);
            Assert.Equal(0xFFFF0000u, PixelAt(frame, pad + 3, pad + H / 2));
        });
    });

    [Fact]
    public Task Stills_of_every_frame_on_a_card() => OnUi((_, clock) =>
    {
        foreach (var (row, name) in new[] { ("fx.card.plain", "plain"), ("fx.card.ink", "ink"), ("fx.card.check", "check"), ("fx.card.lace", "lace"), ("fx.card.year-one", "year-one") })
            Wearing("{\"card\":\"" + row + "\"}", _ => true, () =>
            {
                var (w, _) = Card();
                for (var i = 0; i < 20; i++) Tick(clock, 0.05);   // the Year One band's sparkles are under way
                using var frame = Still(w);
                Evidence(frame, $"deck-frame-{name}.png");
                Assert.Equal(row == "fx.card.plain" ? 0f : (float)DeckLooks.FrameBand(W, H), w.DeckLookFace!.DrewBandPx);
                w.Close();
            });
    });

    // #2001: the frame uses raw Skia, while the image and its black backing use Avalonia.
    // Check composited pixels on the shared window through both ramps and a live slider change.
    [Theory]
    [InlineData("ink")]
    [InlineData("check")]
    [InlineData("lace")]
    [InlineData("year-one")]
    public Task A_staged_frame_fades_once_with_its_picture(string look) => OnUi((s, clock) =>
        Wearing("{\"card\":\"fx.card." + look + "\"}", _ => true, () =>
        {
            var old = (SharedOverlayHost.Configure, s.FlashOpacity);
            const int pad = 48;
            var screen = new PixelRect(0, 0, W + 2 * pad, H + 2 * pad);
            var w = new FlashOverlayWindow(Solid(255, 0, 0));
            try
            {
                SharedOverlayHost.Configure = (stage, b) => { stage.Width = b.Width; stage.Height = b.Height; return true; };
                Assert.True(w.TryStage(screen, 1, screen, unified: true));
                w.AttachDeck(FlickerDeck.Create(0, new Random(7), 3, 3), pad, 1);
                w.Show();
                var stage = w.StageWindow!;
                stage.UpdateLayout();
                s.FlashOpacity = 60;
                w.Run(0.6, TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(30));

                void CheckStep(double expected)
                {
                    // CaptureRenderedFrame pumps the dispatcher. Only the fake clock should step the ramp.
                    w.StopFadeClock();
                    clock.Now += TimeSpan.TicksPerSecond / 10;
                    w.FadeFrame();
                    Assert.Equal(expected, w.DisplayedAlpha, 6);
                    using var frame = stage.CaptureRenderedFrame()!;
                    var centre = PixelAt(frame, pad + W / 2, pad + H / 2);
                    var band = PixelAt(frame, pad + 3, pad + H / 2);
                    Assert.NotEqual(centre, band);
                    Assert.InRange(Math.Abs((centre >> 24) - expected * 255), 0, 2);
                    Assert.InRange(Math.Abs((band >> 24) - expected * 255), 0, 2);
                }

                CheckStep(0.2);
                CheckStep(0.4);
                CheckStep(0.6);
                s.FlashOpacity = 40;
                CheckStep(0.4);
                w.Expire();
                CheckStep(0.2);
            }
            finally
            {
                w.Close();
                (SharedOverlayHost.Configure, s.FlashOpacity) = old;
            }
        }));

    [Fact]
    public Task With_words_behind_the_card_the_flip_turns_to_a_spiral_back_with_the_phrase_and_back_to_a_picture() => OnUi((s, clock) =>
    {
        var oldPool = s.SubliminalPool;
        s.SubliminalPool = new Dictionary<string, bool> { ["Good Girls Obey"] = true };
        try
        {
            Wearing("{\"behind\":\"fx.behind.whisper\",\"card\":\"fx.card.ink\"}", _ => true, () =>
            {
                Assert.True(DeckLookChoice.Whisper);
                var (w, _) = Card();
                var deck = w.Deck!;
                deck.BreakAt = 5;
                var first = w.Picture;
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
                Assert.True(w.DeckBackNext);
                Assert.Null(w.DeckPending);   // no picture fetched for a flip to the back
                Assert.Equal("Good Girls Obey", w.WhisperText);
                for (var i = 0; i < 40 && !w.DeckOnBack; i++) Tick(clock, 0.02);
                Assert.True(w.DeckOnBack);
                Assert.Same(first, w.Picture);   // the picture stays for the next flip
                for (var i = 0; i < 12; i++) Tick(clock, 0.05);   // the phrase is on its way in
                using (var frame = Still(w))
                {
                    Evidence(frame, "deck-back-whisper.png");
                    Assert.True(w.DeckLookFace!.DrewBack);
                    Assert.NotEqual(0xFFFF0000u, PixelAt(frame, (int)(w.Width / 2), (int)(w.Height / 2)));   // the back covers the face
                }
                Assert.False(w.CreditMark?.IsVisible == true);

                for (var i = 0; i < 40 && deck.Busy; i++) Tick(clock, 0.05);
                w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
                Assert.False(w.DeckBackNext);
                Assert.NotNull(w.DeckPending);   // from the back, the next flip fetches a picture
                for (var i = 0; i < 40 && w.DeckOnBack; i++) Tick(clock, 0.02);
                Assert.False(w.DeckOnBack);
                Assert.Equal("next.png", w.SourcePath);
            });
        }
        finally { s.SubliminalPool = oldPool; }
    });

    [Fact]
    public Task Taking_the_look_off_turns_a_card_on_its_back_to_its_picture() => OnUi((s, clock) =>
    {
        FlashOverlayWindow? w = null;
        Wearing("{\"behind\":\"fx.behind.whisper\"}", _ => true, () =>
        {
            (w, _) = Card();
            w.Deck!.BreakAt = 5;
            w.MouseDown(new Point(w.Width / 2, w.Height / 2), MouseButton.Left);
            for (var i = 0; i < 40 && !w.DeckOnBack; i++) Tick(clock, 0.02);
            Assert.True(w.DeckOnBack);
        });
        Assert.False(DeckLookChoice.Whisper);
        Tick(clock, 0.02);
        Assert.False(w!.DeckOnBack);
    });
}
