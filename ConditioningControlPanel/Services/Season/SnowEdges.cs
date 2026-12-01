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

        /// <summary>Smallest element (local DIP) that carries snow by itself: smaller decorations stay bare.</summary>
        public const double MinWidth = 40, MinHeight = 40;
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
            // layout containers and dividers never carry snow; their tiles do (owner 2026-12-01: "snow on an imaginary line")
            if (fe is Panel || fe is ItemsControl || fe is ScrollViewer || fe is Separator || fe is ScrollContentPresenter) return false;
            if (IsDecoration(fe.GetType().Name) || IsDecoration(fe.Name)) return false;
            if (fe is ButtonBase) return fe is not CheckBox && fe is not RadioButton && fe is not ScrollBar && fe is not RepeatButton && fe is not Thumb;
            // a clickable rounded card built from a plain Border (launcher game tiles, LauncherWindow.Tiles.cs)
            if (fe is Border bd && ReferenceEquals(bd.Cursor, System.Windows.Input.Cursors.Hand)
                && bd.CornerRadius.TopLeft >= 6 && bd.ActualWidth >= 60 && bd.ActualHeight >= 40) return true;
            var type = fe.GetType().Name;
            if (EndsWithAny(type)) return fe is not Window;
            var name = fe.Name;
            return !string.IsNullOrEmpty(name) && EndsWithAny(name);
        }

        /// <summary>Badges, stars and premium marks are decorations: no snow on them.</summary>
        internal static bool IsDecoration(string? s) =>
            !string.IsNullOrEmpty(s) && (s.Contains("Badge", StringComparison.OrdinalIgnoreCase) || s.Contains("Star", StringComparison.OrdinalIgnoreCase)
                                         || s.Contains("Premium", StringComparison.OrdinalIgnoreCase));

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
            Raw.Clear();
            var full = new Rect(-1e6, -1e6, 2e6, 2e6);
            Walk(root, layer, full, Raw, names, named);
            var keep = Leaves(Raw.ConvertAll(c => new Cand(c.Found.Bounds, c.Forced, c.Button)));
            foreach (int i in keep) { if (into.Count >= MaxEdges) break; into.Add(Raw[i].Found); }
        }

        private readonly struct RawCand
        {
            public readonly Found Found; public readonly bool Forced, Button;
            public RawCand(Found f, bool forced, bool button) { Found = f; Forced = forced; Button = button; }
        }
        private static readonly List<RawCand> Raw = new();

        /// <summary>A candidate for the leaf choice: its box in layer DIP, whether a page forced it, whether it is a button.</summary>
        internal readonly struct Cand
        {
            public readonly Rect B; public readonly bool Forced, Button;
            public Cand(Rect b, bool forced, bool button) { B = b; Forced = forced; Button = button; }
        }

        /// <summary>
        /// Leaves, not containers: a candidate that holds another candidate (80 % of the other's box inside its own)
        /// never gets snow, the inner one does; two boxes the same size keep the deeper one (later in the walk).
        /// Long thin strips that are not buttons (row backgrounds, inner bars) are skipped too. Returns kept indices
        /// in walk order.
        /// </summary>
        internal static List<int> Leaves(IReadOnlyList<Cand> c)
        {
            var keep = new List<int>();
            for (int a = 0; a < c.Count; a++)
            {
                var A = c[a].B;
                if (!c[a].Forced && !c[a].Button && A.Width > 500 && A.Width > A.Height * 3.5) continue;
                bool container = false;
                double aArea = A.Width * A.Height;
                for (int b = 0; b < c.Count && !container; b++)
                {
                    if (b == a) continue;
                    var B = c[b].B;
                    double bArea = B.Width * B.Height;
                    if (bArea <= 0) continue;
                    var I = Rect.Intersect(A, B);
                    if (I.IsEmpty || I.Width * I.Height < bArea * 0.8) continue;
                    if (bArea < aArea * 0.97 || b > a) container = true;
                }
                if (!container || c[a].Forced) keep.Add(a);
            }
            return keep;
        }

        private static void Walk(DependencyObject node, Visual layer, Rect clip, List<RawCand> into,
                                 ISet<string> names, IDictionary<string, FrameworkElement> named)
        {
            if (into.Count >= MaxEdges * 3) return;
            if (ReferenceEquals(node, layer)) return;
            if (node is UIElement ue && (!ue.IsVisible || ue.Opacity < 0.05)) return;

            if (node is FrameworkElement fe)
            {
                var flag = GetLedge(fe);
                if (flag == false) return;
                if (names.Count > 0 && !string.IsNullOrEmpty(fe.Name) && names.Contains(fe.Name) && !named.ContainsKey(fe.Name))
                    named[fe.Name] = fe;

                bool candidate = flag == true || IsAutoEdge(fe);
                if (candidate && (flag == true || (fe.ActualWidth >= MinWidth && fe.ActualHeight >= MinHeight)))
                {
                    var b = BoundsIn(fe, layer);
                    if (!b.IsEmpty && b.Width >= 20 && b.Top >= clip.Top - 2 && b.Top <= clip.Bottom)
                        into.Add(new RawCand(new Found(fe, b, clip), flag == true, fe is ButtonBase));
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
                Walk(VisualTreeHelper.GetChild(node, i), layer, clip, into, names, named);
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
