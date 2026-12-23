using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Helpers;

/// <summary>The shared badge artwork uses pink neon. Remap its illuminated lines
/// to the active card color, retaining white highlights, shadows and alpha.</summary>
internal static class ProfileBadge
{
    // At most one color per loaded source, released with ModArt's cache.
    private sealed record Tint(Color Accent, Bitmap Image);
    private static readonly ConditionalWeakTable<Bitmap, Tint> Cache = new();

    internal static Bitmap For(Bitmap source, Color accent)
    {
        if (Cache.TryGetValue(source, out var saved) && saved.Accent == accent) return saved.Image;
        var px = source.PixelSize;
        if (px.Width > 512 || px.Height > 512) return source;
        var output = new WriteableBitmap(px, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using (var frame = output.Lock())
            {
                source.CopyPixels(frame);
                var row = new byte[px.Width * 4];
                int pink = 0, vivid = 0;
                for (int y = 0; y < px.Height; y++)
                {
                    var addr = frame.Address + y * frame.RowBytes;
                    Marshal.Copy(addr, row, 0, row.Length);
                    for (int i = 0; i < row.Length; i += 4)
                    {
                        int r = row[i + 2], g = row[i + 1], b = row[i];
                        if (r > g + 45 && b > g + 12) pink++;
                        if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 45) vivid++;
                        int delta = (r - g) * 9;
                        row[i] = (byte)(g + delta * accent.B / 2550);
                        row[i + 1] = (byte)(g + delta * accent.G / 2550);
                        row[i + 2] = (byte)(g + delta * accent.R / 2550);
                    }
                    Marshal.Copy(row, 0, addr, row.Length);
                }
                // A mod can replace the neon badges with full-color illustrations.
                if (pink == 0 || pink * 2 < vivid) saved = new Tint(accent, source);
                else saved = new Tint(accent, output);
            }
            if (saved.Image == source) output.Dispose();
            Cache.AddOrUpdate(source, saved);
            return saved.Image;
        }
        catch (Exception ex)
        {
            output.Dispose();
            Serilog.Log.Debug(ex, "Unable to apply profile badge color");
            return source;
        }
    }
}
