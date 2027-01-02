using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.BubbleCore;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Prizes;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Row s22-baubles-skin (WPF Services/Compositor/BubbleLayer.Skins.Baubles.cs, BubbleLayer.Skins.cs,
/// Services/BubbleService.cs:1310, Services/Prizes/LookWardrobe.cs, Controls/LookRow.cs): the free Baubles pick on the
/// Bubbles page, the ornament drawn in place of the soap sprite, its pop burst, and panic clearing the bursts.</summary>
public sealed class BubbleBaublesSkinTests
{
    private const string Soap = "fx.bubble.soap";

    /// <summary>Swaps the wardrobe's settings, its store and the WornLooks/BubbleSkinChoice wiring for one test.</summary>
    private static void WithWardrobe(LookRowSlotsTests.FakeStore store, Action<AppSettings> body)
    {
        var s = new AppSettings();
        var old = (LookWardrobe.Settings, LookWardrobe.Save, LookWardrobe.Store, WornLooks.Source, BubbleSkinChoice.Worn);
        try
        {
            LookWardrobe.Settings = () => s;
            LookWardrobe.Save = () => { };
            LookWardrobe.Store = store;
            LookWardrobe.Wire();
            WornLooks.Wire();
            body(s);
        }
        finally { (LookWardrobe.Settings, LookWardrobe.Save, LookWardrobe.Store, WornLooks.Source, BubbleSkinChoice.Worn) = old; }
    }

    [Fact]
    public void BaublesIsWornOverSoapOnlyAndSoapTakesItOff()
    {
        var store = new LookRowSlotsTests.FakeStore();
        WithWardrobe(store, s =>
        {
            string? raised = null;
            Action<string> heard = slot => raised = slot;
            WornLooks.Changed += heard;
            try
            {
                Assert.Equal(BubbleSkinIds.Soap, BubbleSkinChoice.Current());
                Assert.True(LookWardrobe.Wear(WornLooks.Bubble, LookWardrobe.FreeBaubles));
                Assert.True(s.BubbleBaubles);
                Assert.Equal(WornLooks.Bubble, raised);
                Assert.Equal(BubbleSkinIds.Baubles, BubbleSkinChoice.Current());
                var row = LookWardrobe.Choices(WornLooks.Bubble);
                Assert.Equal(new[] { Soap, LookWardrobe.FreeBaubles }, row.Take(2).Select(c => c.Id));
                Assert.Equal(new[] { false, true }, row.Take(2).Select(c => c.Worn));
                Assert.All(row.Skip(2), c => Assert.False(c.Owned));   // the bought skins stay listed, locked

                store.Owned.Add("fx.bubble.heart");
                Assert.True(LookWardrobe.Wear(WornLooks.Bubble, "fx.bubble.heart"));   // a bought skin takes Baubles off
                Assert.False(s.BubbleBaubles);
                Assert.Equal("fx.bubble.heart", WornLooks.Get(WornLooks.Bubble));
                Assert.True(LookWardrobe.Wear(WornLooks.Bubble, LookWardrobe.FreeBaubles));
                Assert.Equal((WornLooks.Bubble, (string?)null), store.Equips[^1]);      // the bought skin came off, nothing named baubles goes up
                Assert.Equal(BubbleSkinIds.Baubles, BubbleSkinChoice.Current());

                Assert.True(LookWardrobe.Wear(WornLooks.Bubble, Soap));
                Assert.False(s.BubbleBaubles);
                Assert.Equal(BubbleSkinIds.Soap, BubbleSkinChoice.Current());
                Assert.False(LookWardrobe.Wear(WornLooks.Bubble, "fx.bubble.disco"));   // not owned
                Assert.False(LookWardrobe.Wear(WornLooks.Card, LookWardrobe.FreeBaubles));
            }
            finally { WornLooks.Changed -= heard; }
        });
    }

    [Fact]
    public void NewAmbientBubblesWearTheWornSkinAndSoapStaysPlain() => AvaloniaTestDispatcher.Run(() =>
    {
        var s = new AppSettings { BubbleTriggersEnabled = false };
        var old = BubbleSkinChoice.Worn;
        try
        {
            BubbleSkinChoice.Worn = () => BubbleSkinIds.Baubles;
            var b = BubbleOverlay.CreateAmbient(0, new PixelRect(0, 0, 1280, 720), 1, s, null, true, new Random(1));
            Assert.Equal(BubbleSkinIds.Baubles, b.Skin);
            BubbleSkinChoice.Worn = () => BubbleSkinIds.Heart;   // a bought skin is drawn on this head too now
            Assert.Equal(BubbleSkinIds.Heart, BubbleOverlay.CreateAmbient(0, new PixelRect(0, 0, 1280, 720), 1, s, null, true, new Random(1)).Skin);
            BubbleSkinChoice.Worn = () => BubbleSkinIds.Soap;
            Assert.Null(BubbleOverlay.CreateAmbient(0, new PixelRect(0, 0, 1280, 720), 1, s, null, true, new Random(1)).Skin);
        }
        finally { BubbleSkinChoice.Worn = old; }
    });

    [Fact]
    public void ThePopHandsOneBurstOverAndPanicClearsIt() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        try
        {
            BubbleOverlay.Field.Bubbles.Clear();
            var b = new AmbientBubble { X = 100, Y = 100, Size = 160, Screen = 0, Skin = BubbleSkinIds.Baubles, SkinSeed = 7 };
            BubbleOverlay.Field.Bubbles.Add(b);
            BubbleOverlay.StepSkins();
            Assert.Empty(BubbleOverlay.SkinBursts);   // alive: nothing to burst
            b.Popping = true;
            BubbleOverlay.StepSkins();
            BubbleOverlay.StepSkins();
            Assert.Single(BubbleOverlay.SkinBursts);   // once per pop
            Assert.True(b.SkinBodyHanded);   // the pre-burst draws the breaking glass now
            Assert.True(BubbleOverlay.HasSkinFx(0));

            PanicSurfaces.All.Single(p => p.Id == "bubble-host").Stop(null);
            Assert.Empty(BubbleOverlay.SkinBursts);
            Assert.False(BubbleOverlay.HasSkinFx(0));
        }
        finally { BubbleOverlay.Stop(); BubbleOverlay.ClearSkinFx(); }
    });

    private static int SeedOf(uint argb) => Enumerable.Range(0, 1000).First(i => BubbleSkins.BaubleColor(i) == argb);

    [Fact]
    public void ThePainterDrawsTheOrnamentItsCracksAndItsBurst()
    {
        int seed = SeedOf(0xFFE8344F);   // the red ornament
        using var surface = SKSurface.Create(new SKImageInfo(200, 200, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        var paint = new BubbleOverlay.SkinPainter();
        SKColor At(int x, int y) { using var img = surface.Snapshot(); using var bmp = SKBitmap.FromImage(img); return bmp.GetPixel(x, y); }

        c.Clear(SKColors.Transparent);
        paint.DrawInterior(c, BubbleSkinIds.Baubles, seed, 0, 0, 100, 100, 60, 1);
        var body = At(100, 100 + (int)(60 * (BubbleSkins.BaubleDrop + .5 * BubbleSkins.BaubleBall)));
        Assert.True(body.Alpha > 200 && body.Red > body.Green + 40, $"red ball body, got {body}");
        Assert.Equal(0, At(2, 2).Alpha);   // nothing outside the ornament

        c.Clear(SKColors.Transparent);
        paint.DrawDying(c, BubbleSkinIds.Baubles, seed, 0, 0, 1, false, 100, 100, 60);
        // The end of crack 0 (ball units .95 out), through the ball's drop and the sway about the loop, in pixels.
        double an = BubbleSkins.BaubleCrack(seed, 0), sway = BubbleSkins.BaubleSway(seed, 0, 0), pivot = BubbleSkins.BaublePivotY;
        double qx = Math.Cos(an) * .95 * BubbleSkins.BaubleBall, qy = Math.Sin(an) * .95 * BubbleSkins.BaubleBall + BubbleSkins.BaubleDrop - pivot;
        double gx = qx * Math.Cos(sway) - qy * Math.Sin(sway), gy = qx * Math.Sin(sway) + qy * Math.Cos(sway) + pivot;
        int px = (int)Math.Floor(100 + gx * 60), py = (int)Math.Floor(100 + gy * 60);
        var crack = Enumerable.Range(-1, 3).SelectMany(dx => Enumerable.Range(-1, 3).Select(dy => At(px + dx, py + dy))).MaxBy(p => p.Green);
        Assert.True(crack.Red > 200 && crack.Green > 150, $"a pale crack over the glass, got {crack}");

        var parts = new SkinParticle[BubbleSkins.BurstCapacity];
        int n = BubbleSkins.Burst(BubbleSkinIds.Baubles, seed, 60, 1, parts);
        c.Clear(SKColors.Transparent);
        paint.DrawBurst(c, new ReadOnlySpan<SkinParticle>(parts, 0, n), .1, 100, 100, 60, 1);
        using var snap = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(snap);
        Assert.Contains(bitmap.Pixels, p => p.Alpha > 0);
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().UseSkia().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    [Fact]
    public void TheFieldDrawsTheOrnamentInPlaceOfTheSpriteAtTheBubblesFade() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        var oldImage = BubbleOverlay.Image;
        var w = new BubbleOverlayWindow(0, new PixelRect(0, 0, 300, 300), 1);
        try
        {
            BubbleOverlay.Image = null;   // the fallback circle is bluish white: the ornament is red
            BubbleOverlay.Field.Bubbles.Clear();
            var b = new AmbientBubble { X = 50, Y = 50, Size = 200, Screen = 0, Skin = BubbleSkinIds.Baubles, SkinSeed = SeedOf(0xFFE8344F), SkinStartMs = Environment.TickCount64 };
            BubbleOverlay.Field.Bubbles.Add(b);
            (byte A, byte R, byte G, byte B) Pixel(int x, int y)
            {
                var layer = (Control)w.Content!;
                layer.Measure(new Size(300, 300)); layer.Arrange(new Rect(0, 0, 300, 300));
                using var image = new RenderTargetBitmap(new PixelSize(300, 300));
                image.Render(layer);
                var buf = Marshal.AllocHGlobal(4);
                try
                {
                    image.CopyBgraPixels(new PixelRect(x, y, 1, 1), buf, 4, 4);
                    var v = unchecked((uint)Marshal.ReadInt32(buf));   // BGRA premultiplied
                    return ((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            // The ball's lower half: glass radius 72, the ball 0.8 of it, dropped 0.14 below the middle.
            int y = 150 + (int)(72 * (BubbleSkins.BaubleDrop + .5 * BubbleSkins.BaubleBall));
            b.Angle = 0;
            var full = Pixel(150, y);
            Assert.True(full.A > 200 && full.R > full.B + 40, $"red ornament, not the soap fallback; got {full}");
            b.Fade = .5;
            var half = Pixel(150, y);
            Assert.InRange(half.A, 90, 160);   // the bubble's fade reaches the skin once, not twice
        }
        finally
        {
            BubbleOverlay.Image = oldImage;
            BubbleOverlay.Field.Bubbles.Clear();
            w.Close();
        }
    });

    [Fact]
    public void TheLookRowOffersSoapAndBaublesAndWearsOnClick() => AvaloniaTestDispatcher.Run(() =>
    {
        EnsureApp();
        WithWardrobe(new LookRowSlotsTests.FakeStore(), s =>
        {
            var row = new LookRow { Slot = WornLooks.Bubble };
            var host = new Window { Content = row, Width = 900 };
            try
            {
                host.Show();
                var chips = row.Children.OfType<TwoLinePanel>().Single().Children.OfType<Button>().ToList();
                Assert.Equal(new object?[] { LookChips.State.Worn, LookChips.State.Owned }, chips.Take(2).Select(c => c.Tag));   // Soap is worn
                chips[1].RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.True(s.BubbleBaubles);
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(new object?[] { LookChips.State.Owned, LookChips.State.Worn },
                    row.Children.OfType<TwoLinePanel>().Single().Children.OfType<Button>().Take(2).Select(c => c.Tag));
            }
            finally { host.Close(); }
        });
    });
}
