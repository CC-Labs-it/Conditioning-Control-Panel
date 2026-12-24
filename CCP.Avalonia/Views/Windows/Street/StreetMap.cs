using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>
/// The whole street in one window laid over the panel (its own window, so the browser's native surface never covers
/// it). Walk along it, pick any sign, watch a gate open. Closing always works, also in the middle of a ceremony.
/// </summary>
internal sealed class StreetMap : Window
{
    private readonly DiscoveryBook _book;
    private readonly DiscoveryPlan _plan;
    private readonly StreetClock _clock;
    private readonly StreetScene _scene;
    private readonly StreetFx _fx;
    private readonly StreetEmi _emi;
    private readonly StreetText _title, _name;
    private readonly TranslateTransform _emiAt = new(), _cardAt = new();
    private readonly ScaleTransform _open = new(1, 1);
    private readonly StackPanel _card;
    private readonly ContentControl _pay = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Panel _goSeat = new();
    private readonly StreetButton _back, _on;
    private readonly (Border Frame, StreetSign Sign)[] _tabs = new (Border, StreetSign)[5];
    private readonly int _gate;
    private readonly int? _asked;
    private static StreetMap? _shown;
    private double _walked, _velocity;
    private double? _target;
    private int _chapter = -1, _near = -1;
    private bool _allLit, _closing;
    private (Point From, double Camera, Point Last, ulong At, bool Moved)? _drag;
    private long _wheel;

    internal int? Selected { get; private set; }
    internal bool ToggleHome { get; private set; }
    internal bool Busy => _scene.Busy;
    internal StreetScene Scene => _scene;
    internal StreetClock Clock => _clock;
    internal StreetEmi Emi => _emi;

    /// <param name="gate">A chapter whose gate opens now, or -1.</param>
    /// <param name="asked">The sign someone clicked: EMI goes there after a gate.</param>
    internal StreetMap(DiscoveryBook book, DiscoveryPlan plan, int pick, bool hidden, int gate = -1, int? asked = null)
    {
        _asked = asked;
        _book = book;
        _plan = plan;
        _gate = gate;
        Title = ExploreArt.T("title");
        WindowDecorations = WindowDecorations.None;
        ShowInTaskbar = false;
        CanResize = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = StreetScene.W + 60;
        Height = StreetScene.H + 60;
        _clock = new StreetClock(this);
        _scene = new StreetScene(_clock, book, plan) { Focusable = true, Cursor = new Cursor(StandardCursorType.SizeWestEast) };
        _fx = new StreetFx(_clock) { Width = StreetScene.W, Height = StreetScene.H };
        _emi = new StreetEmi(_clock, 104, gate > 0 ? StreetPlan.Chapters[gate].Outfit : gate == 0 ? "plain" : StreetPlan.Outfit(book));
        _title = new StreetText(_clock, 46, FontWeight.Bold) { Width = 800, Height = 60 };
        _name = new StreetText(_clock, 25) { Width = 300, Height = 34, Centered = true };
        var canvas = new Canvas { Width = StreetScene.W, Height = StreetScene.H, Children = { _scene } };
        void Put(Control c, double x, double y) { Canvas.SetLeft(c, x); Canvas.SetTop(c, y); canvas.Children.Add(c); }

        canvas.Children.Add(new Panel { Width = 104, Height = 106, RenderTransform = _emiAt, IsHitTestVisible = false, Children = { _emi } });
        Put(_title, 34, 18);
        _card = new StackPanel
        {
            Width = 300, Spacing = 6, RenderTransform = _cardAt,
            Children = { _name, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, Children = { _pay, _goSeat } } }
        };
        canvas.Children.Add(_card);

