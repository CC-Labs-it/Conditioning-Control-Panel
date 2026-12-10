using System;
using System.Collections.Generic;
using Avalonia.Platform;
using ConditioningControlPanel.SuperCore;
using SkiaSharp;

namespace ConditioningControlPanel.Controls.Preview.Scenes
{
    /// <summary>
    /// The plain glass bubble of the Bubbles and Bubble Count previews, the Avalonia stand-in for WPF's
    /// <c>BubbleLayer</c> (which the WPF scenes step on a private engine). This head draws its real bubbles
    /// with an Avalonia <c>DrawingContext</c> inside a window per screen (<c>BubbleOverlayWindow.Layer.Render</c>
    /// in Views/Overlays), which cannot paint into the preview's Skia slice, so this draws the same
    /// three things that layer draws for an unskinned ambient bubble, with the same numbers: the shipped
    /// <c>bubble.png</c> (never a mod's or a skin's) at the bubble's size, scaled about its centre by the pop
    /// grow and the Froth squash (q wide, 2 - q tall); the gradient disc with a white 2 DIP ring when the
    /// sprite will not load; and the Froth rim of a ripe bubble, a 7 DIP gold band at 35 % under a 3 DIP gold
    /// line at radius size x <see cref="FrothRules.GlassOfSprite"/>, at 235/255 of the rim.
    /// </summary>
    internal sealed class PreviewBubbleGlass
    {
        /// <summary>One bubble; the field names are WPF <c>BubbleLayer.BubbleItem</c>'s, so the scenes read as WPF's.</summary>
        internal sealed class BubbleItem
        {
            public double CenterXPx, CenterYPx;
            public float SizeDip, HitSizeDip;
            public float Opacity, Scale = 1f;
            /// <summary>Super Froth: grown by merges (1 = its own size), the rim's strength 0..1, the merge wobble.</summary>
            public float FrothScale = 1f, FrothRim, FrothSquash = 1f;
            public double FrothTime;
        }

        private static readonly SKColor FrothGold = new(255, 215, 0);
        private static SKImage? _sprite;
        private static bool _spriteTried;

        private readonly List<BubbleItem> _items = new();
        private readonly SKPaint _img = new() { IsAntialias = true };
        private readonly SKPaint _fill = new() { IsAntialias = true };
        private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };

        internal IReadOnlyList<BubbleItem> Items => _items;

        internal BubbleItem Add(BubbleItem item) { _items.Add(item); return item; }
        internal void Remove(BubbleItem item) => _items.Remove(item);
        internal void Clear() => _items.Clear();

        /// <summary>The shipped glass sprite off this head's own asset, decoded once at 256 px and never freed.
        /// Null (no Avalonia asset loader, a broken file) = the gradient disc.</summary>
        internal static SKImage? GlassSprite()
        {
            if (_spriteTried) return _sprite;
            _spriteTried = true;
            try
            {
                // Shipped media sits loose under Resources/ since the shipped-assets change (#6500).
                using var stream = global::ConditioningControlPanel.Avalonia.Helpers.ShippedAsset.TryOpen("bubble.png");
                if (stream == null) return null;
                using var full = SKBitmap.Decode(stream);
                if (full == null) return null;
                using var small = full.Width > 256
                    ? full.Resize(new SKImageInfo(256, Math.Max(1, full.Height * 256 / full.Width), SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High)
                    : full.Copy(SKColorType.Bgra8888);
                _sprite = small == null ? null : SKImage.FromBitmap(small);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug("Bubbles preview sprite: {E}", ex.Message);
                _sprite = null;
            }
            return _sprite;
        }

        internal void Render(SKCanvas canvas, SKRect visible)
        {
            var sprite = GlassSprite();
            foreach (var item in _items)
            {
                if (item.Opacity <= 0.003f) continue;
                float cx = (float)item.CenterXPx, cy = (float)item.CenterYPx;
                float reach = item.SizeDip * Math.Max(1f, item.Scale) * 0.75f * Math.Max(1f, item.FrothScale) + 20f;
                if (cx + reach < visible.Left || cx - reach > visible.Right || cy + reach < visible.Top || cy - reach > visible.Bottom) continue;

                byte ga = (byte)Math.Clamp(item.Opacity * 255f, 0, 255);
                float size = item.SizeDip, s = item.Scale * item.FrothScale, q = item.FrothSquash;
                int saved = canvas.Save();
                canvas.Translate(cx, cy);
                canvas.Scale(s * q, s * (2f - q));
                canvas.Translate(-cx, -cy);
                if (sprite != null)
                {
                    _img.Color = SKColors.White.WithAlpha(ga);
                    canvas.DrawImage(sprite, new SKRect(cx - size / 2, cy - size / 2, cx + size / 2, cy + size / 2), _img);
                }
                else
                {
                    float r = Math.Max(1f, size / 2 - 5);
                    _fill.Shader = SKShader.CreateRadialGradient(new SKPoint(cx, cy), r,
                        new[] { new SKColor(200, 220, 255, 180), new SKColor(255, 255, 255, 80) }, null, SKShaderTileMode.Clamp);
                    _fill.Color = SKColors.White.WithAlpha(ga);
                    canvas.DrawCircle(cx, cy, r, _fill);
                    _fill.Shader?.Dispose();
                    _fill.Shader = null;
                    _stroke.StrokeWidth = 2f;
                    _stroke.Color = SKColors.White.WithAlpha(ga);
                    canvas.DrawCircle(cx, cy, r, _stroke);
                }
                if (item.FrothRim > 0.003f)
                {
                    float rr = size * (float)FrothRules.GlassOfSprite;
                    byte a = (byte)Math.Clamp(item.FrothRim * item.Opacity * 235f, 0f, 255f);
                    _stroke.Color = FrothGold.WithAlpha((byte)(a * 0.35f));
                    _stroke.StrokeWidth = 7f;
                    canvas.DrawCircle(cx, cy, rr, _stroke);
                    _stroke.Color = FrothGold.WithAlpha(a);
                    _stroke.StrokeWidth = 3f;
                    canvas.DrawCircle(cx, cy, rr, _stroke);
                }
                canvas.RestoreToCount(saved);
            }
        }
    }
}
