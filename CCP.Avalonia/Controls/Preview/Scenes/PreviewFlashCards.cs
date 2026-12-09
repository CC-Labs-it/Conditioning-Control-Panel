using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Flash;
using SkiaSharp;

namespace ConditioningControlPanel.Controls.Preview.Scenes
{
    /// <summary>
    /// The flash pictures of the Flash preview, the Avalonia stand-in for WPF's <c>FlashLayer</c> (which the WPF
    /// scene steps on a private engine). This head shows each real flash in its own window built of Avalonia
    /// controls (<c>FlashOverlayWindow</c>), which cannot draw into the preview's Skia slice, so this draws the
    /// card the way WPF's layer and that window both do, ported from WPF 7.4.5
    /// Services/Compositor/FlashLayer.cs (Update, Render, DrawSparks, DrawGlitch, DrawShards): the picture
    /// inside its glow pad on a pink halo with the corner radius, or on the black backing without the glow;
    /// the motion, the pop exits and Shatter are all Core's own math (<see cref="FlashMotion"/>,
    /// <see cref="FlashExit"/>, <see cref="FlashShatter"/>), stepped and sampled exactly as WPF does.
    /// What a preview never has is left out: Flicker Deck, the bubble entrance, the Whirlpool, the gaze dwell,
    /// Natasha's cue and the online picture credit (the pictures are fake, drawn in code by <see cref="PreviewPictures"/>).
    /// </summary>
    internal sealed class PreviewFlashCards
    {
        /// <summary>One picture; the field names are WPF <c>FlashLayer.FlashItem</c>'s, so the scene reads as WPF's.</summary>
        internal sealed class FlashItem
        {
            internal SKImage? Image;
            /// <summary>The bookkeeping rect (glow pad included), slice DIPs.</summary>
            public float X, Y, W, H;
            public float PaddingPx, CornerRadiusPx;
            public double Opacity;
            public FlashMotionState? Motion;
            public FlashShatterState? Shatter;
            public FlashExitState? Exit;
            internal bool HasGlow;
            internal SKColor GlowColor;
            internal float GlowSigmaPx;
            internal double GlowOpacity;
            internal SKMaskFilter? BlurCache;
            internal float BlurCacheSigma = -1f;

            internal void Release()
            {
                Image?.Dispose();
                Image = null;
                BlurCache?.Dispose();
                BlurCache = null;
            }
        }

        private static readonly SKColor SparkPink = new(0xFF, 0x69, 0xB4);

        private readonly List<FlashItem> _items = new();
        private readonly SKPaint _imagePaint = new() { FilterQuality = SKFilterQuality.Low, IsAntialias = true };
        private readonly SKPaint _fillPaint = new() { IsAntialias = true };

        internal IReadOnlyList<FlashItem> Items => _items;

        /// <summary>A new picture; the list takes ownership of <paramref name="image"/>.</summary>
        internal FlashItem Spawn(SKImage image, float x, float y, float w, float h, float paddingPx, float cornerRadiusPx,
            SKColor glowColor, float glowSigmaPx, double glowOpacity, FlashMotionState? motion = null)
        {
            var item = new FlashItem
            {
                Image = image, X = x, Y = y, W = w, H = h, Motion = motion, PaddingPx = paddingPx, CornerRadiusPx = cornerRadiusPx,
                HasGlow = glowSigmaPx > 0, GlowColor = glowColor, GlowSigmaPx = glowSigmaPx, GlowOpacity = glowOpacity, Opacity = 1,
            };
            _items.Add(item);
            return item;
        }

        /// <summary>WPF FlashLayer.BeginShatter: the shards fall from where the picture is drawn; no shards = the plain cut.</summary>
        internal void BeginShatter(FlashItem item, FlashShatterState shatter)
        {
            if (item.Image == null || shatter.Done || shatter.Shards.Length == 0) { Remove(item); return; }
            item.Shatter = shatter;
            if (item.Motion is { Style: FlashMotionStyle.Pendulum } pend)
                FlashShatter.TakeOverHangingRect(shatter, pend.PivotX, pend.PivotY, pend.Rope, pend.AngleRad, pend.MediaW, pend.MediaH);
            else
                FlashShatter.TakeOverDrawnRect(shatter, item.X, item.Y, item.W, item.H);
        }

