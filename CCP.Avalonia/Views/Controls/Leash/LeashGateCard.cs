// PORTED from WPF ConditioningControlPanel/Controls/Leash/LeashGateCard.cs (THE GATE, leashed side).
// The oldest pending punishment stands over the panel: "Vex says / Lines, five times", progress pips
// (or a bar), the one action, a PUNISHED stamp, the pardon button when a token is held. Panic and Cut
// leash sit on the card ALWAYS; neither is ever disabled here.
// WPF glow effects are BoxShadows here (P82): the card, the bar fill, the chunky buttons and the sparks.
// The look pieces (Chunky, Icon, Stamp) follow WPF LeashLook.cs; icons are its drawn vector paths.
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Avalonia.Controls.Presenters;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Services.Billboard;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Leash;
using F = ConditioningControlPanel.Avalonia.Views.Controls.FriendsDrawer;
using LeashUiRules = ConditioningControlPanel.Controls.Leash.LeashUiRules;

namespace ConditioningControlPanel.Avalonia.Views.Controls.Leash;

public sealed class LeashGateCard : Grid
{
    // WPF LeashLook.Ink (LeashLook.cs:26), the chunky rim (:97) and the pip track (:250).
    private static readonly IBrush Ink = new ImmutableSolidColorBrush(Color.FromRgb(0x1B, 0x10, 0x26));
    private static readonly IBrush Rim = new ImmutableSolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush PipIdle = new ImmutableSolidColorBrush(Color.FromRgb(0x4A, 0x35, 0x61));
    private static readonly IBrush ExitGround = new ImmutableSolidColorBrush(Color.FromRgb(0x2E, 0x20, 0x46));
    private static readonly IBrush BarTrack = new ImmutableSolidColorBrush(Color.FromRgb(0x2A, 0x1C, 0x40));
    private Punishment? _p;
    private int _pardons;
    private int _done;
    private int _total;
    private bool _running;
    private bool _unplayable;
    private readonly Border _card = new();
    private readonly StackPanel _body = new();
    private readonly Canvas _fx = new() { IsHitTestVisible = false, ClipToBounds = false };
    private readonly ScaleTransform _cardScale = new(1, 1);
    private readonly List<(Border Dot, double X, double Y, double Duration, long Start)> _sparks = new();
    private BeatLoop? _beat;
    private Border? _stamp;
    private StackPanel? _pipRow;
    private ScaleTransform? _stampScale, _pipScale;
    private RotateTransform? _stampTurn;
    private long _entranceAt, _stampAt, _pipAt;
    private bool _entrance, _stamping, _popping;
    private double _amount;

    public event Action<Punishment>? StartRequested;
    public event Action<Punishment>? PardonRequested;
    public event Action? PanicRequested;
    public event Action? CutRequested;
    /// <summary>"Not now" on a video that will not play: the gate stands down (the punishment stays pending).</summary>
    public event Action? LaterRequested;

