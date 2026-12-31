using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Season;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>Port of WPF Services/Season/WinterHats.cs: Santa hats drawn in code over EMI's desk sprite,
/// the Sparkle wallet's croupier EMI, and the launcher's square logo while <see cref="WinterSeason.IsOn"/>.</summary>
public static class WinterHats
{
    private static bool _wired;
    private static readonly ConditionalWeakTable<Window, object> Done = new();
    internal static readonly Size CroupierCanvas = new(954, 995);
    internal static readonly Point CroupierHatOrigin = new(508.7, 9.3);
    internal const double CroupierHatCell = 12.67;

    public static void Wire()
    {
        if (_wired) return; _wired = true;
        try
        {
            Control.LoadedEvent.AddClassHandler<Window>((w, e) => { if (ReferenceEquals(e.Source, w)) Dress(w); });
            if (Application.Current?.ApplicationLifetime is global::Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d)
                foreach (var w in d.Windows) if (w.IsLoaded) Dress(w);
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "winter hats wire"); }
    }

    internal static void Dress(Window w)
    {
        try
        {
            if (Done.TryGetValue(w, out _)) return; Done.Add(w, new object());
            // Code-only windows (overlays, speech bubbles) have no XAML NameScope; FindControl throws on them.
            if (NameScope.GetNameScope(w) is null) return;
            if (w.FindControl<Grid>("BodyRoot") is { } body && w.FindControl<Control>("DeskHatOverImage") is { } deskHat)
            {
                var hat = new SantaHat { AnchorX = 575.0 / 859, AnchorY = 176.0 / 869, UnitOfWidth = 6.4 / 859, Tilt = .18, Pixel = true, Blocked = () => deskHat.IsVisible };
                int at = body.Children.IndexOf(deskHat);
                if (w.FindControl<Control>("DeskToyOverImage") is { } toy && body.Children.IndexOf(toy) > at) at = body.Children.IndexOf(toy);
                void OnDeskHat(object? _, AvaloniaPropertyChangedEventArgs e) { if (e.Property == Visual.IsVisibleProperty) hat.Refresh(); }
                hat.BindExtra(() => deskHat.PropertyChanged += OnDeskHat, () => deskHat.PropertyChanged -= OnDeskHat);
                body.Children.Insert(at + 1, hat); hat.Refresh(animate: false);
            }
            if (w.FindControl<Views.Controls.SparkleWallet>("HeaderSparkleWallet") is { } wallet && NameScope.GetNameScope(wallet) is not null && wallet.FindControl<Grid>("CroupierBody") is { } croupier) DressCroupier(croupier);
            if (w.FindControl<Image>("WordmarkImage") is { } mark) Adorn(mark, .6, .16, .42 / 28, .12);
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "winter hats dress"); }
    }

    internal static SantaHat DressCroupier(Grid croupier, bool always = false)
    {
        var hat = new SantaHat { Pixel = true, Always = always, PixelCanvas = CroupierCanvas, PixelCell = CroupierHatCell, PixelOrigin = CroupierHatOrigin };
        // Sub-pixel cells vanish when aliased at wallet size (WPF 77f345556e).
        RenderOptions.SetEdgeMode(hat, EdgeMode.Unspecified);
        int at = croupier.Children.Count;
        for (int i = 0; i < croupier.Children.Count; i++) if (croupier.Children[i].Name == "MascotFace") { at = i; break; }
        croupier.Children.Insert(at, hat); hat.Refresh(animate: false); return hat;
    }

    private static void Adorn(Control target, double anchorX, double anchorY, double unit, double tilt)
    {
        void Attach()
        {
            if (AdornerLayer.GetAdornerLayer(target) is not { } layer) return;
            var hat = new SantaHat { AnchorX = anchorX, AnchorY = anchorY, UnitOfWidth = unit, Tilt = tilt };
            AdornerLayer.SetAdornedElement(hat, target); AdornerLayer.SetIsClipEnabled(hat, false);
            void Detach(object? _, VisualTreeAttachmentEventArgs __) { target.DetachedFromVisualTree -= Detach; if (hat.Parent is Panel p) p.Children.Remove(hat); }
            target.DetachedFromVisualTree += Detach; layer.Children.Add(hat); hat.Refresh(animate: false);
        }
        if (target.IsLoaded) Attach();
        else { void OnLoaded(object? _, global::Avalonia.Interactivity.RoutedEventArgs __) { target.Loaded -= OnLoaded; Attach(); } target.Loaded += OnLoaded; }
    }
}

