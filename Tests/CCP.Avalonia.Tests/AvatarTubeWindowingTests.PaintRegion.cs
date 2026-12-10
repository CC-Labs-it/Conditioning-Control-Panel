using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Desk run 1210d (2026-12-10, preview 5e325bf2ea): the tube's window region follows what is painted, attached
/// and detached, and the tube keeps the fit of the monitor she docks on through a launcher round trip.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    /// <summary>A clip frame of her: <paramref name="w"/> x <paramref name="h"/> px, opaque only in the middle fifth of
    /// its width (rows 10 % to 90 %), so the frame's sides and corners are empty.</summary>
    private static (WriteableBitmap Bitmap, byte[] Pixels) MiddleColumnFrame(int w = 100, int h = 200)
    {
        var px = new byte[w * h * 4];
        for (int y = h / 10; y < h * 9 / 10; y++)
            for (int x = w * 2 / 5; x < w * 3 / 5; x++)
            {
                int o = (y * w + x) * 4;
                px[o] = 180; px[o + 1] = 105; px[o + 2] = 255; px[o + 3] = 255;
            }
        var bitmap = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bitmap.Lock())
            for (int y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, fb.Address + y * fb.RowBytes, w * 4);
        return (bitmap, px);
    }

    /// <summary>Shows the frame on her animated layer (the still layers hidden), with its baked glow cells, as a clip does.</summary>
    private static Rect ShowClipFrame(AvatarTubeWindow tube)
    {
        foreach (var n in new[] { "ImgAvatar", "ImgAvatarB" }) tube.FindControl<Image>(n)!.IsVisible = false;
        var layer = tube.FindControl<AvatarGlowImage>("ImgAvatarAnimated")!;
        var (bitmap, px) = MiddleColumnFrame();
        layer.Source = bitmap;
        layer.IsVisible = true;
        layer.Opacity = 1;
        Dispatcher.UIThread.RunJobs();
        layer.ShowGlow(AvatarGlow.Bake(px, 100, 200, 400, AvatarGlow.LayoutScale(layer, 100, 200), AvatarGlow.AnimatedBlurRadius, AvatarGlow.AnimatedOpacity));
        Dispatcher.UIThread.RunJobs();
        var frame = layer.FrameRect();
        Assert.True(frame.Width > 40 && frame.Height > 80, $"her frame {frame} is too small to tell her sides from her body");
        var a = layer.TranslatePoint(frame.TopLeft, tube)!.Value;
        var b = layer.TranslatePoint(frame.BottomRight, tube)!.Value;
        double s = tube.RenderScaling > 0 ? tube.RenderScaling : 1;
        return new Rect(a.X * s, a.Y * s, (b.X - a.X) * s, (b.Y - a.Y) * s);
    }

    /// <summary>Desk run 1210d check 7: a real click on the DETACHED tube's empty top-right was taken by the tube (it came
    /// to the front, the program under it got nothing): the region's band around her was her whole frame plus 40 DIP, far
    /// wider than her art. Her part of the region is now her painted cells (her glow above the floor included) with a
    /// small margin for her motion: her body is in, the frame's empty sides and corners are out, every input rect is in.</summary>
    [Fact]
    public System.Threading.Tasks.Task ADetachedTubesRegionIsHerPaintedPixelsNotHerFrame() => Run(detached: true, (main, tube) =>
    {
        Dispatcher.UIThread.RunJobs();
        AssertFreeRegion(tube);   // the region's contract with her chamber and plate in place
        // Her part alone: her frame sits inside the chamber's glass, so the chamber, plate and motes go away for this.
        foreach (var n in new[] { "ImgTubeFrame", "TitleBox", "TubeMotes" }) tube.FindControl<Control>(n)!.IsVisible = false;
        var frame = ShowClipFrame(tube);
        tube.ApplyInputShape();
        var region = Assert.IsType<PixelRect[]>(tube.DockRegion);
        foreach (var r in tube.InputRects!)
            Assert.True(TubeInputShape.Hits(region, r.X + r.Width / 2, r.Y + r.Height / 2), $"input rect {r} left the window");

        var body = frame.Center;
        Assert.True(TubeInputShape.Hits(region, (int)body.X, (int)body.Y), $"her body {body} left the window");
        foreach (var (fx, fy) in new[] { (0.04, 0.04), (0.96, 0.04), (0.04, 0.96), (0.96, 0.96), (0.04, 0.5), (0.96, 0.5) })
        {
            int x = (int)(frame.X + frame.Width * fx), y = (int)(frame.Y + frame.Height * fy);
            Assert.False(TubeInputShape.Hits(region, x, y), $"the empty part ({fx}, {fy}) of her frame {frame} is still the tube's window");
        }
        // what her clip paints is never clipped: the painted column, its glow's reach and her motion margin are in
        double s = tube.RenderScaling > 0 ? tube.RenderScaling : 1;
        int edge = (int)(frame.X + frame.Width * 0.6 + (AvatarTubeWindow.AvatarPaintReachX - 1) * s);
        Assert.True(TubeInputShape.Hits(region, edge, (int)body.Y), $"her painted edge (x {edge}) with its margin was cut");
        int above = (int)(frame.Y + frame.Height * 0.1 - (AvatarTubeWindow.AvatarPaintReachY - 2) * s);
        Assert.True(TubeInputShape.Hits(region, (int)body.X, above), $"her bounce room above her head (y {above}) was cut");
    });

    /// <summary>Her clip's union grows as it plays: a frame that reaches past the frames seen so far recomputes the
    /// region at once (not a dispatcher turn later), because on Windows the region clips her drawing too.</summary>
    [Fact]
    public System.Threading.Tasks.Task AFrameThatGrowsHerClipRecomputesTheRegionAtOnce() => Run(detached: true, (main, tube) =>
    {
        Dispatcher.UIThread.RunJobs();
        var frame = ShowClipFrame(tube);
        tube.ApplyInputShape();
        var layer = tube.FindControl<AvatarGlowImage>("ImgAvatarAnimated")!;
        var sent = new System.Collections.Generic.List<PixelRect[]?>();
        tube.DockRegionWriter = sent.Add;
        // the next frame: the whole picture painted (an arm out to the side, as wide as the frame)
        var full = new byte[100 * 200 * 4];
        for (int i = 3; i < full.Length; i += 4) full[i] = 255;
        layer.ShowGlow(AvatarGlow.Bake(full, 100, 200, 400, AvatarGlow.LayoutScale(layer, 100, 200), AvatarGlow.AnimatedBlurRadius, AvatarGlow.AnimatedOpacity));
        if (!OperatingSystem.IsWindows()) Dispatcher.UIThread.RunJobs();   // X11 keeps the coalesced recompute
        var region = Assert.IsType<PixelRect[]>(tube.DockRegion);
        Assert.NotEmpty(sent);
        int x = (int)(frame.X + frame.Width * 0.9), y = (int)(frame.Y + frame.Height * 0.5);
        Assert.True(TubeInputShape.Hits(region, x, y), $"the wider frame's side ({x}, {y}) is not in the region yet");
    });

    /// <summary>Desk run 1210d check 1: the ATTACHED tube's window region was the whole dock-side band, so the clear area
    /// away from main (the far side and the top of the window, over whatever program sits beside the tube) answered
    /// HTTRANSPARENT, which no other program ever receives. Its region is now what paints on the dock side (the plate
    /// whole): her, her chamber and her plate are in, the far side and the top corners are out, on either dock.</summary>
    [Fact]
    public System.Threading.Tasks.Task TheAttachedTubesRegionIsWhatPaintsOnTheDockSide() => Run(detached: false, (main, tube) =>
    {
        void Check(string dock, bool farIsLeft)
        {
            Dispatcher.UIThread.RunJobs();
            tube.ApplyInputShape();
            var region = Assert.IsType<PixelRect[]>(tube.DockRegion);
            var her = Center(tube, "ImgAvatar");
            Assert.True(TubeInputShape.Hits(region, her.X, her.Y), $"{dock}: her centre {her} left the window");
            var plate = Center(tube, "TitleBox");
            Assert.True(TubeInputShape.Hits(region, plate.X, plate.Y), $"{dock}: the plate left the window");
            foreach (var r in tube.InputRects!)
                Assert.True(TubeInputShape.Hits(region, r.X + r.Width / 2, r.Y + r.Height / 2), $"{dock}: input rect {r} left the window");
            double s = tube.RenderScaling > 0 ? tube.RenderScaling : 1;
            int w = (int)Math.Ceiling(tube.ClientSize.Width * s), h = (int)Math.Ceiling(tube.ClientSize.Height * s);
            int far = farIsLeft ? 2 : w - 3;
            foreach (var y in new[] { 2, h / 4, h / 2 })
                Assert.False(TubeInputShape.Hits(region, far, y), $"{dock}: the far side's clear point ({far}, {y}) is still the tube's window");
            foreach (var x in new[] { 2, w - 3 })
                Assert.False(TubeInputShape.Hits(region, x, 2), $"{dock}: the top corner ({x}, 2) is still the tube's window");
        }
        Check("left dock", farIsLeft: true);
        main.Position = new PixelPoint(0, 200);   // no room on the left: she docks on main's right, mirrored
        Dispatcher.UIThread.RunJobs();
        tube.UpdatePosition();
        Check("right dock", farIsLeft: false);
    });

    [Fact]
    public void AnAttachedRegionWithNothingPaintedYetKeepsTheDockSide()
    {
        var window = new PixelRect(0, 0, 100, 200);
        var dock = new PixelRect(0, 0, 80, 200);
        var plate = new[] { new PixelRect(70, 150, 25, 20) };
        var none = Assert.IsType<PixelRect[]>(TubeInputShape.AttachedRegion(Array.Empty<PixelRect>(), window, dock, plate));
        Assert.True(TubeInputShape.Hits(none, 2, 2));                                  // not laid out: the dock side, never empty
        Assert.Null(TubeInputShape.AttachedRegion(Array.Empty<PixelRect>(), window, null, null));   // no dock cut either: the window
        var cut = Assert.IsType<PixelRect[]>(TubeInputShape.AttachedRegion(new[] { new PixelRect(60, 10, 40, 10) }, window, dock, plate));
        Assert.True(TubeInputShape.Hits(cut, 65, 15));
        Assert.False(TubeInputShape.Hits(cut, 85, 15));                                // painted past the seam: cut
        Assert.True(TubeInputShape.Hits(cut, 90, 160));                                // the plate stays whole past the seam
        Assert.False(TubeInputShape.Hits(cut, 2, 2));
    }

    /// <summary>WPF CalculateScaleFactor on desk run 1210d's two monitors: the 1x left monitor (work 1680x1002 px) fits
    /// 30 % of its width, 504 px; the 1.25x primary (work 2560x1380 px) fits 0.788, 768 px.</summary>
    [Fact]
    public void TheFitIsTheMonitorsOwn()
    {
        double left = AvatarTubeWindow.FitScaleFor(new PixelRect(-1680, 235, 1680, 1002), 1.0);
        Assert.Equal(504, (int)Math.Round(780 * left));
        Assert.Equal(659, (int)Math.Round(1020 * left));
        double primary = AvatarTubeWindow.FitScaleFor(new PixelRect(0, 0, 2560, 1380), 1.25);
        Assert.Equal(0.788, primary, 3);
        Assert.Equal(768, (int)Math.Round(780 * primary * 1.25));
    }

    /// <summary>Desk run 1210d: after a round trip through the launcher (the panel and the tube hidden, then shown) the
    /// tube came back 504x660 px instead of 614x804 px. Cause: main had opened on the 1.25x primary and was then moved to
    /// the 1x left monitor; the tube kept the primary's fit there (614 px) until its next show refitted it to the monitor
    /// it is on (504 px, WPF's size on that monitor). Now the attached tube is fitted to main's monitor whenever it docks,
    /// so it has that size before the launcher and keeps it after.</summary>
    [Fact]
    public System.Threading.Tasks.Task TheAttachedTubeKeepsMainsMonitorFitThroughALauncherRoundTrip() => Run(detached: false, (main, tube) =>
    {
        var primary = (Work: new PixelRect(0, 0, 2560, 1380), Scaling: 1.25);
        var left = (Work: new PixelRect(-1680, 235, 1680, 1002), Scaling: 1.0);
        var mainOn = primary;
        tube.TubeMonitorOf = w => ReferenceEquals(w, main) ? mainOn : left;
        tube.UpdatePosition();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AvatarTubeWindow.FitScaleFor(primary.Work, primary.Scaling), tube.FitScaleFactor, 6);

        mainOn = left;   // main moved to the left monitor: she docks there at its fit, at once
        tube.UpdatePosition();
        Dispatcher.UIThread.RunJobs();
        double fit = AvatarTubeWindow.FitScaleFor(left.Work, left.Scaling);
        Assert.Equal(fit, tube.FitScaleFactor, 6);
        Assert.Equal(780 * fit, tube.Width, 3);
        Assert.InRange(tube.Height, 1020 * fit - 1, 1020 * fit + 1);   // the window rounds its height to a whole DIP

        // the launcher: panel and tube hidden, then the panel and the tube shown again
        tube.Hide(); main.Hide();
        Dispatcher.UIThread.RunJobs();
        main.Show(); tube.Show();
        Dispatcher.UIThread.RunJobs();
        tube.UpdatePosition();
        Assert.Equal(fit, tube.FitScaleFactor, 6);
        Assert.Equal(780 * fit, tube.Width, 3);
        Assert.Equal(1.0, CoreSettings.Current.AvatarTubeScale);
    });

    /// <summary>A detached tube is fitted to the monitor it is on, not to main's (WPF measures the tube's own monitor), so
    /// a show does not resize it when main is on another monitor.</summary>
    [Fact]
    public System.Threading.Tasks.Task ADetachedTubeIsFittedToItsOwnMonitor() => Run(detached: true, (main, tube) =>
    {
        var primary = (Work: new PixelRect(0, 0, 2560, 1380), Scaling: 1.25);
        var left = (Work: new PixelRect(-1680, 235, 1680, 1002), Scaling: 1.0);
        tube.TubeMonitorOf = w => ReferenceEquals(w, main) ? primary : left;
        tube.Hide();
        Dispatcher.UIThread.RunJobs();
        tube.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AvatarTubeWindow.FitScaleFor(left.Work, left.Scaling), tube.FitScaleFactor, 6);
    });
}
