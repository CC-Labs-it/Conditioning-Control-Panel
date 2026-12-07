using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ConditioningControlPanel.BubbleCore;
using ConditioningControlPanel.Services;
using Serilog;
using SkiaSharp;
using MotionLevel = ConditioningControlPanel.Models.MotionLevel;

namespace ConditioningControlPanel.Avalonia.Views.Overlays
{
    /// <summary>
    /// WPF Services/Compositor/BubbleLayer.Skins.cs: bubble skins on the field. A skinned bubble draws its skin
    /// inside the glass (riding the sprite's scale, Froth size and squash), and its pop hands a burst to this
    /// list that outlives the bubble. Shapes and motion come from Core <see cref="BubbleSkins"/>; this file only
    /// draws, through a Skia lease (Avalonia's stand-in for WPF's SKCanvas layer). UI thread, except the painter,
    /// which runs on the render thread under its own lock.
    /// </summary>
    internal static partial class BubbleOverlay
    {
        /// <summary>WPF GlassOfHalf: glass radius as a share of half the sprite side (736 of 1024 px on bubble.png).</summary>
        internal const float GlassOfHalf = 0.72f;
        /// <summary>WPF MaxLiveSkinBursts: a newer pop retires the oldest.</summary>
        internal const int MaxLiveSkinBursts = 12;
        private static int s_skinSeq;

        /// <summary>The skins this head draws.
        /// shortcut: only Baubles is painted here; the shop skins (Champagne, Heart, Spiral, Marble, Disco, Frost)
        /// keep the soap look until their WPF BubbleLayer.Skins.*.cs painters are ported.</summary>
        internal static bool DrawnHere(string? skin) => skin == BubbleSkinIds.Baubles;

        internal sealed class SkinFx
        {
            public int Screen;
            /// <summary>Centre in global DIPs and the glass radius in DIPs at the pop.</summary>
            public double X, Y, R;
            public long StartMs;
            public string Skin = BubbleSkinIds.Soap;
            public int Seed;
            public float Pre, Life;
            public double BodySeconds, Motion;
            public bool Gentle;
            public SkinParticle[] Parts = Array.Empty<SkinParticle>();
            public int Count;
        }

        internal static readonly List<SkinFx> SkinBursts = new();
        internal static readonly SkinPainter SkinPaint = new();

        /// <summary>WPF BubbleService.cs:1310 and :3306-3308: a new ambient bubble wears the worn skin, only on the
        /// plain glass sprite (no variant art, no picture face). Soap or a skin not drawn here leaves it as it was.</summary>
        internal static void ApplySkin(AmbientBubble b, string? skin)
        {
            if (!DrawnHere(skin) || VariantImage(b.Spec) != null || b.Spec?.IsTease == true) return;
            b.Skin = skin;
            b.SkinSeed = unchecked(Environment.TickCount * 31 + ++s_skinSeq * 7919);
            b.SkinStartMs = Environment.TickCount64;
        }

        /// <summary>WPF SkinMotion: MotionFx (Gentle visuals included) as a scale: Full 1, Reduced half, Off a still frame.</summary>
        internal static double SkinMotion() => global::ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.Level switch
        {
            MotionLevel.Off => 0,
            MotionLevel.Reduced => .5,
            _ => 1,
        };

        /// <summary>WPF AddSkinBurst: the bubble started its pop, its burst joins once. Off motion bursts nothing.</summary>
        internal static void AddSkinBurst(AmbientBubble b)
        {
            if (b.Skin == null || b.SkinBurst) return;
            b.SkinBurst = true;
            double r = b.Size * .5 * b.FrothScale * GlassOfHalf * Math.Max(1, b.Scale);
            var parts = new SkinParticle[BubbleSkins.BurstCapacity];
            double motion = SkinMotion();
            bool gentle = global::ConditioningControlPanel.Services.Safety.GentleVisuals.On;
            int n = BubbleSkins.Burst(b.Skin, b.SkinSeed, r * ScaleFor(b), motion, parts, gentle);
            if (n == 0) return;
            if (SkinBursts.Count >= MaxLiveSkinBursts) SkinBursts.RemoveAt(0);
            long now = Environment.TickCount64;
            float pre = (float)BubbleSkins.PreBurst(b.Skin, gentle);
            SkinBursts.Add(new SkinFx
            {
                Screen = b.Screen, X = b.CenterX, Y = b.CenterY, R = r, StartMs = now, Parts = parts, Count = n,
                Life = pre + BubbleSkins.LifeOf(new ReadOnlySpan<SkinParticle>(parts, 0, n)),
                Skin = b.Skin, Seed = b.SkinSeed, Pre = pre, Motion = motion, Gentle = gentle,
                BodySeconds = (now - b.SkinStartMs) / 1000.0,
            });
            // A skin with a pre-burst takes over drawing the dying bubble; game logic is not delayed.
            if (pre > 0) b.SkinBodyHanded = true;
        }