public sealed class SantaHat : Control
{
    public double AnchorX { get; init; } = .5; public double AnchorY { get; init; } = .2;
    public double UnitOfWidth { get; init; } = .03; public double Tilt { get; init; }
    public Func<bool>? Blocked { get; set; } public bool Always { get; init; }
    public Size PixelCanvas { get; init; } = new(859, 869); public double PixelCell { get; init; } = 10.1; public Point PixelOrigin { get; init; } = new(439.15, -3.48);
    private bool _pixel, _listening; private Action? _attachExtra, _detachExtra; private BeatLoop? _fade; private double _from, _to, _dur;
    public bool Pixel { get => _pixel; init { _pixel = value; if (value) RenderOptions.SetEdgeMode(this, EdgeMode.Aliased); } }

    // Per hat: a Geometry is an AvaloniaObject owned by the thread that made it.
    private readonly Geometry Crown = Geometry.Parse("M -15,0 Q -7,-27 10,-31 Q 24,-33 26,-19 Q 15,-22 15,0 Z");
    private static readonly IBrush CrownFill = new ImmutableLinearGradientBrush(
        new[] { new ImmutableGradientStop(0, Color.FromRgb(0xFF, 0x4A, 0x64)), new ImmutableGradientStop(1, Color.FromRgb(0xB3, 0x12, 0x2F)) },
        startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(1, 1, RelativeUnit.Relative));
    private static readonly IBrush Shade = new ImmutableSolidColorBrush(Color.FromRgb(0xDF, 0xE8, 0xF7));
    private static readonly IPen Edge = new ImmutablePen(new ImmutableSolidColorBrush(Color.FromArgb(0x66, 0x2A, 0x0A, 0x18)), .9);
    internal static readonly string[] PixelMap =
    {
        "...............oo............", "...........ooooLLooo.........", "..........oLRLLLLLLLoo.......", ".........oLLRRRRRLLLLLo......",
        "........oLLLRRRRRRRRRRRo.....", ".......oLLLRRRRRRRRRRRRRo....", "......oLLLLRRRRRRRRRDRRRo....", "......oLLLRRRRRRDDoooDDRRo...",
        ".....oLLLRRRRRRRRDDoooDDRo...", ".....oLLLRRRRRRRRDDoooDDDo...", "....oLLLRRRRRRRRRDDDoooDDo...", "....oLLLRRRRRRRRRRDDoooDWRo..",
        "...oLLLLRRRRRRRRRRDDDooWWWo..", "...oLLLRRRRRRRRRRRDDDoWWWWWo.", ".ooWWLLWWRRRRRRRRRDDDDWWWWWWo", "oWWWWWWWWWRWWRRWWRRDDDoWWWSSo",
        "oWWWWWWWWWWWWWWWWRRWWDDWSWSo.", ".oWWWWWWWWWWWWWWWWWWWWWWoSo..", ".oWSSWWSSWWWWWWWWWWWWWWWWo...", ".oSooSSooSWSSWWSSWWWWWWWSo...",
        "..o..oo..oSooSSooWWSSWWSo....", "..........o..oo.oSSooSSo.....", ".................oo..oo......",
    };
    private static readonly Lazy<(IBrush Brush, Rect Rect)[]> PixelRuns = new(() =>
    {
        var brushes = new Dictionary<char, IBrush>(); var runs = new List<(IBrush, Rect)>();
        for (int y = 0; y < PixelMap.Length; y++)
            for (int x = 0; x < PixelMap[y].Length;)
            {
                char c = PixelMap[y][x]; int x2 = x; while (x2 < PixelMap[y].Length && PixelMap[y][x2] == c) x2++;
                if (c != '.')
                {
                    if (!brushes.TryGetValue(c, out var b))
                        brushes[c] = b = new ImmutableSolidColorBrush(c switch { 'o' => Color.FromRgb(0x10, 0x13, 0x30), 'L' => Color.FromRgb(0xFF, 0x5F, 0x73), 'D' => Color.FromRgb(0xA1, 0x14, 0x2F), 'W' => Colors.White, 'S' => Color.FromRgb(0xC9, 0xD8, 0xF2), _ => Color.FromRgb(0xD9, 0x2B, 0x45) });
                    runs.Add((b, new Rect(x, y, (x2 - x) + .005, 1.005)));
                }
                x = x2;
            }
        return runs.ToArray();
    });

