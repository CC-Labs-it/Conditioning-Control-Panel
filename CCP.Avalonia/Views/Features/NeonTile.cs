using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.UI;
using Env = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Views.Features;

// A sibling of the cached stock image. Card and split face still own the clipping, labels,
// presses and hit testing. NeonIcons decides whether the board wears these or the pictures.
internal sealed partial class NeonTile : Panel
{
    // Keep the tube bitmap layer independent of the continually changing backlight.
    private sealed class Layer(Action<DrawingContext> draw) : Control
    {
        public override void Render(DrawingContext dc) => draw(dc);
    }

    private readonly Layer _light, _tubes;
    private readonly BeatLoop _beat;
    private readonly int _half;
    private readonly bool _street;   // a sign borrowed from the tutorial street, with that street's own motion
    private double _seconds, _opening;
    internal string Key { get; }
    internal bool IsHoverPlaying => _beat.IsTicking;

    private NeonTile(string key, int half)
    {
        Key = key;
        _half = half;
        _street = DashboardDesign(key) == null;
        IsHitTestVisible = false;
        Children.Add(_light = new Layer(DrawLight) { ClipToBounds = true });
        Children.Add(_tubes = new Layer(DrawTubes));
        _beat = new BeatLoop(this, RenderAt);
        AttachedToVisualTree += (_, _) =>
        {
            CoreMods.ModChanged += PaletteChanged;
            Retint();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            CoreMods.ModChanged -= PaletteChanged;
            Hover(false);
        };
    }

    internal static void Apply(ref NeonTile? tile, Border photo, string? name, int half = 0)
    {
        // One switch for the whole board: never half a mod's pictures and half neon signs.
        string key = !NeonIcons.IsOn ? "" : (name, half) switch
        {
            ("CardFlash", 0) => "flash",
            ("CardBubblePop", 0) => "pop",
            ("CardBouncingText", 0) => "bounce",
            ("CardSubliminal", 0) => "sub",
            ("CardLockCard", 0) => "lock",
            ("CardSessions", 0) => "session",
            ("ComboVideoBubble", 1) => "video",
            ("ComboVideoBubble", -1) => "count",
            ("ComboSpiralPink", 1) => "spiral",
            ("ComboSpiralPink", -1) => "pink",
            ("ComboMindDrain", 1) => "wipe",
            ("ComboMindDrain", -1) => "drain",
            _ => ""
        };
        if (photo.Parent is not Grid parent) return;
        if (tile != null && tile.Key == key)
        {
            photo.IsVisible = false;
            return;
        }
        if (tile != null)
        {
            parent.Children.Remove(tile);
            photo.IsVisible = photo.Background != null;
            tile = null;
        }
        if (key.Length == 0) return;
        tile = new NeonTile(key, half);
        parent.Children.Insert(parent.Children.IndexOf(photo) + 1, tile);
        photo.IsVisible = false;
    }

    internal void Hover(bool play)
    {
        if (play && IsEffectivelyVisible && Env.AllowAmbientLoops && !GentleVisuals.On)
            _beat.Start();
        else if (_beat.IsRunning)
        {
            _beat.Stop();
            RenderAt(0);
        }
    }

    /// <summary>How far a street sign's parts move under the pointer: wider than on the street, to match its neighbours.</summary>
    private const double StreetHover = 2;

    internal void RenderAt(double seconds)
    {
        _seconds = seconds;
        _tubes.InvalidateVisual();
    }

    // -1 when this half is the receding corner, 0 at the diagonal, +1 when it owns the card.
    internal void Sweep(double expansion)
    {
        double next = Math.Clamp(expansion * _half, -1, 1);
        if (_opening == next) return;
        _opening = next;
        _tubes.InvalidateVisual();
        _light.InvalidateVisual();
    }

    private (double X, double Y, double Scale) LayoutSign()
    {
        double w = Bounds.Width, h = Bounds.Height;
        double x = w * .5, y = h * .445, scale = Math.Min(w * .86 / 120, h * .695 / 100);
        if (_street) { y = h * .385; scale *= .93; }   // the door's name takes two lines
        if (_half != 0)
        {
            double grow = Math.Max(0, _opening), shrink = Math.Max(0, -_opening);
            x = w * (.5 - _half * (.235 * (1 - grow) + .145 * shrink));
            y = h * (.5 - _half * (.125 - .19 * grow + .24 * shrink));
            scale = Math.Min(w, h) * (.0037 + .00265 * grow - .0023 * shrink);
        }
        return (x,y,scale);
    }

