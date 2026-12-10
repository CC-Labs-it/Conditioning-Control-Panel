using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Owner, 2026-12-08, Windows desk run: with the tube attached the shell's rail (Home and the
/// rest) took no clicks, and the speech bubble was seen behind the tube.</summary>
public sealed partial class AvatarTubeWindowingTests
{
    /// <summary>The attached tube's window reaches over the shell's left edge (her clear right margin),
    /// and on Windows that window took every click there. The hit-test rule hands a click on the
    /// margin to the window underneath and keeps the clicks on her.</summary>
    [Fact]
    public System.Threading.Tasks.Task TheAttachedMarginOverTheRailPassesClicksThrough() => Run(detached: false, (main, tube) =>
    {
        tube.ApplyInputShape();
        Assert.NotNull(tube.InputRects);

        // A point on the shell's rail, 20 px in from its left edge, in the tube window's px.
        var rail = new PixelPoint(main.Position.X + 20 - tube.Position.X, main.Position.Y + (int)(main.ClientSize.Height / 2) - tube.Position.Y);
        Assert.InRange(rail.X, 0, (int)Math.Round(tube.Width) - 1);    // the tube's window does cover the rail: the cause
        Assert.InRange(rail.Y, 0, (int)Math.Round(tube.Height) - 1);
        Assert.True(Win32Overlay.PassesThrough(tube.InputRects, rail.X, rail.Y), $"rail point {rail} kept by the tube");

        var her = Center(tube, "ImgAvatar");
        Assert.False(Win32Overlay.PassesThrough(tube.InputRects, her.X, her.Y));   // her own clicks stay hers
        Assert.False(Win32Overlay.PassesThrough(null, rail.X, rail.Y));             // no shape yet: keep the click

        main.Position = new PixelPoint(0, 200);   // no room on the left: right dock, the left margin is over the shell
        Dispatcher.UIThread.RunJobs();
        tube.ApplyInputShape();
        var right = new PixelPoint(main.Position.X + (int)main.ClientSize.Width - 20 - tube.Position.X, main.Position.Y + (int)(main.ClientSize.Height / 2) - tube.Position.Y);
        if (right.X >= 0 && right.X < (int)Math.Round(tube.Width))
            Assert.True(Win32Overlay.PassesThrough(tube.InputRects, right.X, right.Y), $"shell point {right} kept by the tube");
    });

    private static IntPtr Pack(int x, int y) => new((long)(((uint)(ushort)(short)y << 16) | (ushort)(short)x));

    /// <summary>Desk run on 3dffdb5fb0: the tube answered HTNOWHERE (0) on the margin, not HTTRANSPARENT.
    /// Avalonia combines a window's hooks into one multicast delegate whose LAST return value wins, and a
    /// second tube hook returned 0 for every message. The tube now has exactly one hook; this drives it.</summary>
    [Fact]
    public async System.Threading.Tasks.Task TheTubeHasOneNativeHookAndItAnswersTransparentOnTheMargin()
    {
        // The hook is Win32's window procedure: the tube adds none on Linux, where the X11 input shape does this job.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows only: the tube has no native window hook on Linux");
        var hooks = new List<(global::Avalonia.Controls.TopLevel Window, global::Avalonia.Controls.Win32Properties.CustomWndProcHookCallback Hook)>();
        var (savedAdd, savedOrigin) = (Win32Overlay.AddWndProcHook, Win32Overlay.WindowOrigin);
        Win32Overlay.AddWndProcHook = (w, h) => { lock (hooks) hooks.Add((w, h)); };
        try
        {
            await Run(detached: false, (main, tube) =>
            {
                var hook = Assert.Single(hooks.Where(h => ReferenceEquals(h.Window, tube))).Hook;
                Win32Overlay.WindowOrigin = _ => tube.Position;
                tube.ApplyInputShape();

                bool handled = false;
                var rail = new PixelPoint(main.Position.X + 20, main.Position.Y + (int)(main.ClientSize.Height / 2));
                Assert.Equal(Win32Overlay.HtTransparent, hook(new IntPtr(1), 0x84, IntPtr.Zero, Pack(rail.X, rail.Y), ref handled));
                Assert.True(handled);

                handled = false;
                var her = Center(tube, "ImgAvatar");
                Assert.Equal(IntPtr.Zero, hook(new IntPtr(1), 0x84, IntPtr.Zero, Pack(tube.Position.X + her.X, tube.Position.Y + her.Y), ref handled));
                Assert.False(handled);   // her own point: Avalonia's normal hit test answers

                // The same hook carries the bubble after a z-order move of the tube.
                var restacks = 0;
                tube.RestackBubbleForTests = (_, _) => restacks++;
                tube.GigglePriority("I'm right here, sweetie. Just say the word.", playSound: false, aiGenerated: false);
                Dispatcher.UIThread.RunJobs();
                restacks = 0;   // the show itself slotted it once
                var pos = System.Runtime.InteropServices.Marshal.AllocHGlobal(64);
                try
                {
                    System.Runtime.InteropServices.Marshal.Copy(new byte[64], 0, pos, 64);
                    int flagsAt = 2 * IntPtr.Size + 16;   // WINDOWPOS: hwnd, hwndInsertAfter, x, y, cx, cy, flags
                    System.Runtime.InteropServices.Marshal.WriteInt32(pos, flagsAt, 0x213);
                    hook(new IntPtr(1), 0x47, IntPtr.Zero, pos, ref handled);
                    Assert.Equal(1, restacks);
                    System.Runtime.InteropServices.Marshal.WriteInt32(pos, flagsAt, 0x15);   // a plain move keeps its place
                    hook(new IntPtr(1), 0x47, IntPtr.Zero, pos, ref handled);
                    Assert.Equal(1, restacks);
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(pos); }
            });
        }
        finally { Win32Overlay.AddWndProcHook = savedAdd; Win32Overlay.WindowOrigin = savedOrigin; }
    }

