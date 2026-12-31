using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// A wheel notch over a list that ports a WPF ListBox with WPF's default item scrolling moves three ROWS, as WPF.
    ///
    /// <para>WPF: a ListBox's default style turns on <c>ScrollViewer.CanContentScroll</c> and its default panel is a
    /// VirtualizingStackPanel with <c>ScrollUnit</c> Item, so the ScrollViewer's offset counts items and
    /// <c>VirtualizingStackPanel.MouseWheelDown/Up</c> move it by <c>SystemParameters.WheelScrollLines</c> (3 by
    /// default) items a notch, the top row always aligned to the viewport's top (in a grouped list a group header is one
    /// of those rows). A list with <c>ScrollUnit</c> Pixel moves 3 x 16 = 48 DIP instead, which is the plain
    /// ScrollViewer step <see cref="WpfWheelStep"/> already gives every Avalonia list (Avalonia's VirtualizingStackPanel
    /// scrolls in pixels). Avalonia moves every list 50 DIP a notch, whatever its rows measure.</para>
    ///
    /// <para>How: a tunnel handler on the list (or on the ScrollViewer that hosts a grouped port) takes the notch before
    /// the presenter: it finds the row at the top of the viewport, counts three rows on (or back) and puts that row's
    /// top at the viewport's top, clamped to the scrollable range. A row past the realised ones is reached by the average
    /// row pitch. It marks the notch handled only when it moved the offset, so at either end the notch goes on to the
    /// presenter and Avalonia's scroll chaining as for every other scroller here (<see cref="WpfWheelStep"/>).</para>
    ///
    /// <para>Kept on purpose: the system "lines per notch" setting is read as WPF's default 3 (Avalonia exposes no such
    /// setting on Linux); a touchpad's fractional notch moves its share of three rows in pixels; at the very end
    /// Avalonia's pixel range lets the last row sit on the bottom edge where WPF's item range keeps the top row
    /// aligned.</para>
    /// </summary>
    internal static class WpfItemWheel
    {
        /// <summary>WPF SystemParameters.WheelScrollLines on a default Windows install.</summary>
        internal const int WheelScrollLines = 3;

        private static readonly ConditionalWeakTable<Control, Func<ScrollViewer?, IReadOnlyList<Row>>> Lists = new();

        /// <summary>One row of the list in the scroller's content coordinates.</summary>
        internal readonly record struct Row(int Index, double Top, double Height);

        /// <summary>A ListBox ported from a WPF ListBox with item scrolling (the default).</summary>
        internal static void ThreeRows(ListBox list) => Attach(list, sv => ListRows(list, sv));

        /// <summary>A grouped WPF ListBox ported as nested items controls in <paramref name="host"/>: the rows are
        /// <paramref name="rows"/> (group headers and items) in their order on screen.</summary>
        internal static void ThreeRows(ScrollViewer host, Func<IEnumerable<Control>> rows) =>
            Attach(host, sv => VisualRows(rows(), sv));

        private static void Attach(Control owner, Func<ScrollViewer?, IReadOnlyList<Row>> rows)
        {
            if (Lists.TryGetValue(owner, out _)) return;
            Lists.Add(owner, rows);
            owner.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        }

        private static void OnWheel(object? sender, PointerWheelEventArgs e)
        {
            try
            {
                if (sender is not Control owner || e.Handled || e.Delta.Y == 0 || e.KeyModifiers != KeyModifiers.None) return;
                if (!Lists.TryGetValue(owner, out var rowsOf)) return;
                var sv = owner as ScrollViewer ?? owner.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
                if (sv is null || sv.Extent.Height <= sv.Viewport.Height + 0.5) return;
                // A scroller inside a row (a text box) keeps its own notch, as WPF's inner ScrollViewer takes it first.
                if (e.Source is Visual src && src.GetSelfAndVisualAncestors().OfType<ScrollViewer>().FirstOrDefault() is { } nearest
                    && !ReferenceEquals(nearest, sv) && nearest.Extent.Height > nearest.Viewport.Height + 0.5) return;
                var max = sv.Extent.Height - sv.Viewport.Height;
                if (Target(rowsOf(sv), sv.Offset.Y, e.Delta.Y) is not double y) return;
                y = Math.Clamp(y, 0, max);
                if (Math.Abs(y - sv.Offset.Y) < 0.01) return;   // at its end: the presenter and its chaining take the notch
                sv.Offset = sv.Offset.WithY(y);
                e.Handled = true;
            }
            catch (Exception ex)
            {
                // Never let a wheel notch take a page down; the worst case is the plain 48 DIP step.
                Serilog.Log.Debug(ex, "WPF item wheel step failed");
            }
        }

        /// <summary>The offset after one wheel message of <paramref name="deltaY"/> notches: the top row (the first one
        /// whose bottom is below <paramref name="top"/>) moves three rows a whole notch and lands aligned; a fractional
        /// (touchpad) notch moves its share of three rows of the top row's height.</summary>
        internal static double? Target(IReadOnlyList<Row> rows, double top, double deltaY)
        {
            var shown = rows.Where(r => r.Height > 0.5).OrderBy(r => r.Index).ToList();
            if (shown.Count == 0) return null;
            int k = shown.FindIndex(r => r.Top + r.Height > top + 0.5);
            if (k < 0) k = shown.Count - 1;
            var cur = shown[k];
            if (Math.Abs(deltaY) < 1) return top - deltaY * WheelScrollLines * cur.Height;

            int n = (int)Math.Round(Math.Abs(deltaY)) * WheelScrollLines;
            bool aligned = Math.Abs(cur.Top - top) < 0.5;
            int target = deltaY < 0 ? cur.Index + n : (aligned ? cur.Index : cur.Index + 1) - n;
            if (target <= 0) return 0;
            foreach (var r in shown) if (r.Index == target) return r.Top;

            var first = shown[0];
            var last = shown[^1];
            double pitch = shown.Count > 1 ? (last.Top + last.Height - first.Top) / (last.Index - first.Index + 1) : cur.Height;
            return target > last.Index ? last.Top + (target - last.Index) * pitch : first.Top - (first.Index - target) * pitch;
        }

        private static IReadOnlyList<Row> ListRows(ListBox list, ScrollViewer? sv)
        {
            var rows = new List<Row>();
            if (sv?.Content is not Visual content) return rows;
            foreach (var c in list.GetRealizedContainers())
            {
                if (!c.IsVisible) continue;
                int i = list.IndexFromContainer(c);
                if (i < 0 || c.TranslatePoint(default, content) is not { } at) continue;
                rows.Add(new Row(i, at.Y - c.Margin.Top, c.Bounds.Height + c.Margin.Top + c.Margin.Bottom));
            }
            return rows;
        }

        private static IReadOnlyList<Row> VisualRows(IEnumerable<Control> controls, ScrollViewer? sv)
        {
            var rows = new List<Row>();
            if (sv?.Content is not Visual content) return rows;
            var placed = new List<(double Top, double Height)>();
            foreach (var c in controls)
            {
                if (!c.IsEffectivelyVisible || c.TranslatePoint(default, content) is not { } at) continue;
                // a row's layout slot starts at its top margin, as WPF's item offset counts the container's slot
                placed.Add((at.Y - c.Margin.Top, c.Bounds.Height + c.Margin.Top + c.Margin.Bottom));
            }
            placed.Sort((a, b) => a.Top.CompareTo(b.Top));
            for (int i = 0; i < placed.Count; i++) rows.Add(new Row(i, placed[i].Top, placed[i].Height));
            return rows;
        }
    }
}
