using System;
using System.Collections.Generic;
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

    [Fact]
    public void TheHitTestPointIsTwoSignedHalves()
    {
        static IntPtr Pack(int x, int y) => new((long)(((uint)(ushort)(short)y << 16) | (ushort)(short)x));
        Assert.Equal((-5, 300), Win32Overlay.ScreenPointOf(Pack(-5, 300)));      // a monitor left of the primary
        Assert.Equal((1200, -40), Win32Overlay.ScreenPointOf(Pack(1200, -40)));   // a monitor above it
        Assert.Equal((-1920, -1080), Win32Overlay.ScreenPointOf(Pack(-1920, -1080)));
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
}