    [Fact]
    public void TheHitTestPointIsTwoSignedHalves()
    {
        Assert.Equal((-5, 300), Win32Overlay.ScreenPointOf(Pack(-5, 300)));      // a monitor left of the primary
        Assert.Equal((1200, -40), Win32Overlay.ScreenPointOf(Pack(1200, -40)));   // a monitor above it
        Assert.Equal((-1920, -1080), Win32Overlay.ScreenPointOf(Pack(-1920, -1080)));
    }

    /// <summary>Desk run 2026-12-08: Avalonia shows the bubble with flags 0x57 (NOSIZE | NOMOVE | NOZORDER |
    /// NOACTIVATE | SHOWWINDOW), so a show that only honoured a z-order change left it wherever it had
    /// been parked while hidden, under the tube and the shell. The show rule drops NOZORDER.</summary>
    [Fact]
    public void ABubbleShowLandsDirectlyAboveTheTube()
    {
        IntPtr bubble = new(7), overTube = new(9), kept = new(3);
        var (flags, after) = Win32Overlay.ShowAboveOwner(0x57, kept, bubble, overTube);
        Assert.Equal(0u, flags & 0x4);                   // the show now changes the z-order...
        Assert.Equal(overTube, after);                   // ...to just under the window over the tube, i.e. directly above it
        Assert.Equal(0x200u | 0x10u, flags & 0x210);     // alone and without activation
        Assert.Equal(0x40u, flags & 0x40);               // still a show

        (flags, after) = Win32Overlay.ShowAboveOwner(0x57, kept, bubble, bubble);   // already right above the tube
        Assert.Equal(0x4u, flags & 0x4); Assert.Equal(kept, after);

        (_, after) = Win32Overlay.ShowAboveOwner(0x43, kept, bubble, IntPtr.Zero);   // the tube is the top window
        Assert.Equal(IntPtr.Zero, after);                // HWND_TOP
    }

    [Fact]
    public void OnlyARealRestackCountsAsAZOrderMove()
    {
        Assert.True(Win32Overlay.ZOrderMoved(0x47, 0x213));    // NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER: the tube slotted above main
        Assert.True(Win32Overlay.ZOrderMoved(0x47, 0x0));      // an activation brings it to the top
        Assert.False(Win32Overlay.ZOrderMoved(0x47, 0x15));    // NOSIZE | NOZORDER | NOACTIVATE: a move beside main only
        Assert.False(Win32Overlay.ZOrderMoved(0x46, 0x213));   // WM_WINDOWPOSCHANGING is not the move itself
    }