        /// <summary>WPF FlashLayer.BeginExit: a popped picture plays its leave animation, then goes.</summary>
        internal void BeginExit(FlashItem item, FlashExitState exit)
        {
            if (item.Image == null || item.Opacity <= 0) { Remove(item); return; }
            item.Exit = exit;
        }

        internal void Remove(FlashItem item)
        {
            item.Release();
            _items.Remove(item);
        }

        internal void Clear()
        {
            foreach (var item in _items) item.Release();
            _items.Clear();
        }

        /// <summary>WPF FlashLayer.Update, the parts a preview card has: shatter, exit, then motion.</summary>
        internal void Update(double dt)
        {
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                var item = _items[i];
                if (item.Shatter is { } shatter)
                {
                    FlashShatter.Step(shatter, dt);
                    if (shatter.Done) { item.Release(); _items.RemoveAt(i); }
                    continue;
                }
                if (item.Exit is { } exit)
                {
                    FlashExit.Step(exit, dt);
                    if (exit.Done) { item.Release(); _items.RemoveAt(i); }
                    continue;
                }
                if (item.Motion != null && FlashMotion.Step(item.Motion, dt))
                {
                    var m = item.Motion;
                    item.X = (float)m.X; item.Y = (float)m.Y; item.W = (float)m.W; item.H = (float)m.H;
                }
            }
        }