        /// <summary>One field step: a real pop hands its burst over (a defuse deflate or a treat dissolve does not,
        /// WPF SyncLayerItem :3329-3330); finished bursts leave.</summary>
        internal static void StepSkins()
        {
            foreach (var b in Field.Bubbles)
                if (b.Skin != null && b.Popping && !b.Deflating && !b.Dissolving) AddSkinBurst(b);
            long now = Environment.TickCount64;
            SkinBursts.RemoveAll(fx => (now - fx.StartMs) / 1000.0 >= fx.Life);
        }

        /// <summary>WPF ClearSkinFx: panic, Stop or Clear, every skin burst goes at once.</summary>
        internal static void ClearSkinFx() => SkinBursts.Clear();

        internal static bool HasSkinFx(int screen)
        {
            foreach (var fx in SkinBursts) if (fx.Screen == screen) return true;
            return false;
        }

        /// <summary>One skin draw recorded on the UI thread, painted on the render thread with the values of that frame.</summary>
        internal sealed class SkinOp : ICustomDrawOperation
        {
            private readonly SkinFx? _fx;
            private readonly string _skin;
            private readonly int _seed;
            private readonly double _seconds, _motion;
            private readonly float _cx, _cy, _r;

            /// <summary>The living bubble's skin at (cx, cy), glass radius r, in the pushed bubble transform.</summary>
            public SkinOp(string skin, int seed, double seconds, double motion, double cx, double cy, double r)
            {
                (_skin, _seed, _seconds, _motion, _cx, _cy, _r) = (skin, seed, seconds, motion, (float)cx, (float)cy, (float)r);
                Bounds = new Rect(cx - r * 2, cy - r * 2, r * 4, r * 4);
            }

            /// <summary>A pop burst <paramref name="age"/> seconds in, at window DIPs (cx, cy) and radius r.</summary>
            public SkinOp(SkinFx fx, double age, double cx, double cy, double r, Rect bounds)
            {
                (_fx, _skin, _seed, _seconds, _motion, _cx, _cy, _r) = (fx, fx.Skin, fx.Seed, age, fx.Motion, (float)cx, (float)cy, (float)r);
                Bounds = bounds;
            }

            public Rect Bounds { get; }
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
                if (feature == null) return;
                using var lease = feature.Lease();
                try { Paint(lease.SkCanvas, (float)lease.CurrentOpacity); }
                catch (Exception ex) { Log.Debug("Bubble skin: draw failed: {E}", ex.Message); }
            }

            internal void Paint(SKCanvas c, float alpha)
            {
                lock (SkinPaint)
                {
                    if (_fx == null) SkinPaint.DrawInterior(c, _skin, _seed, _seconds, _motion, _cx, _cy, _r, alpha);
                    else if (_seconds < _fx.Pre)
                        SkinPaint.DrawDying(c, _skin, _seed, _fx.BodySeconds + _seconds, _motion, _seconds / _fx.Pre, _cx, _cy, _r);
                    else SkinPaint.DrawBurst(c, new ReadOnlySpan<SkinParticle>(_fx.Parts, 0, _fx.Count), _seconds - _fx.Pre, _cx, _cy, _r, alpha);
                }
            }
        }

        /// <summary>WPF SkinPainter: the Skia draw of a skin, apart from the field so a test can render it offscreen.
        /// Paints, the path and the prim buffer are built once and reused: nothing native per frame.</summary>
        internal sealed partial class SkinPainter
        {
            private readonly SKPaint _fill = new() { IsAntialias = true };
            private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
            private readonly SKPath _poly = new();
            private readonly SkinPrim[] _prims = new SkinPrim[BubbleSkins.MaxInterior];

