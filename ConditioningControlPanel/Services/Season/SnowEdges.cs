using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ConditioningControlPanel.Services.Season
{
    /// <summary>
    /// The edge registry for settled snow (winter brief lane 1). Most edges are found on their own: buttons, and
    /// anything whose class or name ends in Card, Tile, Pill or Chip (feature cards, launcher tiles, title bar chips).
    /// A page can steer it without code:
    /// <c>season:SnowEdges.Ledge="True"</c> puts snow on an element the finder skips, <c>"False"</c> keeps snow off an
    /// element AND everything inside it. Nothing here draws; <see cref="WinterLayer"/> walks the window with
    /// <see cref="Find"/> about once a second.
    /// </summary>
    public static class SnowEdges
    {
        public static readonly DependencyProperty LedgeProperty = DependencyProperty.RegisterAttached(
            "Ledge", typeof(bool?), typeof(SnowEdges), new PropertyMetadata(null));

        public static void SetLedge(DependencyObject d, bool? value) => d.SetValue(LedgeProperty, value);
        public static bool? GetLedge(DependencyObject d) => (bool?)d.GetValue(LedgeProperty);

        /// <summary>Smallest element (local DIP) that carries snow.</summary>
        public const double MinWidth = 36, MinHeight = 18;
        /// <summary>A nested candidate must sit at least this far below its parent's top edge to get its own snow.</summary>
        private const double NestGap = 16;
        public const int MaxEdges = 160;

        internal readonly struct Found
        {
            public readonly FrameworkElement Element;
            public readonly Rect Bounds;
            public readonly Rect Clip;
            public Found(FrameworkElement e, Rect b, Rect c) { Element = e; Bounds = b; Clip = c; }
        }

        /// <summary>Does this element carry snow by itself (no attached flag)?</summary>
        internal static bool IsAutoEdge(FrameworkElement fe)
        {
            if (fe is ButtonBase) return fe is not CheckBox && fe is not RadioButton && fe is not ScrollBar && fe is not RepeatButton && fe is not Thumb;
            // a clickable rounded card built from a plain Border (launcher game tiles, LauncherWindow.Tiles.cs)
            if (fe is Border bd && ReferenceEquals(bd.Cursor, System.Windows.Input.Cursors.Hand)
                && bd.CornerRadius.TopLeft >= 6 && bd.ActualWidth >= 60 && bd.ActualHeight >= 40) return true;
            var type = fe.GetType().Name;
            if (EndsWithAny(type)) return fe is not Window;
            var name = fe.Name;
            return !string.IsNullOrEmpty(name) && EndsWithAny(name);
        }

        private static bool EndsWithAny(string s) =>
            s.EndsWith("Card", StringComparison.Ordinal) || s.EndsWith("Tile", StringComparison.Ordinal)
            || s.EndsWith("Pill", StringComparison.Ordinal) || s.EndsWith("Chip", StringComparison.Ordinal);

        /// <summary>
        /// Walk the visible tree under <paramref name="root"/> and collect snow edges in <paramref name="layer"/> coords,
        /// with the clip each one is seen through. Named anchors the layer wants (marquee, logo) are reported through
        /// <paramref name="named"/> when their name is in <paramref name="names"/>.
        /// </summary>
        internal static void Find(Visual root, Visual layer, List<Found> into, ISet<string> names, IDictionary<string, FrameworkElement> named)
        {
            into.Clear();
            var full = new Rect(-1e6, -1e6, 2e6, 2e6);
            Walk(root, layer, full, double.NegativeInfinity, into, names, named);
        }

        private static void Walk(DependencyObject node, Visual layer, Rect clip, double parentTop, List<Found> into,
                                 ISet<string> names, IDictionary<string, FrameworkElement> named)
        {
            if (into.Count >= MaxEdges) return;
            if (ReferenceEquals(node, layer)) return;
            if (node is UIElement ue && (!ue.IsVisible || ue.Opacity < 0.05)) return;

            if (node is FrameworkElement fe)
            {
                var flag = GetLedge(fe);
                if (flag == false) return;
                if (names.Count > 0 && !string.IsNullOrEmpty(fe.Name) && names.Contains(fe.Name) && !named.ContainsKey(fe.Name))
                    named[fe.Name] = fe;

                bool candidate = flag == true || IsAutoEdge(fe);
                if (candidate && fe.ActualWidth >= MinWidth && fe.ActualHeight >= MinHeight)
                {
                    var b = BoundsIn(fe, layer);
                    if (!b.IsEmpty && b.Width >= 20 && b.Top > parentTop + NestGap && b.Top >= clip.Top - 2 && b.Top <= clip.Bottom)
                    {
                        into.Add(new Found(fe, b, clip));
                        parentTop = b.Top;
                    }
                }

                if (fe is ScrollViewer || fe.ClipToBounds)
                {
                    var b = BoundsIn(fe, layer);
                    if (!b.IsEmpty)
                    {
                        clip = Rect.Intersect(clip, b);
                        if (clip.IsEmpty) return;
                    }
                }
            }

            if (node is not Visual) return;
            int n;
            try { n = VisualTreeHelper.GetChildrenCount(node); } catch { return; }
            for (int i = 0; i < n; i++)
                Walk(VisualTreeHelper.GetChild(node, i), layer, clip, parentTop, into, names, named);
        }

        /// <summary>The element's box in the layer's coordinates, or Empty when it shares no tree with it.</summary>
        internal static Rect BoundsIn(FrameworkElement fe, Visual layer)
        {
            try
            {
                if (!fe.IsVisible) return Rect.Empty;
                return fe.TransformToVisual(layer).TransformBounds(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
            }
            catch { return Rect.Empty; }
        }

        /// <summary>
        /// Is the top of this edge covered by something that is not the element itself (a sheet, a popup layer inside
        /// the window)? Disabled elements fall through hit testing to their parent, which counts as not covered.
        /// </summary>
        internal static bool IsCovered(UIElement root, FrameworkElement fe, Rect bounds)
        {
            try
            {
                var p = new Point(bounds.Left + bounds.Width / 2, bounds.Top + Math.Min(4, bounds.Height / 2));
                if (root.InputHitTest(p) is not DependencyObject hit) return false;
                if (ReferenceEquals(hit, fe)) return false;
                if (hit is Visual hv)
                {
                    if (fe.IsAncestorOf(hv)) return false;
                    if (hv.IsAncestorOf(fe)) return false;
                    return true;
                }
                return false;
            }
            catch { return false; }
        }
    }
}
