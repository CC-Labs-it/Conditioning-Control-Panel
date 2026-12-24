using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.VisualTree;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Helpers;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Chaos;

// WPF ChaosHubWindow.xaml.cs:2240-2265, 2291-2324, 2408-2510, 2751-2782.
internal sealed class ChaosHubLogoFx : Control
{
    private const float Dt = .033f;
    private readonly Random _rng = new();
    private readonly List<Twinkle> _twinkles = new();
    private (float x, float y, float weight)[] _spots = Array.Empty<(float, float, float)>();
    private SKImage? _mask, _bloom;
    private float _glowI = 1, _glowF = 1, _twinkleI = 1, _twinkleF = 1, _sheenI = 1, _sheenF = 1;
    private float _clock, _sweep, _accum;
    private int _logoWidth, _logoHeight;
    private readonly BeatLoop _beat;
    internal static readonly SKColorFilter BlueChannel = Channel(2);
    private static readonly SKShader WhiteGlow = UnitRadial(SKColors.White), GoldGlow = UnitRadial(new SKColor(255, 230, 176)), PinkGlow = UnitRadial(new SKColor(255, 199, 230));
    private FxCache? _skia;
    internal int TwinkleCount => _twinkles.Count;
    internal int SpotCount => _spots.Length;

    private struct Twinkle { public float X, Y, Age, Life, Size; public SKColor Color; }

    internal sealed class FxCache : IDisposable
    {
        public readonly SKPictureRecorder Recorder = new();
        public readonly SKPaint Bloom = new() { BlendMode = SKBlendMode.Plus, FilterQuality = SKFilterQuality.High }, Layer = new() { BlendMode = SKBlendMode.Plus }, Sheen = new(), Mask, Twinkle = new() { IsAntialias = true, BlendMode = SKBlendMode.Plus };
        public readonly SKColor[] SheenColors = { SKColors.Transparent, SKColors.White, SKColors.Transparent };
        public readonly float[] SheenStops = new float[3];
        public FxCache(SKFilterQuality maskQ) => Mask = new SKPaint { BlendMode = SKBlendMode.DstIn, ColorFilter = BlueChannel, FilterQuality = maskQ };
        public void Dispose() { Recorder.Dispose(); Bloom.Dispose(); Layer.Dispose(); Sheen.Dispose(); Mask.Dispose(); Twinkle.Dispose(); }
    }
    internal static SKShader UnitRadial(SKColor c) => SKShader.CreateRadialGradient(SKPoint.Empty, 1f, new[] { c.WithAlpha(255), c.WithAlpha(0) }, null, SKShaderTileMode.Clamp);
    internal static SKShader TwinkleShader(SKColor c) => c == SKColors.White ? WhiteGlow : c.Green == 230 ? GoldGlow : PinkGlow;
    internal static void DrawRadial(SKCanvas c, SKPaint p, SKShader s, float x, float y, float r, byte a) { if (r <= 0 || a == 0) return; p.Shader = s; p.Color = SKColors.White.WithAlpha(a); c.Save(); c.Translate(x, y); c.Scale(r); c.DrawCircle(0, 0, 1f, p); c.Restore(); }