    private void DrawLight(DrawingContext dc)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var (x,y,_) = LayoutSign();
        Backlight(dc,Bounds.Width,Bounds.Height,x,y);
    }

    private void DrawTubes(DrawingContext dc)
    {
        var (x,y,scale) = LayoutSign();
        if (scale<=0) return;
        if (_street)
        {
            DrawStreet(dc, Key, x, y, 120 * scale, 1, _seconds, _seconds > 0 ? StreetHover : 0);
            return;
        }
        using var fit = dc.PushTransform(Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation(x - 60 * scale, y - 50 * scale));
        foreach (var piece in Sign(Key))
        {
            var (motion, opacity) = Pose(piece.Name, _seconds);
            using var move = dc.PushTransform(motion);
            using var fade = dc.PushOpacity(opacity);
            dc.DrawImage(piece.Image, new Rect(-10, -10, 140, 120));
        }
    }

    private static (Matrix, double) Pose(string part, double seconds)
    {
        static Matrix Move(double x, double y) => Matrix.CreateTranslation(x, y);
        static Matrix Turn(double x, double y, double angle) =>
            Move(-x,-y) * Matrix.CreateRotation(angle * Math.PI / 180) * Move(x,y);
        static Matrix Zoom(double x, double y, double scale) =>
            Move(-x,-y) * Matrix.CreateScale(scale,scale) * Move(x,y);
        static double Pulse(double phase) => .5 - .5 * Math.Cos(Math.Tau * phase);
        double Wave(double period) => Pulse(seconds / period);
        if (seconds <= 0) return (Matrix.Identity, 1);
        double soap = Wave(1.85);
        switch (part)
        {
            case "badge":
                // Reflect at the two side walls twice for every lap between top and bottom.
                double phase = seconds / 3.2;
                static double Triangle(double t) => 1 - 4 * Math.Abs(t - Math.Floor(t) - .5);
                return (Move(9 * Triangle(2 * phase + .25), -14 * Triangle(phase + .25)), 1);
            case "leftArm":
            case "rightArm":
                double sweep = Pulse(Math.Min(1, (seconds / 1.65 % 1) / .85));
                return (Turn(part == "leftArm" ? 49 : 91, 85, 36 * sweep), 1);
            case "gleam":
            case "shine":
                double shine = Wave(part == "gleam" ? 1.65 : 1.8);
                return (Move(5 * shine, -3 * shine), 1 - .9 * shine);
            case "brain":
                double sag = Wave(1.8);
                return (Move(-60,-20) * Matrix.CreateScale(1 - .03 * sag, 1 + .07 * sag) * Move(60,20), 1);
            case "drop":
                double drip = seconds / 1.8 % 1;
                return drip < .55
                    ? (Zoom(59,74,1 - .45 * drip * drip) * Move(0,52 * drip * drip), Math.Clamp((.55 - drip) / .23,0,1))
                    : (Zoom(59,74,1 - Pulse(drip)), 1 - Pulse(drip));
            case "soapBig": return (Zoom(43,58,1 + .09 * soap) * Move(soap,-5 * soap), 1);
            case "soapTiny": return (Move(3 * soap,-7 * soap), 1);
            case "soapTop":
                double pop = seconds / 1.85 % 1;
                return pop < .45
                    ? (Zoom(86,28,1 + .7 * pop) * Move(6 * pop,-6 * pop), Math.Clamp((.45 - pop) / .2,0,1))
                    : (Zoom(86,28,1 - Pulse(pop)), Math.Clamp((pop - .45) / .4,0,1));
            case "twinkle":
            case "rays": return (Zoom(60,50,1 - .08 * soap), 1 - .52 * soap);
            case "photo": return (Turn(60,74,7 * Wave(1.9)) * Move(3 * Wave(1.9),-4 * Wave(1.9)), 1);
            case "backPhoto": return (Turn(56,66,-8 * Wave(1.9)), 1);
            case "coil": return (Turn(60,51,360 * (seconds / 4.5 % 1)), 1);
            case "heart": return (Zoom(60,43,1 + .18 * Wave(.9)), 1);
            case "hasp": return (Turn(41,39,-11 * Wave(2)) * Move(0,-3 * Wave(2)), 1);
            case "clap": return (Turn(21,42,12 * Pulse(Math.Min(1,(seconds / 1.9 % 1) / .65))), 1);
            case "play": return (Zoom(60,63,1 + .18 * Wave(.95)), 1);
            case "digits": return (Turn(52,52,9 * Wave(1.7)) * Move(0,-4 * Wave(1.7)), 1);
            case "quote1":
            case "quote2":
                double time = Math.Max(0,seconds - (part == "quote1" ? 0 : .2));
                return (Move(0,-7 * Pulse(Math.Min(1,(time / 1.7 % 1) * 2))), 1);
            default: return (Matrix.Identity, 1);
        }
    }
}
