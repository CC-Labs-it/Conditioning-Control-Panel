using System;
using System.Collections.Generic;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Super.Draw;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Ported from WPF Tests DeckLooksTests and DeckWhisperTests: the shop's Deck looks (slot <c>card</c>, the card frames,
/// and slot <c>behind</c>, the spiral back with a phrase). Rules and picture are Core's, shared by both heads; the free
/// rows draw nothing, so the stock card is today's.
/// </summary>
public class DeckLooksRulesTests
{
    private const int CardW = 240, CardH = 300, Cell = 320;
    private static readonly SKColor Bg = new(0x16, 0x12, 0x1E);

    [Fact]
    public void The_free_row_draws_no_frame() => Assert.False(DeckLooks.FrameShows(DeckLooks.BackOf(WornLooks.DefaultOf(WornLooks.Card))));

    [Theory]
    [InlineData("fx.card.plain", DeckBack.Plain)]
    [InlineData("fx.card.ink", DeckBack.Ink)]
    [InlineData("fx.card.check", DeckBack.Check)]
    [InlineData("fx.card.lace", DeckBack.Lace)]
    [InlineData("fx.card.year-one", DeckBack.YearOne)]
    [InlineData("fx.card.bogus", DeckBack.Plain)]
    [InlineData("fx.bubble.heart", DeckBack.Plain)]
    [InlineData(null, DeckBack.Plain)]
    public void A_worn_row_names_its_back(string? row, DeckBack back) => Assert.Equal(back, DeckLooks.BackOf(row));

    [Fact]
    public void A_frame_is_a_small_margin_that_scales_with_the_card()
    {
        Assert.False(DeckLooks.FrameShows(DeckBack.Plain));
        Assert.True(DeckLooks.FrameShows(DeckBack.Lace));
        Assert.Equal(0, DeckLooks.FrameBand(30, 200));
        Assert.Equal(DeckLooks.FrameMinPx, DeckLooks.FrameBand(60, 80));
        Assert.Equal(DeckLooks.FrameMaxPx, DeckLooks.FrameBand(2000, 2000));
        Assert.True(DeckLooks.FrameBand(480, 600) > DeckLooks.FrameBand(160, 200));
        foreach (var (w, h) in new[] { (60.0, 80.0), (160.0, 200.0), (480.0, 600.0), (1200.0, 900.0) })
            Assert.InRange(DeckLooks.FrameBand(w, h) / Math.Min(w, h), 0.02, 0.09);
        Assert.True(DeckLooks.FrameInnerRadius(0, 10) > 0);
        Assert.Equal(14, DeckLooks.FrameInnerRadius(24, 10));
    }

    [Fact]
    public void Plain_draws_no_frame_and_a_frame_leaves_the_picture_past_its_band()
    {
        using var draw = new DeckLookDraw();
        var r = new SKRect(40, 10, 40 + CardW, 10 + CardH);
        using var plain = Surface(out var pc);
        Face(pc, r);
        using var before = plain.Snapshot();
        Assert.Equal(0f, draw.DrawFrame(pc, r, 12, DeckBack.Plain, 255));
        using var after = plain.Snapshot();
        Assert.Equal(before.Encode().ToArray(), after.Encode().ToArray());

        foreach (var back in new[] { DeckBack.Ink, DeckBack.Check, DeckBack.Lace, DeckBack.YearOne })
        {
            using var s = Surface(out var c);
            Face(c, r);
            var want = Pixel(s, (int)r.MidX, (int)r.MidY);
            var edgeBefore = Pixel(s, (int)r.Left + 2, (int)r.MidY);
            float band = draw.DrawFrame(c, r, 12, back, 255);
            Assert.Equal((float)DeckLooks.FrameBand(CardW, CardH), band);
            Assert.Equal(want, Pixel(s, (int)r.MidX, (int)r.MidY));
            Assert.NotEqual(edgeBefore, Pixel(s, (int)r.Left + 2, (int)r.MidY));
            Assert.Equal(Bg, Pixel(s, (int)r.Left - 2, (int)r.MidY));
        }
    }

    [Fact]
    public void The_year_one_band_stands_still_with_motion_off_and_at_half_under_gentle()
    {
        Assert.Equal(0, DeckLooks.GiltSpeed(off: true, gentle: false, level: 1));
        Assert.Equal(0.5, DeckLooks.GiltSpeed(off: false, gentle: true, level: 1));
        Assert.Equal(1, DeckLooks.GiltSpeed(off: false, gentle: false, level: 1));
    }

    [Fact]
    public void Only_the_whisper_row_gives_the_card_a_spiral_back()
    {
        Assert.False(DeckWhisper.On(WornLooks.DefaultOf(WornLooks.Behind)));
        Assert.False(DeckWhisper.On(null));
        Assert.False(DeckWhisper.On("fx.card.ink"));
        Assert.True(DeckWhisper.On("fx.behind.whisper"));
    }

    [Fact]
    public void The_word_comes_from_the_player_s_own_ticked_words()
    {
        var rng = new Random(3);
        Assert.Null(DeckWhisper.Pick(null, null, rng));
        Assert.Null(DeckWhisper.Pick(new Dictionary<string, bool> { ["off"] = false, [" "] = true }, null, rng));
        var pool = new Dictionary<string, bool>
        {
            ["Sink"] = true, ["deeper"] = true, ["skipped"] = false, ["a word far too long to whisper"] = true,
        };
        for (int i = 0; i < 40; i++) Assert.Equal("deeper", DeckWhisper.Pick(pool, "sink", rng));
        Assert.Equal("sink", DeckWhisper.Pick(new Dictionary<string, bool> { ["Sink"] = true }, "sink", rng));
    }

    [Fact]
    public void A_back_takes_whole_phrases_in_the_player_s_own_case()
    {
        var rng = new Random(5);
        var pool = new Dictionary<string, bool> { ["Good  Girls Obey"] = true, ["x".PadRight(41, 'x')] = true };
        for (int i = 0; i < 10; i++)
            Assert.Equal("Good Girls Obey", DeckWhisper.Pick(pool, null, rng, DeckSpiralBack.MaxChars, lower: false));
    }

    private static void Face(SKCanvas c, SKRect r)
    {
        using var p = new SKPaint { IsAntialias = true };
        p.Shader = SKShader.CreateLinearGradient(new SKPoint(r.Left, r.Top), new SKPoint(r.Right, r.Bottom),
            new[] { SKColor.FromHsl(320, 55, 62), SKColor.FromHsl(0, 50, 38) }, SKShaderTileMode.Clamp);
        c.DrawRect(r, p);
    }

    private static SKSurface Surface(out SKCanvas c)
    {
        var s = SKSurface.Create(new SKImageInfo(Cell, Cell, SKColorType.Rgba8888, SKAlphaType.Premul));
        c = s.Canvas;
        c.Clear(Bg);
        return s;
    }

    private static SKColor Pixel(SKSurface s, int x, int y)
    {
        using var img = s.Snapshot();
        using var bmp = SKBitmap.FromImage(img);
        return bmp.GetPixel(x, y);
    }
}