    /// <summary>Whatever slots the tube above main (main activating, a game host sinking it) slots the
    /// bubble back above the tube right after, and only while the bubble is up.</summary>
    [Fact]
    public System.Threading.Tasks.Task TheBubbleFollowsTheTubeWheneverTheTubeIsRestacked() => Run(detached: false, (main, tube) =>
    {
        var calls = new List<string>();
        tube.RestackAboveForTests = (t, owner) => { Assert.Same(tube, t); Assert.Same(main, owner); calls.Add("tube"); };
        tube.SinkToMainForTests = (t, owner) => calls.Add("sink");
        tube.RestackBubbleForTests = (bubble, t) => { Assert.Same(tube.BubbleWindow, bubble); Assert.Same(tube, t); calls.Add("bubble"); };

        tube.GigglePriority("I'm right here, sweetie. Just say the word.", playSound: false, aiGenerated: false);
        Dispatcher.UIThread.RunJobs();
        Assert.True(tube.BubbleWindow!.IsVisible);
        Assert.Contains("bubble", calls);   // every show slots it above the tube: a hidden bubble's old place is stale

        calls.Clear();
        tube.OnParentActivated(null, EventArgs.Empty);
        Assert.Equal(new[] { "tube", "bubble" }, calls);

        calls.Clear();
        tube.SinkToMainZOrder();
        Assert.Equal(new[] { "sink", "bubble" }, calls);

        calls.Clear();
        tube.BubbleWindow.Hide();
        tube.OnParentActivated(null, EventArgs.Empty);
        Assert.Equal(new[] { "tube" }, calls);   // no bubble up, nothing to carry
    });
    /// <summary>Desk run app8 (2026-12-08): the "Classic | 3D" pill widened the plate and pushed the dressing room's
    /// hanger past the dock seam, over the shell's left edge. The dock cut (#1847) treated everything past the seam
    /// as her clear margin, so a click or hover on the painted coin went to the shell (its padlock card, then a tab).
    /// The plate is opaque: the coin's whole disc and both pill segments answer as the tube's, past the seam too.</summary>
    [Fact]
    public System.Threading.Tasks.Task ThePlatesHangerAndPillTakeTheirOwnClicksPastTheDockSeam() => Run(detached: false, (main, tube) =>
    {
        global::Avalonia.Controls.ControlExtensions.FindControl<global::Avalonia.Controls.Border>(tube, "BtnAvatarGeneration")!.IsVisible = true;
        global::Avalonia.Controls.ControlExtensions.FindControl<global::Avalonia.Controls.Border>(tube, "BtnDressingRoom")!.IsVisible = true;
        Dispatcher.UIThread.RunJobs();
        tube.ApplyInputShape();
        var rects = tube.InputRects;
        Assert.NotNull(rects);

        var seam = Assert.IsType<PixelRect>(tube.InputRect);   // the attached dock cut
        var hanger = Box(tube, "BtnDressingRoom");
        Assert.True(hanger.Right > seam.Right, $"hanger {hanger} sits inside the seam {seam}: the test no longer covers the overlap");

        foreach (var name in new[] { "BtnDressingRoom", "BtnAvatarGeneration", "PillSegV1", "PillSegV2" })
        {
            var b = Box(tube, name);
            foreach (var (x, y) in new[] { (b.X + b.Width / 2, b.Y + b.Height / 2), (b.X + 1, b.Y + 1), (b.Right - 2, b.Y + 1),
                                           (b.X + 1, b.Bottom - 2), (b.Right - 2, b.Bottom - 2), (b.Right - 2, b.Y + b.Height / 2) })
                Assert.False(Win32Overlay.PassesThrough(rects, x, y), $"{name} point ({x}, {y}) of {b} passes to the shell");
        }

        // The cut still holds for her clear margin: a point past the seam below the plate goes to the shell.
        var plate = Box(tube, "TitleBox");
        int below = Math.Min(plate.Bottom + 40, (int)Math.Round(tube.Height) - 2);
        if (below > plate.Bottom && seam.Right + 5 < (int)Math.Round(tube.Width))
            Assert.True(Win32Overlay.PassesThrough(rects, seam.Right + 5, below), "the clear margin past the seam is kept by the tube");
    });

    /// <summary>A control's laid-out box in the tube window's px.</summary>
    private static PixelRect Box(AvatarTubeWindow tube, string name)
    {
        var c = global::Avalonia.Controls.ControlExtensions.FindControl<global::Avalonia.Controls.Control>(tube, name)!;
        var a = c.TranslatePoint(new Point(0, 0), tube)!.Value;
        var b = c.TranslatePoint(new Point(c.Bounds.Width, c.Bounds.Height), tube)!.Value;
        return new PixelRect((int)Math.Ceiling(a.X), (int)Math.Ceiling(a.Y), (int)Math.Floor(b.X - a.X), (int)Math.Floor(b.Y - a.Y));
    }

