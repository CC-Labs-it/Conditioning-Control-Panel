// PORTED from ConditioningControlPanel/AvatarTube/AvatarTubeWindow.Windowing.cs:1034-1160:
// measured mod-art alpha bounds (with stock fallback) and art-only right-dock mirroring (the drawn frame, or the 3D tube's layers).

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.AvatarTube
{
    /// <summary>Cached non-transparent column bounds for a tube frame bitmap (alpha &gt; 12,
    /// matching WPF Windowing.cs:1115). Keyed weakly per Bitmap so replaced mod bitmaps reclaim
    /// without pinning native memory.</summary>
    internal sealed class TubeArtColumnBounds
    {
        internal const byte AlphaThreshold = 12;
        internal const long MaxMeasuredPixels = 64_000_000L;

        public int MinCol { get; }
        public int MaxCol { get; }
        public bool HasArt => MaxCol >= 0;

        private TubeArtColumnBounds(int minCol, int maxCol)
        {
            MinCol = minCol;
            MaxCol = maxCol;
        }

        private static readonly ConditionalWeakTable<Bitmap, TubeArtColumnBounds> Cache = new();

        internal static bool IsWithinPixelLimit(int width, int height, long maxPixels = MaxMeasuredPixels) =>
            width > 0 && height > 0 && (long)width * height <= maxPixels;

        internal static bool HasValidFramebuffer(IntPtr address, int rowBytes, PixelSize size, int width, int height, int rowByteLength) =>
            address != IntPtr.Zero && rowBytes >= rowByteLength && size.Width >= width && size.Height >= height;

        internal static bool TryMeasure(Bitmap bitmap, out int minCol, out int maxCol, out bool cacheHit) =>
            TryMeasure(bitmap, MaxMeasuredPixels, out minCol, out maxCol, out cacheHit);

        internal static bool TryMeasure(Bitmap bitmap, long maxPixels, out int minCol, out int maxCol, out bool cacheHit)
        {
            minCol = maxCol = -1;
            cacheHit = false;
            if (Cache.TryGetValue(bitmap, out var cached))
            {
                cacheHit = true;
                minCol = cached.MinCol;
                maxCol = cached.MaxCol;
                return cached.HasArt;
            }

            try
            {
                var ps = bitmap.PixelSize;
                int pw = ps.Width, ph = ps.Height;
                if (!IsWithinPixelLimit(pw, ph, maxPixels)) return false;

                // Bgra8888 staging transcodes any decoder pixel format and disposes immediately.
                using var staging = new WriteableBitmap(ps, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                using var fb = staging.Lock();
                int rowByteLength = checked(pw * 4);
                if (!HasValidFramebuffer(fb.Address, fb.RowBytes, fb.Size, pw, ph, rowByteLength))
                    return false;
                bitmap.CopyPixels(fb);

                var row = new byte[rowByteLength];
                int min = int.MaxValue, max = -1;
                for (int y = 0; y < ph; y++)
                {
                    Marshal.Copy(fb.Address + (nint)y * fb.RowBytes, row, 0, row.Length);
                    for (int x = 0; x < pw; x++)
                    {
                        if (row[x * 4 + 3] <= AlphaThreshold) continue;
                        if (x < min) min = x;
                        if (x > max) max = x;
                    }
                }

                var entry = max < 0 ? new TubeArtColumnBounds(-1, -1) : new TubeArtColumnBounds(min, max);
                Cache.AddOrUpdate(bitmap, entry);
                minCol = entry.MinCol;
                maxCol = entry.MaxCol;
                return entry.HasArt;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "AvatarTube art bounds skipped");
                return false;
            }
        }
    }

    public partial class AvatarTubeWindow
    {
        private bool _tubeArtFlipped;
        internal bool IsTubeArtFlipped => _tubeArtFlipped;

        // Track layout and art changes that can alter measured insets or the avatar-centred flip axis.
        private (Rect, Rect, Matrix?, object?, Size, double, bool)? _lastArtLayout;

        private (Rect, Rect, Matrix?, object?, Size, double, bool) CaptureArtLayout() =>
            (_imgTubeFrame.Bounds, _avatarBorder.Bounds, _avatarBorder.RenderTransform?.Value,
             (object?)_imgTubeFrame.Source, ClientSize, DesktopScaling, _imgTubeFrame.IsVisible);

        private void OnTubeArtLayoutUpdated(object? sender, EventArgs e)
        {
            if (_avatarSetsClosed || PlatformImpl == null || !IsVisible) return;
            var layout = CaptureArtLayout();
            if (_lastArtLayout == layout) return;
            _lastArtLayout = layout;
            UpdatePosition();
        }

        /// <summary>Her centre in <paramref name="layer"/>'s own (untransformed) coordinates; the layer's centre
        /// when she has no layout yet (WPF Windowing.cs:1060-1078). The drawn frame and the 3D layers share her parent grid.</summary>
        private double TubeFlipAxis(Image layer)
        {
            try
            {
                if (_avatarBorder.Bounds.Width > 0 && layer.Parent is Visual parent
                    && _avatarBorder.TranslatePoint(new Point(_avatarBorder.Bounds.Width / 2, 0), parent) is { } center)
                    return center.X - layer.Bounds.X;
            }
            catch (Exception ex) { Log.Debug(ex, "AvatarTube flip axis fallback"); }
            return layer.Bounds.Width / 2;
        }

        /// <summary>True while the 3D tube's layers are drawn mirrored (a right dock, or the detach one-shot leaving one).</summary>
        internal bool IsTube3dArtFlipped => Tube3dBackImage.RenderTransform is ScaleTransform { ScaleX: < 0 };

        /// <summary>Docked on main's RIGHT, mirror the tube ART about her centre so cables plug into main while the
        /// avatar sprite, labels, arrows and bubble stay unflipped (WPF Windowing.cs:1036-1058). The art is the drawn
        /// frame, or the 3D tube's layers (back, steam, puff, glass) when that shows: every one of them mirrors about
        /// her centre, and her clip between them does not. <paramref name="holdTube3d"/> keeps the 3D layers mirrored
        /// while the user's detach one-shot leaves a right dock, so the pipes reel in from main's side; the one-shot's
        /// end lets them go (<see cref="ReleaseTube3dFlipHold"/>).</summary>
        private void ApplyTubeArtFlip(bool flip, bool holdTube3d = false)
        {
            _t3FlipHeld = !flip && holdTube3d && IsTube3dArtFlipped;
            _tubeArtFlipped = flip;
            FlipTubeLayer(_imgTubeFrame, flip);
            FlipTubeLayer(_imgTubeFront, flip);
            if (_t3FlipHeld) return;
            foreach (var layer in Tube3dLayers()) FlipTubeLayer(layer, flip);
        }

        /// <summary>The 3D layers drop a held mirror once the detach one-shot has landed or been cut.</summary>
        private void ReleaseTube3dFlipHold()
        {
            if (!_t3FlipHeld) return;
            _t3FlipHeld = false;
            foreach (var layer in Tube3dLayers()) FlipTubeLayer(layer, _tubeArtFlipped);
        }

        private Image[] Tube3dLayers() => new[] { Tube3dBackImage, Tube3dSteamImage, Tube3dPuffImage, SmokeImage, Tube3dGlassImage };

        private void FlipTubeLayer(Image layer, bool flip)
        {
            if (!flip)
            {
                if (layer.RenderTransform is ScaleTransform)
                {
                    layer.RenderTransform = null;
                    layer.RenderTransformOrigin = RelativePoint.Center;
                }
                return;
            }

            double cx = TubeFlipAxis(layer);
            if (layer.RenderTransform is ScaleTransform { ScaleX: -1, ScaleY: 1 }
                && layer.RenderTransformOrigin.Unit == RelativeUnit.Absolute
                && Math.Abs(layer.RenderTransformOrigin.Point.X - cx) < 0.5)
                return;

            layer.RenderTransformOrigin = new RelativePoint(cx, 0, RelativeUnit.Absolute);
            if (layer.RenderTransform is not ScaleTransform { ScaleX: -1, ScaleY: 1 })
                layer.RenderTransform = new ScaleTransform(-1, 1);
        }

        /// <summary>Transparent px left and right of her painted art inside the tube window (physical
        /// px), measured from the loaded tube frame bitmap and unioned with AvatarBorder. Returns
        /// false on null, hidden, empty or unreadable bitmaps so callers fall back to stock 239/353
        /// insets (WPF Windowing.cs:1086-1160).</summary>
        internal bool TryMeasureArtInsetsPx(out int leftInset, out int rightInset, out double axisPx)
        {
            leftInset = rightInset = 0;
            var tubePx = TubePixelSize;
            axisPx = tubePx.Width / 2.0;

            // The 3D tube measures its resting chamber (the state's back still and the glass, Stretch="Fill" on the
            // back layer's crop) in the drawing's place, so its pipes dock on main and a right dock gets its mirrored inset.
            bool t3 = _t3On && Tube3dBackImage.IsVisible;
            Image layer = t3 ? Tube3dBackImage : _imgTubeFrame;
            if (layer.Bounds.Width <= 0 || layer.Bounds.Height <= 0) return false;
            int minCol, maxCol;
            PixelSize ps;
            if (t3)
            {
                if (!TryMeasureTube3dColumns(out minCol, out maxCol, out ps)) return false;
            }
            else
            {
                if (_imgTubeFrame.Source is not Bitmap bitmap || !_imgTubeFrame.IsVisible) return false;
                if (!TubeArtColumnBounds.TryMeasure(bitmap, out minCol, out maxCol, out _)) return false;
                ps = bitmap.PixelSize;
            }

            try
            {
                if (ps.Width <= 0 || ps.Height <= 0) return false;

                // Stretch="Uniform", centred inside ImgTubeFrame; the 3D layers fill their crop (one scale per axis).
                double aw = layer.Bounds.Width, ah = layer.Bounds.Height;
                double sc = t3 ? aw / ps.Width : Math.Min(aw / ps.Width, ah / ps.Height);
                double offX = t3 ? 0 : (aw - ps.Width * sc) / 2.0;

                // Measure UNflipped: TranslatePoint goes through ImgTubeFrame's applied RenderTransform,
                // and a reflection about its applied origin is its own inverse (WPF Windowing.cs:1133-1139).
                double? appliedFlipAxis = layer.RenderTransform is ScaleTransform { ScaleX: < 0 }
                    ? layer.RenderTransformOrigin.ToPixels(layer.Bounds.Size).X
                    : null;
                double UnflipX(double x) => appliedFlipAxis is { } c ? 2 * c - x : x;

                var (coordRoot, ToWindowX) = WindowProjection(layer.Parent as Visual);

                var a = layer.TranslatePoint(new Point(UnflipX(offX + minCol * sc), ah / 2), coordRoot);
                var b = layer.TranslatePoint(new Point(UnflipX(offX + (maxCol + 1) * sc), ah / 2), coordRoot);
                if (a == null || b == null) return false;

                double ax = ToWindowX(a.Value.X), bx = ToWindowX(b.Value.X);
                double artL = Math.Min(ax, bx), artR = Math.Max(ax, bx);

                // Her own layer (drop shadow, emote art) can reach past the glass.
                if (_avatarBorder.Bounds.Width > 0
                    && _avatarBorder.TranslatePoint(default, coordRoot) is { } al
                    && _avatarBorder.TranslatePoint(new Point(_avatarBorder.Bounds.Width, 0), coordRoot) is { } ar)
                {
                    double alX = ToWindowX(al.X), arX = ToWindowX(ar.X);
                    artL = Math.Min(artL, Math.Min(alX, arX));
                    artR = Math.Max(artR, Math.Max(alX, arX));
                    axisPx = (alX + arX) / 2.0 * DesktopScaling;
                }

                leftInset = Math.Max(0, (int)Math.Floor(artL * DesktopScaling));
                rightInset = Math.Max(0, (int)Math.Floor(tubePx.Width - artR * DesktopScaling));
                return artR > artL;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "AvatarTube art bounds skipped");
                return false;
            }
        }

        /// <summary>Right after Show()/FitToScreen(), PlatformImpl.Resize is posted asynchronously so ClientSize and
        /// ContentViewbox still hold the XAML size (780x1080). Project through the unscaled design grid into the target
        /// (Width, Height) until ClientSize catches up. Hands back the root to translate into and its x projection.</summary>
        private (Visual Root, Func<double, double> ToWindowX) WindowProjection(Visual? designGrid)
        {
            bool pendingResize = designGrid != null
                && designGrid.Bounds.Width > 0 && designGrid.Bounds.Height > 0
                && !double.IsNaN(Width) && !double.IsNaN(Height) && Width > 0 && Height > 0
                && (Math.Abs(ClientSize.Width - Width) > 0.5 || Math.Abs(ClientSize.Height - Height) > 0.5);
            if (!pendingResize) return (this, static x => x);
            var gridSize = designGrid!.Bounds.Size;
            double layoutScale = LayoutHelper.GetLayoutScale(this);
            var target = UseLayoutRounding
                ? LayoutHelper.RoundLayoutSizeUp(new Size(Width, Height), layoutScale)
                : new Size(Width, Height);
            double viewScale = Math.Min(target.Width / gridSize.Width, target.Height / gridSize.Height);
            var arranged = new Size(gridSize.Width * viewScale, gridSize.Height * viewScale);
            if (UseLayoutRounding) arranged = LayoutHelper.RoundLayoutSizeUp(arranged, layoutScale);
            double viewOffX = (target.Width - arranged.Width) / 2.0;
            if (UseLayoutRounding) viewOffX = LayoutHelper.RoundLayoutValue(viewOffX, layoutScale);
            return (designGrid, x => viewOffX + x * viewScale);
        }

        /// <summary>Transparent px left and right of the name plate (TitleBox: name, level, Classic | 3D pill, hanger) in
        /// physical px. The plate is never mirrored and is wider than the 3D chamber, so a dock that keeps only the art
        /// on the monitor let its left end run off the screen (owner, 2026-12-11, 1680x1050 monitor, tube at x -157).
        /// WPF measures only the art and her own layer (Windowing.cs:1086-1160), and its plate is wider than its art too.
        /// False while the plate is hidden or not laid out.</summary>
        internal bool TryMeasurePlateInsetsPx(out int leftInset, out int rightInset)
        {
            leftInset = rightInset = 0;
            try
            {
                if (this.FindControl<Border>("TitleBox") is not { } plate || !plate.IsEffectivelyVisible
                    || plate.Opacity <= 0 || plate.Bounds.Width <= 0) return false;
                var (root, toWindowX) = WindowProjection(_imgTubeFrame.Parent as Visual);
                if (plate.TranslatePoint(default, root) is not { } a
                    || plate.TranslatePoint(new Point(plate.Bounds.Width, 0), root) is not { } b) return false;
                double l = Math.Min(toWindowX(a.X), toWindowX(b.X)), r = Math.Max(toWindowX(a.X), toWindowX(b.X));
                if (r <= l) return false;
                leftInset = Math.Max(0, (int)Math.Floor(l * DesktopScaling));
                rightInset = Math.Max(0, (int)Math.Floor(TubePixelSize.Width - r * DesktopScaling));
                return true;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "AvatarTube plate bounds skipped");
                return false;
            }
        }

        /// <summary>The 3D chamber's painted columns: the union of the current state's back still and the glass
        /// (both on the crop's pixel grid). False while neither has art, so the stock insets stay.</summary>
        private bool TryMeasureTube3dColumns(out int minCol, out int maxCol, out PixelSize size)
        {
            minCol = int.MaxValue; maxCol = -1; size = default;
            foreach (var name in new[] { Tube3dStillName(_t3Detached), "glass.png" })
            {
                if (Tube3dBitmap(name) is not { } art || !TubeArtColumnBounds.TryMeasure(art, out int lo, out int hi, out _)) continue;
                if (size == default) size = art.PixelSize;
                else if (size != art.PixelSize) continue;   // a layer on another grid would not line up
                minCol = Math.Min(minCol, lo);
                maxCol = Math.Max(maxCol, hi);
            }
            return maxCol >= 0;
        }
    }
}