    public LeashGateCard()
    {
        IsVisible = false;
        Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x08, 0x05, 0x10));
        Tag = "leash-gate";
        _card.Width = 400;
        _card.HorizontalAlignment = HorizontalAlignment.Center;
        _card.VerticalAlignment = VerticalAlignment.Center;
        _card.CornerRadius = new CornerRadius(18);
        _card.Padding = new Thickness(22, 20, 22, 18);
        _card.BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0x5F, 0x7A));
        _card.BorderThickness = new Thickness(1);
        _card.Background = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.9, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.8, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.FromRgb(0x3A, 0x10, 0x30), 0), new GradientStop(Color.FromRgb(0x0D, 0x09, 0x14), 1) },
        };
        _card.BoxShadow = BoxShadows.Parse("0 0 30 0 #40FF5F7A");
        _card.RenderTransformOrigin = RelativePoint.Center;
        _card.RenderTransform = _cardScale;
        _card.Child = new Grid { Children = { _body, _fx } };
        DetachedFromVisualTree += (_, _) => StopFx();
        Children.Add(_card);
    }

    public bool IsUp => IsVisible;
    public string? Pid => _p?.Pid;
    public bool ShowsUnplayable => IsUp && _unplayable;
    internal bool Running => _running;
    internal (int Done, int Total) ProgressShown => (_done, _total);

    /// <summary>Shows (or refreshes) the card for <paramref name="p"/>.</summary>
    public void Present(Punishment p, int pardons, bool unplayable = false)
    {
        bool fresh = _p?.Pid != p.Pid || !IsUp;
        if (_p?.Pid != p.Pid) { _done = 0; _total = LeashUiRules.Pips(p); _running = false; }
        _p = p;
        _pardons = pardons;
        _unplayable = unplayable;
        if (unplayable) _running = false;
        Render();
        bool entering = !IsUp;
        IsVisible = true;
        if (entering || fresh)
        {
            _amount = F.FeedMotionAmount;
            if (entering && _amount > 0 && !RenderProof.Rendering)
            {
                _entrance = true;
                _entranceAt = BeatLoop.Time.GetTimestamp();
            }
            if (fresh)
            {
                if (_amount > 0 && !RenderProof.Rendering && _stamp != null)
                {
                    _stamping = true;
                    _stampAt = BeatLoop.Time.GetTimestamp();
                    _stampScale = new ScaleTransform(1, 1);
                    _stampTurn = new RotateTransform(10);
                    _stamp.RenderTransformOrigin = RelativePoint.Center;
                    _stamp.RenderTransform = new TransformGroup { Children = { _stampScale, _stampTurn } };
                }
            }
            StartFx();
        }
        if (!fresh) return;
        Platform.LeashSound.Stamp(DateTime.UtcNow);   // WPF LeashGateCard.StampIn (LeashGateCard.cs:290)
        // The panel only presents the gate while it is up and idle: the punishment is on screen.
        try { Platform.LeashHead.Service?.NoteShown(p.Pid); }
        catch (Exception ex) { Serilog.Log.Debug("[Leash] gate seen note failed: {E}", ex.Message); }
    }

    public void Dismiss() { StopFx(); IsVisible = false; }

    /// <summary>The runner moved: pips fill, the button relabels.</summary>
    public void SetProgress(int done, int total, bool running)
    {
        bool moved = done > _done;
        (_done, _total, _running) = (done, total, running);
        Render();
        _amount = F.FeedMotionAmount;
        if (moved && _amount > 0 && !RenderProof.Rendering && _pipRow != null && done > 0 && done <= _pipRow.Children.Count
            && _pipRow.Children[done - 1] is Control pip)
        {
            _pipScale = new ScaleTransform(1, 1);
            pip.RenderTransformOrigin = RelativePoint.Center;
            pip.RenderTransform = _pipScale;
            _popping = true;
            _pipAt = BeatLoop.Time.GetTimestamp();
            UpdateLayout(); Spark(pip);
            StartFx();
        }
    }

    /// <summary>The runner went idle without finishing: the pips stay, the button is live again.</summary>
    public void StopRunning()
    {
        if (!_running) return;
        _running = false;
        Render();
    }

    private void Render()
    {
        _body.Children.Clear();
        _pipRow = null;
        if (_p is not { } p) return;

        var top = new Grid();
        var help = LeashExplainWindow.HelpButton("gate", () => TopLevel.GetTopLevel(this) as Window);
        help.HorizontalAlignment = HorizontalAlignment.Left;
        help.VerticalAlignment = VerticalAlignment.Top;
        top.Children.Add(help);
        // WPF LeashLook.Stamp (LeashLook.cs:333-355): mono 11 bold, padding 6,2, 0.88 opacity, tilted 10 deg.
        var stamp = _stamp = new Border
        {
            BorderBrush = F.Red, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2),
            Opacity = 0.88, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            RenderTransformOrigin = RelativePoint.Center, RenderTransform = new RotateTransform(10), Tag = "leash-gate-stamp",
            Child = F.Label(Loc.Get("leash_gate_stamp"), 11, F.Red, F.Mono, FontWeight.Bold),
        };
        top.Children.Add(stamp);
        var from = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        var av = F.Avatar(p.From.Name, 26, null, p.From.Look, p.From.AvatarUrl);
        av.Margin = new Thickness(0, 0, 8, 0);
        from.Children.Add(av);
        from.Children.Add(F.Label(Loc.GetF("leash_gate_says", p.From.Name), 13.5, F.Gold, null, FontWeight.SemiBold));
        top.Children.Add(from);
        _body.Children.Add(top);

        var (key, arg) = LeashUiRules.GateTitle(p);
        var big = Centered(F.Label(Loc.GetF(key, arg), 30, F.Text, F.Display, FontWeight.SemiBold), 12);
        big.Tag = "leash-gate-title";
        _body.Children.Add(big);

        if (_unplayable)
        {
            // The video would not play and the holder could not be told: say so, no Play button,
            // Pardon and Cut stay, "Not now" stands the gate down.
            var why = Centered(F.Label(Loc.GetF("leash_gate_unplayable", p.From.Name), 13, F.Gold, null, FontWeight.SemiBold), 12);
            why.Tag = "leash-gate-unplayable";
            _body.Children.Add(why);
            var later = Chunky(Loc.Get("leash_gate_later"), pink: false, null, 14, "leash-gate-later", 14);   // WPF :178
            later.Click += (_, _) => LaterRequested?.Invoke();
            _body.Children.Add(later);
        }
        else
        {
            _body.Children.Add(ProgressView(p));
            var go = Chunky(_running ? Loc.Get("leash_gate_running") : Loc.Get(LeashUiRules.GateActionKey(p, _done)),
                pink: true, PunishIcon(p.Kind), 16, "leash-gate-go", 14);
            go.IsEnabled = !_running;
            go.Click += (_, _) => { if (_p != null) StartRequested?.Invoke(_p); };
            _body.Children.Add(go);
        }

        if (_pardons > 0)
        {
            var pardon = Chunky(Loc.GetF("leash_gate_pardon", _pardons), pink: false, "star", 12.5, "leash-gate-pardon", 8);
            pardon.Click += (_, _) => { if (_p != null) PardonRequested?.Invoke(_p); };
            _body.Children.Add(pardon);
        }

        var hours = Math.Max(1, (int)Math.Ceiling((p.ExpiresAt - DateTimeOffset.UtcNow).TotalHours));
        var note = F.Label(Loc.GetF("leash_gate_expires", hours), 11, F.Dim);
        note.HorizontalAlignment = HorizontalAlignment.Center;
        note.Margin = new Thickness(0, 10, 0, 0);
        _body.Children.Add(note);

        // The two ways out. Always here, never disabled.
        var exits = new UniformGrid { Columns = 2, Margin = new Thickness(0, 14, 0, 0) };
        var panic = Exit(Loc.Get("leash_gate_panic"), F.Red, "panic", "leash-gate-panic");
        panic.Margin = new Thickness(0, 0, 4, 0);
        panic.Click += (_, _) => PanicRequested?.Invoke();
        var cut = Exit(Loc.Get("leash_cut"), F.Mint, "scissors", "leash-gate-cut");
        cut.Margin = new Thickness(4, 0, 0, 0);
        cut.Click += (_, _) => CutRequested?.Invoke();
        exits.Children.Add(panic);
        exits.Children.Add(cut);
        _body.Children.Add(exits);
    }

    private static TextBlock Centered(TextBlock t, double top)
    {
        (t.TextWrapping, t.TextTrimming, t.TextAlignment) = (TextWrapping.Wrap, TextTrimming.None, TextAlignment.Center);
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.Margin = new Thickness(0, top, 0, 0);
        return t;
    }

    private static StackPanel IconAndText(string? icon, double iconSize, string text, double size, IBrush fg)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        if (icon != null)
        {
            var g = Icon(icon, fg, iconSize);
            (g.Margin, g.VerticalAlignment) = (new Thickness(0, 0, 6, 0), VerticalAlignment.Center);
            sp.Children.Add(g);
        }
        sp.Children.Add(F.Label(text, size, fg, F.Display, FontWeight.SemiBold));
        return sp;
    }

    /// <summary>WPF LeashLook.Chunky (LeashLook.cs:64-101), horizontal: a top-lit gradient (Pink FF8CC6 to FF5FB4 with
    /// Ink words, Ghost 2E2046 to 261A3C with Muted words), a 33FFFFFF rim, radius 11, padding 8,7, a 15 px drawn icon,
    /// and for Pink a 12 px glow of the foot colour at 0.35, the presenter's own box shadow (P82).</summary>
    private static Button Chunky(string text, bool pink, string? icon, double size, string tag, double top)
    {
        var (hi, lo) = pink ? (Color.FromRgb(0xFF, 0x8C, 0xC6), Color.FromRgb(0xFF, 0x5F, 0xB4)) : (Color.FromRgb(0x2E, 0x20, 0x46), Color.FromRgb(0x26, 0x1A, 0x3C));
        var fg = pink ? Ink : F.Muted;
        IBrush body = new ImmutableLinearGradientBrush(new[] { new ImmutableGradientStop(0, hi), new ImmutableGradientStop(1, lo) },
            startPoint: new RelativePoint(0, 0, RelativeUnit.Relative), endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));
        var b = F.Pill(IconAndText(icon, 15, text, size, fg), body, fg, tag, Rim, body);
        (b.HorizontalAlignment, b.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Center);
        (b.Padding, b.CornerRadius, b.Margin) = (new Thickness(8, 7, 8, 7), new CornerRadius(11), new Thickness(0, top, 0, 0));
        if (pink)
        {
            var glow = new BoxShadows(new BoxShadow { Blur = 12, Color = Color.FromArgb(0x59, lo.R, lo.G, lo.B) });
            b.Styles.Add(new Style(x => x.OfType<Button>().Template().OfType<ContentPresenter>().Name("PART_ContentPresenter"))
            { Setters = { new Setter(ContentPresenter.BoxShadowProperty, glow) } });
        }
        return b;
    }

    /// <summary>WPF LeashGateCard.Exit (:223-233): a 14 px drawn icon, 13 Display SemiBold words, 2E2046 ground.</summary>
    private static Button Exit(string text, IBrush accent, string icon, string tag)
    {
        var b = F.Pill(IconAndText(icon, 14, text, 13, accent), ExitGround, accent, tag, F.Line2);
        (b.HorizontalAlignment, b.HorizontalContentAlignment) = (HorizontalAlignment.Stretch, HorizontalAlignment.Center);
        (b.Padding, b.CornerRadius) = (new Thickness(8, 7, 8, 7), new CornerRadius(10));
        return b;
    }

    // WPF LeashLook.cs:187-205: (path data, filled, stroke width) per icon in a 24 unit box; the ones the gate draws.
    private static readonly Dictionary<string, (string Data, bool Fill, double Stroke)[]> Icons = new()
    {
        ["lock"] = new[] { ("M8,10 L16,10 A3,3 0 0 1 19,13 L19,18 A3,3 0 0 1 16,21 L8,21 A3,3 0 0 1 5,18 L5,13 A3,3 0 0 1 8,10 Z", true, 0.0), ("M8,10 V7 A4,4 0 0 1 16,7 V10", false, 2.4) },
        ["eye"] = new[] { ("M2,12 C2,12 6,5 12,5 C18,5 22,12 22,12 C22,12 18,19 12,19 C6,19 2,12 2,12 Z", false, 2.0), ("M8.8,12 A3.2,3.2 0 1 0 15.2,12 A3.2,3.2 0 1 0 8.8,12 Z", true, 0.0) },
        ["scissors"] = new[] { ("M3,6 A3,3 0 1 0 9,6 A3,3 0 1 0 3,6 Z", false, 2.0), ("M3,18 A3,3 0 1 0 9,18 A3,3 0 1 0 3,18 Z", false, 2.0), ("M8.5,7.5 L20,18 M8.5,16.5 L20,6", false, 2.0) },
        ["star"] = new[] { ("M12,2 L15,8.5 L22,9.3 L16.8,14.1 L18.2,21.1 L12,17.6 L5.8,21 L7.2,14 L2,9.3 L9,8.5 Z", true, 0.0) },
        ["play"] = new[] { ("M7,4 V20 L20,12 Z", true, 0.0) },
        ["bubble"] = new[] { ("M3,12 A8,8 0 1 0 19,12 A8,8 0 1 0 3,12 Z", false, 2.0), ("M6,9 A2,2 0 1 0 10,9 A2,2 0 1 0 6,9 Z", true, 0.0) },
        ["panic"] = new[] { ("M12,2 A10,10 0 1 0 12.01,2 Z", false, 2.2), ("M12,7 V13 M12,16.5 V17", false, 2.6) },
        ["clock"] = new[] { ("M12,2 A10,10 0 1 0 12.01,2 Z", false, 2.0), ("M12,6 V12 L16,14", false, 2.2) },
    };

    /// <summary>WPF LeashLook.Icon (:207-227): the drawn icon in a 24 box, scaled to <paramref name="size"/>.</summary>
    internal static Control Icon(string name, IBrush brush, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        if (Icons.TryGetValue(name, out var parts))
            foreach (var (data, fill, stroke) in parts)
            {
                var p = new Path { Data = Geometry.Parse(data), StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round };
                if (fill) p.Fill = brush;
                else { p.Stroke = brush; p.StrokeThickness = stroke; }
                canvas.Children.Add(p);
            }
        return new Viewbox { Width = size, Height = size, Child = canvas, Tag = "leash-icon:" + name };
    }

    private Control ProgressView(Punishment p)
    {
        int n = LeashUiRules.Pips(p);
        if (n > 0)
        {
            var row = _pipRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), Tag = "leash-gate-pips" };
            double w = n > 6 ? 24 : 32;
            for (int i = 0; i < n; i++)
            {
                bool done = i < _done;
                var pip = new Border
                {
                    Width = w, Height = w * 1.3, CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(2),
                    BorderBrush = done ? F.Pink : PipIdle,
                    Background = done ? F.Pink : Brushes.Transparent, Margin = new Thickness(3, 0, 3, 0),
                    Tag = done ? "leash-pip-done" : "leash-pip",
                };
                // WPF :250: the drawn lock in Ink, stretched to the pip inside a 5 px margin.
                if (done) pip.Child = new Viewbox { Margin = new Thickness(5), Child = Icon("lock", Ink, 16) };
                row.Children.Add(pip);
            }
            return row;
        }
        var track = new Grid { Height = 12, Margin = new Thickness(10, 16, 10, 0), Tag = "leash-gate-bar" };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(6), Background = BarTrack });
        double frac = _total > 0 ? Math.Clamp(_done / (double)_total, 0, 1) : 0;
        // WPF :269-273 sizes the fill 356 * frac in a 336 track (it overflows past 94%): the track's own width here.
        // Its Glow(Pink, 10, 0.6) is the fill's box shadow (P82).
        track.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left, Width = 336 * frac, Tag = "leash-gate-bar-fill",
            BoxShadow = new BoxShadows(new BoxShadow { Blur = 10, Color = Color.FromArgb(0x99, 0xFF, 0x5F, 0xB4) }),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromRgb(0xFF, 0x5F, 0xB4), 0), new GradientStop(Color.FromRgb(0xFF, 0xCF, 0x6B), 1) },
            },
        });
        return track;
    }

    private void StartFx()
    {
        if (!_entrance && !_stamping && !_popping && _sparks.Count == 0) return;
        if (_beat != null) return;
        _beat = new BeatLoop(this, _ => AdvanceFx());
        _beat.Start();
    }

    private void StopFx()
    {
        _beat?.Stop(); _beat = null;
        _entrance = _stamping = _popping = false;
        Opacity = 1;
        _cardScale.ScaleX = _cardScale.ScaleY = 1;
        if (_stampScale != null) _stampScale.ScaleX = _stampScale.ScaleY = 1;
        if (_stampTurn != null) _stampTurn.Angle = 10;
        if (_pipScale != null) _pipScale.ScaleX = _pipScale.ScaleY = 1;
        _fx.Children.Clear(); _sparks.Clear();
    }

    private void AdvanceFx()
    {
        double Age(long at) => BeatLoop.Time.GetElapsedTime(at).TotalMilliseconds;
        double Thud(double ms) => BillboardTiming.Thud(Math.Clamp(ms / 340, 0, 1));
        if (_entrance)
        {
            double ms = Age(_entranceAt);
            Opacity = Math.Clamp(ms / 200, 0, 1);
            _cardScale.ScaleX = _cardScale.ScaleY = 1 + 0.06 * _amount * (1 - Thud(ms));
            if (ms >= 340) _entrance = false;
        }
        if (_stamping && _stampScale != null && _stampTurn != null)
        {
            double ms = Age(_stampAt);
            double t = Thud(ms - 180);
            _stampScale.ScaleX = _stampScale.ScaleY = ms < 180 ? 1 : 1 + 1.4 * _amount * (1 - t);
            _stampTurn.Angle = ms < 180 ? 10 : -14 * _amount + (10 + 14 * _amount) * t;
            if (ms >= 520) _stamping = false;
        }
        if (_popping && _pipScale != null)
        {
            double ms = Age(_pipAt);
            _pipScale.ScaleX = _pipScale.ScaleY = 1 + 0.4 * _amount * (1 - Thud(ms));
            if (ms >= 340) _popping = false;
        }
        for (int i = _sparks.Count - 1; i >= 0; i--)
        {
            var (dot, x, y, duration, start) = _sparks[i];
            double p = Math.Clamp(Age(start) / duration, 0, 1), q = 1 - (1 - p) * (1 - p);
            if (dot.RenderTransform is TranslateTransform t) { t.X = x * q; t.Y = y * q; }
            dot.Opacity = 1 - p;
            if (p >= 1) { _fx.Children.Remove(dot); _sparks.RemoveAt(i); }
        }
        if (!_entrance && !_stamping && !_popping && _sparks.Count == 0) StopFx();
    }

    private void Spark(Control pip)
    {
        var center = pip.TranslatePoint(new Point(pip.Bounds.Width / 2, pip.Bounds.Height / 2), _fx);
        if (center is not { } c) return;
        var rng = Random.Shared;
        for (int i = 0; i < (int)(8 * _amount); i++)
        {
            double size = 3 + rng.NextDouble() * 4, angle = rng.NextDouble() * Math.PI * 2;
            double distance = (24 + rng.NextDouble() * 60) * _amount;
            // WPF LeashFx.Sparks (LeashFx.cs:169): a round dot with Glow(colour, 6, 0.9), a box shadow here (P82).
            var colour = i % 2 == 0 ? Color.FromRgb(0xFF, 0x5F, 0xB4) : Color.FromRgb(0xFF, 0xCF, 0x6B);
            var dot = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = i % 2 == 0 ? F.Pink : F.Gold,
                BoxShadow = new BoxShadows(new BoxShadow { Blur = 6, Color = Color.FromArgb(0xE6, colour.R, colour.G, colour.B) }),
                IsHitTestVisible = false, RenderTransform = new TranslateTransform(), Tag = "leash-gate-spark" };
            Canvas.SetLeft(dot, c.X - size / 2); Canvas.SetTop(dot, c.Y - size / 2);
            _fx.Children.Add(dot);
            _sparks.Add((dot, Math.Cos(angle) * distance, Math.Sin(angle) * distance + 10,
                520 + rng.Next(320), BeatLoop.Time.GetTimestamp()));
        }
    }

    private static string PunishIcon(PunishKind k) => k switch
    {
        PunishKind.Lines => "lock",
        PunishKind.Pink => "eye",
        PunishKind.Bubbles => "bubble",
        PunishKind.Video => "play",
        _ => "clock",
    };
}
