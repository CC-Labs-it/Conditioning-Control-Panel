using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.AvatarTubeLayout;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Parity lane M10: mirrored right-dock tube art, measured mod-art insets with stock
/// fallback, and mirrored X11 input-shape alignment (WPF Windowing.cs:873-894,1034-1160).</summary>
public sealed class AvatarTubeArtMirrorTests
{
    [Fact]
    public Task MeasuredInsetsFollowModArtAlphaBoundsAndFallbackToStock() => Run((main, tube) =>
    {
        var frame = tube.FindControl<Image>("ImgTubeFrame")!;
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        using var first = MakeArt(100, 50, minCol: 10, maxCol: 70);
        using var second = MakeArt(100, 50, minCol: 2, maxCol: 95);

        void AssertMeasured(int minCol, int maxCol)
        {
            double sc = Math.Min(frame.Bounds.Width / 100, frame.Bounds.Height / 50);
            double off = (frame.Bounds.Width - 100 * sc) / 2;
            var a = frame.TranslatePoint(new Point(off + minCol * sc, 0), tube)!.Value;
            var b = frame.TranslatePoint(new Point(off + (maxCol + 1) * sc, 0), tube)!.Value;
            var al = avatar.TranslatePoint(default, tube)!.Value;
            var ar = avatar.TranslatePoint(new Point(avatar.Bounds.Width, 0), tube)!.Value;
            Assert.True(tube.TryMeasureArtInsetsPx(out var left, out var right, out var axis));
            Assert.Equal(Math.Max(0, (int)Math.Floor(Math.Min(a.X, al.X))), left);
            Assert.Equal(Math.Max(0, (int)Math.Floor(tube.Width - Math.Max(b.X, ar.X))), right);
            Assert.Equal((al.X + ar.X) / 2, axis, 6);
            Assert.Equal(main.Position.X - (int)Math.Round(tube.Width) + Math.Max(0, right - 3), tube.Position.X);
        }

        frame.Source = first;
        Dispatcher.UIThread.RunJobs();
        AssertMeasured(10, 70);

        // Switching to wider mod art updates both measured insets and dock position.
        frame.Source = second;
        Dispatcher.UIThread.RunJobs();
        AssertMeasured(2, 95);

        // Caching: same bitmap hits the weak cache; fresh bitmap misses once then hits.
        Assert.True(TubeArtColumnBounds.TryMeasure(second, out var cMin, out var cMax, out var cacheHit));
        Assert.True(cacheHit);
        Assert.Equal(2, cMin);
        Assert.Equal(95, cMax);

        using var fresh = MakeArt(80, 40, minCol: 5, maxCol: 60);
        Assert.True(TubeArtColumnBounds.TryMeasure(fresh, out var fMin, out var fMax, out var firstHit));
        Assert.False(firstHit);
        Assert.Equal(5, fMin);
        Assert.Equal(60, fMax);
        Assert.True(TubeArtColumnBounds.TryMeasure(fresh, out _, out _, out var secondHit));
        Assert.True(secondHit);

        // Stock fallback on hidden frame, empty/haze-only art, null source, and disposed bitmap.
        double s = tube.Width / 780;
        int stockLeftDockX = main.Position.X - (int)Math.Round(tube.Width) + (int)Math.Round(353 * s - 3);

        frame.IsVisible = false;
        Assert.False(tube.TryMeasureArtInsetsPx(out _, out _, out _));
        tube.UpdatePosition();
        Assert.Equal(stockLeftDockX, tube.Position.X);
        frame.IsVisible = true;

        using var hazeOnly = MakeArt(100, 50, minCol: -1, maxCol: -1);
        frame.Source = hazeOnly;
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.TryMeasureArtInsetsPx(out _, out _, out _));
        Assert.Equal(stockLeftDockX, tube.Position.X);

        frame.Source = null;
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.TryMeasureArtInsetsPx(out _, out _, out _));
        Assert.Equal(stockLeftDockX, tube.Position.X);