    public ChaosHubLogoFx()
    {
        IsHitTestVisible = false;
        _beat = new BeatLoop(this, elapsed =>
        {
            if (elapsed > 0 && IsEffectivelyVisible) { Step(); InvalidateVisual(); }
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_mask == null) Load();
        _beat.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _beat.Stop();
        _mask?.Dispose(); _mask = null;
        _bloom?.Dispose(); _bloom = null;
        _skia?.Dispose(); _skia = null;
        _twinkles.Clear();
        base.OnDetachedFromVisualTree(e);
    }

    // Green-channel twinkle anchors: the brightest cells of a 96 px wide copy (WPF ChaosBackdropService.cs:436-466).
    internal static (float x, float y, float weight)[] Spots(SKBitmap raw)
    {
        int h = Math.Max(1, raw.Height * 96 / Math.Max(1, raw.Width));
        using var small = raw.Resize(new SKImageInfo(96, h), SKFilterQuality.Medium);
        if (small != null)
        {
            int cols = Math.Max(1, small.Width / 8), rows = Math.Max(1, small.Height / 8);
            var best = new (float v, int x, int y)[cols * rows];
            float max = .001f;
            for (int y = 0; y < small.Height; y++) for (int x = 0; x < small.Width; x++)
            {
                float v = small.GetPixel(x, y).Green / 255f;
                int i = Math.Min(rows - 1, y * rows / small.Height) * cols + Math.Min(cols - 1, x * cols / small.Width);
                if (v > best[i].v) best[i] = (v, x, y);
                max = Math.Max(max, v);
            }
            return best.Where(b => b.v > max * .5f)
                .OrderByDescending(b => b.v).Take(10)
                .Select(b => ((b.x + .5f) / small.Width, (b.y + .5f) / small.Height, b.v / max)).ToArray();
        }
        return Array.Empty<(float, float, float)>();
    }

    // The art's glow pixels (art x red mask), blurred (WPF ChaosBackdropService.cs:378-401).
    internal static SKImage Bloom(SKImage source, SKImage mask)
    {
        int w = Math.Min(source.Width, 540), bh = Math.Max(1, source.Height * w / source.Width);
        var info = new SKImageInfo(w, bh, SKColorType.Rgba8888, SKAlphaType.Premul);
        var rect = new SKRect(0, 0, w, bh);
        using var s1 = SKSurface.Create(info);
        s1.Canvas.Clear(SKColors.Transparent);
        using (var p = new SKPaint { FilterQuality = SKFilterQuality.Medium }) s1.Canvas.DrawImage(source, rect, p);
        using (var filter = Channel(0))
        using (var p = new SKPaint { BlendMode = SKBlendMode.DstIn, ColorFilter = filter, FilterQuality = SKFilterQuality.Medium }) s1.Canvas.DrawImage(mask, rect, p);
        using var masked = s1.Snapshot();
        using var s2 = SKSurface.Create(info);
        s2.Canvas.Clear(SKColors.Transparent);
        using (var blur = SKImageFilter.CreateBlur(w * .013f, w * .013f))
        using (var p = new SKPaint { ImageFilter = blur }) s2.Canvas.DrawImage(masked, rect, p);
        return s2.Snapshot();
    }

    internal static SKColorFilter Channel(int channel)
    {
        var m = new float[20];
        m[4] = m[9] = m[14] = 1;
        m[15 + channel] = 1;
        return SKColorFilter.CreateColorMatrix(m);
    }

    private void Load()
    {
        _spots = Array.Empty<(float, float, float)>();
        _glowI = _glowF = _twinkleI = _twinkleF = _sheenI = _sheenF = 1;
        try
        {
            var path = ChaosArt.FilePath("menu_logo_fx.png");
            var logo = ChaosArt.FilePath("menu_logo.png");
            if (path == null || logo == null) return;
            using var raw = SKBitmap.Decode(path);
            using var source = SKImage.FromEncodedData(logo);
            if (raw == null || source == null) return;
            _logoWidth = source.Width; _logoHeight = source.Height;
            _mask = SKImage.FromBitmap(raw);
            _spots = Spots(raw);
            _bloom = Bloom(source, _mask);
            var json = ChaosArt.FilePath("menu_logo_fx.json");
            if (json == null) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(json));
            float Get(string group, string key) => doc.RootElement.TryGetProperty(group, out var g) && g.TryGetProperty(key, out var v) && v.TryGetSingle(out var n) ? n : 1f;
            _glowI = Get("glow", "intensity"); _glowF = Get("glow", "frequency");
            _twinkleI = Get("twinkle", "intensity"); _twinkleF = Get("twinkle", "frequency");
            _sheenI = Get("sheen", "intensity"); _sheenF = Get("sheen", "frequency");
        }
        catch (Exception) { /* Missing or invalid optional art leaves the wordmark intact. */ }
    }

    internal void Step()
    {
        _clock += Dt;
        if (!ChaosSkiaFxOverlay.Enabled) return;
        _sweep += Dt;
        if (_spots.Length > 0)
        {
            _accum -= Dt;
            if (_accum <= 0)
            {
                _accum = (.35f + (float)_rng.NextDouble() * .45f) / Math.Max(.05f, _twinkleF);
                if (_twinkles.Count < Math.Max(1, (int)Math.Round(3 * _twinkleI)))
                {
                    float total = 0; foreach (var s in _spots) total += s.weight + .05f;
                    float pick = (float)_rng.NextDouble() * total;
                    var spot = _spots[0];
                    foreach (var s in _spots) { pick -= s.weight + .05f; if (pick <= 0) { spot = s; break; } }
                    double r = _rng.NextDouble();
                    _twinkles.Add(new Twinkle { X = spot.x, Y = spot.y, Life = .7f + (float)_rng.NextDouble() * .45f,
                        Size = 6 + (float)_rng.NextDouble() * 8, Color = r < .55 ? SKColors.White : r < .8 ? new SKColor(255, 230, 176) : new SKColor(255, 199, 230) });
                }
            }
        }
        for (int i = _twinkles.Count - 1; i >= 0; i--)
        {
            var tw = _twinkles[i]; tw.Age += Dt;
            if (tw.Age >= tw.Life) _twinkles.RemoveAt(i); else _twinkles[i] = tw;
        }
    }