            public void DrawInterior(SKCanvas c, string skin, int seed, double seconds, double motion, float cx, float cy, float r, float alpha)
            {
                if (r < 2f || alpha <= .003f) return;
                if (skin == BubbleSkinIds.Baubles) DrawBaubles(c, seed, seconds, motion, cx, cy, r, alpha, 0);
            }

            /// <summary>The dying body during the skin's pre-burst, k 0..1 through it.</summary>
            public void DrawDying(SKCanvas c, string skin, int seed, double seconds, double motion, double k, float cx, float cy, float r)
            {
                if (r < 2f) return;
                if (skin == BubbleSkinIds.Baubles) DrawBaubles(c, seed, seconds, motion, cx, cy, r, 1f, (float)k);
            }

            /// <summary>WPF DrawBurst, the particle kinds the skins drawn here throw (dots, sticks, flakes, stars).</summary>
            public void DrawBurst(SKCanvas c, ReadOnlySpan<SkinParticle> parts, double age, float cx, float cy, float r, float alpha)
            {
                foreach (ref readonly var p in parts)
                {
                    var st = BubbleSkins.At(p, age);
                    if (!st.Alive) continue;
                    float a = st.Alpha * alpha, x = cx + st.X * r, y = cy + st.Y * r, s = st.Size * r;
                    if (a <= .004f || s <= 0) continue;
                    switch (p.Kind)
                    {
                        case SkinParticleKind.Star:
                            int save = c.Save();
                            c.Translate(x, y);
                            Star4(c, 0, 0, s, Tone(p.Argb, a));   // WPF DrawMarbleParticle's star branch
                            c.RestoreToCount(save);
                            break;
                        case SkinParticleKind.Flake:
                        case SkinParticleKind.Stick:
                            DrawStickOrFlake(c, p, st, x, y, s, r, a);
                            break;
                        default:
                            _fill.Color = p.Argb != 0 ? Tone(p.Argb, a) : new SKColor(255, 244, 214, A(.9f * a));
                            c.DrawCircle(x, y, s, _fill);
                            break;
                    }
                }
            }

            /// <summary>WPF DrawFrostParticle without the puff: a stick, or a small flake of three crossing strokes.</summary>
            private void DrawStickOrFlake(SKCanvas c, in SkinParticle p, in SkinParticleState st, float x, float y, float s, float r, float a)
            {
                int save = c.Save();
                c.Translate(x, y);
                c.RotateRadians(st.Rot);
                _poly.Rewind();
                _stroke.StrokeCap = SKStrokeCap.Round;
                _stroke.Color = Tone(p.Argb, a);
                if (p.Kind == SkinParticleKind.Stick)
                {
                    _poly.MoveTo(-s / 2, 0); _poly.LineTo(s / 2, 0);
                    _stroke.StrokeWidth = Math.Max(1f, r * .034f);
                }
                else
                {
                    for (int i = 0; i < 3; i++)
                    {
                        float q = i * MathF.PI / 3, dx = MathF.Cos(q) * s, dy = MathF.Sin(q) * s;
                        _poly.MoveTo(-dx, -dy); _poly.LineTo(dx, dy);
                    }
                    _stroke.StrokeWidth = Math.Max(.8f, s * .28f);
                }
                c.DrawPath(_poly, _stroke);
                _stroke.StrokeCap = SKStrokeCap.Butt;
                c.RestoreToCount(save);
            }

            /// <summary>The lab's star4: four points pulled in by quadratic curves.</summary>
            private void Star4(SKCanvas c, float x, float y, float s, SKColor col)
            {
                _poly.Rewind();
                _poly.MoveTo(x, y - s);
                _poly.QuadTo(x, y, x + s, y); _poly.QuadTo(x, y, x, y + s); _poly.QuadTo(x, y, x - s, y); _poly.QuadTo(x, y, x, y - s);
                _poly.Close();
                _fill.Color = col;
                c.DrawPath(_poly, _fill);
            }

            private static byte A(float a) => (byte)Math.Clamp(a * 255f, 0f, 255f);

            /// <summary>A skin colour (0xAARRGGBB) with its own alpha times <paramref name="a"/>.</summary>
            private static SKColor Tone(uint argb, float a) => new SKColor(argb).WithAlpha(A((argb >> 24) / 255f * a));
        }
    }
}
