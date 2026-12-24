using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services.EmiDesk;
using Serilog;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>EMI on the street: her shipped bodies, her shipped face and the four shipped outfits. "gold" is her plain
/// self cast in gold, with the screen of her main skin (owner, 2026-12-24).</summary>
internal sealed class StreetEmi : Panel
{
    private const int Wide = 400;
    // Where the glass sits in every frame of her art, as EmiDeskWindow has it.
    internal static readonly Rect Glass = new(.3446, .2946, .4168, .3763);
    private static readonly Dictionary<string, Bitmap?> Art = new();
    private static readonly string[] Rest = ["idle", "sway1", "sway2", "sway3", "sway4", "idle", "idle", "idle"];

    private readonly Image _body = new() { Stretch = Stretch.Fill }, _over = new() { Stretch = Stretch.Fill };
    private readonly EmiFace _face = new();
    private readonly MatrixTransform _move = new();
    private readonly StreetClock _clock;
    private readonly double _size;
    private string _pose = "", _outfit = "plain", _mood = "0_0";
    private double _sway, _step, _reactUntil = -1, _hop, _stretch, _settle = 1;
    private bool _walking;
    private int _turn;

    /// <summary>A lean in degrees, a sideways squeeze (1 = none) and whether she is walking.</summary>
    internal double Lean { get; set; }
    internal double Squeeze { get; set; } = 1;
    internal string Outfit => _outfit;
    internal string Pose => _pose;

    internal StreetEmi(StreetClock clock, double size, string outfit = "plain")
    {
        _clock = clock;
        _size = size;
        Width = size;
        Height = size * 869 / 859;
        IsHitTestVisible = false;
        RenderTransform = _move;
        RenderTransformOrigin = new RelativePoint(.5, .96, RelativeUnit.Relative);
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        Children.Add(_body);
        Children.Add(_face);
        Children.Add(_over);
        Wear(outfit);
        AttachedToVisualTree += (_, _) => _clock.Frame += Tick;
        DetachedFromVisualTree += (_, _) => _clock.Frame -= Tick;
    }

