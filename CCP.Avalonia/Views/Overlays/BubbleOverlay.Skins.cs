using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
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
            /// <summary>WPF SkinFx.Art/Sprite/Palette: the bubble's baked pictures (owned from the pop on, freed with the
            /// burst), the plain sprite the dying film draws, and the Disco ball's hues.</summary>
            public SkinArt? Art;
            public SKImage? Sprite;
            public DiscoPalette? Palette;
            public SkinParticle[] Parts = Array.Empty<SkinParticle>();
            public int Count;
        }

        internal static readonly List<SkinFx> SkinBursts = new();
        internal static readonly SkinPainter SkinPaint = new();
        /// <summary>WPF BubbleItem.SkinArt: each living Spiral bubble's baked weave, until its pop hands it to the burst.</summary>
        internal static readonly Dictionary<AmbientBubble, SkinArt> SkinArts = new();
        private static Bitmap? s_spriteSource;
        private static SKImage? s_sprite;

        /// <summary>WPF BubbleService.cs:1310 and :3306-3308: a new ambient bubble wears the worn skin, only on the
        /// plain glass sprite (no variant art, no picture face). Soap or an unknown id leaves it as it was.</summary>
        internal static void ApplySkin(AmbientBubble b, string? skin)
        {
            // WPF ctor (BubbleService.cs:1268-1270): EVERY ambient bubble keeps the worn skin for its pop sound and takes the
            // plain sprite when that skin would otherwise sit on the Locked mod's lock picture; only the drawing below is
            // limited to the plain glass.
            b.PopSkin = BubbleSkinChoice.Resolve(skin);
            b.PlainSprite = BubbleSkinChoice.SkinTakesPlainBubble(skin, ImageCarriesLock);
            if (!BubbleSkinIds.IsDrawn(skin) || VariantImage(b.Spec) != null || b.Spec?.IsTease == true) return;
            b.Skin = skin;
            b.SkinSeed = unchecked(Environment.TickCount * 31 + ++s_skinSeq * 7919);
            b.SkinStartMs = Environment.TickCount64;
            // WPF ApplySkin: Disco wears the mod's colours as they are now, so a mod switch reaches the next bubbles.
            if (skin == BubbleSkinIds.Disco) b.SkinPalette = DiscoPaletteNow();
        }

        /// <summary>WPF DiscoPaletteSource.Current: the active mod's accent and secondary, the fallback four without a mod service.</summary>
        internal static DiscoPalette DiscoPaletteNow()
        {
            if (CoreMods.Service == null) return DiscoPalette.Fallback;
            uint? a = DiscoPalette.TryParseHex(CoreMods.AccentColorHex, out var av) ? av : null;
            uint? s = DiscoPalette.TryParseHex(CoreMods.SecondaryColorHex, out var sv) ? sv : null;
            return DiscoPalette.FromMod(a, s);
        }

        /// <summary>The plain bubble sprite as a Skia image, for the skins that draw it themselves (a tinted film, the
        /// dying film of Spiral and Frost). Rebuilt when <see cref="Image"/> changes; UI thread.
        /// shortcut: the previous image is left to the GC, not disposed, since a recorded draw may still hold it; a mod
        /// switch is rare.</summary>
        internal static SKImage? SkinSprite()
        {
            // WPF SpriteForNewBubble: a drawn skin never sits on the lock picture, it takes the plain bubble.
            var src = SpriteFor(skinned: true);
            if (ReferenceEquals(src, s_spriteSource)) return s_sprite;
            s_spriteSource = src;
            s_sprite = null;
            if (src == null || src.PixelSize.Width <= 0 || src.PixelSize.Height <= 0) return null;
            try
            {
                using var staging = new WriteableBitmap(src.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                using var frame = staging.Lock();
                src.CopyPixels(frame);   // transcodes Rgba/Unpremul sources to Bgra8888 Premul
                s_sprite = SKImage.FromPixelCopy(new SKImageInfo(src.PixelSize.Width, src.PixelSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                    frame.Address, frame.RowBytes);
            }
            catch (Exception ex) { Log.Debug("Bubble skin: sprite copy failed: {E}", ex.Message); }
            return s_sprite;
        }

        /// <summary>WPF DrawSkinInterior :87: a Spiral bubble bakes its weave once, for its glass radius in pixels.</summary>
        internal static SkinArt? ArtFor(AmbientBubble b, double glassPx)
        {
            if (b.Skin != BubbleSkinIds.Spiral) return null;
            if (!SkinArts.TryGetValue(b, out var art)) SkinArts[b] = art = SkinPainter.SpiralArt(b.SkinSeed, (float)glassPx);
            return art;
        }

        /// <summary>Frees a skin picture under the painter's lock, so no render-thread draw is using it.</summary>
        private static void Free(SkinArt? art)
        {
            if (art == null) return;
            lock (SkinPaint) art.Dispose();
        }

        /// <summary>WPF ReleaseSkinArt: a bubble gone from the field frees its weave.</summary>
        private static void PruneSkinArt()
        {
            if (SkinArts.Count == 0) return;
            foreach (var b in new List<AmbientBubble>(SkinArts.Keys))
                if (!Field.Bubbles.Contains(b)) { Free(SkinArts[b]); SkinArts.Remove(b); }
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
            int n = BubbleSkins.Burst(b.Skin, b.SkinSeed, r * ScaleFor(b), motion, parts, gentle, b.SkinPalette);
            if (n == 0) return;
            if (SkinBursts.Count >= MaxLiveSkinBursts) { Free(SkinBursts[0].Art); SkinBursts.RemoveAt(0); }
            long now = Environment.TickCount64;
            float pre = (float)BubbleSkins.PreBurst(b.Skin, gentle);
            SkinBursts.Add(new SkinFx
            {
                Screen = b.Screen, X = b.CenterX, Y = b.CenterY, R = r, StartMs = now, Parts = parts, Count = n,
                Life = pre + BubbleSkins.LifeOf(new ReadOnlySpan<SkinParticle>(parts, 0, n)),
                Skin = b.Skin, Seed = b.SkinSeed, Pre = pre, Motion = motion, Gentle = gentle,
                BodySeconds = (now - b.SkinStartMs) / 1000.0,
                Art = pre > 0 && SkinArts.Remove(b, out var art) ? art : null, Sprite = SkinSprite(), Palette = b.SkinPalette,
            });
            // A skin with a pre-burst takes over drawing the dying bubble (and its pictures); game logic is not delayed.
            if (pre > 0) b.SkinBodyHanded = true;
        }

        /// <summary>One field step: a real pop hands its burst over (a defuse deflate or a treat dissolve does not,
        /// WPF SyncLayerItem :3329-3330); finished bursts leave.</summary>
        internal static void StepSkins()
        {
            foreach (var b in Field.Bubbles)
                if (b.Skin != null && b.Popping && !b.Deflating && !b.Dissolving) AddSkinBurst(b);
            long now = Environment.TickCount64;
            SkinBursts.RemoveAll(fx =>
            {
                if ((now - fx.StartMs) / 1000.0 < fx.Life) return false;
                Free(fx.Art);
                return true;
            });
            PruneSkinArt();
        }

        /// <summary>WPF ClearSkinFx: panic, Stop or Clear, every skin burst goes at once (and the weaves of bubbles gone).</summary>
        internal static void ClearSkinFx()
        {
            foreach (var fx in SkinBursts) Free(fx.Art);
            SkinBursts.Clear();
            PruneSkinArt();
        }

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
            private readonly SkinArt? _art;
            private readonly SKImage? _sprite;
            private readonly DiscoPalette? _palette;

            /// <summary>The living bubble's skin at (cx, cy), glass radius r, in the pushed bubble transform, with the
            /// plain sprite the film-wearing skins draw (tinted for Champagne and Frost) and its Spiral weave.</summary>
            public SkinOp(AmbientBubble b, double seconds, double motion, double cx, double cy, double r, SkinArt? art, SKImage? sprite)
            {
                (_skin, _seed, _seconds, _motion, _cx, _cy, _r) = (b.Skin!, b.SkinSeed, seconds, motion, (float)cx, (float)cy, (float)r);
                (_art, _sprite, _palette) = (art, sprite, b.SkinPalette);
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
                using var lease = feature.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(lease.GrContext);
                try { Paint(lease.SkCanvas, (float)lease.CurrentOpacity); }
                catch (Exception ex) { Log.Debug("Bubble skin: draw failed: {E}", ex.Message); }
            }

            internal void Paint(SKCanvas c, float alpha)
            {
                lock (SkinPaint)
                {
                    if (_fx == null) SkinPaint.DrawBody(c, _skin, _seed, _seconds, _motion, _cx, _cy, _r, alpha, _art, _sprite, _palette);
                    else if (_seconds < _fx.Pre)
                        SkinPaint.DrawDying(c, _skin, _seed, _fx.BodySeconds + _seconds, _motion, _seconds / _fx.Pre, _fx.Gentle, _cx, _cy, _r,
                                            _fx.Sprite, _fx.Art, _fx.Palette);
                    else SkinPaint.DrawBurst(c, new ReadOnlySpan<SkinParticle>(_fx.Parts, 0, _fx.Count), _seconds - _fx.Pre, _cx, _cy, _r, alpha, _fx.Seed);
                }
            }
        }

        /// <summary>WPF SkinPainter: the Skia draw of a skin, apart from the field so a test can render it offscreen.
        /// Paints, the path, the prim buffer and the unit-space shaders are built once and reused: nothing native per frame.</summary>
        internal sealed partial class SkinPainter
        {
            private static SKColorFilter? s_goldShell;
            private static readonly SKSamplingOptions ArtSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);   // WPF FilterQuality.Medium

            private readonly SKPaint _fill = new() { IsAntialias = true };
            private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
            private readonly SKPaint _img = new() { IsAntialias = true };
            private readonly SKPath _poly = new();
            private readonly SkinPrim[] _prims = new SkinPrim[BubbleSkins.MaxInterior];
            private readonly SKShader _tint = SKShader.CreateLinearGradient(new SKPoint(0, -1), new SKPoint(0, 1),
                new[] { new SKColor(255, 224, 160, 10), new SKColor(255, 196, 90, 61) }, SKShaderTileMode.Clamp);
            private readonly SKShader _mist = SKShader.CreateRadialGradient(new SKPoint(0, 0), 1,
                new[] { new SKColor(255, 240, 210, 255), new SKColor(255, 240, 210, 0) }, SKShaderTileMode.Clamp);

            /// <summary>The colour filter the base sprite wears for a skin (Champagne: a light gold film, Frost: ice), else null.
            /// App-lifetime and shared, like the sprites.</summary>
            public static SKColorFilter? ShellTint(string? skin)
                => skin == BubbleSkinIds.Champagne
                    ? s_goldShell ??= SKColorFilter.CreateBlendMode(new SKColor(255, 212, 140, 110), SKBlendMode.SrcATop)
                    : skin == BubbleSkinIds.Frost ? IceShell() : null;

            /// <summary>WPF BubbleLayer.Render :226-248 for a living skinned bubble: a skin under the film (Spiral, Frost),
            /// then the sprite (tinted, or none for a skin with its own body), then a skin over it.</summary>
            public void DrawBody(SKCanvas c, string skin, int seed, double seconds, double motion, float cx, float cy, float r, float alpha,
                                 SkinArt? art = null, SKImage? sprite = null, DiscoPalette? palette = null)
            {
                bool under = BubbleSkins.UnderShell(skin);
                if (under) DrawInterior(c, skin, seed, seconds, motion, cx, cy, r, alpha, art);
                if (!BubbleSkins.OwnsBody(skin))
                {
                    float half = r / GlassOfHalf;
                    if (sprite != null)
                    {
                        _img.Color = SKColors.White.WithAlpha(A(alpha));
                        _img.ColorFilter = ShellTint(skin);
                        c.DrawImage(sprite, new SKRect(cx - half, cy - half, cx + half, cy + half), ArtSampling, _img);
                        _img.ColorFilter = null;   // the shared filter is app-lifetime
                    }
                    else
                    {
                        // No bitmap: WPF's soft circle so the field is playable.
                        _fill.Color = new SKColor(0xE8, 0xE8, 0xF0, A(alpha));
                        c.DrawCircle(cx, cy, half, _fill);
                        _stroke.Color = SKColors.White.WithAlpha(A(.8f * alpha));
                        _stroke.StrokeWidth = 2f;
                        c.DrawCircle(cx, cy, half, _stroke);
                    }
                }
                if (!under) DrawInterior(c, skin, seed, seconds, motion, cx, cy, r, alpha, null, palette);
            }

            public void DrawInterior(SKCanvas c, string skin, int seed, double seconds, double motion,
                                     float cx, float cy, float r, float alpha, SkinArt? art = null, DiscoPalette? palette = null)
            {
                if (r < 2f || alpha <= .003f) return;
                if (skin == BubbleSkinIds.Spiral) { DrawSpiral(c, seed, seconds, motion, cx, cy, r, alpha, 0, false, art, null); return; }
                if (skin == BubbleSkinIds.Marble) { DrawMarble(c, seed, seconds, motion, cx, cy, r, alpha, 0, false); return; }
                if (skin == BubbleSkinIds.Disco) { DrawDisco(c, seed, seconds, motion, cx, cy, r, alpha, 0, false, palette); return; }
                if (skin == BubbleSkinIds.Frost) { DrawFrost(c, seed, seconds, motion, cx, cy, r, alpha, 0, null); return; }
                if (skin == BubbleSkinIds.Baubles) { DrawBaubles(c, seed, seconds, motion, cx, cy, r, alpha, 0); return; }
                int n = BubbleSkins.Interior(skin, seed, seconds, motion, r, _prims);
                if (n == 0) return;
                if (skin == BubbleSkinIds.Heart) { DrawHeart(c, _prims[0], _prims[1], cx, cy, r, alpha, 1, 0); return; }
                int save = c.Save();
                c.Translate(cx, cy);
                c.Scale(r, r);
                // Gold wine tint, light at the top. A circle at the inner share is the clip: every shape
                // from BubbleSkins sits inside it by construction, so no clip path per bubble per frame.
                _fill.Shader = _tint;
                _fill.Color = SKColors.White.WithAlpha(A(alpha));
                c.DrawCircle(0, 0, (float)BubbleSkins.Inner, _fill);
                _fill.Shader = null;
                for (int i = 0; i < n; i++)
                {
                    var p = _prims[i];
                    float a = p.Alpha * alpha;
                    if (a <= .004f) continue;
                    switch (p.Kind)
                    {
                        case SkinPrimKind.Ring:
                            _stroke.Color = new SKColor(255, 236, 190, A(a));
                            _stroke.StrokeWidth = Math.Max(.6f / r, p.R * .2f);
                            c.DrawCircle(p.X, p.Y, p.R, _stroke);
                            _fill.Color = new SKColor(255, 255, 255, A(a));
                            c.DrawCircle(p.X - p.R * .35f, p.Y - p.R * .35f, p.R * .2f, _fill);
                            break;
                        case SkinPrimKind.Foam:
                            _fill.Color = new SKColor(255, 250, 235, A(a));
                            c.DrawCircle(p.X, p.Y, p.R, _fill);
                            break;
                        default:
                            _fill.Color = new SKColor(255, 250, 232, A(a));
                            c.DrawCircle(p.X, p.Y, p.R, _fill);
                            break;
                    }
                }
                c.RestoreToCount(save);
            }

            /// <summary>The dying body during the skin's pre-burst, k 0..1 through it (squeeze, cracks, wind-in).
            /// Under Gentle visuals nothing flashes white.</summary>
            public void DrawDying(SKCanvas c, string skin, int seed, double seconds, double motion, double k, bool gentle,
                                  float cx, float cy, float r, SKImage? sprite = null, SkinArt? art = null, DiscoPalette? palette = null)
            {
                if (r < 2f) return;
                if (skin == BubbleSkinIds.Spiral) DrawSpiral(c, seed, seconds, motion, cx, cy, r, 1f, (float)k, gentle, art, sprite);
                if (skin == BubbleSkinIds.Marble) DrawMarble(c, seed, seconds, motion, cx, cy, r, 1f, (float)k, gentle);
                if (skin == BubbleSkinIds.Disco) DrawDisco(c, seed, seconds, motion, cx, cy, r, 1f, (float)k, gentle, palette);
                if (skin == BubbleSkinIds.Frost) DrawFrost(c, seed, seconds, motion, cx, cy, r, 1f, (float)k, sprite);
                if (skin == BubbleSkinIds.Baubles) DrawBaubles(c, seed, seconds, motion, cx, cy, r, 1f, (float)k);
                if (skin == BubbleSkinIds.Heart)
                {
                    if (BubbleSkins.Interior(skin, seed, seconds, motion, r, _prims) < 2) return;
                    float white = gentle ? 0 : (float)Math.Max(0, (k - .5) * 1.2);
                    DrawHeart(c, _prims[0], _prims[1], cx, cy, r, 1f, (float)BubbleSkins.HeartSqueeze(k), white);
                }
            }

            /// <summary>WPF DrawBurst: every particle kind the skins throw.</summary>
            public void DrawBurst(SKCanvas c, ReadOnlySpan<SkinParticle> parts, double age, float cx, float cy, float r, float alpha, int seed = 0)
            {
                foreach (ref readonly var p in parts)
                {
                    var st = BubbleSkins.At(p, age);
                    if (!st.Alive) continue;
                    float a = st.Alpha * alpha, x = cx + st.X * r, y = cy + st.Y * r, s = st.Size * r;
                    if (a <= .004f || s <= 0) continue;
                    switch (p.Kind)
                    {
                        case SkinParticleKind.Ring:
                            _stroke.Color = new SKColor(255, 214, 140, A(.95f * a));
                            _stroke.StrokeWidth = Math.Max(.6f, s * .2f);
                            c.DrawCircle(x, y, s, _stroke);
                            if (s > 2f)
                            {
                                _fill.Color = new SKColor(255, 255, 255, A(.85f * a));
                                c.DrawCircle(x - s * .35f, y - s * .35f, s * .22f, _fill);
                            }
                            break;
                        case SkinParticleKind.Wave:
                            float u = (float)(age / p.Life);
                            // Thinner and softer than the lab's ring: a field pops many at once.
                            _stroke.Color = p.Argb != 0 ? Tone(p.Argb, .7f * a) : new SKColor(255, 214, 140, A(.7f * a));
                            _stroke.StrokeWidth = Math.Max(.5f, p.Size * r * .05f * (1 - u));
                            c.DrawCircle(x, y, s, _stroke);
                            break;
                        case SkinParticleKind.Mist:
                            int save = c.Save();
                            c.Translate(x, y);
                            c.Scale(s, s);
                            _fill.Shader = _mist;
                            _fill.Color = SKColors.White.WithAlpha(A(.3f * a));
                            c.DrawCircle(0, 0, 1, _fill);
                            _fill.Shader = null;
                            c.RestoreToCount(save);
                            break;
                        case SkinParticleKind.Spark:
                            _fill.Color = new SKColor(255, 236, 190, A(.9f * a));
                            c.DrawCircle(x, y, s, _fill);
                            break;
                        case SkinParticleKind.Shard:
                        case SkinParticleKind.Star:
                            DrawMarbleParticle(c, p, st, seed, x, y, s, r, a);
                            break;
                        case SkinParticleKind.Heart:
                        case SkinParticleKind.HeartWave:
                            DrawHeartParticle(c, p, st, age, x, y, s, a);
                            break;
                        case SkinParticleKind.Square:
                        case SkinParticleKind.Beam:
                            DrawDiscoParticle(c, p, st, age, x, y, s, a);
                            break;
                        case SkinParticleKind.Flake:
                        case SkinParticleKind.Stick:
                        case SkinParticleKind.Puff:
                            DrawFrostParticle(c, p, st, x, y, s, r, a);
                            break;
                        default:
                            _fill.Color = p.Argb != 0 ? Tone(p.Argb, a) : new SKColor(255, 244, 214, A(.9f * a));
                            c.DrawCircle(x, y, s, _fill);
                            break;
                    }
                }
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
