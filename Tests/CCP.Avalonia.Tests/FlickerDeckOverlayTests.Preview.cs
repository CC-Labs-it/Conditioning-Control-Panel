using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Models;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class FlickerDeckOverlayTests
{
    private sealed class Roll(int value) : Random
    {
        public override int Next(int maxValue) => value < maxValue ? value : 0;
        public override double NextDouble() => 0.75;
    }

    /// <summary>WPF FlashService.cs:2700 and :3136-3151: a Back Room preview flash is grabbed by a left press whatever the
    /// drag switch says; on release it pops with motion Off or on a 1-in-3 roll, otherwise it is flung off screen at
    /// 1100 px/s, even after a tap.</summary>
    [Fact]
    public Task A_back_room_preview_is_grabbed_then_flung_or_popped() => OnUi((s, _) =>
    {
        s.FlashDraggable = false;
        int pops = 0, taps = 0;
        FlashOverlayWindow Preview(int x)
        {
            var w = new FlashOverlayWindow(Solid(255, 0, 0), "first.png") { PreviewV2 = true };
            w.MakeClickable(() => pops++, () => taps++);
            var rect = new PixelRect(x, 300, W, H);
            (w.Width, w.Height, w.Position) = (W, H, rect.Position);
            FlashOverlay.Active.Add((w, rect));
            w.Closed += (_, _) => FlashOverlay.Active.RemoveAll(e => e.Window == w);
            w.Show();
            w.UpdateLayout();
            return w;
        }

        FlashOverlay.Rng = new Roll(1);   // not the 1-in-3 pop
        var a = Preview(400);
        a.MouseDown(new Point(W / 2.0, H / 2.0), MouseButton.Left);
        Assert.Equal((0, 0), (pops, taps));
        var m = FlashOverlay.Drifting.Single(x => x.Window == a).Motion;
        Assert.True(m.Drag?.Held, "the press took hold of the preview");
        a.MouseUp(new Point(W / 2.0, H / 2.0), MouseButton.Left);   // a tap, and still thrown
        Assert.Equal((0, 0), (pops, taps));
        Assert.True(m.Drag?.Flinging, "the preview is flung");
        Assert.Equal(1100, Math.Abs(m.Vx));
        Assert.Equal(125, m.Vy, 6);

        s.MotionLevel = MotionLevel.Off;
        UiMotionPreference.CacheStamp = long.MinValue;
        var b = Preview(900);
        b.MouseDown(new Point(W / 2.0, H / 2.0), MouseButton.Left);
        b.MouseUp(new Point(W / 2.0, H / 2.0), MouseButton.Left);
        Assert.Equal((1, 0), (pops, taps));
    });
}
