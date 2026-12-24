using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.UI;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Controls
{
    public readonly record struct VaultZone(Rect Bounds, Color Color, bool Diamond);

    public partial class AmbientFxCanvas
    {
        private struct VMote
        {
            public float X, Y, VX, VY, Life, Max, SizePx, Phase, PhaseSpd, Spin;
            public uint Rgb;
            public bool Diamond;
        }

        internal readonly record struct VaultSprite(float X, float Y, float Size, float Alpha, float Tilt, uint Rgb, bool Diamond, bool Glint);

        private VMote[] _vault = Array.Empty<VMote>();
        private int _vaultN;
        private float _vaultT;
        private VaultZone[] _vaultZones = Array.Empty<VaultZone>();

        /// <summary>Motes alive right now (tests).</summary>
        internal int VaultMoteCount => _vaultN;

        private bool VaultLayer => (_config.Layers & AmbientFxLayers.VaultMotes) != 0;

        /// <summary>Where the motes rise from. The page calls this after layout and on scroll, so the
        /// gold stays near the Basic cards and the cyan near the Prime ones.</summary>
        public void SetVaultZones(IReadOnlyList<VaultZone> zones)
        {
            var copy = new VaultZone[zones?.Count ?? 0];
            for (int i = 0; i < copy.Length; i++) copy[i] = zones![i];
            _vaultZones = copy;
        }

        /// <summary>The Reduced level may tick for this layer alone (the page starts no other layer then).</summary>
        private bool ReducedVaultMayRun() =>
            VaultLayer && Env.Level == MotionLevel.Reduced
            && Env.AllowAmbientMotion(_tier) && _particleBudget > 0;

        internal void StepVault(float dt)
        {
            if (!VaultLayer)
            {
                _vaultN = 0;
                return;
            }
            var level = Env.Level;
            int target = _fogOnly ? 0 : VaultMoteRules.Target(level, _liveBudget);
            if (_vault.Length < VaultMoteRules.Cap(MotionLevel.Full)) _vault = new VMote[VaultMoteRules.Cap(MotionLevel.Full)];

            float speed = (float)VaultMoteRules.SpeedScale(level);
            for (int i = _vaultN - 1; i >= 0; i--)
            {
                var m = _vault[i];
                m.X += m.VX * dt * speed;
                m.Y += m.VY * dt * speed;
                m.Phase += m.PhaseSpd * dt;
                m.Life -= dt;
                if (m.Life <= 0f || m.Y < -0.05f) _vault[i] = _vault[--_vaultN];
                else _vault[i] = m;
            }
            if (_vaultN > target) _vaultN = target;

            double every = 1.0 / Math.Max(0.001, VaultMoteRules.SpawnPerSecond(level));
            _vaultT = _vaultN >= target ? Math.Min(_vaultT + dt, (float)every) : _vaultT + dt;
            double w = Bounds.Width, h = Bounds.Height;
            if (w <= 1 || h <= 1) return;
            while (_vaultN < target && _vaultT > every)
            {
                _vaultT -= (float)every;
                SpawnVaultMote(w, h);
            }
        }

        private static readonly Color[] LooseHues =
        {
            Color.FromRgb(0xFF, 0xD2, 0x7A),   // gold
            Color.FromRgb(0x8C, 0xF0, 0xFF),   // ice cyan
            Color.FromRgb(0xD8, 0xC6, 0xFF),   // lilac
        };

        private void SpawnVaultMote(double w, double h)
        {
            Point at;
            Color c;
            bool diamond;
            if (_vaultZones.Length > 0 && _rng.NextDouble() < VaultMoteRules.ZoneShare)
            {
                var z = _vaultZones[_rng.Next(_vaultZones.Length)];
                var p = VaultMoteRules.SpawnOnRing(z.Bounds.X, z.Bounds.Y, z.Bounds.Width, z.Bounds.Height,
                    _rng.NextDouble(), _rng.NextDouble(), _rng.NextDouble());
                at = new Point(p.X, p.Y);
                c = z.Color;
                diamond = z.Diamond;
            }
            else
            {
                at = new Point(_rng.NextDouble() * w, h * (0.15 + _rng.NextDouble() * 0.85));
                int k = _rng.Next(LooseHues.Length);
                c = LooseHues[k];
                diamond = k == 1;
            }
            if (at.X < 0 || at.X > w || at.Y < 0 || at.Y > h) return;

            float life = (float)(VaultMoteRules.LifeMin + _rng.NextDouble() * (VaultMoteRules.LifeMax - VaultMoteRules.LifeMin));
            _vault[_vaultN++] = new VMote
            {
                X = (float)(at.X / w),
                Y = (float)(at.Y / h),
                VX = (float)((_rng.NextDouble() - 0.5) * 0.012),
                VY = -(float)(0.012 + _rng.NextDouble() * 0.030),
                Life = life, Max = life,
                SizePx = (float)(diamond ? 3.0 + _rng.NextDouble() * 3.5 : 2.2 + _rng.NextDouble() * 3.0),
                Phase = (float)(_rng.NextDouble() * Math.PI * 2),
                PhaseSpd = (float)(3.0 + _rng.NextDouble() * 5.0),
                Spin = (float)(_rng.NextDouble() * 0.6 - 0.3),
                Rgb = (uint)((c.R << 16) | (c.G << 8) | c.B),
                Diamond = diamond,
            };
        }

        private VaultSprite[]? CollectVault(float w, float h)
        {
            var sprites = new List<VaultSprite>(_vaultN);
            for (int i = 0; i < _vaultN; i++)
            {
                var m = _vault[i];
                float env = (float)Math.Sin(Math.PI * Math.Clamp(1.0 - m.Life / m.Max, 0.0, 1.0));
                float twinkle = 0.55f + 0.45f * (float)Math.Sin(m.Phase);
                float a = env * twinkle;
                if (a <= 0.01f) continue;
                sprites.Add(new VaultSprite(m.X * w, m.Y * h, m.SizePx, a, m.Spin * m.Phase * 0.15f, m.Rgb, m.Diamond, twinkle > 0.93f));
            }
            return sprites.Count == 0 ? null : sprites.ToArray();
        }

        /// <summary>The vault motes alone, in their own transparent layer (motes add to each other only).</summary>
        internal static void PaintVault(SKCanvas canvas, VaultSprite[] sprites, SKRect bounds)
        {
            canvas.SaveLayer(bounds, null);
            try { PaintVaultPlus(canvas, sprites); }
            finally { canvas.Restore(); }
        }

        /// <summary>The motes drawn with Plus straight onto the canvas's current layer: inside the shared additive
        /// layer they add light where they cross the fog and glow (WPF AmbientFxCanvas.cs:1226).</summary>
        internal static void PaintVaultPlus(SKCanvas canvas, VaultSprite[] sprites)
        {
            {
                var tints = new Dictionary<uint, SKColorFilter>();
                using var haloPaint = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
                using var shapePaint = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus, Style = SKPaintStyle.Fill };
                using var path = new SKPath();
                try
                {
                    foreach (var m in sprites)
                    {
                        if (!tints.TryGetValue(m.Rgb, out var filter))
                        {
                            filter = SKColorFilter.CreateBlendMode(
                                new SKColor((byte)(m.Rgb >> 16), (byte)(m.Rgb >> 8), (byte)m.Rgb), SKBlendMode.Modulate);
                            tints[m.Rgb] = filter;
                        }
                        float x = m.X, y = m.Y, s = m.Size;

                        haloPaint.ColorFilter = filter;
                        haloPaint.Color = SKColors.White.WithAlpha(VaultAlpha(0.42f * m.Alpha));
                        float hr = s * 2.1f;
                        canvas.DrawImage(DotSprite.Value, new SKRect(x - hr, y - hr, x + hr, y + hr), haloPaint);

                        shapePaint.Color = new SKColor((byte)(m.Rgb >> 16), (byte)(m.Rgb >> 8), (byte)m.Rgb, VaultAlpha(0.95f * m.Alpha));
                        if (m.Diamond)
                        {
                            float cos = (float)Math.Cos(m.Tilt), sin = (float)Math.Sin(m.Tilt);
                            float hw = s * 0.62f, hh = s;
                            path.Reset();
                            path.MoveTo(x - sin * hh, y - cos * hh);
                            path.LineTo(x + cos * hw, y - sin * hw);
                            path.LineTo(x + sin * hh, y + cos * hh);
                            path.LineTo(x - cos * hw, y + sin * hw);
                            path.Close();
                            canvas.DrawPath(path, shapePaint);
                        }
                        else
                        {
                            canvas.DrawCircle(x, y, s * 0.45f, shapePaint);
                        }

                        if (m.Glint)
                        {
                            float g = s * (m.Diamond ? 2.6f : 2.0f);
                            shapePaint.Color = SKColors.White.WithAlpha(VaultAlpha(0.75f * m.Alpha));
                            shapePaint.Style = SKPaintStyle.Stroke;
                            shapePaint.StrokeWidth = Math.Max(1f, s * 0.22f);
                            canvas.DrawLine(x - g, y, x + g, y, shapePaint);
                            canvas.DrawLine(x, y - g, x, y + g, shapePaint);
                            shapePaint.Style = SKPaintStyle.Fill;
                        }
                    }
                }
                finally
                {
                    foreach (var filter in tints.Values) filter.Dispose();
                }
            }
        }

        private static byte VaultAlpha(float a) => (byte)Math.Clamp(a * 255f, 0f, 255f);

        private static readonly ImmutablePen VaultGlintPen = new(Brushes.White, 1);

        private sealed class VaultDrawOp : ICustomDrawOperation
        {
            private readonly VaultSprite[] _sprites;
            public VaultDrawOp(Rect bounds, VaultSprite[] sprites) => (Bounds, _sprites) = (bounds, sprites);
            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }
            public void Render(ImmediateDrawingContext context)
            {
                var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (feature != null)
                {
                    using var lease = feature.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(lease.GrContext);
                    PaintVault(lease.SkCanvas, _sprites, new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height));
                    return;
                }
                var tints = new Dictionary<uint, (IImmutableBrush Halo, IImmutableBrush Core)>();
                foreach (var m in _sprites)
                {
                    if (!tints.TryGetValue(m.Rgb, out var tint))
                    {
                        var c = Color.FromRgb((byte)(m.Rgb >> 16), (byte)(m.Rgb >> 8), (byte)m.Rgb);
                        tints[m.Rgb] = tint = (
                            new ImmutableRadialGradientBrush(
                                new[] { new ImmutableGradientStop(0, c), new ImmutableGradientStop(1, Color.FromArgb(0, c.R, c.G, c.B)) },
                                radiusX: new RelativeScalar(0.5, RelativeUnit.Relative), radiusY: new RelativeScalar(0.5, RelativeUnit.Relative)),
                            new ImmutableSolidColorBrush(c));
                    }
                    float x = m.X, y = m.Y, s = m.Size;
                    using (context.PushOpacity(Math.Clamp(0.42 * m.Alpha, 0, 1), Bounds))
                        context.DrawEllipse(tint.Halo, null, new Point(x, y), s * 2.1, s * 2.1);
                    using (context.PushOpacity(Math.Clamp(0.95 * m.Alpha, 0, 1), Bounds))
                    {
                        if (m.Diamond)
                        {
                            var transform = Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateScale(0.62 * Math.Sqrt(2), Math.Sqrt(2))
                                * Matrix.CreateRotation(m.Tilt) * Matrix.CreateTranslation(x, y);
                            using (context.PushPreTransform(transform))
                                context.DrawRectangle(tint.Core, null, new Rect(-s / 2, -s / 2, s, s));
                        }
                        else context.DrawEllipse(tint.Core, null, new Point(x, y), s * 0.45, s * 0.45);
                    }
                    if (m.Glint)
                    {
                        double g = s * (m.Diamond ? 2.6 : 2);
                        double stroke = Math.Max(1, s * 0.22);
                        g /= stroke;
                        using (context.PushOpacity(Math.Clamp(0.75 * m.Alpha, 0, 1), Bounds))
                        using (context.PushPreTransform(Matrix.CreateScale(stroke, stroke) * Matrix.CreateTranslation(x, y)))
                        {
                            context.DrawLine(VaultGlintPen, new Point(-g, 0), new Point(g, 0));
                            context.DrawLine(VaultGlintPen, new Point(0, -g), new Point(0, g));
                        }
                    }
                }
            }
        }
    }
}
