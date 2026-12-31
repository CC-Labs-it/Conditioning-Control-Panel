using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.AvatarTubeLayout;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Owner 2026-12-11 (desk747w, one 1680x1050 monitor, main at 124,0 1556 wide): the left-docked 3D tube sat at
/// x -157 and its name plate ran off the left screen edge. The dock kept only the art (chamber and her) on the monitor;
/// the plate is wider than the 3D chamber and is never mirrored. WPF measures the same two things only (Windowing.cs
/// 1086-1160) and its plate is wider than its drawn art too, so WPF would cut it as well; this head keeps the plate on
/// the monitor as the owner asked. The plate counts on the dock's OUTER side only, so the pipes still plug into main.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    private const string PlateProofDir = "C:/Projects/ccp-p9-proof/zpop";

    private static (int Left, int Right) PlateOnScreen(AvatarTubeWindow tube)
    {
        Assert.True(tube.TryMeasurePlateInsetsPx(out var pl, out var pr));
        int w = (int)Math.Round(tube.Width);
        return (tube.Position.X + pl, tube.Position.X + w - pr);
    }

    [Fact]
    public Task Tube3d_TheDockedPlateStaysInsideTheWorkArea() => Run3d(detached: false, async (main, tube, rig) =>
    {
        await Task.CompletedTask;
        var work = main.Screens.Primary!.WorkingArea;   // the headless monitor (main starts off it, at 2000,200)
        int w = (int)Math.Round(tube.Width), h = (int)Math.Round(tube.Height);
        Assert.True(tube.TryMeasureArtInsetsPx(out var artL, out var artR, out _));
        Assert.True(tube.TryMeasurePlateInsetsPx(out var plateL, out var plateR));
        Assert.True(plateL < artL - 3, $"precondition: the plate ({plateL}) reaches further left than the art ({artL})");

        // The owner's desk: main as far left as the ART alone allows on a left dock, and reaching the monitor's right
        // edge, so no right dock either.
        int mainX = work.X + w - Math.Max(0, artR - 3) - Math.Max(0, artL - 3);
        var old = TubeDockPlacement.Place(new Box(mainX, 200, work.Right - mainX, 700), w, h,
            Math.Max(0, artL - 3), Math.Max(0, artR - 3), 0, new Box(work.X, work.Y, work.Width, work.Height));
        Assert.Equal(DockSide.Left, old.Side);
        Assert.True(old.Left + plateL < work.X, "before: the art-only dock puts the plate's left end off the monitor");
        SavePlateProof(main, tube, work, new PixelPoint(old.Left, old.Top), new PixelRect(mainX, 200, work.Right - mainX, 700), "tube-plate-before-offscreen.png");

        main.Width = work.Right - mainX;
        main.Position = new PixelPoint(mainX, 200);
        Dispatcher.UIThread.RunJobs();
        tube.UpdatePosition();
        Dispatcher.UIThread.RunJobs();

        var (onL, onR) = PlateOnScreen(tube);
        Assert.InRange(onL, work.X, work.Right);
        Assert.InRange(onR, work.X, work.Right);
        Assert.True(tube.Position.X + artL - 3 >= work.X, "the art stays on the monitor too");
        // Make room (WPF's rule when no side fits): main moved right just enough, and she docks on its left edge,
        // pipes on main as before.
        Assert.True(main.Position.X > mainX, $"main at {main.Position.X} did not make room (was {mainX})");
        Assert.False(tube.IsTubeArtFlipped);
        Assert.Equal(main.Position.X - w + Math.Max(0, artR - 3), tube.Position.X);
        SavePlateProof(main, tube, work, tube.Position, new PixelRect(main.Position, PixelSize.FromSize(main.ClientSize, 1)), "tube-plate-after-on-screen.png");

        // No room can be made (main maximised): she floats with the plate on the monitor.
        main.WindowState = WindowState.Maximized;
        main.Position = new PixelPoint(work.X, work.Y);
        main.Width = work.Width;
        Dispatcher.UIThread.RunJobs();
        tube.UpdatePosition();
        Dispatcher.UIThread.RunJobs();
        (onL, onR) = PlateOnScreen(tube);
        Assert.InRange(onL, work.X, work.Right);
        Assert.InRange(onR, work.X, work.Right);
    });

    [Fact]
    public void ThePlateCountsOnTheOuterSideOnly()
    {
        var work = new Box(0, 0, 1680, 1050);
        // tube 504 wide; art 163..280 (insets 163/224); plate 143..293 (insets 143/211)
        var artOnly = TubeDockPlacement.Place(new Box(330, 0, 1300, 1000), 504, 660, 163, 224, 0, work);
        var withPlate = TubeDockPlacement.Place(new Box(330, 0, 1300, 1000), 504, 660, 163, 224, 0, work, null, 143, 211);
        Assert.Equal(artOnly, withPlate);   // room on the left for both: the pipes still meet main where they did
        Assert.Equal(330 - 504 + 224, withPlate.Left);

        // Main at 124 (the owner's desk): the art fits, the plate does not.
        Assert.Equal(DockSide.Left, TubeDockPlacement.Place(new Box(124, 0, 1556, 1000), 504, 660, 163, 224, 0, work).Side);
        var desk = TubeDockPlacement.Place(new Box(124, 0, 1556, 1000), 504, 660, 163, 224, 0, work, null, 143, 211);
        Assert.Equal(DockSide.Float, desk.Side);
        Assert.True(desk.Left + 143 >= 0 && desk.Left + 504 - 211 <= 1680);

        // Right dock: the unmirrored plate's right end must fit as well as the mirrored art. Mirrored left inset 170:
        // the art reaches 117 px past main, the plate 504 - 211 - 170 = 123 px.
        var right = TubeDockPlacement.Place(new Box(100, 0, 1400, 1000), 504, 660, 163, 224, 0, work, 170, 143, 211);
        Assert.Equal(DockSide.Right, right.Side);
        Assert.Equal(1500 + 123, right.Left + 504 - 211);
        var tight = new Box(100, 0, 1680 - 100 - 120, 1000);   // 120 px right of main: the art fits, the plate does not
        Assert.Equal(DockSide.Right, TubeDockPlacement.Place(tight, 504, 660, 163, 224, 0, work, 170).Side);
        var tightPlate = TubeDockPlacement.Place(tight, 504, 660, 163, 224, 0, work, 170, 143, 211);
        Assert.Equal(DockSide.Float, tightPlate.Side);
        Assert.True(tightPlate.Left + 143 >= 0 && tightPlate.Left + 504 - 211 <= 1680);

        // No plate given (WPF): every placement is what it was.
        Assert.Equal(TubeDockPlacement.Place(tight, 504, 660, 163, 224, 0, work, 170),
            TubeDockPlacement.Place(tight, 504, 660, 163, 224, 0, work, 170, null, null));
    }

    /// <summary>A still of the monitor's left part: the work area's edge in red, main as a grey block, the tube's own
    /// pixels where it sits.</summary>
    private static void SavePlateProof(Window main, AvatarTubeWindow tube, PixelRect work, PixelPoint at, PixelRect mainRect, string name)
    {
        if (!Directory.Exists("C:/Projects") || tube.Content is not Control root) return;
        Directory.CreateDirectory(PlateProofDir);
        int width = 900, height = Math.Max(1, (int)Math.Round(tube.Height) + 80);
        using var front = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(root.Bounds.Width), (int)Math.Ceiling(root.Bounds.Height)));
        front.Render(root);
        using var rtb = new RenderTargetBitmap(new PixelSize(width, height));
        using (var ctx = rtb.CreateDrawingContext())
        {
            // 200 px of the outside of the monitor on the left, so a plate cut by the edge shows.
            double ox = 200 - work.X, oy = 40 - at.Y;
            ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(20, 20, 24)), new Rect(0, 0, width, height));
            ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(6, 6, 8)), new Rect(0, 0, 200, height));
            ctx.FillRectangle(new SolidColorBrush(Color.FromRgb(70, 70, 80)), new Rect(mainRect.X + ox, mainRect.Y + oy, mainRect.Width, mainRect.Height));
            ctx.DrawImage(front, new Rect(at.X + ox, 40, front.PixelSize.Width, front.PixelSize.Height));
            ctx.FillRectangle(Brushes.Red, new Rect(199, 0, 2, height));
        }
        rtb.Save(Path.Combine(PlateProofDir, name));
    }
}