    /// <summary>Owner desk run 2026-12-09 (carried from 2568ebb7da without the 3D avatar work): with a web sheet
    /// open, the strip of the sheet under her clear margin took no clicks. The hook's pass-through reaches this
    /// app's own windows only, and the sheet is a web view (another process). Attached, the margin is cut out of
    /// the WINDOW (a region): the dock side and the title plate stay, the margin past the seam is not the tube's.</summary>
    [Fact]
    public System.Threading.Tasks.Task TheAttachedTubesMarginOverTheShellIsCutOutOfTheWindow() => Run(detached: false, (main, tube) =>
    {
        Dispatcher.UIThread.RunJobs();
        var sent = new List<PixelRect[]?>();
        tube.DockRegionWriter = sent.Add;
        tube.ApplyInputShape();

        var region = tube.DockRegion;
        Assert.NotNull(region);
        Assert.Same(region, sent[^1]);
        var seam = Assert.IsType<PixelRect>(tube.InputRect);
        Assert.True(TubeInputShape.Hits(region, seam.X + seam.Width / 2, seam.Y + seam.Height / 2), "the dock side left the window");
        var plate = Center(tube, "TitleBox");
        Assert.True(TubeInputShape.Hits(region, plate.X, plate.Y), "the title plate left the window");
        int width = (int)Math.Round(tube.Width), height = (int)Math.Round(tube.Height);
        Assert.True(seam.Right + 5 < width, "no margin past the seam: the test covers nothing");
        var title = global::Avalonia.Controls.ControlExtensions.FindControl<global::Avalonia.Controls.Control>(tube, "TitleBox")!;
        var top = title.TranslatePoint(new Point(0, 0), tube)!.Value.Y;
        var bottom = top + title.Bounds.Height;
        foreach (var y in new[] { 2, height / 2, height - 3 })
            if (y < top || y >= bottom)
                Assert.False(TubeInputShape.Hits(region, seam.Right + 5, y), $"margin point ({seam.Right + 5}, {y}) is still the tube's window");

        int count = sent.Count;
        tube.ApplyInputShape();   // unchanged: not sent again
        Assert.Equal(count, sent.Count);
    });

    [Fact]
    public System.Threading.Tasks.Task ADetachedTubeKeepsItsWholeWindow() => Run(detached: true, (main, tube) =>
    {
        var sent = new List<PixelRect[]?>();
        tube.DockRegionWriter = sent.Add;
        tube.ApplyInputShape();
        Assert.Null(tube.DockRegion);
        Assert.Null(sent[^1]);
    });

    /// <summary>Owner desk run 2026-12-09 (carried from 3777baa2f1): started while another program had the
    /// focus, main opened behind that program and the attached tube stood alone on top of it. On Windows the
    /// tube is not an owned window, so when its own z-order moves (a show lands it on top) it slots itself
    /// directly above main again; the half-second tick already restacks it (PeriodicRestackEnabled).</summary>
    [Fact]
    public System.Threading.Tasks.Task AnAttachedTubePutsItselfBackDirectlyAboveMain() => Run(detached: false, (main, tube) =>
    {
        Dispatcher.UIThread.RunJobs();
        var calls = new List<string>();
        tube.RestackAboveForTests = (t, owner) => { Assert.Same(tube, t); Assert.Same(main, owner); calls.Add("tube"); };
        tube.SinkToMainForTests = (t, owner) => calls.Add("sink");

        tube.OnTubeZOrderMoved();
        tube.OnTubeZOrderMoved();            // a burst of moves is one check
        Assert.Empty(calls);                 // never from inside the window message
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "tube" }, calls);

        calls.Clear();
        main.WindowState = global::Avalonia.Controls.WindowState.Minimized;
        tube.KeepAboveMain();
        Assert.Empty(calls);                 // nothing to sit above
    });

    [Fact]
    public System.Threading.Tasks.Task ADetachedTubeNeverSlotsItselfAboveMain() => Run(detached: true, (main, tube) =>
    {
        Dispatcher.UIThread.RunJobs();
        var calls = new List<string>();
        tube.RestackAboveForTests = (t, owner) => calls.Add("tube");
        tube.SinkToMainForTests = (t, owner) => calls.Add("sink");
        tube.OnTubeZOrderMoved();
        Dispatcher.UIThread.RunJobs();
        tube.KeepAboveMain();
        Assert.Empty(calls);
    });
}
