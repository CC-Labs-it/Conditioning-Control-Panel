using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>Edge registry for settled winter snow (WPF Services/Season/SnowEdges.cs).</summary>
public static class SnowEdges
{
    public static readonly AttachedProperty<bool?> LedgeProperty = AvaloniaProperty.RegisterAttached<Control, bool?>("Ledge", typeof(SnowEdges));
    public static void SetLedge(Control d, bool? value) => d.SetValue(LedgeProperty, value);
    public static bool? GetLedge(Control d) => d.GetValue(LedgeProperty);
    /// <summary>A backdrop the snow ground reads THROUGH (owner, 1210 preview: the lit rail door's snow sat on "an imaginary
    /// line above" the Home tile, the top of the row's faint active fill). <see cref="SnowSilhouette.Measure"/> leaves a plate
    /// out of the picture it reads, so the ground is the art in front of it; the plate still draws as before. WPF 7.4.5 reads
    /// the same fill as ground (WPF SnowSilhouette.Measure renders the whole button, NavActiveFill at alpha 0x33 included).</summary>
    public static readonly AttachedProperty<bool> PlateProperty = AvaloniaProperty.RegisterAttached<Control, bool>("Plate", typeof(SnowEdges));
    public static void SetPlate(Control d, bool value) => d.SetValue(PlateProperty, value);
    public static bool GetPlate(Control d) => d.GetValue(PlateProperty);
    /// <summary>The free height above an element whose top stands close under words (<see cref="ConditioningControlPanel.Services.Season.SnowLedge.Room"/>); 0 = no limit.</summary>
    public static readonly AttachedProperty<double> RoomProperty = AvaloniaProperty.RegisterAttached<Control, double>("Room", typeof(SnowEdges));
    public static void SetRoom(Control d, double value) => d.SetValue(RoomProperty, value);
    public static double GetRoom(Control d) => d.GetValue(RoomProperty);
    public const double MinWidth = 40, MinHeight = 40; public const int MaxEdges = 160;
    internal readonly record struct Found(Control Element, Rect Bounds, Rect Clip);
    internal readonly record struct Cand(Rect B, bool Forced, bool Button);
    private readonly record struct RawCand(Found Found, bool Forced, bool Button);
    private static readonly List<RawCand> Raw = new();
    internal static bool HasArea(Rect r) => r.Width > 0 && r.Height > 0;
    internal static bool HasOwnHand(Control c) => c.IsSet(InputElement.CursorProperty) && IsHand(c.Cursor);
    private static bool IsHand(Cursor? c) => c != null && string.Equals(c.ToString(), nameof(StandardCursorType.Hand), StringComparison.OrdinalIgnoreCase);
    internal static bool IsDecoration(string? s) => !string.IsNullOrEmpty(s) && (s.Contains("Badge", StringComparison.OrdinalIgnoreCase) || s.Contains("Star", StringComparison.OrdinalIgnoreCase) || s.Contains("Premium", StringComparison.OrdinalIgnoreCase));
    private static bool EndsWithAny(string s) => s.EndsWith("Card", StringComparison.Ordinal) || s.EndsWith("Tile", StringComparison.Ordinal) || s.EndsWith("Pill", StringComparison.Ordinal) || s.EndsWith("Chip", StringComparison.Ordinal) || s.EndsWith("Banner", StringComparison.Ordinal);
    internal static bool IsAutoEdge(Control c)
    {
        if (c is Panel or ItemsControl or ScrollViewer or Separator or global::Avalonia.Controls.Presenters.ScrollContentPresenter || IsDecoration(c.GetType().Name) || IsDecoration(c.Name)) return false;
        if (c is Button) return c is not CheckBox and not RepeatButton;
        // The hand must be the Border's own: Avalonia's Cursor inherits (WPF's does not), so every rounded Border inside a
        // hand-cursor card read as a card of its own (preview bug 20: the launcher Play button's two template Borders
        // made the game card a container and won its snow; an on feature card's glow layer, covered by the card, took it).
        if (c is Border bd && HasOwnHand(bd) && bd.CornerRadius.TopLeft >= 6 && bd.Bounds.Width >= 60 && bd.Bounds.Height >= 40) return true;
        return EndsWithAny(c.GetType().Name) ? c is not Window : !string.IsNullOrEmpty(c.Name) && (EndsWithAny(c.Name) || c.Name.Contains("Card", StringComparison.Ordinal));
    }
    internal static void Find(Visual root, Visual layer, List<Found> into, ISet<string>? names = null, IDictionary<string, Control>? named = null)
    {
        into.Clear(); Raw.Clear();
        try
        {
            Walk(root, layer, new Rect(-1e6, -1e6, 2e6, 2e6), Raw, names, named);
            foreach (int i in Leaves(Raw.ConvertAll(c => new Cand(c.Found.Bounds, c.Forced, c.Button)))) { if (into.Count >= MaxEdges) break; into.Add(Raw[i].Found); }
        }
        finally { Raw.Clear(); }   // static: controls left in it kept their closed window alive until the next walk (15 Dec 2026)
    }
    internal static List<int> Leaves(IReadOnlyList<Cand> c)
    {
        int n = c.Count; var surface = new bool[n]; var container = new bool[n]; var keep = new List<int>();
        for (int a = 0; a < n; a++) { var A = c[a].B; double aA = A.Width * A.Height; int med = 0, any = 0; for (int b = 0; b < n; b++) { if (b == a) continue; var B = c[b].B; double bA = B.Width * B.Height; if (bA > 0 && In(B, A) && bA <= aA * 0.85) { any++; if (bA >= aA * 0.12) med++; } } container[a] = med >= 2 || (any >= 6 && A.Height > 360); }
        for (int a = 0; a < n; a++) { var A = c[a].B; double aA = A.Width * A.Height; bool strip = false; if (!container[a] && !c[a].Button && A.Width > 500 && A.Width > A.Height * 3.5) for (int b = 0; b < n && !strip; b++) if (b != a && !container[b] && aA > 0 && In(A, c[b].B) && aA < c[b].B.Width * c[b].B.Height * 0.97) strip = true; surface[a] = !container[a] && !strip; }
        for (int a = 0; a < n; a++) { if (c[a].Forced) { keep.Add(a); continue; } if (!surface[a]) continue; var A = c[a].B; double aA = A.Width * A.Height; bool beaten = false; for (int b = 0; b < n && !beaten; b++) { if (b == a || !surface[b]) continue; var B = c[b].B; double bA = B.Width * B.Height; if (In(A, B) && (aA < bA * 0.995 || (aA <= bA * 1.005 && a > b))) beaten = true; } if (!beaten) keep.Add(a); }
        return keep;
    }
    private static bool In(Rect inner, Rect outer) { double area = inner.Width * inner.Height; if (area <= 0) return false; var i = inner.Intersect(outer); return HasArea(i) && i.Width * i.Height >= area * 0.8; }
    private static void Walk(Visual node, Visual layer, Rect clip, List<RawCand> into, ISet<string>? names, IDictionary<string, Control>? named)
    {
        if (into.Count >= MaxEdges * 3 || ReferenceEquals(node, layer) || !node.IsVisible || node.Opacity < 0.05) return;
        if (node is Control c) { var flag = GetLedge(c); if (flag == false) return; if (names != null && named != null && names.Count > 0 && !string.IsNullOrEmpty(c.Name) && names.Contains(c.Name) && !named.ContainsKey(c.Name)) named[c.Name] = c; if ((flag == true || IsAutoEdge(c)) && (flag == true || (c.Bounds.Width >= MinWidth && c.Bounds.Height >= MinHeight))) { var b = BoundsIn(c, layer); if (HasArea(b) && b.Width >= 20 && b.Top >= clip.Top - 2 && b.Top <= clip.Bottom) into.Add(new RawCand(new Found(c, b, clip), flag == true, c is Button)); } if (c is ScrollViewer || c.ClipToBounds) { var b = BoundsIn(c, layer); if (HasArea(b)) { clip = clip.Intersect(b); if (!HasArea(clip)) return; } } }
        foreach (var ch in node.GetVisualChildren()) Walk(ch, layer, clip, into, names, named);
    }
    internal static Rect BoundsIn(Control c, Visual layer) { try { return !c.IsEffectivelyVisible || c.Bounds.Width <= 0 || c.Bounds.Height <= 0 ? default : c.TransformToVisual(layer) is { } m ? new Rect(c.Bounds.Size).TransformToAABB(m) : default; } catch { return default; } }
    internal static bool IsCovered(InputElement root, Control c, Rect bounds) { try { var p = new Point(bounds.Left + bounds.Width / 2, bounds.Top + Math.Min(4, bounds.Height / 2)); return root.InputHitTest(p) is Visual hit && !ReferenceEquals(hit, c) && !c.IsVisualAncestorOf(hit) && !hit.IsVisualAncestorOf(c); } catch { return false; } }
}
