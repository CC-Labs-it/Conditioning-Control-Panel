using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using SkiaSharp;

namespace ConditioningControlPanel.Avalonia.Views.Features;

// The Studio rack's signs: the dashboard's and the street's, plus the three modules neither has.
internal sealed partial class NeonTile
{
    private static Design? RackDesign(string key)
    {
        string[] light;
        var parts = new List<(string, Tube[])>();
        void Part(string name, params Tube[] tubes) => parts.Add((name, tubes));
        switch (key)
        {
            case "haptics":
                light = ["#ffb0f2", "#ff48c4", "#a24dff"];
                Part("wand", new Tube("M60 9C72 9 79 17 79 27C79 36 74 42 69 45L68 84Q68 92 60 92Q52 92 52 84L51 45C46 42 41 36 41 27C41 17 48 9 60 9Z", 8.6f, Glass: .115f));
                Part("button", new Tube("M60 60V69", 7.4f, "#ffd84a"));
                Part("buzz", new Tube("M28 15Q20 28 28 41 M92 15Q100 28 92 41 M13 9Q2 28 13 47 M107 9Q118 28 107 47", 7f, "#5ff2ff"));
                break;
            case "visuals":
                light = ["#a6f7ff", "#2cc0ff", "#6a62ff"];
                Part("lids", new Tube("M10 53C29 23 45 17 60 17C75 17 91 23 110 53C91 80 75 87 60 87C45 87 29 80 10 53Z", 8.6f, Glass: .115f));
                Part("iris", new Tube("M77 52a17 17 0 1 1-34 0 17 17 0 1 1 34 0Z", 7.6f, "#ff6fc8", .3f));
                Part("pupil", new Tube("M60 52h.1", 9f, "#ffd84a"));
                break;
            case "wallpaper":
                light = ["#b4ffd0", "#2ce29a", "#00a9b6"];
                Part("screen", new Tube("M20 12H100Q109 12 109 21V63Q109 72 100 72H20Q11 72 11 63V21Q11 12 20 12Z M60 73V88 M41 88H79", 8.6f, Glass: .115f));
                Part("hills", new Tube("M25 59L44 37L57 51L72 33L95 59", 7f, "#ff6fc8"));
                Part("sun", new Tube("M91 29h.1", 10f, "#ffd84a"));
                break;
            default: return null;
        }
        return new Design(light, parts);
    }

    private static readonly Dictionary<string, (Bitmap Image, Color Light)> Chips = new();

    /// <summary>One sign as a small square picture, scaled so its tubes fill it. Painted once per key.</summary>
    internal static (Bitmap Image, Color Light) Chip(string key)
    {
        if (Chips.TryGetValue(key, out var cached)) return cached;
        var design = SignOf(key);
        return Chips[key] = (Square(design, 96), Color.Parse(design.Light[1]));
    }

    private static readonly Dictionary<string, Bitmap> Bigs = new();

    /// <summary>The same picture, large enough for a page's big button on a scaled screen.</summary>
    internal static Bitmap Big(string key) => Bigs.TryGetValue(key, out var made) ? made : Bigs[key] = Square(SignOf(key), 240);

    private static Design SignOf(string key) => DashboardDesign(key) ?? StreetDesign(key) ?? RackDesign(key) ?? RailDesign(key) ?? LibraryDesign(key)
        ?? throw new ArgumentException($"No sign for {key}", nameof(key));

    private static Bitmap Square(Design design, int side)
    {
        var ink = SKRect.Empty;
        foreach (var (_, tubes) in design.Parts)
        foreach (var tube in tubes)
        {
            using var path = SKPath.ParseSvgPathData(tube.Path);
            var box = path.TightBounds;
            box.Inflate(tube.Width / 2, tube.Width / 2);
            ink = ink.IsEmpty ? box : SKRect.Union(ink, box);
        }
        using var bitmap = new SKBitmap(side, side, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        float edge = side / 16f, k = Math.Min((side - edge) / ink.Width, (side - edge) / ink.Height);
        canvas.Translate(side / 2f, side / 2f);
        canvas.Scale(k);
        canvas.Translate(-ink.MidX, -ink.MidY);
        foreach (var (_, tubes) in design.Parts) Ink(canvas, design.Light, tubes);
        return Freeze(bitmap);
    }
}

/// <summary>A still neon sign on a dark plate, lit or resting. Nothing moves, so it costs nothing once painted.</summary>
internal sealed class NeonChip : Border
{
    /// <summary>A resting sign steps back but stays readable.</summary>
    internal const double RestOpacity = .5;
    private static readonly IBrush PlateBrush = new ImmutableSolidColorBrush(Color.Parse("#FF130E22"));
    private readonly Face _face;
    private global::ConditioningControlPanel.Avalonia.Controls.IconGlyph? _glyph;
    private readonly double _inset;
    private bool _lit = true;

    internal string Key { get; }

    /// <param name="inset">How far the sign stays inside the plate, for a plate whose edge wears a frame.</param>
    internal NeonChip(string key, double size, double round = 11, double inset = 2)
    {
        Key = key;
        _inset = inset;
        Width = Height = size;
        CornerRadius = new CornerRadius(round);
        Background = PlateBrush;
        IsHitTestVisible = false;
        _face = new Face(this, round);
        RenderOptions.SetBitmapInterpolationMode(_face, BitmapInterpolationMode.MediumQuality);
        Dress();
    }

    /// <summary>The sign, the mod's picture (both drawn by the face), or the plain icon of a page that never had a picture.</summary>
    private void Dress()
    {
        if (FeaturePictures.Wears(Key) && FeaturePictures.For(Key) == null)
        {
            _glyph ??= new global::ConditioningControlPanel.Avalonia.Controls.IconGlyph
            {
                Kind = FeaturePictures.Glyph(Key), Size = Width * .5, Foreground = Brushes.White,
                HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            };
            if (Child != _glyph) Child = _glyph;
        }
        else if (Child != _face) Child = _face;
        _face.InvalidateVisual();
    }

    private void OnIconsChanged() => global::Avalonia.Threading.Dispatcher.UIThread.Post(Dress);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Services.UI.NeonIcons.Changed += OnIconsChanged;
        Dress();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Services.UI.NeonIcons.Changed -= OnIconsChanged;
        base.OnDetachedFromVisualTree(e);
    }

    internal bool Lit
    {
        get => _lit;
        set
        {
            if (_lit == value) return;
            _lit = value;
            _face.InvalidateVisual();
        }
    }

    private sealed class Face(NeonChip chip, double round) : Control
    {
        private IBrush? _glow;

        public override void Render(DrawingContext dc)
        {
            var box = new Rect(Bounds.Size);
            if (box.Width <= 0 || box.Height <= 0) return;
            if (FeaturePictures.Wears(chip.Key) && FeaturePictures.For(chip.Key) is { } picture)
            {
                using var corners = dc.PushClip(new RoundedRect(box, round));
                dc.DrawImage(picture, FeaturePictures.Crop(picture, box.Size), box);
                return;
            }
            var (image, light) = NeonTile.Chip(chip.Key);
            if (chip._lit)
                dc.DrawRectangle(_glow ??= new RadialGradientBrush
                {
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(0x5C, light.R, light.G, light.B), 0),
                        new GradientStop(Color.FromArgb(0x10, light.R, light.G, light.B), 1),
                    },
                }, null, box, round, round);
            using var fade = dc.PushOpacity(chip._lit ? 1 : RestOpacity);
            dc.DrawImage(image, box.Deflate(chip._inset));
        }
    }
}
