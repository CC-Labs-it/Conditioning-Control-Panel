using System;
using System.Collections.Generic;

namespace ConditioningControlPanel.AvatarTubeLayout
{
    /// <summary>
    /// The tube's size and detached placement, lifted from WPF's CalculateScaleFactor,
    /// ClampAvatarPosition and RestoreSavedPlacement (AvatarTubeWindow.Windowing.cs:632-677,
    /// 2566-2660) so every head shares them. Positions are physical px; saved values are DIPs.
    /// </summary>
    public static class TubeWindowMath
    {
        /// <summary>Art scale for a work area in DIPs: 85% of its height, 30% of its width, 0.4..1.</summary>
        public static double FitScale(double workW, double workH, double designW = 780, double designH = 1020)
            => Math.Max(0.4, Math.Min(1.0, Math.Min(workH * 0.85 / designH, workW * 0.3 / designW)));

        /// <summary>Keep at least half the detached tube on the work area; only the bottom edge bounds Top.</summary>
        public static (int X, int Y) ClampDetached(double left, double top, double w, double h, Box work)
        {
            double x = Math.Clamp(left, work.X - w / 2, Math.Max(work.X - w / 2, work.Right - w / 2));
            double y = Math.Min(top, work.Bottom - h / 2);
            return ((int)Math.Round(x), (int)Math.Round(y));
        }

        /// <summary>Use the centre of the fitted tube. Its transparent top and left margins can be
        /// outside every screen even when the companion is fully visible.</summary>
        public static (int X, int Y) RestoreDetached(double dipLeft, double dipTop, double w, double h,
            IReadOnlyList<(Box Bounds, double Scaling, Box Work)> screens, double fallbackScaling,
            double? userScale = null)
        {
            double fx = dipLeft * fallbackScaling, fy = dipTop * fallbackScaling;
            if (screens.Count == 0) return ((int)Math.Round(fx), (int)Math.Round(fy));
            double nearest = double.PositiveInfinity;
            var best = screens[0];
            foreach (var sc in screens)
            {
                var (width, height) = SizeOn(sc.Work, sc.Scaling);
                double x = dipLeft * sc.Scaling, y = dipTop * sc.Scaling;
                double cx = x + width / 2, cy = y + height / 2;
                // Different scales can put the centre on two screens. Prefer the one containing
                // both the origin and centre, keeping a clipped margin as a fallback.
                if (x >= sc.Bounds.X && y >= sc.Bounds.Y && cx < sc.Bounds.Right && cy < sc.Bounds.Bottom)
                {
                    best = sc;
                    break;
                }
                double dx = (cx - Math.Clamp(cx, sc.Bounds.X, sc.Bounds.Right)) / sc.Scaling;
                double dy = (cy - Math.Clamp(cy, sc.Bounds.Y, sc.Bounds.Bottom)) / sc.Scaling;
                double distance = dx * dx + dy * dy;
                if (distance >= nearest) continue;
                best = sc;
                nearest = distance;
            }
            var (bw, bh) = SizeOn(best.Work, best.Scaling);
            return ClampDetached(dipLeft * best.Scaling, Math.Max(dipTop * best.Scaling, best.Work.Y - bh / 2),
                bw, bh, best.Work);

            (double, double) SizeOn(Box work, double k)
            {
                if (userScale is not { } scale) return (w, h);
                var factor = FitScale(work.W / k, work.H / k) * scale * k;
                return (Math.Ceiling(780 * factor), Math.Ceiling(1020 * factor));
            }
        }
    }
}