    public SantaHat() { IsHitTestVisible = false; Focusable = false; Opacity = 0; IsVisible = false; HorizontalAlignment = global::Avalonia.Layout.HorizontalAlignment.Stretch; VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Stretch; }
    internal void BindExtra(Action attach, Action detach) { _attachExtra = attach; _detachExtra = detach; if (_listening) attach(); }
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); if (!_listening) { _listening = true; WinterSeason.Changed += OnSeasonChanged; _attachExtra?.Invoke(); } Refresh(animate: false); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { _fade?.Stop(); if (_listening) { _listening = false; WinterSeason.Changed -= OnSeasonChanged; _detachExtra?.Invoke(); } base.OnDetachedFromVisualTree(e); }
    private void OnSeasonChanged() { if (!Dispatcher.UIThread.CheckAccess()) Dispatcher.UIThread.Post(() => { if (_listening) Refresh(); }); else Refresh(); }
    private bool Wanted => Always || (WinterSeason.IsOn && !(Blocked?.Invoke() ?? false));
    public void Refresh(bool animate = true)
    {
        try
        {
            bool on = Wanted; double to = on ? 1 : 0; if (on) IsVisible = true;
            if (!animate || AmbientFxCanvas.Env.Level == ConditioningControlPanel.Models.MotionLevel.Off || !IsEffectivelyVisible || Math.Abs(Opacity - to) < .001) { _fade?.Stop(); Opacity = to; IsVisible = on; return; }
            _from = Opacity; _to = to; _dur = Math.Max(.01, ConditioningControlPanel.Services.Safety.GentleVisuals.Fade(.45));
            _fade ??= new BeatLoop(this, StepFade) { OnParked = FinishFade }; _fade.Stop(); _fade.Start();
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "santa hat refresh"); }
    }
    private void StepFade(double t) { double u = Math.Clamp(t / _dur, 0, 1); Opacity = _from + (_to - _from) * (u < .5 ? 2 * u * u : 1 - Math.Pow(-2 * u + 2, 2) / 2); if (u >= 1) FinishFade(); }
    private void FinishFade() { _fade?.Stop(); Opacity = _to; if (!Wanted) IsVisible = false; }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, h = Bounds.Height; if (w <= 0 || h <= 0) return;
        if (_pixel)
        {
            using (dc.PushTransform(Matrix.CreateScale(PixelCell, PixelCell) * Matrix.CreateTranslation(PixelOrigin.X, PixelOrigin.Y) * Matrix.CreateScale(w / PixelCanvas.Width, h / PixelCanvas.Height)))
                foreach (var (b, r) in PixelRuns.Value) dc.DrawRectangle(b, null, r);
            return;
        }
        double s = UnitOfWidth * w;
        using (dc.PushTransform(Matrix.CreateScale(s, s) * Matrix.CreateRotation(Tilt) * Matrix.CreateTranslation(AnchorX * w, AnchorY * h)))
        { dc.DrawGeometry(CrownFill, Edge, Crown); dc.DrawRectangle(Brushes.White, Edge, new Rect(-18, -5, 36, 10), 5, 5); dc.DrawRectangle(Shade, null, new Rect(-16, 2, 32, 2)); dc.DrawEllipse(Brushes.White, Edge, new Point(26, -18), 5.5, 5.5); }
    }
}