    public override void Render(DrawingContext context)
    {
        if (!ChaosSkiaFxOverlay.Enabled || _mask == null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var sk = _skia ??= new FxCache(SKFilterQuality.Medium);
        // Match Image's Uniform stretch and center the effects on the same pixels.
        float scale = Math.Min((float)Bounds.Width / _logoWidth, (float)Bounds.Height / _logoHeight);
        float w = _logoWidth * scale, h = _logoHeight * scale;
        var rect = SKRect.Create(((float)Bounds.Width - w) / 2, ((float)Bounds.Height - h) / 2, w, h);
        var bounds = new Rect(Bounds.Size);
        var canvas = sk.Recorder.BeginRecording(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
        if (_bloom != null && _glowI > .001f)
        {
            float a = (.42f + .22f * (float)Math.Sin(_clock * 1.6 * _glowF)) * _glowI;
            var p = sk.Bloom; p.Color = SKColors.White.WithAlpha((byte)Math.Clamp(a * 255, 0, 255));
            canvas.DrawImage(_bloom, rect, p);
        }
        float phase = _sweep % (7.5f / Math.Max(.05f, _sheenF));
        if (_sheenI > .001f && phase < 1.4f)
        {
            float pp = phase / 1.4f, center = -.15f + 1.3f * pp;
            float c0 = Math.Max(0, center - .16f), c2 = Math.Min(1, center + .16f);
            byte a = (byte)Math.Clamp(.5f * Math.Sin(Math.PI * pp) * _sheenI * 255, 0, 255);
            if (a > 1 && c2 > c0)
            {
                canvas.SaveLayer(sk.Layer);
                sk.SheenColors[1] = SKColors.White.WithAlpha(a); sk.SheenStops[0] = c0; sk.SheenStops[1] = Math.Clamp(center, c0, c2); sk.SheenStops[2] = c2;
                using (var shader = SKShader.CreateLinearGradient(new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Bottom), sk.SheenColors, sk.SheenStops, SKShaderTileMode.Clamp))
                { sk.Sheen.Shader = shader; canvas.DrawRect(rect, sk.Sheen); sk.Sheen.Shader = null; }
                canvas.DrawImage(_mask, rect, sk.Mask);
                canvas.Restore();
            }
        }
        {
            // WPF reuses one paint per frame, so each halo is scaled by the previous core's alpha.
            var p = sk.Twinkle; p.Color = SKColors.Black;
            foreach (var t in _twinkles)
            {
                float env = (float)Math.Sin(Math.PI * t.Age / t.Life) * _twinkleI;
                if (env <= .01f) continue;
                float x = rect.Left + t.X * rect.Width, y = rect.Top + t.Y * rect.Height;
                float r = t.Size * rect.Height / 240f * (.7f + .3f * env);
                DrawRadial(canvas, p, TwinkleShader(t.Color), x, y, r * 2.4f, (byte)(Math.Clamp(env, 0, 1) * 150 * p.Color.Alpha / 255));
                p.Shader = null; p.Color = SKColors.White.WithAlpha((byte)(Math.Clamp(env, 0, 1) * 220));
                canvas.DrawCircle(x, y, r * .45f, p);
            }
        }
        context.Custom(new PictureOp(sk.Recorder.EndRecording(), bounds));
    }

    internal sealed class PictureOp : ICustomDrawOperation
    {
        private readonly SKPicture _picture;
        public PictureOp(SKPicture picture, Rect bounds) { _picture = picture; Bounds = bounds; }
        public Rect Bounds { get; }
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => false;
        public void Dispose() => _picture.Dispose();
        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature == null) return;
            using var lease = feature.Lease(); global::ConditioningControlPanel.Avalonia.Platform.GpuSweep.Tick(lease.GrContext);
            lease.SkCanvas.DrawPicture(_picture);
        }
    }
}
