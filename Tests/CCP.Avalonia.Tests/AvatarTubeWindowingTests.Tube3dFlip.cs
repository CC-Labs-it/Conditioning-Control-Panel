using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using SkiaSharp;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Owner 2026-12-10 (preview 1210, "the tube doesnt auto turn like in the wpf"): docked on main's right, her 3D
/// tube turns round as WPF's drawn tube does (WPF Windowing.cs:1036-1058). Every 3D layer (back, steam, puff, glass)
/// mirrors about HER centre, her clip and the plate do not, the dock uses the mirrored inset of the 3D chamber, and the
/// input shape follows what is drawn. Docked left, floating or detached the layers read unmirrored; a user's detach from
/// a right dock keeps the mirror while the pipes reel in, so they leave from main's side, and drops it when the one-shot lands.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    private static readonly string[] Tube3dLayerNames = { "ImgTube3dBack", "ImgTube3dSteam", "ImgTube3dPuff", "ImgTube3dGlass" };
    private static readonly string[] HerLayerNames = { "ImgAvatarAnimated", "ImgAvatarAnimatedB", "ImgAvatar" };

    /// <summary>Stand-in stills with the pipes only: the attached still paints its rightmost column (where the pipes
    /// reach main on a left dock), so a mirror shows in the input shape. The cache is emptied by a teardown first.</summary>
    private static async Task UsePipeStills(AvatarTubeWindow tube, Tube3dRig rig)
    {
        rig.FilesPresent = false;
        await tube.RefreshRainPlayback();
        Dispatcher.UIThread.RunJobs();
        using (var bitmap = new SKBitmap(new SKImageInfo(4, 4, SKColorType.Rgba8888, SKAlphaType.Unpremul)))
        {
            for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++)
                bitmap.SetPixel(x, y, x == 3 ? new SKColor(90, 90, 90, 255) : SKColors.Transparent);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(Path.Combine(rig.Dir, "still_back_attached.png"), png.ToArray());
        }
        rig.FilesPresent = true;
        await tube.RefreshRainPlayback();
        await tube.Tube3dSettled;
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.Tube3dShowing);
    }

    /// <summary>A point of a 3D layer (fractions of its box) in window px, through the layer's transform: where it is drawn.</summary>
    private static PixelPoint Drawn(AvatarTubeWindow tube, double fx, double fy)
    {
        var img = Layer(tube, "ImgTube3dBack");
        var p = img.TranslatePoint(new Point(img.Bounds.Width * fx, img.Bounds.Height * fy), tube)!.Value;
        double s = tube.RenderScaling > 0 ? tube.RenderScaling : 1;
        return new PixelPoint((int)(p.X * s), (int)(p.Y * s));
    }

    private static double HerCentreX(AvatarTubeWindow tube)
    {
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        return avatar.TranslatePoint(new Point(avatar.Bounds.Width / 2, 0), tube)!.Value.X * (tube.RenderScaling > 0 ? tube.RenderScaling : 1);
    }

    /// <summary>Her clip, her still, her border and the plate never mirror (their bob and squash transforms come and go).</summary>
    private static void AssertHerUnmirrored(AvatarTubeWindow tube)
    {
        foreach (var n in HerLayerNames) Assert.False(Layer(tube, n).RenderTransform?.Value.M11 < 0, n + " mirrored");
        foreach (var n in new[] { "AvatarBorder", "TitleBox" }) Assert.False(tube.FindControl<Border>(n)!.RenderTransform?.Value.M11 < 0, n + " mirrored");
    }

    private static void AssertLayersPlain(AvatarTubeWindow tube)
    {
        foreach (var n in Tube3dLayerNames) Assert.False(Layer(tube, n).RenderTransform is ScaleTransform { ScaleX: < 0 }, n + " mirrored");
        Assert.False(tube.IsTube3dArtFlipped);
    }

    private static void AssertLayersMirroredAboutHer(AvatarTubeWindow tube)
    {
        var avatar = tube.FindControl<Border>("AvatarBorder")!;
        var grid = (Visual)Layer(tube, "ImgTube3dBack").Parent!;
        double herX = avatar.TranslatePoint(new Point(avatar.Bounds.Width / 2, 0), grid)!.Value.X;
        foreach (var n in Tube3dLayerNames)
        {
            var img = Layer(tube, n);
            var flip = Assert.IsType<ScaleTransform>(img.RenderTransform);
            Assert.Equal(-1, flip.ScaleX);
            Assert.Equal(1, flip.ScaleY);
            Assert.Equal(RelativeUnit.Absolute, img.RenderTransformOrigin.Unit);
            Assert.Equal(herX - img.Bounds.X, img.RenderTransformOrigin.Point.X, 6);   // her centre, not the crop's
        }
        Assert.True(tube.IsTube3dArtFlipped);
    }

    [Fact]
    public Task Tube3d_ARightDockMirrorsEveryLayerAboutHerCentreAndLeavesHerAlone() => Run3d(detached: false, async (main, tube, rig) =>
    {
        await UsePipeStills(tube, rig);

        // Docked left: as drawn, the pipes on her right toward main.
        Assert.False(tube.IsTubeArtFlipped);
        AssertLayersPlain(tube);
        tube.ApplyInputShape();
        var pipe = Drawn(tube, 0.875, 0.99);
        Assert.True(pipe.X > HerCentreX(tube), $"left dock: pipes at {pipe.X} are not on main's side of her ({HerCentreX(tube)})");
        Assert.False(Win32Overlay_PassesThrough(tube, pipe), $"left dock: drawn pipes {pipe} pass through");
        Assert.True(Win32Overlay_PassesThrough(tube, Drawn(tube, 0.125, 0.99)), "left dock: the empty side takes clicks");

        // The 3D chamber's own insets dock her (not the drawing's stock 239/353).
        Assert.True(tube.TryMeasureArtInsetsPx(out var left, out var right, out var axis));
        Assert.Equal(main.Position.X - (int)Math.Round(tube.Width) + Math.Max(0, right - 3), tube.Position.X);

        // Docked right: every 3D layer mirrors about her centre; she, her plate and the frame's own state follow WPF.
        main.Position = new PixelPoint(0, 200);
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.IsTubeArtFlipped);
        AssertLayersMirroredAboutHer(tube);
        AssertHerUnmirrored(tube);

        // The dock uses the mirrored left inset, measured unflipped as WPF does (Windowing.cs:876-889).
        Assert.True(tube.TryMeasureArtInsetsPx(out var fl, out var fr, out var fa));
        Assert.Equal((left, right), (fl, fr));
        Assert.Equal(axis, fa, 6);
        int mirrored = Math.Max(0, (int)Math.Round(2 * axis - ((int)Math.Round(tube.Width) - right)) - 3);
        Assert.Equal(main.Position.X + (int)Math.Round(main.ClientSize.Width) - mirrored, tube.Position.X);
        Assert.Equal(mirrored, tube.InputRect!.Value.X);

        // The pipes now point at main (her left), and the input shape is where they are drawn.
        tube.ApplyInputShape();
        pipe = Drawn(tube, 0.875, 0.99);
        Assert.True(pipe.X < HerCentreX(tube), $"right dock: pipes at {pipe.X} still point away from main (her centre {HerCentreX(tube)})");
        Assert.False(Win32Overlay_PassesThrough(tube, pipe), $"right dock: drawn pipes {pipe} pass through");
        Assert.True(Win32Overlay_PassesThrough(tube, Drawn(tube, 0.125, 0.99)), "right dock: the empty side takes clicks");

        // The loops play on in the mirror: players write Source, never the transform.
        rig.Step(tube, 100); rig.Step(tube, 100);
        Assert.Equal(2, tube.Tube3dBackPlayer!.FrameIndex);
        AssertLayersMirroredAboutHer(tube);

        // Back to a left dock: plain again.
        main.Position = new PixelPoint(2000, 200);
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.IsTubeArtFlipped);
        AssertLayersPlain(tube);
    });

    [Fact]
    public Task Tube3d_DetachingFromARightDockReelsInMirroredAndLandsPlain() => Run3d(detached: false, async (main, tube, rig) =>
    {
        main.Position = new PixelPoint(0, 200);
        Dispatcher.UIThread.RunJobs();
        AssertLayersMirroredAboutHer(tube);

        ClickMenu(tube, "MenuItemDetach");
        Assert.True(tube.IsDetached);
        Assert.Equal("detach", tube.Tube3dOneShot);
        await tube.Tube3dSettled;
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.IsTubeArtFlipped);       // the free tube is unmirrored (WPF Windowing.cs:266)...
        Assert.True(tube.IsTube3dArtFlipped);      // ...but the pipes reel in from main's side first
        AssertLayersMirroredAboutHer(tube);
        AssertHerUnmirrored(tube);

        rig.Step(tube, 100); rig.Step(tube, 100); rig.Step(tube, 100);   // the one-shot lands
        Assert.Null(tube.Tube3dOneShot);
        AssertLayersPlain(tube);
        tube.ApplyInputShape();
        Assert.IsType<PixelRect[]>(tube.DockRegion);

        // Grow while free keeps her plain.
        ClickMenu(tube, "MenuItemGrow");
        Dispatcher.UIThread.RunJobs();
        AssertLayersPlain(tube);

        // Attaching again docks right and turns her tube round for the attach one-shot and the loop after it.
        ClickMenu(tube, "MenuItemAttach");
        Dispatcher.UIThread.RunJobs();
        await tube.Tube3dSettled;
        Dispatcher.UIThread.RunJobs();
        Assert.False(tube.IsDetached);
        Assert.True(tube.IsTubeArtFlipped);
        AssertLayersMirroredAboutHer(tube);
        rig.Step(tube, 100); rig.Step(tube, 100); rig.Step(tube, 100);
        Assert.Null(tube.Tube3dOneShot);
        AssertLayersMirroredAboutHer(tube);
    });

    [Fact]
    public Task Tube3d_ADetachWithNoOneShotDropsTheMirrorAtOnce() => Run3d(detached: false, async (main, tube, rig) =>
    {
        main.Position = new PixelPoint(0, 200);
        Dispatcher.UIThread.RunJobs();
        AssertLayersMirroredAboutHer(tube);
        rig.Motion = new AvatarTubeWindow.Tube3dMotionState(false, 1, false);   // Motion Off: no one-shot, a straight cut
        ClickMenu(tube, "MenuItemDetach");
        await tube.Tube3dSettled;
        Dispatcher.UIThread.RunJobs();
        Assert.Null(tube.Tube3dOneShot);
        AssertLayersPlain(tube);
    });

    private static bool Win32Overlay_PassesThrough(AvatarTubeWindow tube, PixelPoint p)
        => ConditioningControlPanel.Avalonia.Platform.Win32Overlay.PassesThrough(tube.InputRects!, p.X, p.Y);
}
