using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ConditioningControlPanel.Services.Season;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>Reads an element's visible top contour for settled winter snow (WPF Services/Season/SnowSilhouette.cs).</summary>
internal static class SnowSilhouette
{
    public const byte Solid = 90; public const int Step = 40;
    public const float MaxDrop = 40f, OnWords = SnowLedge.OnWords;
    public static int LastMaxAlpha;
    public static float[]? HoldScale(float[] ground) => SnowLedge.HoldScale(ground);
    public static float[] FromPixels(ReadOnlySpan<byte> bgra, int w, int h, int stride, float pxPerDip, float gain = 1f)
    {
        int cols = Math.Max(1, (int)Math.Ceiling(w / pxPerDip)); var g = new float[cols]; float top = float.MaxValue;
        for (int c = 0; c < cols; c++)
        {
            int x = Math.Min(w - 1, (int)((c + 0.5f) * pxPerDip)), soft = -1, prev = 0; g[c] = float.NaN;
            for (int y = 0; y < h; y++) { int a = Math.Min(255, (int)(bgra[y * stride + x * 4 + 3] * gain)); if (a - prev >= Step && a >= Solid / 2) { int below = y + 1 < h ? Math.Min(255, (int)(bgra[(y + 1) * stride + x * 4 + 3] * gain)) : a; g[c] = (y + (below > a + 8 && prev < 8 ? 1f - a / (float)below : 0)) / pxPerDip; soft = -2; break; } if (soft < 0 && a >= Solid) soft = y; else if (soft >= 0 && y > soft + 14) break; prev = a; }
            if (soft >= 0) g[c] = (soft - (soft > 0 ? Math.Min(255, bgra[(soft - 1) * stride + x * 4 + 3] * gain) / 255f : 0)) / pxPerDip;
            if (!float.IsNaN(g[c])) top = Math.Min(top, g[c]);
        }
        if (top == float.MaxValue) return g;
        for (int c = 0; c < cols; c++) if (g[c] > top + MaxDrop) g[c] = float.NaN;
        var m = (float[])g.Clone();
        for (int c = 1; c < cols - 1; c++) { float a = g[c - 1], b = g[c], d = g[c + 1]; if (!float.IsNaN(a) && !float.IsNaN(b) && !float.IsNaN(d)) m[c] = Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), d)); }
        for (int c = 0; c < cols; c++) { if (float.IsNaN(m[c])) { g[c] = float.NaN; continue; } float s = m[c] * 2, n = 2; if (c > 0 && !float.IsNaN(m[c - 1])) { s += m[c - 1]; n++; } if (c < cols - 1 && !float.IsNaN(m[c + 1])) { s += m[c + 1]; n++; } g[c] = s / n; }
        return g;
    }
    public static float[]? Measure(Control c)
    {
        try
        {
            double w = c.Bounds.Width, h = Math.Min(c.Bounds.Height, MaxDrop + 120); if (w < 1 || h < 1 || w > 4000) return null;
            int pw = (int)Math.Ceiling(w), ph = (int)Math.Ceiling(h), stride = pw * 4, maxA = 0;
            using var rtb = new RenderTargetBitmap(new PixelSize(pw, ph), new Vector(96, 96));
            using (HidePlates(c)) RenderUntransformed(rtb, c);
            var px = new byte[stride * ph]; var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
            try { rtb.CopyPixels(new PixelRect(0, 0, pw, ph), pin.AddrOfPinnedObject(), px.Length, stride); } finally { pin.Free(); }
            for (int i = 3; i < px.Length; i += 4) if (px[i] > maxA) maxA = px[i];
            LastMaxAlpha = maxA; if (maxA < 24) return null;
            var g = FromPixels(px, pw, ph, stride, 1f, maxA >= 200 ? 1f : 255f / maxA);
            foreach (var v in g) if (!float.IsNaN(v)) { MarkWords(c, g); return g; }
            return null;
        }
        catch { return null; }
    }
    // Avalonia's RenderTargetBitmap.Render(visual) = ImmediateRenderer.Render(context, visual) (internal), which draws the visual
    // through its own RenderTransform; reached by reflection so the transform can be undone first. Missing: plain Render.
    private static readonly System.Reflection.MethodInfo? ImmediateRender = typeof(Visual).Assembly
        .GetType("Avalonia.Rendering.ImmediateRenderer")?
        .GetMethod("Render", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null,
            new[] { typeof(global::Avalonia.Media.DrawingContext), typeof(Visual) }, null);

    /// <summary>WPF SnowSilhouette.Measure (VisualBrush over the element's own box) reads the UNtransformed picture: a card
    /// lifted, pressed or popped by its RenderTransform keeps its contour, and the edge's bounds (SnowEdges.BoundsIn) carry
    /// the transform. Here the render goes through the transform, so a 20 px press read as a 20 px lower contour and the
    /// snow sank into the card; the inverse is pushed first so the picture is the untransformed one.</summary>
    internal static void RenderUntransformed(RenderTargetBitmap rtb, Visual c)
    {
        var t = c.RenderTransform?.Value;
        if (t is not { } v || v.IsIdentity || ImmediateRender == null) { rtb.Render(c); return; }
        var o = c.RenderTransformOrigin.ToPixels(c.Bounds.Size);
        var m = Matrix.CreateTranslation(-o.X, -o.Y) * v * Matrix.CreateTranslation(o.X, o.Y);
        if (!m.TryInvert(out var inverse)) { rtb.Render(c); return; }
        try
        {
            using var ctx = rtb.CreateDrawingContext();
            using (ctx.PushTransform(inverse)) ImmediateRender.Invoke(null, new object[] { ctx, c });
        }
        catch { rtb.Render(c); }
    }

    /// <summary>Hide every visible <see cref="SnowEdges.PlateProperty"/> part under <paramref name="c"/> for one render: its
    /// opacity goes to 0 at Animation priority (no transition starts, the style and local values stay) and comes back when
    /// the result is disposed, before the compositor ever sees the change.</summary>
    internal static IDisposable HidePlates(Control c)
    {
        List<IDisposable>? held = null; var stack = new Stack<(Visual Node, int Depth)>(); stack.Push((c, 0)); int seen = 0;
        while (stack.Count > 0 && seen++ < 600)
        {
            var (node, depth) = stack.Pop(); if (!node.IsVisible) continue;
            if (node is Control k && SnowEdges.GetPlate(k) && k.Opacity > 0 && k.SetValue(Visual.OpacityProperty, 0.0, global::Avalonia.Data.BindingPriority.Animation) is { } undo) { (held ??= new()).Add(undo); continue; }
            if (depth < 40) foreach (var ch in node.GetVisualChildren()) stack.Push((ch, depth + 1));
        }
        return new Restore(held);
    }
    private sealed class Restore(List<IDisposable>? held) : IDisposable { public void Dispose() { if (held != null) foreach (var d in held) d.Dispose(); } }

    private static void MarkWords(Control c, float[] g)
    {
        float[]? scale = null; var stack = new Stack<(Visual Node, int Depth)>(); stack.Push((c, 0)); int seen = 0;
        while (stack.Count > 0 && seen++ < 600)
        {
            var (node, depth) = stack.Pop(); if (!node.IsVisible) continue;
            if (node is TextBlock tb && tb.IsEffectivelyVisible && tb.Bounds.Width > 0 && tb.Bounds.Height > 0 && tb.TransformToVisual(c) is { } mat) { var r = new Rect(tb.Bounds.Size).TransformToAABB(mat); int c0 = Math.Max(0, (int)Math.Floor(r.Left)), c1 = Math.Min(g.Length - 1, (int)Math.Ceiling(r.Right)); for (int col = c0; col <= c1; col++) if (!float.IsNaN(g[col]) && g[col] >= r.Top - 3 && g[col] <= r.Bottom) { if (scale == null) { scale = new float[g.Length]; Array.Fill(scale, 1f); } scale[col] = OnWords; } continue; }
            if (depth < 40) foreach (var ch in node.GetVisualChildren()) stack.Push((ch, depth + 1));
        }
        if (scale != null) SnowLedge.SetHoldScale(g, scale);
    }
}
