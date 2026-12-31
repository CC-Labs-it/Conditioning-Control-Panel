using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;

public partial class EmiDeskWindow
{
    // WPF Services/EmiDesk/EmiChannels.cs:574-625: up to four rotated still-frame tiles pulsing on dark glass.
    internal sealed class BurstPainter : IDisposable
    {
        private const int DecodeWidth = 96;
        private readonly double _w, _h;
        private readonly List<Bitmap> _bitmaps;
        private readonly List<Image> _tiles = new(4);

        private BurstPainter(double w, double h, List<Bitmap> bitmaps) { _w = w; _h = h; _bitmaps = bitmaps; }

        internal static BurstPainter? FromDecoded(double w, double h, List<Bitmap> bitmaps)
            => bitmaps.Count == 0 ? null : new BurstPainter(w, h, bitmaps);

        internal static BurstPainter? TryBuild(double w, double h)
        {
            var bitmaps = new List<Bitmap>(4);
            foreach (var file in EmiOffers.RandomImages(4))
            {
                try { using var stream = System.IO.File.OpenRead(file); bitmaps.Add(Bitmap.DecodeToWidth(stream, DecodeWidth)); }
                catch (Exception ex) { Log.Debug(ex, "[EmiDesk] burst thumbnail failed for {Path}", file); }
            }
            return bitmaps.Count == 0 ? null : new BurstPainter(w, h, bitmaps);
        }

        internal void Attach(Canvas host)
        {
            AddGlassBox(host, 0, 0, _w, _h, "#0E0E1C", 1);
            double tile = Math.Min(_w, _h) * 0.52;
            for (int i = 0; i < _bitmaps.Count; i++)
            {
                var img = new Image
                {
                    Source = _bitmaps[i], Width = tile, Height = tile, Stretch = Stretch.UniformToFill,
                    IsHitTestVisible = false, RenderTransformOrigin = RelativePoint.Center,
                    RenderTransform = new RotateTransform((i % 2 == 0 ? -1 : 1) * (4 + i * 2))
                };
                Canvas.SetLeft(img, (i % 2) * (_w - tile) * 0.85 + _w * 0.06);
                Canvas.SetTop(img, (i / 2) * (_h - tile) * 0.85 + _h * 0.06);
                _tiles.Add(img); host.Children.Add(img);
            }
        }

        internal void Tick(double ms)
        {
            for (int i = 0; i < _tiles.Count; i++)
                _tiles[i].Opacity = 0.35 + 0.65 * (1.0 - (((ms / 900.0) + i * 0.37) % 1.0));
        }

        public void Dispose()
        {
            foreach (var tile in _tiles) tile.Source = null;
            _tiles.Clear();
            foreach (var bmp in _bitmaps) bmp.Dispose();
            _bitmaps.Clear();
        }
    }
}
