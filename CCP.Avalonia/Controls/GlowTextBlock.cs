using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.VisualTree;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Controls
{
    /// <summary>
    /// A <see cref="TextBlock"/> that paints a cached Skia-blurred text glow beneath its own glyphs
    /// and any visible descendant <see cref="TextBlock"/>s (for <see cref="InlineUIContainer"/> lines)
    /// without attaching a <see cref="Visual.Effect"/> (P82). Because the glow is blitted in
    /// <see cref="Render"/>, transforms (drum roll, pop) and opacity crossfades follow it for free.
    /// </summary>
    public sealed class GlowTextBlock : TextBlock
    {
        public static readonly StyledProperty<Color> GlowColorProperty =
            AvaloniaProperty.Register<GlowTextBlock, Color>(nameof(GlowColor), Colors.Transparent);

        public static readonly StyledProperty<double> GlowRadiusProperty =
            AvaloniaProperty.Register<GlowTextBlock, double>(nameof(GlowRadius), 0);

        public static readonly StyledProperty<double> GlowOpacityProperty =
            AvaloniaProperty.Register<GlowTextBlock, double>(nameof(GlowOpacity), 0.6);

        static GlowTextBlock()
        {
            AffectsRender<GlowTextBlock>(GlowColorProperty, GlowRadiusProperty, GlowOpacityProperty);
        }

        private Bitmap? _glowBitmap;
        private Rect _glowDest;
        private Color _bakedColor;
        private double _bakedRadius;
        private double _bakedOpacity;
        private double _bakedScale;
        private (TextLayout Layout, Point Origin)[] _bakedSources = Array.Empty<(TextLayout, Point)>();

        public Color GlowColor
        {
            get => GetValue(GlowColorProperty);
            set => SetValue(GlowColorProperty, value);
        }

        public double GlowRadius
        {
            get => GetValue(GlowRadiusProperty);
            set => SetValue(GlowRadiusProperty, value);
        }

        public double GlowOpacity
        {
            get => GetValue(GlowOpacityProperty);
            set => SetValue(GlowOpacityProperty, value);
        }

        protected override void RenderTextLayout(DrawingContext context, Point origin)
        {
            var color = GlowColor;
            var radius = GlowRadius;
            var opacity = GlowOpacity;

            if (radius > 0 && opacity > 0 && color.A > 0 && Bounds.Width > 0 && Bounds.Height > 0)
            {
                var sources = CollectTextSources(origin);
                if (sources.Count > 0)
                {
                    var scale = TopLevel.GetTopLevel(this)?.RenderScaling is > 0 and var s ? s : 1.0;
                    if (!MatchesCache(color, radius, opacity, scale, sources))
                        RebuildGlow(color, radius, opacity, scale, sources);

                    if (_glowBitmap is not null)
                        context.DrawImage(_glowBitmap, _glowDest);
                }
                else
                {
                    ClearGlowCache();
                }
            }
            else if (_glowBitmap is not null)
            {
                ClearGlowCache();
            }

            base.RenderTextLayout(context, origin);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnDetachedFromVisualTree(e);
            ClearGlowCache();
        }

        private List<(TextLayout Layout, Point Origin)> CollectTextSources(Point selfOrigin)
        {
            var list = new List<(TextLayout, Point)>(3);
            if (HasShapedText(TextLayout))
                list.Add((TextLayout, selfOrigin));

            foreach (var descendant in this.GetVisualDescendants())
            {
                if (descendant is TextBlock child && child.IsVisible && child.Opacity > 0
                    && HasShapedText(child.TextLayout)
                    && child.TranslatePoint(new Point(child.Padding.Left, child.Padding.Top), this) is { } origin)
                {
                    list.Add((child.TextLayout, origin));
                }
            }
            return list;
        }

        private static bool HasShapedText(TextLayout? layout)
        {
            if (layout is null) return false;
            foreach (var line in layout.TextLines)
                foreach (var run in line.TextRuns)
                    if (run is ShapedTextRun) return true;
            return false;
        }

        private bool MatchesCache(Color color, double radius, double opacity, double scale,
            List<(TextLayout Layout, Point Origin)> sources)
        {
            if (_glowBitmap is null || _bakedColor != color || _bakedRadius != radius
                || _bakedOpacity != opacity || _bakedScale != scale || _bakedSources.Length != sources.Count)
                return false;

            for (int i = 0; i < sources.Count; i++)
            {
                if (!ReferenceEquals(_bakedSources[i].Layout, sources[i].Layout)
                    || _bakedSources[i].Origin != sources[i].Origin)
                    return false;
            }
            return true;
        }

        private void RebuildGlow(Color color, double radius, double opacity, double scale,
            List<(TextLayout Layout, Point Origin)> sources)
        {
            ClearGlowCache();

            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            foreach (var (layout, origin) in sources)
            {
                double lineY = 0;
                foreach (var line in layout.TextLines)
                {
                    if (line.Width > 0 && line.Height > 0)
                    {
                        double x0 = origin.X + line.Start;
                        double y0 = origin.Y + lineY;
                        if (x0 < minX) minX = x0;
                        if (y0 < minY) minY = y0;
                        if (x0 + line.Width > maxX) maxX = x0 + line.Width;
                        if (y0 + line.Height > maxY) maxY = y0 + line.Height;
                    }
                    lineY += line.Height;
                }
            }

            if (!(maxX > minX) || !(maxY > minY)) return;

            double pad = Math.Ceiling(radius) + 4;
            int pxW = Math.Max(1, (int)Math.Ceiling((maxX - minX + 2 * pad) * scale));
            int pxH = Math.Max(1, (int)Math.Ceiling((maxY - minY + 2 * pad) * scale));
            var pxSize = new PixelSize(pxW, pxH);
            var dpi = new Vector(96.0 * scale, 96.0 * scale);

            using var rtb = new RenderTargetBitmap(pxSize, dpi);
            using (var ctx = rtb.CreateDrawingContext())
            {
                foreach (var (layout, origin) in sources)
                    layout.Draw(ctx, new Point(origin.X - minX + pad, origin.Y - minY + pad));
            }

            using var staging = new WriteableBitmap(pxSize, dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var locked = staging.Lock();
            rtb.CopyPixels(locked);

            var info = new SKImageInfo(pxW, pxH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var src = new SKBitmap();
            src.InstallPixels(info, locked.Address, locked.RowBytes);
            using var blurred = new SKBitmap(info);
            using (var canvas = new SKCanvas(blurred))
            {
                canvas.Clear(SKColors.Transparent);
                // Gaussian three-sigma extent maps WPF BlurRadius to sigma = BlurRadius / 3 (AttentionCheckControl).
                float sigma = (float)(radius / 3.0 * scale);
                byte alpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * (color.A / 255.0) * 255.0);
                using var filter = SKImageFilter.CreateDropShadowOnly(
                    0, 0, sigma, sigma, new SKColor(color.R, color.G, color.B, alpha));
                using var paint = new SKPaint { IsAntialias = true, ImageFilter = filter };
                canvas.DrawBitmap(src, 0, 0, paint);
            }

            _glowBitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, blurred.GetPixels(),
                pxSize, dpi, blurred.RowBytes);
            _glowDest = new Rect(minX - pad, minY - pad, pxW / scale, pxH / scale);
            _bakedColor = color;
            _bakedRadius = radius;
            _bakedOpacity = opacity;
            _bakedScale = scale;
            _bakedSources = sources.ToArray();
        }

        private void ClearGlowCache()
        {
            _glowBitmap?.Dispose();
            _glowBitmap = null;
            _bakedSources = Array.Empty<(TextLayout, Point)>();
        }
    }
}
