using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.SuperCore;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane h2 (look motion): the bought Two-tone on the Pink Filter's FLAT tint (WPF Core PinkTintLayer.cs:33-40, 119-163;
/// WearsLooks only on the filter's own layer, OverlayService.cs:252). The tint's strength stays the filter's (the mix
/// paints at the painted alpha), its colour one is the filter's own, the second colour moves through it on the shared
/// mix clock (still at motion Off, half at Reduced), Steam on keeps it flat, nothing worn is today's flat tint, and the
/// other users of the tint window (bubble veil, Pink Rush) never wear it. Set CCP_TEST_EVIDENCE_DIR for the stills.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class PinkTintTwoToneTests
{
    private const int W = 320, H = 180;

    private static Task OnUi(Action<Func<double>, Action<double>, Action<bool>> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var (read, clock, ownSecond) = (WornFog.Read, WornFog.Clock, WornFog.OwnSecond);
        var (level, steam) = (PinkTintTwoTone.Level, PinkTintTwoTone.SteamCarriesMix);
        double now = 20_000;
        var mix = true;
        try
        {
            WornFog.Clock = () => now;
            WornFog.OwnSecond = () => null;
            WornFog.Read = slot => slot == WornLooks.Mix ? (mix ? FogLooks.Twotone : null) : slot == WornLooks.Fog2 ? FogLooks.Mint : WornLooks.DefaultOf(slot);
            WornFog.Retarget();
            now += 60;   // past the cross-fade
            PinkTintTwoTone.Level = () => MotionLevel.Full;
            PinkTintTwoTone.SteamCarriesMix = () => false;
            body(() => now, dt => now += dt, on => { mix = on; WornFog.Retarget(); });
        }
        finally
        {
            // Retarget to the real worn rows on the test clock, then hand the real clock back: retargeted on the real
            // clock the fade eased out over the next tests, and a tint built then (PinkComfortLimitAvaloniaTests) wore it.
            (WornFog.Read, WornFog.OwnSecond) = (read, ownSecond);
            WornFog.Retarget();
            WornFog.Clock = clock;
            WornFog.Retarget();
            (PinkTintTwoTone.Level, PinkTintTwoTone.SteamCarriesMix) = (level, steam);
        }
        return Task.CompletedTask;
    });

    private static TintOverlayWindow Tint(bool wears)
    {
        var w = new TintOverlayWindow { WearsLooks = wears };
        (w.Width, w.Height) = (W, H);
        w.SetTint(255, 105, 180, 0.6);
        w.Show();
        w.UpdateLayout();
        return w;
    }

    private static WriteableBitmap Still(TintOverlayWindow w, string? name)
    {
        w.TwoTone?.Sync();
        w.TwoTone?.InvalidateVisual();
        w.InvalidateVisual();
        var frame = w.CaptureRenderedFrame()!;
        if (name != null && Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            frame.Save(Path.Combine(dir, name));
        }
        return frame;
    }

    /// <summary>The shares of pixels that read as the filter's pink and as the mint second colour, and the alpha range.</summary>
    private static (double Pink, double Mint, int MinA, int MaxA) Read(WriteableBitmap frame)
    {
        using var fb = frame.Lock();
        int pink = 0, mint = 0, n = 0, minA = 255, maxA = 0;
        var rgba = fb.Format == global::Avalonia.Platform.PixelFormat.Rgba8888;
        for (var y = 3; y < fb.Size.Height; y += 6)
            for (var x = 3; x < fb.Size.Width; x += 6)
            {
                var px = (uint)System.Runtime.InteropServices.Marshal.ReadInt32(fb.Address + y * fb.RowBytes + x * 4);
                int a = (int)(px >> 24), c0 = (int)(px & 0xFF), g = (int)((px >> 8) & 0xFF), c2 = (int)((px >> 16) & 0xFF);
                int r = rgba ? c0 : c2;
                n++;
                minA = Math.Min(minA, a); maxA = Math.Max(maxA, a);
                if (r > g + 30) pink++;
                else if (g > r + 20) mint++;
            }
        return (pink / (double)n, mint / (double)n, minA, maxA);
    }

    [Fact]
    public Task The_filter_tint_wears_two_tone_at_its_own_strength_and_moves_with_the_mix_clock() => OnUi((now, advance, wear) =>
    {
        var w = Tint(wears: true);
        try
        {
            Assert.NotNull(w.TwoTone);
            var t0 = Read(Still(w, "pink-two-tone-1-start.png"));
            Assert.True(w.TwoTone!.Showing);
            Assert.Null(((Border)w.Content!).Background);   // the flat fill steps aside
            Assert.True(t0.Pink > 0.05, $"the filter's own colour shows ({t0.Pink:P0})");
            Assert.True(t0.Mint > 0.05, $"the second colour shows ({t0.Mint:P0})");
            Assert.InRange(t0.MinA, 150, 156);   // 0.6 x 255: the tint's strength, exactly the filter's
            Assert.InRange(t0.MaxA, 150, 156);
            Assert.Equal((byte)255, w.TwoTone.Worn.Main.R);
            Assert.Equal((byte)105, w.TwoTone.Worn.Main.G);
            var mixT0 = w.TwoTone.MixT;

            advance(0.05);
            Still(w, null);
            Assert.Equal(mixT0 + 0.05, w.TwoTone.MixT, 6);   // full motion: real time
            for (var i = 0; i < 120; i++) { advance(0.05); Still(w, null); }   // six seconds on
            Still(w, "pink-two-tone-2-middle.png").Dispose();
            for (var i = 0; i < 120; i++) { advance(0.05); Still(w, null); }
            Still(w, "pink-two-tone-3-end.png").Dispose();

            PinkTintTwoTone.Level = () => MotionLevel.Reduced;
            var before = w.TwoTone.MixT;
            advance(0.05); Still(w, null);
            Assert.Equal(before + 0.025, w.TwoTone.MixT, 6);   // Reduced (and Gentle, through the level): half
            PinkTintTwoTone.Level = () => MotionLevel.Off;
            before = w.TwoTone.MixT;
            advance(0.05); Still(w, null);
            Assert.Equal(before, w.TwoTone.MixT, 9);   // Off: a still frame

            // a slider move repaints at once, the mix at the new strength
            w.SetTint(255, 105, 180, 0.3);
            var dim = Read(Still(w, null));
            Assert.InRange(dim.MaxA, 74, 79);

            // Steam on wears the two-tone itself: the tint stays one flat colour
            PinkTintTwoTone.SteamCarriesMix = () => true;
            Still(w, null).Dispose();
            Assert.False(w.TwoTone.Showing);
            Assert.NotNull(((Border)w.Content!).Background);
        }
        finally { w.Close(); }
    });

    [Fact]
    public Task Taking_two_tone_off_cross_fades_back_to_the_flat_tint() => OnUi((now, advance, wear) =>
    {
        var w = Tint(wears: true);
        try
        {
            Still(w, null).Dispose();
            Assert.True(w.TwoTone!.Showing);
            wear(false);
            Assert.True(WornFog.Easing);
            Still(w, "pink-two-tone-off-1-start.png").Dispose();
            Assert.True(w.TwoTone.Showing);   // still fading out: two-tone draws until the second colour is home
            advance(FogLooks.EaseSeconds(false, 0) / 2);
            Still(w, "pink-two-tone-off-2-middle.png").Dispose();
            Assert.True(w.TwoTone.Showing);
            advance(FogLooks.EaseSeconds(false, 0));
            var end = Read(Still(w, "pink-two-tone-off-3-end.png"));
            Assert.False(w.TwoTone.Showing);
            Assert.IsType<SolidColorBrush>(((Border)w.Content!).Background);
            Assert.Equal(0, end.Mint);
            Assert.True(end.Pink > 0.95);
        }
        finally { w.Close(); }
    });

    [Fact]
    public Task Other_tints_and_a_bare_account_stay_one_flat_colour() => OnUi((now, advance, wear) =>
    {
        var veil = Tint(wears: false);   // bubble veil, Pink Rush: not the filter
        try
        {
            Assert.Null(veil.TwoTone);
            var flat = Read(Still(veil, null));
            Assert.Equal(0, flat.Mint);
            Assert.True(flat.Pink > 0.95);
        }
        finally { veil.Close(); }
        wear(false);
        advance(60);
        var w = Tint(wears: true);
        try
        {
            var bare = Read(Still(w, null));
            Assert.False(w.TwoTone!.Showing);
            Assert.Equal(0, bare.Mint);
            Assert.InRange(bare.MinA, 150, 156);
        }
        finally { w.Close(); }
    });
}