        var close = Round(Loc.Get("btn_close"), IconKind.Dismiss, Leave);
        var score = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, VerticalAlignment = VerticalAlignment.Center };
        if (Enumerable.Range(0, 30).Any(i => DiscoveryRewards.Pending(book, i) > 0)) score.Children.Add(StreetPay.Chip(DiscoveryRewards.Balance(book).ToString(), 23, 30));
        score.Children.Add(StreetPay.Words($"{book.Count} / 30", 23, "#FFFFFF"));
        var top = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 12,
            Children = { Pill(score, new Thickness(18, 0)), close }
        };
        Canvas.SetRight(top, 26);
        Canvas.SetTop(top, 22);
        canvas.Children.Add(top);

        _back = Round(ExploreArt.T("chapter_back"), IconKind.ChevronLeft, () => Pan(Near() - 1));
        _on = Round(ExploreArt.T("chapter_next"), IconKind.ChevronRight, () => Pan(Near() + 1));
        Put(_back, 22, 640);
        Put(_on, StreetScene.W - 74, 640);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        for (int c = 0; c < 5; c++) tabs.Children.Add(Tab(c));
        var bar = new Panel { Width = StreetScene.W, Children = { tabs }, Background = null };
        tabs.HorizontalAlignment = HorizontalAlignment.Center;
        Put(bar, 0, StreetScene.H - 88);
        var hide = new StreetButton(ExploreArt.T(hidden ? "restore" : "hide"), ExploreArt.T(hidden ? "restore" : "hide"), StreetButton.Look.Quiet,
            () => { StreetSfx.Click(); ToggleHome = true; Leave(); }, 15) { MaxWidth = 300 };
        Put(hide, 22, StreetScene.H - 74);
        canvas.Children.Add(_fx);

        var frame = new Border
        {
            CornerRadius = new CornerRadius(30), ClipToBounds = true, Background = StreetGlass.Ink("#0D0C18"), Child = canvas
        };
        var edge = new Border
        {
            CornerRadius = new CornerRadius(36), BorderThickness = new Thickness(6), BorderBrush = StreetGlass.Ink("#2D2642"), Child = frame,
            BoxShadow = BoxShadows.Parse("0 0 0 3 #0B0914, 0 26 60 0 #CC000000"), RenderTransform = _open, RenderTransformOrigin = RelativePoint.Center
        };
        var dim = new Border { Background = StreetGlass.Ink("#CC05040A") };
        dim.PointerPressed += (_, _) => Leave();
        Content = new Panel { Children = { dim, new Viewbox { StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(18), Child = edge } } };

        int start = gate >= 0 ? gate * 6 + 5 : pick >= 0 ? pick : book.Count == 30 ? 29 : 0;
        _scene.Selected = start;
        for (int i = 0; i < 30; i++)
        {
            _scene.Stops[i].Lit = book.IsComplete(i) ? 1 : 0;
            _scene.Stops[i].Lift = i == start ? 1 : 0;
        }
        for (int c = 0; c < 5; c++) _scene.Arches[c].Open = _scene.Arches[c].Glow = book.IsChapterComplete(c) && c != gate ? 1 : 0;
        _scene.WakeNow();
        _scene.Camera = start / 6 * StreetScene.W;
        _walked = StreetScene.AnchorOf(start);
        _card.Opacity = 0;
        Choose();
        Place();

        _scene.PointerMoved += Move;
        _scene.PointerPressed += Press;
        _scene.PointerReleased += Release;
        _scene.PointerWheelChanged += Wheel;
        _clock.Frame += Tick;
        Opened += (_, _) => { _shown = this; _clock.Open(); Dispatcher.UIThread.Post(() => { Cover(); StreetClock.Play(Enter); }, DispatcherPriority.Loaded); };
        Closed += (_, _) => { if (_shown == this) _shown = null; _clock.Dispose(); StreetSfx.StopAll(); NeonTile.ForgetStreet(); };
    }

    // Lies exactly over the panel, on whichever screen that is.
    private void Cover()
    {
        if (Owner is not Window owner || owner.WindowState == WindowState.Minimized) return;
        Position = owner.PointToScreen(default);
        Width = owner.ClientSize.Width;
        Height = owner.ClientSize.Height;
    }

    private static Border Pill(Control content, Thickness padding) => new()
    {
        Height = 52, CornerRadius = new CornerRadius(26), Background = StreetGlass.Ink("#0B0915"), BorderBrush = StreetGlass.Ink("#2D2642"),
        BorderThickness = new Thickness(3), Padding = padding, Child = content, IsHitTestVisible = false
    };

    private static StreetButton Round(string name, IconKind kind, Action act) =>
        new(name, new IconGlyph { Kind = kind, Size = 24, Foreground = StreetGlass.Ink("#CFC4E6") }, StreetButton.Look.Dark, () => { StreetSfx.Click(); act(); }, 20, 24)
            { Width = 52, Height = 56, Padding = default };

    private Button Tab(int chapter)
    {
        var light = StreetPlan.Chapters[chapter].Light;
        int lit = StreetPlan.Lit(_book, chapter);
        var sign = new StreetSign(_clock, "c" + (chapter + 1), 44);
        sign.Set(sign.Key, lit / 6d);
        var bulbs = new global::Avalonia.Controls.Primitives.UniformGrid { Columns = 3, Width = 48, VerticalAlignment = VerticalAlignment.Center };
        for (int j = 0; j < 6; j++)
            bulbs.Children.Add(new Border { Width = 11, Height = 11, CornerRadius = new CornerRadius(6), Margin = new Thickness(2, 3), Background = _book.IsComplete(chapter * 6 + j) ? StreetGlass.Ink(light) : StreetGlass.Ink("#3D3656") });
        var frame = new Border
        {
            Height = 64, CornerRadius = new CornerRadius(32), Background = StreetGlass.Ink("#0B0915"), BorderThickness = new Thickness(3), Padding = new Thickness(9, 0, 18, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { sign, bulbs } }
        };
        _tabs[chapter] = (frame, sign);
        var button = new Button { Padding = default, Cursor = new Cursor(StandardCursorType.Hand), Template = new FuncControlTemplate<Button>((_, _) => frame) };
        AutomationProperties.SetName(button, $"{StreetPlan.Chapters[chapter].Title} {lit}/6");
        ToolTip.SetTip(button, StreetPlan.Chapters[chapter].Title);
        button.PointerEntered += (_, _) => { sign.Dance = true; StreetSfx.Note(5 + chapter, .15); };
        button.PointerExited += (_, _) => sign.Dance = false;
        button.Click += (_, _) => { StreetSfx.Click(); Pan(chapter); };
        return button;
    }

    private int Near() => _target is { } t ? (int)Math.Round(t / StreetScene.W) : _scene.Chapter;

    private void Pan(int chapter)
    {
        _velocity = 0;
        _target = Math.Clamp(chapter, 0, 4) * StreetScene.W;
        if (StreetClock.Calm) { _scene.Camera = _target.Value; _target = null; _scene.Tick(0); Place(); }
    }

    private void Choose()
    {
        int slot = _scene.Selected;
        var item = _plan.At(slot);
        bool done = _book.IsComplete(slot);
        int pay = DiscoveryRewards.Pending(_book, _plan.StartSlot(slot));
        _name.Say(StreetPlan.Name(item), Brushes.White);
        ToolTip.SetTip(_card, item.Title);
        _pay.Content = pay > 0 ? StreetPay.Chip("+" + pay, 19, 23) : null;
        var go = new StreetButton($"{ExploreArt.T(done ? "again" : "go")}  {item.Title}", ExploreArt.T(done ? "again" : "go"),
            done ? StreetButton.Look.Dark : StreetButton.Look.Main, Go, 22) { Height = 56, MinWidth = 110, IsEnabled = _plan.Available(slot) };
        if (!go.IsEnabled) ToolTip.SetTip(go, ExploreArt.T("paused"));
        bool here = _goSeat.Children.Count > 0 && _goSeat.Children[0].IsFocused;
        _goSeat.Children.Clear();
        _goSeat.Children.Add(go);
        AutomationProperties.SetName(_scene, StreetPlan.Name(item));
        if (here) Read();
    }

    // Focus on the button (or the street, when the sign is resting) is what a screen reader speaks.
    private void Read()
    {
        if (_goSeat.Children[0].IsEffectivelyEnabled) _goSeat.Children[0].Focus(NavigationMethod.Directional);
        else _scene.Focus(NavigationMethod.Directional);
    }

    internal void Go()
    {
        if (_scene.Busy || _closing || !_plan.Available(_scene.Selected)) return;
        int slot = _scene.Selected;
        _scene.Busy = true;
        StreetSfx.Click();
        StreetClock.Play(async () =>
        {
            _emi.React("up", ">.<", 500);
            await _emi.Hop(34, 340);
            Selected = slot;
            Leave();
        });
    }

    internal static void CloseForPanic()
    {
        if (_shown is not { } map) return;
        map._closing = true;
        map.Selected = null;
        map._clock.Cancel();
        map.Close();
    }

    /// <summary>Stops whatever plays and closes.</summary>
    internal void Leave()
    {
        if (_closing) return;
        _closing = true;
        _clock.Cancel();
        StreetClock.Play(async () =>
        {
            try { await _clock.Tween(130, Ease.In, p => Opacity = 1 - p); }
            finally { Close(); }
        });
    }

    private void Tick(double dt)
    {
        if (_drag == null)
        {
            if (_target is { } to)
            {
                _scene.Camera = Ease.Chase(_scene.Camera, to, 7, dt);
                if (Math.Abs(_scene.Camera - to) < .4) { _scene.Camera = to; _target = null; }
            }
            else if (Math.Abs(_velocity) > 30) { _scene.Camera += _velocity * dt; _velocity *= Math.Exp(-4 * dt); }
            else if (_velocity != 0) Pan(_scene.Chapter);
        }
        _scene.Camera = Math.Clamp(_scene.Camera, 0, StreetScene.W * 4);
        _scene.Tick(dt);
        Place();
    }

    private void Place()
    {
        var at = _scene.Along(_walked);
        _emiAt.X = at.X - _scene.Camera - 52;
        _emiAt.Y = at.Y - 100;
        var spot = _scene.Anchor(StreetScene.AnchorOf(_scene.Selected));
        double x = spot.X - _scene.Camera;
        _cardAt.X = Math.Clamp(x, 130, StreetScene.W - 130) - 150;
        _cardAt.Y = spot.Y + 28;
        bool show = x > 20 && x < StreetScene.W - 20 && !_scene.Busy && !_allLit;
        _card.IsHitTestVisible = show;
        _card.Opacity = StreetClock.Calm ? show ? 1 : 0 : Math.Clamp(_card.Opacity + (show ? .12 : -.2), 0, 1);
        int chapter = _scene.Chapter;
        if (chapter == _chapter) return;
        _chapter = chapter;
        if (!_allLit) _title.Say(StreetPlan.Chapters[chapter].Title, StreetGlass.Ink(StreetPlan.Chapters[chapter].Light));
        _back.IsVisible = chapter > 0;
        _on.IsVisible = chapter < 4;
        for (int c = 0; c < 5; c++) _tabs[c].Frame.BorderBrush = StreetGlass.Ink(c == chapter ? StreetPlan.Chapters[c].Light : Color.Parse("#2D2642"));
    }

    // ---- hands on the street

    private void Move(object? sender, PointerEventArgs e)
    {
        var at = e.GetPosition(_scene);
        if (_drag is { } drag)
        {
            double far = at.X - drag.From.X;
            bool moved = drag.Moved || Math.Abs(far) > 6;
            if (moved)
            {
                _scene.Camera = Math.Clamp(drag.Camera - far, 0, StreetScene.W * 4);
                _scene.InvalidateVisual();
                Place();
            }
            _drag = drag with { Last = at, At = e.Timestamp, Moved = moved };
            return;
        }
        int near = _scene.Hit(at);
        if (near == _near) return;
        if (_near >= 0) _scene.Stops[_near].Hover = false;
        _near = near;
        _scene.Cursor = new Cursor(near >= 0 ? StandardCursorType.Hand : StandardCursorType.SizeWestEast);
        if (StreetClock.Calm) _scene.InvalidateVisual();
        if (near < 0) return;
        _scene.Stops[near].Hover = true;
        StreetSfx.Note(StreetSfx.Rung(near), .16);
    }

    private void Press(object? sender, PointerPressedEventArgs e)
    {
        if (_scene.Busy || !e.GetCurrentPoint(_scene).Properties.IsLeftButtonPressed) return;
        var at = e.GetPosition(_scene);
        _target = null;
        _velocity = 0;
        _drag = (at, _scene.Camera, at, e.Timestamp, false);
        e.Pointer.Capture(_scene);
    }

    private void Release(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag) return;
        _drag = null;
        e.Pointer.Capture(null);
        if (drag.Moved)
        {
            double way = _scene.Camera - drag.Camera;
            Pan(Math.Abs(way) > 150 ? (int)Math.Round(drag.Camera / StreetScene.W) + Math.Sign(way) : _scene.Chapter);
            return;
        }
        int hit = _scene.Hit(e.GetPosition(_scene));
        if (hit >= 0) StreetClock.Play(() => PickStop(hit));
    }

    private void Wheel(object? sender, PointerWheelEventArgs e)
    {
        e.Handled = true;
        if (_scene.Busy || Environment.TickCount64 - _wheel < 420) return;
        _wheel = Environment.TickCount64;
        double way = e.Delta.Y != 0 ? -e.Delta.Y : -e.Delta.X;
        Pan(Near() + Math.Sign(way));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) { e.Handled = true; Leave(); return; }
        if (e.Handled || _scene.Busy) return;
        if (e.Key is Key.Left or Key.Right)
        {
            int slot = Math.Clamp(_scene.Selected + (e.Key == Key.Right ? 1 : -1), 0, 29);
            Pan(slot / 6);
            StreetClock.Play(() => PickStop(slot));
            Read();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && FocusManager?.GetFocusedElement() is not Button) { Go(); e.Handled = true; }
    }

    internal async Task PickStop(int slot)
    {
        if (_scene.Busy) return;
        StreetSfx.Note(StreetSfx.Rung(slot));
        if (_allLit) { _allLit = false; _chapter = -1; }
        if (slot == _scene.Selected) { await _emi.Hop(18, 340); return; }
        _scene.Selected = slot;
        Choose();
        _scene.Busy = true;
        try { await Walk(StreetScene.AnchorOf(slot)); }
        finally { _scene.Busy = false; }
        _emi.React("up", _book.IsComplete(slot) ? "^_^" : "o_o", 900);
        Place();
    }

    private async Task Walk(double to, double ms = 0)
    {
        double from = _walked, far = Math.Abs(to - from);
        if (far < .01) return;
        if (ms == 0) ms = Math.Clamp(420 * Math.Pow(far, .62), 420, 1700);
        int steps = 0;
        _emi.Walk(true);
        try
        {
            await _clock.Tween(ms, Ease.Both, p =>
            {
                _walked = Ease.Mix(from, to, p);
                int step = (int)(p * far * 2);
                if (step == steps) return;
                steps = step;
                StreetSfx.Note(3 + step % 3, .08);
            });
        }
        finally { _emi.Walk(false); }
        _walked = to;
        Place();
    }

    // ---- what plays by itself

    private async Task Enter()
    {
        StreetSfx.Cards();
        _scene.Busy = true;
        await _clock.Tween(340, Ease.Thud, p => _open.ScaleX = _open.ScaleY = .9 + .1 * p);
        if (_gate >= 0) { await Ceremony(_gate); return; }
        _scene.Busy = false;
        _emi.React("up", _book.Count == 30 ? "^_^" : "o_o", _book.Count == 30 ? 3000 : 800);
        Place();
    }

    private void Bump(int slot) => StreetClock.Play(() => _clock.Tween(380, Ease.Line, p => _scene.Stops[slot].Bump = Math.Sin(p * Math.PI) * .13));

    private async Task Ceremony(int c)
    {
        var arch = _scene.Arches[c];
        var next = StreetPlan.Chapters[Math.Min(4, c + 1)];
        await _clock.Wait(160);
        // The chapter's phrase once more, sign by sign.
        for (int j = 0; j < 6; j++)
        {
            StreetSfx.Note(StreetSfx.Rung(c * 6 + j));
            Bump(c * 6 + j);
            await _clock.Wait(115);
        }
        await Walk(StreetScene.GateOf(c) - (c == 4 ? .66 : .42), 900);
        _emi.React("up", "o_o", 900);
        await _clock.Tween(560, Ease.Out, p => arch.Glow = p);
        StreetSfx.Gate();
        var at = new Point(_scene.Anchor(StreetScene.GateOf(c)).X - _scene.Camera, 430);
        var colors = StreetPlan.Chapters.Select(x => x.Light).ToArray();
        _fx.Ring(at, 240, next.Light, 12, 760);
        await _clock.Tween(720, Ease.Thud, p => arch.Open = Math.Clamp(p, 0, 1));
        _book.OpenGate(c);
        _fx.Burst(at, 34, colors, 520, 8, StreetFx.Spark.Tube, 1.3);
        if (c == 4) { await Finale(colors); return; }
        await Walk(StreetScene.GateOf(c), 420);
        if (next.Outfit != _emi.Outfit)
        {
            await _clock.Tween(240, Ease.In, p => _emi.Squeeze = 1 - p);
            _emi.Wear(next.Outfit);
            StreetSfx.Dress();
            await _clock.Tween(420, Ease.Thud, p => _emi.Squeeze = p);
            _emi.Squeeze = 1;
        }
        _emi.Stand("up");
        _emi.Feel("^_^");
        _fx.Burst(at + new Vector(0, 90), 14, [Colors.White], 360, 9, StreetFx.Spark.Star);
        await _emi.Hop(44, 520);
        await _clock.Wait(650);
        _emi.Settle();
        int first = Enumerable.Range((c + 1) * 6, 6).FirstOrDefault(i => !_book.IsComplete(i), -1);
        if (_asked is >= 0 and < 30) first = _asked.Value;
        else if (first < 0) first = Enumerable.Range(0, 30).FirstOrDefault(i => !_book.IsComplete(i), (c + 1) * 6);
        Pan(first / 6);
        _scene.Selected = first;
        Choose();
        await Walk(StreetScene.AnchorOf(first), 1250);
        _scene.Busy = false;
        _emi.React("up", "o_o", 900);
        Place();
    }

    private async Task Finale(Color[] colors)
    {
        _allLit = true;
        _emi.Stand("up");
        _emi.Feel("\\o/");
        await _emi.Hop(50, 560);
        StreetSfx.Street();
        await _clock.Wait(500);
        if (!StreetClock.Calm)
        {
            // Back over the whole street while it plays its thirty notes, then home.
            for (int i = 0; i < 30; i++)
            {
                int slot = 29 - i;
                StreetClock.Play(async () =>
                {
                    await _clock.Wait(260 + (29 - slot) * 62);
                    StreetSfx.Note(StreetSfx.Rung(slot), .18);
                    Bump(slot);
                });
            }
            await _clock.Tween(2350, Ease.Both, p => { _target = null; _scene.Camera = StreetScene.W * 4 * (1 - p); });
            await _clock.Wait(420);
            await _clock.Tween(1500, Ease.Both, p => { _target = null; _scene.Camera = StreetScene.W * 4 * p; });
        }
        var at = new Point(_scene.Anchor(StreetScene.GateOf(4)).X - _scene.Camera, 430);
        for (int i = 0; i < 3; i++)
        {
            _fx.Burst(at, 22, i % 2 == 0 ? colors : [Colors.White], 560, 9, i % 2 == 0 ? StreetFx.Spark.Tube : StreetFx.Spark.Star, 1.5);
            await _clock.Wait(260);
        }
        _title.Say(ExploreArt.T("all_lit"), StreetGlass.Ink("#FFE08A"));
        _emi.React("up", "^_^", 4000);
        StreetSfx.Last();
        _scene.Busy = false;
    }
}