    protected override Size MeasureOverride(Size available)
    {
        foreach (var child in Children) child.Measure(new Size(Width, Height));
        return new Size(Width, Height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        _body.Arrange(new Rect(final));
        _over.Arrange(new Rect(final));
        _face.Arrange(new Rect(final.Width * Glass.X, final.Height * Glass.Y, final.Width * Glass.Width, final.Height * Glass.Height));
        return final;
    }

    internal void Wear(string outfit)
    {
        _outfit = outfit;
        var pose = _pose.Length == 0 ? "idle" : _pose;
        _pose = "";
        Stand(pose);
    }

    /// <summary>"up" is her arms in the air; the rest are the desk's pose names.</summary>
    internal void Stand(string pose)
    {
        if (_pose == pose) return;
        _pose = pose;
        _body.Source = Load(pose, _outfit, false);
        _over.Source = _outfit is "plain" or "gold" ? null : Load(pose, _outfit, true);
    }

    internal void Feel(string face) { _mood = face; _face.Face = face; }

    /// <summary>A pose and a face for a moment, then back to rest.</summary>
    internal void React(string pose, string face, double ms = 1100)
    {
        Stand(pose);
        Feel(face);
        _reactUntil = StreetClock.Calm ? -1 : _clock.Now + ms / 1000;
        // Without motion the clock stands still, so the way back to rest needs its own.
        int turn = ++_turn;
        if (StreetClock.Calm) global::Avalonia.Threading.DispatcherTimer.RunOnce(() => { if (turn == _turn) Settle(); }, TimeSpan.FromMilliseconds(ms));
    }

    internal void Settle() { _turn++; _reactUntil = -1; Stand("idle"); Feel("0_0"); }

    internal void Walk(bool on)
    {
        _walking = on;
        if (!on) Stand("idle");
        Place();
    }

    internal async Task Hop(double height = 26, double ms = 420)
    {
        await _clock.Tween(ms, Ease.Line, p =>
        {
            _hop = p >= 1 ? 0 : height * 4 * p * (1 - p);
            _stretch = p >= 1 ? 0 : Math.Sin(p * Math.Tau);
            Place();
        });
        _settle = 0;
        _ = Quiet(_clock.Tween(360, Ease.Line, p => { _settle = p; Place(); }));
    }

    private static async Task Quiet(Task task) { try { await task; } catch (OperationCanceledException) { } }

    private void Tick(double dt)
    {
        if (_reactUntil >= 0 && _clock.Now >= _reactUntil) Settle();
        if (StreetClock.Calm) { Place(); return; }
        if (_walking)
        {
            _step += dt * 9;
            Stand(Math.Sin(_step) > 0 ? "sway1" : "sway3");
        }
        else
        {
            _sway += dt;
            if (_pose == "idle" || _pose.StartsWith("sway", StringComparison.Ordinal)) Stand(Rest[(int)(_sway * 3) % 8]);
            if (_mood == "0_0") _face.Face = _sway % 4.2 < .13 ? "-_-" : "0_0";
        }
        Place();
    }

    private void Place()
    {
        double x = 1, y = 1, lean = Lean, up = _hop;
        if (_stretch != 0) { x -= .07 * _stretch; y += .09 * _stretch; }
        if (_settle < 1) { double w = Ease.Settle(_settle) * .12; x += w; y -= w * .8; }
        if (_walking && !StreetClock.Calm) { lean += Math.Sin(_step) * 5; up += Math.Abs(Math.Cos(_step)) * _size * .09; }
        _move.Matrix = Matrix.CreateScale(x * Math.Max(.001, Squeeze), y) * Matrix.CreateRotation(lean * Math.PI / 180) * Matrix.CreateTranslation(0, -up);
    }

    /// <summary>One frame of her art, small enough to keep. Missing art leaves her in the standard sheet.</summary>
    internal static Bitmap? Load(string pose, string outfit, bool over)
    {
        bool gold = outfit == "gold", plain = gold || outfit == "plain";
        var id = $"{outfit}/{pose}/{over}";
        if (Art.TryGetValue(id, out var cached)) return cached;
        Bitmap? art = null;
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "Resources", "web", "arcademy", "art", "emi");
            string? path;
            if (pose == "up")
                path = plain ? Path.Combine(folder, "body.png") : Path.Combine(folder, outfit, over ? "over-body.png" : "body.png");
            else path = over ? EmiChains.OverPath(outfit, pose) : EmiChains.BodyPath(pose, plain ? null : outfit);
            if (path != null && File.Exists(path) && gold) art = over ? null : Gild(path);
            else if (path != null && File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                art = Bitmap.DecodeToWidth(stream, Wide, BitmapInterpolationMode.HighQuality);
            }
            else if (!over) art = ExploreArt.Sticker.Value;
        }
        catch (Exception ex) { Log.Debug(ex, "No EMI art for {Pose} {Outfit}", pose, outfit); }
        return Art[id] = art;
    }

    /// <summary>The picture of a prize for a small round window: the garment itself, or golden EMI.</summary>
    internal static Bitmap? Prize(string prize)
    {
        var id = "prize/" + prize;
        if (Art.TryGetValue(id, out var cached)) return cached;
        Bitmap? art = null;
        try
        {
            if (prize == "gold")
            {
                // With her face on it, which the art itself does not carry.
                var whole = new RenderTargetBitmap(new PixelSize(200, 202), new Vector(96, 96));
                using (var dc = whole.CreateDrawingContext())
                using (dc.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
                    Draw(dc, "gold", new Rect(0, 0, 200, 202), "^_^");
                return Art[id] = whole;
            }
            var path = Path.Combine(AppContext.BaseDirectory, "Resources", "web", "arcademy", "art", "prizes", $"emi_{prize}.png");
            if (File.Exists(path)) art = new Bitmap(path);
        }
        catch (Exception ex) { Log.Debug(ex, "No picture for {Prize}", prize); }
        return Art[id] = art;
    }

    // The shape of a face, made once: she is drawn on every frame.
    private static readonly Dictionary<string, (Geometry? Shape, Matrix Spot)> Faces = new();

    /// <summary>Draws her standing still with her arms up, for a surface that paints itself.</summary>
    internal static void Draw(DrawingContext dc, string outfit, Rect place, string face)
    {
        if (Load("up", outfit, false) is { } body) dc.DrawImage(body, place);
        if (!Faces.TryGetValue(face, out var made))
        {
            var (geo, _, at, _) = EmiFace.Layout(face, false, false);
            Faces[face] = made = (geo, at);
        }
        var (shape, spot) = made;
        if (shape != null)
            using (dc.PushTransform(spot * Matrix.CreateScale(place.Width * Glass.Width / EmiFace.VirtualWidth, place.Height * Glass.Height / EmiFace.VirtualHeight)
                * Matrix.CreateTranslation(place.X + place.Width * Glass.X, place.Y + place.Height * Glass.Y)))
                dc.DrawGeometry(EmiFace.PinkBrush, EmiFace.PinkPen, shape);
        if (outfit is not ("plain" or "gold") && Load("up", outfit, true) is { } over) dc.DrawImage(over, place);
    }

    // Her body is nearly black, so gold is a ramp over her shading and not a tint. Her screen keeps its own colours.
    private static Bitmap Gild(string path)
    {
        using var raw = SKBitmap.Decode(path);
        int wide = raw.Width, high = raw.Height;
        int left = (int)(wide * Glass.X), right = (int)(wide * Glass.Right), top = (int)(high * Glass.Y), bottom = (int)(high * Glass.Bottom);
        var gold = Ramp();
        var ink = raw.Pixels;
        for (int y = 0, i = 0; y < high; y++)
        for (int x = 0; x < wide; x++, i++)
        {
            var c = ink[i];
            if (c.Alpha == 0) continue;
            // The dark frame cuts the corners of the glass. It is part of the case.
            if (x >= left && x <= right && y >= top && y <= bottom && (c.Red >= 30 || c.Green >= 30)) continue;
            ink[i] = gold[Math.Min(255, (int)Math.Round(.3 * c.Red + .59 * c.Green + .11 * c.Blue))].WithAlpha(c.Alpha);
        }
        using var full = new SKBitmap(wide, high, SKColorType.Bgra8888, SKAlphaType.Premul) { Pixels = ink };
        using var small = full.Resize(new SKImageInfo(Wide, Wide * high / wide, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.High);
        return new Bitmap(global::Avalonia.Platform.PixelFormat.Bgra8888, global::Avalonia.Platform.AlphaFormat.Premul, small.GetPixels(),
            new PixelSize(small.Width, small.Height), new Vector(96, 96), small.RowBytes);
    }

    private static SKColor[] Ramp()
    {
        (int At, byte R, byte G, byte B)[] ramp =
        [
            (0, 100, 51, 7), (18, 139, 77, 8), (28, 170, 100, 11), (35, 202, 126, 15), (43, 232, 157, 25), (51, 239, 168, 33), (59, 252, 191, 49),
            (80, 255, 215, 95), (112, 255, 229, 133), (144, 255, 237, 161), (190, 255, 238, 170), (220, 255, 250, 212), (255, 255, 252, 226)
        ];
        var made = new SKColor[256];
        for (int i = 0, k = 0; i < 256; i++)
        {
            while (k < ramp.Length - 2 && i > ramp[k + 1].At) k++;
            var (from, to) = (ramp[k], ramp[k + 1]);
            double t = (i - from.At) / (double)(to.At - from.At);
            made[i] = new SKColor((byte)Ease.Mix(from.R, to.R, t), (byte)Ease.Mix(from.G, to.G, t), (byte)Ease.Mix(from.B, to.B, t));
        }
        return made;
    }
}