        /// <summary>WPF FlashLayer.Render for a plain, moving, leaving or breaking card.</summary>
        internal void Render(SKCanvas canvas, SKRect bounds)
        {
            foreach (var item in _items)
            {
                var image = item.Image;
                if (image == null || item.Opacity <= 0) continue;
                var rect = new SKRect(item.X, item.Y, item.X + item.W, item.Y + item.H);

                if (item.Shatter is { } shatter) { DrawShards(canvas, item, shatter, image); continue; }
                if (item.Exit == null && !rect.IntersectsWith(bounds)) continue;

                FlashExitSample? exit = item.Exit is { } exitState ? FlashExit.Sample(exitState) : null;
                var alpha = (byte)Math.Clamp(item.Opacity * (exit?.Alpha ?? 1.0) * 255, 0, 255);
                if (alpha == 0 && item.Exit != null) { DrawSparks(canvas, item); continue; }

                int saves = canvas.Save();
                if (item.Motion is { Style: FlashMotionStyle.Pendulum } pend)
                {
                    canvas.RotateDegrees((float)(pend.AngleRad * 180.0 / Math.PI), (float)pend.PivotX, (float)pend.PivotY);
                    float cx = (float)pend.PivotX, cy = (float)(pend.PivotY + pend.Rope);
                    float hw = (float)(pend.MediaW / 2.0), hh = (float)(pend.MediaH / 2.0);
                    rect = new SKRect(cx - hw, cy - hh, cx + hw, cy + hh);
                }
                if (exit is { } ex)
                {
                    var px = rect.MidX;
                    var py = rect.Top + (float)(rect.Height * ex.PivotY);
                    canvas.Translate(px, py + (float)(ex.OffsetY * rect.Height));
                    if (ex.RotationDeg != 0) canvas.RotateDegrees((float)ex.RotationDeg);
                    canvas.Scale((float)Math.Max(0.0001, ex.ScaleX), (float)Math.Max(0.0001, ex.ScaleY));
                    canvas.Translate(-px, -py);
                }

                var inner = new SKRect(rect.Left + item.PaddingPx, rect.Top + item.PaddingPx, rect.Right - item.PaddingPx, rect.Bottom - item.PaddingPx);
                var fit = UniformFit(image.Width, image.Height, inner);
                if (item.HasGlow)
                {
                    // Halo: a blurred round-rect behind the picture (the window's BoxShadow on the glow card).
                    var q = MathF.Round(item.GlowSigmaPx * 2f) / 2f;
                    if (item.BlurCache == null || Math.Abs(q - item.BlurCacheSigma) > 0.01f)
                    {
                        item.BlurCache?.Dispose();
                        item.BlurCache = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, Math.Max(0.5f, q));
                        item.BlurCacheSigma = q;
                    }
                    _fillPaint.MaskFilter = item.BlurCache;
                    _fillPaint.Color = item.GlowColor.WithAlpha((byte)Math.Clamp(item.GlowOpacity * item.Opacity * 255, 0, 255));
                    canvas.DrawRoundRect(new SKRoundRect(fit, item.CornerRadiusPx), _fillPaint);
                    _fillPaint.MaskFilter = null;
                    canvas.ClipRoundRect(new SKRoundRect(fit, item.CornerRadiusPx), antialias: true);
                }
                else
                {
                    // No glow: the black backing behind the picture, rounded with it when the corners are.
                    _fillPaint.Color = new SKColor(0, 0, 0, alpha);
                    if (item.CornerRadiusPx > 0)
                    {
                        canvas.DrawRoundRect(new SKRoundRect(inner, item.CornerRadiusPx), _fillPaint);
                        canvas.ClipRoundRect(new SKRoundRect(fit, item.CornerRadiusPx), antialias: true);
                    }
                    else canvas.DrawRect(inner, _fillPaint);
                }

                _imagePaint.Color = new SKColor(255, 255, 255, alpha);
                if (exit is { Glitch: > 0 } && item.Exit is { } glitchState) DrawGlitch(canvas, image, fit, alpha, glitchState, exit.Value.Glitch);
                else canvas.DrawImage(image, fit, _imagePaint);
                if (exit is { Whiten: > 0 } lit)
                {
                    // TV off: the picture burns bright as it collapses to its line.
                    _fillPaint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(lit.Whiten * alpha, 0, 255));
                    canvas.DrawRoundRect(new SKRoundRect(fit, item.CornerRadiusPx), _fillPaint);
                }
                canvas.RestoreToCount(saves);
                if (item.Exit != null) DrawSparks(canvas, item);
            }
        }

        /// <summary>Pop's spray of pink sparks around the picture's box.</summary>
        private void DrawSparks(SKCanvas canvas, FlashItem item)
        {
            if (item.Exit is not { } exit) return;
            int n = FlashExit.SparkCount(exit);
            if (n == 0) return;
            float cx = item.X + item.W / 2, cy = item.Y + item.H / 2, half = Math.Max(item.W, item.H) / 2;
            for (int i = 0; i < n; i++)
            {
                var sp = FlashExit.Spark(exit, i);
                if (sp.Alpha <= 0 || sp.RadiusPx <= 0.2) continue;
                _fillPaint.Color = SparkPink.WithAlpha((byte)Math.Clamp(sp.Alpha * 255, 0, 255));
                canvas.DrawCircle(cx + (float)(sp.Dx * sp.Distance * half), cy + (float)(sp.Dy * sp.Distance * half), (float)sp.RadiusPx, _fillPaint);
            }
        }

        /// <summary>Glitch exit: the picture in sideways-knocked slices plus a red and a cyan ghost pulled apart.</summary>
        private void DrawGlitch(SKCanvas canvas, SKImage image, SKRect fit, byte alpha, FlashExitState state, double amount)
        {
            const int slices = 7;
            float split = (float)(amount * 0.04 * fit.Width);
            if (split > 0.5f)
            {
                using var red = SKColorFilter.CreateBlendMode(new SKColor(255, 40, 90, (byte)(alpha / 2)), SKBlendMode.Modulate);
                using var cyan = SKColorFilter.CreateBlendMode(new SKColor(40, 230, 255, (byte)(alpha / 2)), SKBlendMode.Modulate);
                _imagePaint.ColorFilter = red;
                canvas.DrawImage(image, new SKRect(fit.Left - split, fit.Top, fit.Right - split, fit.Bottom), _imagePaint);
                _imagePaint.ColorFilter = cyan;
                canvas.DrawImage(image, new SKRect(fit.Left + split, fit.Top, fit.Right + split, fit.Bottom), _imagePaint);
                _imagePaint.ColorFilter = null;
            }
            _imagePaint.Color = new SKColor(255, 255, 255, alpha);
            for (int k = 0; k < slices; k++)
            {
                float t0 = (float)k / slices, t1 = (float)(k + 1) / slices;
                var src = new SKRect(0, image.Height * t0, image.Width, image.Height * t1);
                float dx = (float)(FlashExit.SliceOffset(state, k) * fit.Width);
                canvas.DrawImage(image, src, new SKRect(fit.Left + dx, fit.Top + fit.Height * t0, fit.Right + dx, fit.Top + fit.Height * t1), _imagePaint);
            }
        }

        /// <summary>A broken picture: each shard a sub-rect of the picture at its offset, turned about its own centre.
        /// No halo and no corner radius (a break is no longer a card); a non-glow picture keeps its black backing.</summary>
        private void DrawShards(SKCanvas canvas, FlashItem item, FlashShatterState shatter, SKImage image)
        {
            var rect = new SKRect((float)shatter.RectX, (float)shatter.RectY, (float)(shatter.RectX + shatter.RectW), (float)(shatter.RectY + shatter.RectH));
            int saves = canvas.Save();
            if (shatter.FrozenAngleRad != 0)
                canvas.RotateDegrees((float)(shatter.FrozenAngleRad * 180.0 / Math.PI), (float)shatter.PivotX, (float)shatter.PivotY);
            var inner = new SKRect(rect.Left + item.PaddingPx, rect.Top + item.PaddingPx, rect.Right - item.PaddingPx, rect.Bottom - item.PaddingPx);
            var fit = UniformFit(image.Width, image.Height, inner);
            if (fit.Width > 0 && fit.Height > 0)
                foreach (var shard in shatter.Shards)
                {
                    var a = shard.Alpha * item.Opacity;
                    if (a <= 0) continue;
                    float dx = (float)shard.Dx, dy = (float)shard.Dy;
                    var dest = new SKRect(fit.Left + (float)(shard.U0 * fit.Width) + dx, fit.Top + (float)(shard.V0 * fit.Height) + dy,
                        fit.Left + (float)(shard.U1 * fit.Width) + dx, fit.Top + (float)(shard.V1 * fit.Height) + dy);
                    if (dest.Width <= 0 || dest.Height <= 0) continue;
                    var src = new SKRect((float)(shard.U0 * image.Width), (float)(shard.V0 * image.Height),
                        (float)(shard.U1 * image.Width), (float)(shard.V1 * image.Height));
                    var shardAlpha = (byte)Math.Clamp(a * 255, 0, 255);
                    int shardSaves = canvas.Save();
                    canvas.RotateDegrees((float)(shard.AngleRad * 180.0 / Math.PI), dest.MidX, dest.MidY);
                    if (!item.HasGlow)
                    {
                        _fillPaint.Color = new SKColor(0, 0, 0, shardAlpha);
                        canvas.DrawRect(dest, _fillPaint);
                    }
                    _imagePaint.Color = new SKColor(255, 255, 255, shardAlpha);
                    canvas.DrawImage(image, src, dest, _imagePaint);
                    canvas.RestoreToCount(shardSaves);
                }
            canvas.RestoreToCount(saves);
        }

        private static SKRect UniformFit(int srcW, int srcH, SKRect dest)
        {
            if (srcW <= 0 || srcH <= 0 || dest.Width <= 0 || dest.Height <= 0) return dest;
            var ratio = Math.Min(dest.Width / srcW, dest.Height / srcH);
            float w = srcW * ratio, h = srcH * ratio;
            var x = dest.Left + (dest.Width - w) / 2f;
            var y = dest.Top + (dest.Height - h) / 2f;
            return new SKRect(x, y, x + w, y + h);
        }
    }
}
