using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace ConditioningControlPanel.Avalonia.Possession;

// WPF Services/Possession/Ghost.cs:140-190, 294-395: snapshot, hide, restore and tile explosion.
internal sealed class PossessionGhost : IDisposable
{
    private static readonly List<PossessionGhost> Live = new();
    private readonly Canvas _layer;
    private readonly Control _target;
    private readonly RenderTargetBitmap _bitmap;
    private readonly List<Control> _extras = new();
    private readonly List<Image> _tiles = new();
    private IDisposable? _opacity, _hitTest;
    private bool _disposed;
    internal Image Image { get; }

    private PossessionGhost(Control target, Canvas layer, RenderTargetBitmap bitmap, Rect bounds)
    {
        _target = target; _layer = layer; _bitmap = bitmap;
        Image = new Image { Source = bitmap, Width = bounds.Width, Height = bounds.Height,
            Stretch = Stretch.Fill, IsHitTestVisible = false };
        Canvas.SetLeft(Image, bounds.X); Canvas.SetTop(Image, bounds.Y);
        layer.Children.Add(Image);
        Live.Add(this);
    }

    internal static PossessionGhost? Capture(Control target, Canvas layer)
    {
        if (!target.IsEffectivelyVisible || target.Bounds.Width <= 0 || target.Bounds.Height <= 0) return null;
        using var neutral = target.SetValue(global::Avalonia.Visual.RenderTransformProperty, null, BindingPriority.Animation);
        if (target.TransformToVisual(layer) is not { } transform) return null;
        var bounds = new Rect(target.Bounds.Size).TransformToAABB(transform);
        var scale = TopLevel.GetTopLevel(target)?.RenderScaling ?? 1;
        var pixels = PixelSize.FromSize(target.Bounds.Size, scale);
        if (pixels.Width <= 0 || pixels.Height <= 0 || pixels.Width > 8192 || pixels.Height > 8192) return null;
        var bitmap = new RenderTargetBitmap(pixels, new Vector(96 * scale, 96 * scale));
        try { bitmap.Render(target); return new PossessionGhost(target, layer, bitmap, bounds); }
        catch { bitmap.Dispose(); return null; }
    }

    // WPF Ghost.cs:355-395: cols x rows tiles parked over their own slice; the full ghost image leaves.
    internal IReadOnlyList<Image> ExplodeIntoTiles(int cols, int rows)
    {
        if (_disposed || _tiles.Count > 0) return _tiles;
        cols = Math.Clamp(cols, 1, 24); rows = Math.Clamp(rows, 1, 24);
        double x = Canvas.GetLeft(Image), y = Canvas.GetTop(Image), tw = Image.Width / cols, th = Image.Height / rows;
        var px = _bitmap.PixelSize;
        for (var r = 0; r < rows; r++)
        for (var c = 0; c < cols; c++)
        {
            int x0 = px.Width * c / cols, y0 = px.Height * r / rows;
            var crop = new PixelRect(x0, y0, Math.Max(1, px.Width * (c + 1) / cols - x0), Math.Max(1, px.Height * (r + 1) / rows - y0));
            var tile = new Image { Source = new CroppedBitmap(_bitmap, crop), Width = tw, Height = th,
                Stretch = Stretch.Fill, IsHitTestVisible = false };
            Canvas.SetLeft(tile, x + c * tw); Canvas.SetTop(tile, y + r * th);
            _layer.Children.Add(tile);
            _tiles.Add(tile);
        }
        _layer.Children.Remove(Image);
        return _tiles;
    }

    internal void AddExtra(Control extra, double x, double y)
    {
        Canvas.SetLeft(extra, x); Canvas.SetTop(extra, y);
        _layer.Children.Add(extra);
        _extras.Add(extra);
    }

    internal void Hide(bool disableHitTesting = false)
    {
        if (_disposed || _opacity != null) return;
        // Animation priority leaves local values, styles and bindings intact underneath the lease.
        _opacity = _target.SetValue(global::Avalonia.Visual.OpacityProperty, 0d, BindingPriority.Animation);
        if (disableHitTesting) _hitTest = _target.SetValue(InputElement.IsHitTestVisibleProperty, false, BindingPriority.Animation);
    }

    // Re-render the live control so a stand-in keeps its current highlight and badges.
    internal void Refresh()
    {
        if (_disposed) return;
        var hold = _opacity; _opacity = null; hold?.Dispose();
        // The bitmap draws the control in its own space; a lease's move would push it off the bitmap.
        var still = _target.SetValue(global::Avalonia.Visual.RenderTransformProperty, null, BindingPriority.Animation);
        try { _bitmap.Render(_target); }
        finally
        {
            still?.Dispose();
            if (hold != null) _opacity = _target.SetValue(global::Avalonia.Visual.OpacityProperty, 0d, BindingPriority.Animation);
        }
        Image.InvalidateVisual();
    }

    internal void Restore() => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hitTest?.Dispose();
        _opacity?.Dispose();
        foreach (var extra in _extras) _layer.Children.Remove(extra);
        _extras.Clear();
        foreach (var tile in _tiles) _layer.Children.Remove(tile);
        _tiles.Clear();
        _layer.Children.Remove(Image);
        _bitmap.Dispose();
        Live.Remove(this);
    }

    internal static void UndoAll()
    {
        // Panic path: one failed restore must not skip the other ghosts or the runtime undo after it.
        foreach (var ghost in Live.ToArray())
        {
            try { ghost.Dispose(); }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Possession ghost restore failed"); Live.Remove(ghost); }
        }
    }
}
