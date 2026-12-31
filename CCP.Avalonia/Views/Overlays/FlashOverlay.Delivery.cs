using System;
using Avalonia;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

// WPF FlashService.cs:787-859 + FlashDelivery.cs + FlashLayer.cs:435-446: a Flash Images bubble
// hands over the picture on its face, its centre and its face diameter (physical px); the lead
// flash is placed at the bubble and flies out of it to its own rect.
internal static partial class FlashOverlay
{
    internal sealed record Delivered(string Path, double X, double Y, double Diameter);

    /// <summary>WPF EffectPayload.cs:104-108: a bubble that showed a picture delivers that picture; else a plain burst.</summary>
    internal static Delivered? DeliveryOf(ConditioningControlPanel.Services.Chaos.FlashPayload p) =>
        p.ImagePath != null && p.OriginPx is { } o ? new Delivered(p.ImagePath, o.X, o.Y, p.FaceDiameterPx) : null;

    /// <summary>WPF FlashDelivery.Duration.</summary>
    internal const double DeliverySeconds = 0.32;

    /// <summary>A "\0poster..." lead came from Scrolller: its cached poster has a hash name, not a
    /// Scrolller one, so the mark is the proof (as ChaosGifCascadeOverlay.OnSpawned reads it).</summary>
    internal static bool IsRemoteLead(Delivered? delivery) => delivery?.Path.StartsWith('\0') == true;

    /// <summary>The lead rect centred on the bubble and kept on its screen (WPF FlashService.cs:849-852).</summary>
    internal static PixelRect AtBubble(PixelRect rect, PixelRect screen, double x, double y) => new(
        (int)Math.Clamp(x - rect.Width / 2.0, screen.X, screen.X + Math.Max(0, screen.Width - rect.Width)),
        (int)Math.Clamp(y - rect.Height / 2.0, screen.Y, screen.Y + Math.Max(0, screen.Height - rect.Height)),
        rect.Width, rect.Height);

    /// <summary>WPF FlashDelivery.Sample: an ease-out cubic from the bubble's face circle to the target.</summary>
    internal static (double X, double Y, double W, double H, double Progress) DeliverySample(
        double ox, double oy, double diameter, double tx, double ty, double tw, double th, double seconds, MotionLevel motion)
    {
        // Geometry only: the window's own .18 s fade-in (FlashOverlay.Spawn, WPF FlashService.cs:3614-3618) is the reveal at every level.
        if (motion != MotionLevel.Full) return (tx, ty, tw, th, 1);
        var p = 1 - Math.Pow(1 - Math.Clamp(seconds / DeliverySeconds, 0, 1), 3);
        var d = Math.Max(1, diameter);
        double sx = ox - d / 2, sy = oy - d / 2;
        return (sx + (tx - sx) * p, sy + (ty - sy) * p, d + (tw - d) * p, d + (th - d) * p, p);
    }

    /// <summary>One entrance frame on the drift tick; the motion waits until the picture lands on its
    /// start rect (WPF FlashLayer.cs:479, :507, bdbf614d15).</summary>
    internal static void StepDelivery(FlashOverlayWindow w, FlashMotionState m)
    {
        var d = w.Delivery!;
        var (x, y, width, height, progress) = DeliverySample(d.X, d.Y, d.Diameter, m.X, m.Y, m.W, m.H,
            Clock.GetElapsedTime(w.SpawnedAt).TotalSeconds, global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level);
        var k = w.DesktopScaling > 0 ? w.DesktopScaling : 1;
        var pad = w.GlowPadPx;
        w.Width = width / k + 2 * pad / k;
        w.Height = height / k + 2 * pad / k;
        w.Position = new PixelPoint((int)Math.Round(x) - pad, (int)Math.Round(y) - pad);
        w.SetEntrance(progress);   // WPF FlashLayer.cs:641-664: the circle opens to the card, a worn Deck frame grows in with it
        if (progress < 1) return;
        w.Delivery = null;
        // WPF FlashLayer.cs:479, :1045: a landed still picture leaves the drift tick so the Whirlpool can pull it.
        if (m.Style != FlashMotionStyle.Still) return;
        Drifting.RemoveAll(e => e.Window == w);
        if (Drifting.Count == 0) { _driftTimer?.Stop(); _driftTimer = null; }
    }
}