        var disposed = MakeArt(60, 40, minCol: 10, maxCol: 40);
        disposed.Dispose();
        Assert.False(TubeArtColumnBounds.TryMeasure(disposed, out _, out _, out _));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(10)] // Sets 2+ shift AvatarBorder right; WPF Windowing.cs:1068 includes that transform.
    public Task RightDockMirrorsFrameAboutAvatarAndRestoresOnLeftFloatAndDetach(double avatarTranslation) => Run((main, tube) =>
    {
        var frame = tube.FindControl<Image>("ImgTubeFrame")!;
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        var sprite = tube.FindControl<Image>("ImgAvatar")!;
        var titleBox = tube.FindControl<Border>("TitleBox")!;
        var spriteTransform = sprite.RenderTransform;
        var titleTransform = titleBox.RenderTransform;

        avatar.RenderTransform = new TranslateTransform(avatarTranslation, 0);
        using var art = MakeArt(100, 50, minCol: 10, maxCol: 70);
        frame.Source = art;
        Dispatcher.UIThread.RunJobs();

        // Left dock: normal orientation.
        Assert.False(tube.IsTubeArtFlipped);
        Assert.Null(frame.RenderTransform);
        Assert.True(tube.TryMeasureArtInsetsPx(out var left, out var right, out var axis));

        // Right dock: frame mirrors about avatar's visual centre; sprite and chrome stay unflipped.
        main.Position = new PixelPoint(0, 200);
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.IsTubeArtFlipped);
        var flip = Assert.IsType<ScaleTransform>(frame.RenderTransform);
        Assert.Equal(-1, flip.ScaleX);
        Assert.Equal(1, flip.ScaleY);
        Assert.Equal(RelativeUnit.Absolute, frame.RenderTransformOrigin.Unit);
        Assert.Equal(avatar.Bounds.Center.X + avatarTranslation - frame.Bounds.X, frame.RenderTransformOrigin.Point.X, 6);
        Assert.Same(spriteTransform, sprite.RenderTransform);
        Assert.Same(titleTransform, titleBox.RenderTransform);

        int mirrored = Math.Max(0, (int)Math.Round(2 * axis - ((int)Math.Round(tube.Width) - right)) - 3);
        Assert.Equal(main.Position.X + (int)Math.Round(main.ClientSize.Width) - mirrored, tube.Position.X);
        Assert.Equal(mirrored, tube.InputRect!.Value.X);

        // Measuring while flipped still returns the UNflipped bounds.
        Assert.True(tube.TryMeasureArtInsetsPx(out var flippedLeft, out var flippedRight, out var flippedAxis));
        Assert.Equal(left, flippedLeft);
        Assert.Equal(right, flippedRight);
        Assert.Equal(axis, flippedAxis, 6);

        // Moving AvatarBorder while flipped still cancels the APPLIED flip origin on the first pass.
        avatar.RenderTransform = new TranslateTransform(avatarTranslation + 20, 0);
        Assert.True(tube.TryMeasureArtInsetsPx(out var movedLeft, out var movedRight, out _));
        Assert.Equal(left, movedLeft);
        Assert.Equal(right, movedRight);
        tube.UpdatePosition();
        var newCentre = avatar.TranslatePoint(new Point(avatar.Bounds.Width / 2, 0), tube)!.Value.X;
        int freshInset = Math.Max(0, (int)Math.Round(2 * newCentre - ((int)Math.Round(tube.Width) - right)) - 3);
        var freshX = main.Position.X + (int)Math.Round(main.ClientSize.Width) - freshInset;
        Assert.Equal(freshX, tube.Position.X);
        Assert.Equal(freshInset, tube.InputRect!.Value.X);

        // Float (maximized shell): restores normal orientation.
        main.WindowState = WindowState.Maximized;
        main.Width = 4000;
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.IsTubeArtFlipped);
        Assert.Null(frame.RenderTransform);

        // Restore right dock, then Detach restores normal orientation; Attach re-mirrors; left dock restores normal.
        main.WindowState = WindowState.Normal;
        main.Width = 1000;
        main.Position = new PixelPoint(0, 200);
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.IsTubeArtFlipped);

        tube.Detach();
        Assert.False(tube.IsTubeArtFlipped);
        Assert.Null(frame.RenderTransform);

        tube.Attach();
        Assert.True(tube.IsTubeArtFlipped);
        Assert.Equal(-1, Assert.IsType<ScaleTransform>(frame.RenderTransform).ScaleX);

        main.Position = new PixelPoint(2000, 200);
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.IsTubeArtFlipped);
        Assert.Null(frame.RenderTransform);
    });

    [Fact]
    public void InputShapeAddArtMirrorsMaskRunsHorizontallyWhenFlipXIsTrue()
    {
        var px = new byte[10 * 4 * 4];
        // Paint only columns [1, 3) on row 1 (near the left edge of the 10-wide art).
        for (int x = 1; x < 3; x++) px[(1 * 10 + x) * 4 + 3] = 255;
        var mask = TubeArtMask.FromPixels(px, 10, 4, 40);

        var normal = new List<PixelRect>();
        var mirrored = new List<PixelRect>();
        var dest = new Rect(100, 20, 100, 40); // 10x scale
        TubeInputShape.AddArt(normal, mask, dest, flipX: false);
        TubeInputShape.AddArt(mirrored, mask, dest, flipX: true);

        Assert.Equal(new PixelRect(110, 30, 20, 10), Assert.Single(normal));
        Assert.Equal(new PixelRect(170, 30, 20, 10), Assert.Single(mirrored));
    }

    [Fact]
    public Task MirroredRightDockInputShapeTracksReflectedModArtAndStaysOffShell() => Run((main, tube) =>
    {
        var frame = tube.FindControl<Image>("ImgTubeFrame")!;
        // Asymmetric square mod art: tall band on the LEFT side [5, 25] of 100x100, empty on right [26, 99].
        // When docked right and mirrored about AvatarBorder, this band lands on the RIGHT side of the tube,
        // well away from the left-hand avatar/shell seam.
        using var art = MakeBandArt(100, 100, minCol: 5, maxCol: 25, minRow: 5, maxRow: 25);
        frame.Source = art;
        Dispatcher.UIThread.RunJobs();

        // Dock right: main at x=0 forces right dock.
        main.Position = new PixelPoint(0, 200);
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.IsTubeArtFlipped);

        tube.InputShapeWriter = _ => { };
        tube.ApplyInputShape();
        var rects = tube.InputRects!;
        var clip = tube.InputRect!.Value;
        var shell = new PixelRect(main.Position, PixelSize.FromSize(main.ClientSize, 1));
        Assert.NotEmpty(rects);
        foreach (var r in rects)
        {
            Assert.Equal(r, clip.Intersect(r));
            Assert.False(r.Translate(new PixelVector(tube.Position.X, tube.Position.Y)).Intersects(shell), $"{r} overlaps shell");
        }

        // Project a pixel inside the painted band [5..25]x[5..25] through ImgTubeFrame's active flip transform.
        double sc = Math.Min(frame.Bounds.Width / 100, frame.Bounds.Height / 100);
        double offX = (frame.Bounds.Width - 100 * sc) / 2;
        double offY = (frame.Bounds.Height - 100 * sc) / 2;
        var renderedBandCenter = frame.TranslatePoint(new Point(offX + 15 * sc, offY + 15 * sc), tube)!.Value;
        // Also project where the UNFLIPPED band used to sit (symmetric counterpart in transparent space [75, 15]).
        var emptyMirrorCounterpart = frame.TranslatePoint(new Point(offX + 85 * sc, offY + 15 * sc), tube)!.Value;

        Assert.True(TubeInputShape.Hits(rects, (int)Math.Round(renderedBandCenter.X), (int)Math.Round(renderedBandCenter.Y)),
            $"Mirrored painted art at {renderedBandCenter} must take input");
        Assert.False(TubeInputShape.Hits(rects, (int)Math.Round(emptyMirrorCounterpart.X), (int)Math.Round(emptyMirrorCounterpart.Y)),
            $"Transparent counterpart at {emptyMirrorCounterpart} must remain click-through");
    });

    [Fact]
    public Task OpeningMakesRoomOnlyForFittedMeasuredArt() => Run((main, tube) =>
    {
        Assert.Equal(780 * TubeWindowMath.FitScale(1920, 1040), tube.Width, 6);
        Assert.True(tube.TryMeasureArtInsetsPx(out var left, out var right, out _));
        int painted = (int)Math.Round(tube.Width) - Math.Max(0, left - 3) - Math.Max(0, right - 3);
        var plan = MakeRoomPlacement.Plan(new Box(100, 100, 1800, 700), 800, painted, new Box(0, 0, 1920, 1040));
        Assert.NotNull(plan);
        Assert.Equal(Math.Round(plan.Value.W), main.Width);
        Assert.Equal((int)Math.Round(plan.Value.X), main.Position.X);
    }, cramped: true);

    [Fact]
    public Task UnchangedArtLayoutDoesNotRedock() => Run((_, tube) =>
    {
        var sentinel = tube.Position + new PixelVector(17, 0);
        tube.Position = sentinel;
        int layouts = 0;
        tube.LayoutUpdated += (_, _) => layouts++;
        tube.FindControl<TextBlock>("TxtSpeech")!.Text = "Layout regression";
        tube.InvalidateMeasure();
        tube.UpdateLayout();
        Assert.True(layouts > 0);
        Assert.Equal(sentinel, tube.Position);
    });

    private static Bitmap MakeArt(int width, int height, int minCol, int maxCol)
    {
        var bytes = new byte[width * height * 4];
        // Alpha <= 12 across row 0 must be ignored as haze (WPF Windowing.cs:1115).
        for (int x = 0; x < width; x++) bytes[x * 4 + 3] = 12;
        for (int x = minCol; x >= 0 && x <= maxCol && x < width; x++) bytes[(width + x) * 4 + 3] = 13;
        return CreateBitmap(bytes, width, height);
    }

    private static Bitmap MakeBandArt(int width, int height, int minCol, int maxCol, int minRow, int maxRow)
    {
        var bytes = new byte[width * height * 4];
        for (int y = minRow; y <= maxRow; y++)
            for (int x = minCol; x <= maxCol; x++)
            {
                int o = (y * width + x) * 4;
                bytes[o] = bytes[o + 1] = bytes[o + 2] = 200;
                bytes[o + 3] = 255;
            }
        return CreateBitmap(bytes, width, height);
    }

    private static Bitmap CreateBitmap(byte[] bgra, int width, int height)
    {
        var pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try { return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, pin.AddrOfPinnedObject(), new PixelSize(width, height), new Vector(96, 96), width * 4); }
        finally { pin.Free(); }
    }

    private static void SetFiniteScreen(Window window)
    {
        var impl = Activator.CreateInstance(typeof(AvaloniaHeadlessPlatformOptions).Assembly.GetType("HeadlessScreensStub")!, true)!;
        var screens = (Screens)Activator.CreateInstance(typeof(Screens), BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
            null, new[] { impl }, null)!;
        foreach (var (name, value) in new (string, object)[]
        {
            ("Bounds", new PixelRect(0, 0, 1920, 1080)),
            ("WorkingArea", new PixelRect(0, 0, 1920, 1040)),
            ("Scaling", 1.0),
            ("IsPrimary", true),
        })
            typeof(Screen).GetProperty(name)!.SetValue(screens.Primary!, value);
        typeof(TopLevel).GetField("_screens", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, screens);
    }

    private static Task Run(Action<Window, AvatarTubeWindow> body, bool cramped = false) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var settingsDir = Path.Combine(Path.GetTempPath(), "ccp-tube-mirror-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        var service = new SettingsService(Path.Combine(settingsDir, "settings.json"));
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.AvatarTubeDetached = false;
        CoreSettings.Current.AvatarTubeScale = 1.0;
        var main = new Window { Width = 1000, Height = 700, Position = new PixelPoint(2000, 200) };
        AvatarTubeWindow? tube = null;
        try
        {
            if (cramped) { SetFiniteScreen(main); main.Width = 1800; main.Position = new PixelPoint(100, 100); }
            main.Show();
            tube = new AvatarTubeWindow(main);
            if (cramped) SetFiniteScreen(tube);
            tube.Show();
            Dispatcher.UIThread.RunJobs();
            body(main, tube);
        }
        finally
        {
            tube?.Close();
            main.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
            try { Directory.Delete(settingsDir, recursive: true); } catch { }
        }
        return Task.CompletedTask;
    });
}
