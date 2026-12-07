using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// Where the wash draws its picture (WPF ConditioningControlPanel/Chaos/WashTiles.cs:15-41): one tile
    /// per screen, each filling its own screen, so one picture is not stretched across the joint width of
    /// side by side monitors. One screen = one tile the size of the stage. Pure maths.
    /// </summary>
    internal static class WashTiles
    {
        /// <summary>The tiles in the window's DIPs (origin = the stage's top-left). Stage and screens are
        /// physical pixels; <paramref name="scale"/> is the window's render scaling. Screens outside the
        /// stage are dropped, a screen half outside is cut, mirrored screens count once. Never empty.</summary>
        internal static IReadOnlyList<Rect> For(PixelRect stage, IEnumerable<PixelRect> screens, double scale)
        {
            double s = scale > 0 && double.IsFinite(scale) ? scale : 1;
            var tiles = new List<Rect>();
            if (stage.Width > 0 && stage.Height > 0)
            {
                foreach (var screen in screens ?? Enumerable.Empty<PixelRect>())
                {
                    var cut = stage.Intersect(screen);
                    if (cut.Width <= 0 || cut.Height <= 0) continue;
                    var tile = new Rect((cut.X - stage.X) / s, (cut.Y - stage.Y) / s, cut.Width / s, cut.Height / s);
                    if (!tiles.Contains(tile)) tiles.Add(tile);
                }
            }
            if (tiles.Count == 0) tiles.Add(new Rect(0, 0, Math.Max(0, stage.Width) / s, Math.Max(0, stage.Height) / s));
            return tiles.OrderBy(t => t.X).ThenBy(t => t.Y).ToList();
        }
    }
}
