// WPF AvatarTubeWindow.xaml:569-575, 589-592: each animated avatar layer carries a pink DropShadowEffect
// (BlurRadius 10, ShadowDepth 0, Opacity 0.6) that hugs her outline frame by frame. A live Effect under
// the clip's 30 Hz frame loop is what the house rule forbids here (Avalonia re-runs the blur over the
// layer every frame), so the same glow is BAKED: per clip frame, her alpha is boxed down to cells of
// about 2 DIP, blurred with a separable Gaussian (sigma = BlurRadius / 3, the kernel WPF truncates at the
// radius), tinted pink at 0.6 and kept per frame index. AvatarGlowUnderlay, a sibling just under the layer,
// draws that small bitmap stretched under her frame through the layer's own transform and opacity, so it
// rides her crossfade, visibility and scale exactly as an Effect would. Each frame bakes once per clip
// load and is cached by frame index (cost measured by AvatarTubeProofStills, numbers in lane-y5.log).
// A click (WPF ChatInput.cs:116-142) crossfades this resting glow into a wide one (blur 60, opacity 1)
// baked from the same cells on 4x coarser ones, so the pulse needs no Effect either.
//
// The same cells decide which pixels take the mouse (WPF's layered window gives a click to every pixel
// painted with alpha above zero, glow included): a cell is hit when her alpha or the glow is above
// TubeArtMask.Floor, as the tube art is masked (TubeInputShape.cs).

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    /// <summary>One baked frame: the glow alpha (A8) and the hit cells over a padded cell grid.</summary>
    internal sealed class AvatarGlowCells
    {
        /// <summary>Grid size in cells, padding included.</summary>
        internal int Cols, Rows;
        /// <summary>Cells of padding on every side (the glow reaches past the frame by this much).</summary>
        internal int Pad;
        /// <summary>Source pixels per cell.</summary>
        internal int Cell;
        /// <summary>Source frame size in pixels.</summary>
        internal int SourceWidth, SourceHeight;
        /// <summary>Glow alpha per cell (opacity applied), or null when the layer has no glow.</summary>
        internal byte[]? Glow;
        /// <summary>The cells that take the mouse.</summary>
        internal TubeArtMask Mask = null!;
        /// <summary>255 per hit cell (the union of a clip's frames is ORed from these).</summary>
        internal byte[] Hit = Array.Empty<byte>();
        /// <summary>The glow's Gaussian sigma in cells and the opacity it was baked at.</summary>
        internal double Sigma, Opacity;
        /// <summary>The click pulse's wide glow for this frame, baked the first time a pulse shows it.</summary>
        internal AvatarGlowWide? Wide;

        /// <summary>The padded grid's rect for a frame drawn at <paramref name="frame"/> (any space).</summary>
        internal Rect GridRect(Rect frame)
        {
            double kx = frame.Width / SourceWidth, ky = frame.Height / SourceHeight;
            return new Rect(frame.X - Pad * Cell * kx, frame.Y - Pad * Cell * ky, Cols * Cell * kx, Rows * Cell * ky);
        }
    }

    /// <summary>A frame's click-pulse glow: coarse cells that cover the frame's grid plus <see cref="PadFine"/> frame cells a side.</summary>
    internal sealed class AvatarGlowWide
    {
        internal int Cols, Rows, Factor, PadFine;
        internal byte[] Glow = Array.Empty<byte>();

        /// <summary>Where the coarse grid lands, given where the frame's own grid is drawn.</summary>
        internal Rect GridRect(Rect fineGrid, int fineCols, int fineRows)
        {
            double cw = fineGrid.Width / fineCols, ch = fineGrid.Height / fineRows;
            return new Rect(fineGrid.X - PadFine * cw, fineGrid.Y - PadFine * ch, Cols * Factor * cw, Rows * Factor * ch);
        }
    }

    internal static class AvatarGlow
    {
        /// <summary>WPF ImgAvatarAnimated / ImgAvatarAnimatedB DropShadowEffect.</summary>
        internal const double AnimatedBlurRadius = 10, AnimatedOpacity = 0.6;
        /// <summary>WPF ImgAvatar's DropShadowEffect (static poses; Avalonia keeps it as a live Effect, it never animates per frame).</summary>
        internal const double StaticBlurRadius = 20, StaticOpacity = 0.6;
        /// <summary>DIPs a cell spans: fine enough for a blurred halo, a few hundred mask runs.</summary>
        internal const double CellDip = 2;
        /// <summary>PinkColor (#FF69B4), the effect's colour.</summary>
        internal static readonly Color Pink = Color.FromRgb(0xFF, 0x69, 0xB4);

        /// <summary>The layer's DIPs per source pixel: its laid-out box, else its max size (before the first layout).</summary>
        internal static double LayoutScale(Image layer, int width, int height)
        {
            double bw = layer.Bounds.Width, bh = layer.Bounds.Height;
            if (!(bw > 0 && bh > 0)) { bw = layer.MaxWidth; bh = layer.MaxHeight; }
            if (!(bw > 0 && bh > 0) || double.IsInfinity(bw) || double.IsInfinity(bh)) return 1;
            return Math.Min(bw / width, bh / height);
        }

        /// <summary>Bakes one frame of premultiplied BGRA pixels. <paramref name="blurRadiusDip"/> 0 = no glow,
        /// only her own alpha takes the mouse.</summary>
        internal static AvatarGlowCells Bake(ReadOnlySpan<byte> bgra, int width, int height, int stride,
            double dipPerPixel, double blurRadiusDip, double opacity)
        {
            if (!(dipPerPixel > 0)) dipPerPixel = 1;
            int cell = Math.Max(1, (int)Math.Round(CellDip / dipPerPixel));
            double sigma = blurRadiusDip > 0 ? blurRadiusDip / 3 / (cell * dipPerPixel) : 0;   // in cells
            int reach = sigma > 0 ? (int)Math.Ceiling(3 * sigma) : 0;
            int cols0 = (width + cell - 1) / cell, rows0 = (height + cell - 1) / cell;
            int cols = cols0 + 2 * reach, rows = rows0 + 2 * reach;
            var sum = new float[cols * rows];
            var max = new byte[cols * rows];
            for (int y = 0; y < height; y++)
            {
                int row = (y / cell + reach) * cols + reach, o = y * stride + 3;
                for (int x = 0; x < width; x++, o += 4)
                {
                    byte a = bgra[o];
                    if (a == 0) continue;
                    int i = row + x / cell;
                    sum[i] += a;
                    if (a > max[i]) max[i] = a;
                }
            }
            var result = new AvatarGlowCells { Cols = cols, Rows = rows, Pad = reach, Cell = cell, SourceWidth = width, SourceHeight = height, Sigma = sigma, Opacity = opacity };
            var hit = new byte[cols * rows];
            for (int i = 0; i < hit.Length; i++) if (max[i] > TubeArtMask.Floor) hit[i] = 255;
            if (sigma > 0)
            {
                // Box mean per cell (edge cells count only the pixels they hold), then the Gaussian.
                for (int cy = 0; cy < rows0; cy++)
                {
                    int bh = Math.Min(cell, height - cy * cell);
                    for (int cx = 0; cx < cols0; cx++)
                    {
                        int bw = Math.Min(cell, width - cx * cell);
                        sum[(cy + reach) * cols + cx + reach] /= bw * bh;
                    }
                }
                var blurred = GaussianBlur(sum, cols, rows, sigma, reach);
                var glow = new byte[cols * rows];
                double k = Math.Clamp(opacity, 0, 1);
                for (int i = 0; i < glow.Length; i++)
                {
                    int g = (int)Math.Round(blurred[i] * k);
                    glow[i] = (byte)Math.Clamp(g, 0, 255);
                    if (glow[i] > TubeArtMask.Floor) hit[i] = 255;
                }
                result.Glow = glow;
            }
            result.Hit = hit;
            result.Mask = TubeArtMask.FromPixels(hit, cols, rows, cols, floor: 0, alphaOffset: 0, step: 1);
            return result;
        }

        private static float[] GaussianBlur(float[] src, int cols, int rows, double sigma, int reach)
        {
            var kernel = new float[2 * reach + 1];
            double total = 0;
            for (int i = -reach; i <= reach; i++) total += kernel[i + reach] = (float)Math.Exp(-i * i / (2 * sigma * sigma));
            for (int i = 0; i < kernel.Length; i++) kernel[i] = (float)(kernel[i] / total);
            var tmp = new float[src.Length];
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    float acc = 0;
                    for (int i = -reach; i <= reach; i++)
                    {
                        int xx = x + i;
                        if ((uint)xx < (uint)cols) acc += src[y * cols + xx] * kernel[i + reach];
                    }
                    tmp[y * cols + x] = acc;
                }
            var dst = new float[src.Length];
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < cols; x++)
                {
                    float acc = 0;
                    for (int i = -reach; i <= reach; i++)
                    {
                        int yy = y + i;
                        if ((uint)yy < (uint)rows) acc += tmp[yy * cols + x] * kernel[i + reach];
                    }
                    dst[y * cols + x] = acc;
                }
            return dst;
        }

        /// <summary>WPF ChatInput.cs:121-141: a click pulses the layer's shadow up to BlurRadius 60 at opacity 1.</summary>
        internal const double PulseBlurRadius = 60, PulseOpacity = 1.0;
        /// <summary>The wide glow is blurred on cells this many times coarser than the frame's (it is a 60 DIP haze).</summary>
        internal const int WideFactor = 4;

        /// <summary>
        /// The click pulse's glow for one baked frame: the frame's own glow (blur 10) blurred again so the two
        /// Gaussians compose to blur 60 (sigma adds in squares), on 4x coarser cells, brought to opacity 1.
        /// No pixels are read again, so a frame costs well under a millisecond the first time and nothing after.
        /// </summary>
        internal static AvatarGlowWide? Widen(AvatarGlowCells fine)
        {
            if (fine.Glow is not { } glow || !(fine.Sigma > 0) || !(fine.Opacity > 0)) return null;
            int f = WideFactor;
            double target = fine.Sigma * (PulseBlurRadius / AnimatedBlurRadius);
            double extra = Math.Sqrt(target * target - fine.Sigma * fine.Sigma) / f;   // in coarse cells
            int reach = (int)Math.Ceiling(3 * extra);
            int cols0 = (fine.Cols + f - 1) / f, rows0 = (fine.Rows + f - 1) / f;
            int cols = cols0 + 2 * reach, rows = rows0 + 2 * reach;
            var coarse = new float[cols * rows];
            for (int y = 0; y < fine.Rows; y++)
            {
                int row = (y / f + reach) * cols + reach;
                for (int x = 0; x < fine.Cols; x++)
                    coarse[row + x / f] += glow[y * fine.Cols + x];
            }
            float k = (float)(PulseOpacity / fine.Opacity / (f * f));
            for (int i = 0; i < coarse.Length; i++) coarse[i] *= k;
            var blurred = GaussianBlur(coarse, cols, rows, extra, reach);
            var wide = new byte[cols * rows];
            for (int i = 0; i < wide.Length; i++) wide[i] = (byte)Math.Clamp((int)Math.Round(blurred[i]), 0, 255);
            return new AvatarGlowWide { Cols = cols, Rows = rows, Glow = wide, Factor = f, PadFine = reach * f };
        }

        /// <summary>Writes glow alpha as premultiplied pink BGRA into a framebuffer of the grid's size.</summary>
        internal static void Paint(byte[] glow, IntPtr address, int rowBytes, int cols, int rows)
        {
            var line = new byte[cols * 4];
            for (int y = 0; y < rows; y++)
            {
                for (int x = 0; x < cols; x++)
                {
                    int a = glow[y * cols + x], o = x * 4;
                    line[o] = (byte)((Pink.B * a + 127) / 255);
                    line[o + 1] = (byte)((Pink.G * a + 127) / 255);
                    line[o + 2] = (byte)((Pink.R * a + 127) / 255);
                    line[o + 3] = (byte)a;
                }
                Marshal.Copy(line, 0, address + y * rowBytes, line.Length);
            }
        }

        private sealed class StaticEntry { internal double Scale, Radius; internal AvatarGlowCells Cells = null!; }
        private static readonly ConditionalWeakTable<Bitmap, StaticEntry> StaticCache = new();

        /// <summary>The hit cells of a still picture drawn with <paramref name="blurRadiusDip"/> of glow, computed
        /// once per picture (and again only if its drawn scale moves by a tenth). Null when the pixels cannot be
        /// read; callers then treat the whole layer box as painted.</summary>
        internal static AvatarGlowCells? ForStill(Bitmap art, double dipPerPixel, double blurRadiusDip, double opacity)
        {
            if (StaticCache.TryGetValue(art, out var known) && known.Radius == blurRadiusDip
                && Math.Abs(known.Scale - dipPerPixel) <= known.Scale * 0.1) return known.Cells;
            try
            {
                var ps = art.PixelSize;
                if (ps.Width <= 0 || ps.Height <= 0) return null;
                using var staging = new WriteableBitmap(ps, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                byte[] px;
                int stride;
                using (var fb = staging.Lock())
                {
                    art.CopyPixels(fb);
                    stride = fb.RowBytes;
                    px = new byte[stride * ps.Height];
                    Marshal.Copy(fb.Address, px, 0, px.Length);
                }
                var cells = Bake(px, ps.Width, ps.Height, stride, dipPerPixel, blurRadiusDip, opacity);
                cells.Glow = null;   // a still's glow is its own live Effect; only the hit cells are kept
                StaticCache.AddOrUpdate(art, new StaticEntry { Scale = dipPerPixel, Radius = blurRadiusDip, Cells = cells });
                return cells;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "AvatarGlow: avatar pixels unreadable; the whole layer takes input");
                return null;
            }
        }
    }

    /// <summary>
    /// An animated avatar layer (ImgAvatarAnimated / ImgAvatarAnimatedB). Its <see cref="RainClipPlayer"/>
    /// hands it each frame's baked cells: it draws the glow under the frame and keeps the hit cells of the
    /// frame on show and the union over the clip so far, for the tube's input shape.
    /// </summary>
    public sealed class AvatarGlowImage : Image
    {
        protected override Type StyleKeyOverride => typeof(Image);

        private WriteableBitmap? _glowBitmap;
        private AvatarGlowCells? _cells;
        private byte[]? _union;
        private int _unionCols, _unionRows, _unionPad, _unionCell, _unionW, _unionH;

        /// <summary>The frame on show (null = nothing baked: the whole layer box takes input).</summary>
        internal AvatarGlowCells? FrameCells => _cells;

        /// <summary>The union of every frame of the clip shown so far.</summary>
        internal AvatarGlowCells? UnionCells { get; private set; }

        /// <summary>True when a glow is painted under the frame now.</summary>
        internal bool HasGlow => IsVisible && _cells?.Glow != null && _glowBitmap != null && Source != null;

        /// <summary>Every new frame (the per-frame hit shape moved).</summary>
        internal event Action? FrameCellsChanged;
        /// <summary>The clip's union grew (or was reset).</summary>
        internal event Action? UnionCellsChanged;

        /// <summary>A new clip starts: the union starts again from its first frame.</summary>
        internal void ResetGlow()
        {
            _cells = null; UnionCells = null; _union = null;
            UnionCellsChanged?.Invoke();
        }

        internal void ShowGlow(AvatarGlowCells cells)
        {
            _cells = cells;
            if (cells.Glow is { } glow)
            {
                if (_glowBitmap == null || _glowBitmap.PixelSize.Width != cells.Cols || _glowBitmap.PixelSize.Height != cells.Rows)
                {
                    _glowBitmap?.Dispose();
                    _glowBitmap = new WriteableBitmap(new PixelSize(cells.Cols, cells.Rows), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                }
                using (var fb = _glowBitmap.Lock()) AvatarGlow.Paint(glow, fb.Address, fb.RowBytes, cells.Cols, cells.Rows);
            }
            MergeUnion(cells);
            if (GlowPulse > 0) PaintWide();
            Underlay.InvalidateVisual();
            FrameCellsChanged?.Invoke();
        }

        private WriteableBitmap? _wideBitmap;
        private AvatarGlowWide? _wideShown;

        /// <summary>0 = the resting glow; 1 = the click pulse's peak (blur 60, opacity 1). The underlay
        /// crossfades the frame's resting glow into its wide glow by this amount: no Effect is involved.</summary>
        internal double GlowPulse { get; private set; }

        /// <summary>True while the wide glow is drawn (a pulse is under way on a frame that has a glow).</summary>
        internal bool HasPulseGlow => HasGlow && GlowPulse > 0 && _wideBitmap != null && _wideShown != null;

        internal void SetGlowPulse(double amount)
        {
            amount = double.IsNaN(amount) ? 0 : Math.Clamp(amount, 0, 1);
            if (amount == GlowPulse) return;
            GlowPulse = amount;
            if (amount > 0) PaintWide();
            else { _wideBitmap?.Dispose(); _wideBitmap = null; _wideShown = null; }
            Underlay.InvalidateVisual();
        }

        private void PaintWide()
        {
            if (_cells is not { } cells) return;
            var wide = cells.Wide ??= AvatarGlow.Widen(cells);   // cached on the frame's cells, so per frame index
            if (wide == null || ReferenceEquals(wide, _wideShown)) return;
            if (_wideBitmap == null || _wideBitmap.PixelSize.Width != wide.Cols || _wideBitmap.PixelSize.Height != wide.Rows)
            {
                _wideBitmap?.Dispose();
                _wideBitmap = new WriteableBitmap(new PixelSize(wide.Cols, wide.Rows), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            }
            using (var fb = _wideBitmap.Lock()) AvatarGlow.Paint(wide.Glow, fb.Address, fb.RowBytes, wide.Cols, wide.Rows);
            _wideShown = wide;
        }

        private void MergeUnion(AvatarGlowCells cells)
        {
            bool same = _union != null && _unionCols == cells.Cols && _unionRows == cells.Rows && _unionPad == cells.Pad
                && _unionCell == cells.Cell && _unionW == cells.SourceWidth && _unionH == cells.SourceHeight;
            bool grew = false;
            if (!same)
            {
                _union = (byte[])cells.Hit.Clone();
                (_unionCols, _unionRows, _unionPad, _unionCell, _unionW, _unionH) = (cells.Cols, cells.Rows, cells.Pad, cells.Cell, cells.SourceWidth, cells.SourceHeight);
                grew = true;
            }
            else
                for (int i = 0; i < _union!.Length; i++)
                    if (cells.Hit[i] != 0 && _union[i] == 0) { _union[i] = 255; grew = true; }
            if (!grew) return;
            UnionCells = new AvatarGlowCells
            {
                Cols = _unionCols, Rows = _unionRows, Pad = _unionPad, Cell = _unionCell, SourceWidth = _unionW, SourceHeight = _unionH,
                Hit = _union!, Mask = TubeArtMask.FromPixels(_union!, _unionCols, _unionRows, _unionCols, floor: 0, alphaOffset: 0, step: 1),
            };
            UnionCellsChanged?.Invoke();
        }

        /// <summary>Where the frame is drawn in this control (Image.Render's Uniform fit, centred).</summary>
        internal Rect FrameRect()
        {
            if (Source is not { } source || !(Bounds.Width > 0) || !(Bounds.Height > 0)) return default;
            var viewPort = new Rect(Bounds.Size);
            var scale = Stretch.CalculateScaling(Bounds.Size, source.Size, StretchDirection);
            var scaled = source.Size * scale;
            return viewPort.CenterRect(new Rect(scaled));
        }

        /// <summary>Draws the glow of the frame on show into <paramref name="context"/>, in this layer's own space
        /// (the underlay pushes this layer's transform first). Image.Render is sealed in Avalonia 12.</summary>
        internal void RenderGlow(DrawingContext context)
        {
            if (!HasGlow || _cells is not { } cells || FrameRect() is not { Width: > 0 } frame) return;
            var grid = cells.GridRect(frame);
            if (!HasPulseGlow)
            {
                context.DrawImage(_glowBitmap!, new Rect(0, 0, cells.Cols, cells.Rows), grid);
                return;
            }
            double a = GlowPulse;
            using (context.PushOpacity(1 - a))
                context.DrawImage(_glowBitmap!, new Rect(0, 0, cells.Cols, cells.Rows), grid);
            using (context.PushOpacity(a))
                context.DrawImage(_wideBitmap!, new Rect(0, 0, _wideShown!.Cols, _wideShown.Rows), _wideShown.GridRect(grid, cells.Cols, cells.Rows));
        }

        /// <summary>The sibling that paints this layer's glow under it.</summary>
        internal AvatarGlowUnderlay Underlay { get; }

        public AvatarGlowImage() => Underlay = new AvatarGlowUnderlay(this);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == OpacityProperty || change.Property == IsVisibleProperty || change.Property == RenderTransformProperty
                || change.Property == BoundsProperty || change.Property == SourceProperty)
                Underlay.Follow();
        }

        internal void ReleaseGlow()
        {
            _cells = null; UnionCells = null; _union = null;
            _glowBitmap?.Dispose(); _glowBitmap = null;
            _wideBitmap?.Dispose(); _wideBitmap = null; _wideShown = null; GlowPulse = 0;
            Underlay.InvalidateVisual();
            UnionCellsChanged?.Invoke();
        }
    }

    /// <summary>
    /// Paints an <see cref="AvatarGlowImage"/>'s baked glow just under it: a non-hit-testable sibling placed
    /// before the layer in its panel, filling the same cell. It draws through the layer's own transform
    /// (TransformToVisual) at the layer's opacity, so the glow moves, scales and crossfades with her frame
    /// exactly as WPF's Effect on the layer did.
    /// </summary>
    public sealed class AvatarGlowUnderlay : Control
    {
        private readonly AvatarGlowImage _layer;
        private Transform? _watched;

        /// <summary>--render-all (RenderProof): Rain's first pose (the shipped <c>avatar_pose1.png</c>) 320 DIP tall, with
        /// the resting glow an animated layer bakes (blur 10, opacity 0.6) painted under her. In the app the layer is this
        /// control's sibling; here it rides as the underlay's own visual child, so the glow and her frame draw together.</summary>
        internal AvatarGlowUnderlay() : this(new AvatarGlowImage { Width = 320, Height = 320, Stretch = Stretch.Uniform })
        {
            HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center;
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center;
            var art = global::ConditioningControlPanel.Avalonia.Helpers.ModArt.TryLoadBuiltIn("avatar_pose1.png");
            _layer.Source = art;
            VisualChildren.Add(_layer);
            LogicalChildren.Add(_layer);
            if (art is null || art.PixelSize.Width <= 0 || art.PixelSize.Height <= 0) return;
            var ps = art.PixelSize;
            using var staging = new WriteableBitmap(ps, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            byte[] px;
            int stride;
            using (var fb = staging.Lock())
            {
                art.CopyPixels(fb);
                stride = fb.RowBytes;
                px = new byte[stride * ps.Height];
                Marshal.Copy(fb.Address, px, 0, px.Length);
            }
            var dipPerPixel = Math.Min(320.0 / ps.Width, 320.0 / ps.Height);
            _layer.ShowGlow(AvatarGlow.Bake(px, ps.Width, ps.Height, stride, dipPerPixel, AvatarGlow.AnimatedBlurRadius, AvatarGlow.AnimatedOpacity));
        }

        internal AvatarGlowUnderlay(AvatarGlowImage layer)
        {
            _layer = layer;
            IsHitTestVisible = false;
            Focusable = false;
        }

        internal AvatarGlowImage Layer => _layer;

        /// <summary>Puts each animated layer's underlay right before it in its panel (once).</summary>
        internal static void Mount(AvatarGlowImage layer)
        {
            if (layer.Parent is not Panel panel || panel.Children.Contains(layer.Underlay)) return;
            panel.Children.Insert(panel.Children.IndexOf(layer), layer.Underlay);
            layer.Underlay.Margin = layer.Margin;
        }

        internal void Follow()
        {
            if (!ReferenceEquals(_watched, _layer.RenderTransform))
            {
                if (_watched != null) _watched.Changed -= OnTransformChanged;
                _watched = _layer.RenderTransform as Transform;
                if (_watched != null) _watched.Changed += OnTransformChanged;
            }
            InvalidateVisual();
        }

        private void OnTransformChanged(object? sender, EventArgs e) => InvalidateVisual();

        public override void Render(DrawingContext context)
        {
            if (!_layer.HasGlow || _layer.Opacity <= 0) return;
            if (_layer.TransformToVisual(this) is not { } m) return;
            using (context.PushTransform(m))
            using (context.PushOpacity(_layer.Opacity))
                _layer.RenderGlow(context);
        }
    }
}
