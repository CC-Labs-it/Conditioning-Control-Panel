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
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>
/// The whole street in one window laid over the panel (its own window, so the browser's native surface never covers
/// it), laid out as a pass: every step with its Sparkles on one track, a prize behind glass after every six. Closing
/// always works, also in the middle of a ceremony.
/// </summary>
internal sealed class StreetMap : Window
{
    private readonly DiscoveryBook _book;
    private readonly DiscoveryPlan _plan;
    private readonly StreetClock _clock;
    private readonly StreetScene _scene;
    private readonly StreetFx _fx;
    private readonly StreetEmi _emi;
    private readonly StreetText _title;
    private readonly TextBlock _line;
    private readonly TranslateTransform _emiAt = new(), _panelAt = new();
    private readonly ScaleTransform _open = new(1, 1);
    private readonly Panel _panel, _show;
    private readonly Border _plate, _beak, _chip;
    private readonly Panel _goSeat = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StreetButton _back, _on;
    private readonly (Border Frame, StreetSign Sign)[] _tabs = new (Border, StreetSign)[5];
    private readonly Border[] _won = new Border[5];
    private readonly bool _pays;
    private RenderTargetBitmap? _beams;
    private readonly int _gate;
    private readonly int? _asked;
    private static StreetMap? _shown;
    private double _walked, _velocity;
    private double? _target;
    private int _chapter = -1, _near = -1;
    private bool _closing;
    private Action? _shut;
    private (Point From, double Camera, Point Last, ulong At, bool Moved)? _drag;
    private long _wheel;

    internal int? Selected { get; private set; }
    internal bool ToggleHome { get; private set; }
    internal bool Busy => _scene.Busy;
    internal StreetScene Scene => _scene;
    internal StreetClock Clock => _clock;
    internal StreetEmi Emi => _emi;
    /// <summary>The prize that fills the window, or null.</summary>
    internal string? Showing { get; private set; }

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
        _emi = new StreetEmi(_clock, 104, StreetPlan.Outfit(book, gate));
        _pays = Enumerable.Range(0, 30).Any(i => DiscoveryRewards.Worth(book, i) > 0);
        var canvas = new Canvas { Width = StreetScene.W, Height = StreetScene.H, Children = { _scene } };
        RenderOptions.SetBitmapInterpolationMode(canvas, BitmapInterpolationMode.HighQuality);
        void Put(Control c, double x, double y) { Canvas.SetLeft(c, x); Canvas.SetTop(c, y); canvas.Children.Add(c); }

        // What you can do with the chosen step, under its card.
        _line = new TextBlock { FontFamily = StreetText.Face, FontWeight = FontWeight.Medium, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        _plate = new Border
        {
            Width = 438, MinHeight = 98, CornerRadius = new CornerRadius(28), Background = StreetGlass.Ink("#15102A"), BorderThickness = new Thickness(4),
            BoxShadow = BoxShadows.Parse("0 0 0 4 #0B0914"), Padding = new Thickness(20, 10, 16, 10),
            Child = new DockPanel { Children = { _goSeat, _line } }
        };
        DockPanel.SetDock(_goSeat, Dock.Right);
        _beak = new Border { Width = 19, Height = 19, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -8, 0, 0), RenderTransform = new RotateTransform(45) };
        _panel = new Panel { Width = 438, RenderTransform = _panelAt, Children = { _beak, _plate } };
        Put(_panel, 0, 626);
        canvas.Children.Add(new Panel { Width = 104, Height = 106, RenderTransform = _emiAt, IsHitTestVisible = false, Children = { _emi } });

        _title = new StreetText(_clock, 44, FontWeight.Bold) { MaxWidth = 560, Height = 56, VerticalAlignment = VerticalAlignment.Center };
        _chip = new Border
        {
            Height = 42, CornerRadius = new CornerRadius(21), Background = StreetGlass.Ink("#0B0915"), BorderThickness = new Thickness(3), Padding = new Thickness(8, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center, IsVisible = _pays
        };
        Put(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Height = 64, IsHitTestVisible = false, Children = { _title, _chip } }, 28, 20);

        var close = Round(Loc.Get("btn_close"), IconKind.Dismiss, Leave);
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { Total(), close } };
        Canvas.SetRight(top, 26);
        Canvas.SetTop(top, 20);
        canvas.Children.Add(top);

        _back = Round(ExploreArt.T("chapter_back"), IconKind.ChevronLeft, () => Pan(Near() - 1));
        _on = Round(ExploreArt.T("chapter_next"), IconKind.ChevronRight, () => Pan(Near() + 1));
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children = { _back } };
        for (int c = 0; c < 5; c++) tabs.Children.Add(Tab(c));
        tabs.Children.Add(_on);
        Put(tabs, 155, 761);
        var hideName = ExploreArt.T(hidden ? "restore" : "hide");
        var hide = new StreetButton(hideName, new TextBlock
        {
            Text = hideName, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = StreetText.Fit(hideName, 15, 112, 60, FontWeight.Medium)
        }, StreetButton.Look.Quiet, () => { StreetSfx.Click(); ToggleHome = true; Leave(); }, 15) { Width = 132, Height = 74, Padding = new Thickness(8) };
        Put(hide, 14, 761);

        _show = new Panel { Width = StreetScene.W, Height = StreetScene.H, Background = StreetGlass.Ink("#F20A0716"), IsVisible = false, Opacity = 0 };
        KeyboardNavigation.SetTabNavigation(_show, KeyboardNavigationMode.Cycle);
        canvas.Children.Add(_show);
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
        _scene.Next = Enumerable.Range(0, 30).FirstOrDefault(i => !book.IsComplete(i) && plan.Available(i), -1);
        _scene.Camera = start / 6 * StreetScene.W;
        _walked = StreetScene.XOf(start);
        _panel.Opacity = 0;
        Choose();
        Place();

        _scene.PointerMoved += Move;
        _scene.PointerPressed += Press;
        _scene.PointerReleased += Release;
        _scene.PointerWheelChanged += Wheel;
        _clock.Frame += Tick;
        Opened += (_, _) => { _shown = this; _clock.Open(); Dispatcher.UIThread.Post(() => { Cover(); StreetClock.Play(Enter); }, DispatcherPriority.Loaded); };
        Closed += (_, _) => { if (_shown == this) _shown = null; _clock.Dispose(); _beams?.Dispose(); StreetSfx.StopAll(); NeonTile.ForgetStreet(); };
    }

    // Lies exactly over the panel, on whichever screen that is.
    private void Cover()
    {
        if (Owner is not Window owner || owner.WindowState == WindowState.Minimized) return;
        Position = owner.PointToScreen(default);
        Width = owner.ClientSize.Width;
        Height = owner.ClientSize.Height;
    }

    // What some steps brought and what they bring in all. The second is 0 when nothing more can come just now, so the
    // map never names a sum that will not be paid.
    private (int Got, int All) Score(int first, int count)
    {
        var steps = Enumerable.Range(first, count).ToArray();
        int got = steps.Where(i => DiscoveryRewards.Paid(_book, i)).Sum(DiscoveryRewards.Amount), all = steps.Sum(i => DiscoveryRewards.Worth(_book, i));
        return (got, all > got || steps.All(i => DiscoveryRewards.Paid(_book, i)) ? all : 0);
    }

    /// <summary>What the whole tour has brought so far, and how many steps are done.</summary>
    private Border Total()
    {
        var (got, all) = Score(0, 30);
        double share = _pays ? got / (double)Enumerable.Range(0, 30).Sum(DiscoveryRewards.Amount) : _book.Count / 30d;
        var words = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { StreetPay.Words($"{got:N0}", 25, "#FFD95E", FontWeight.Bold) } };
        if (all > 0) words.Children.Add(StreetPay.Words($"/ {all:N0}", 18, "#E8DCC0"));
        var bar = new Border
        {
            Width = 268, Height = 13, CornerRadius = new CornerRadius(7), Background = StreetGlass.Ink("#332A4D"), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center,
            Child = new Border
            {
                Width = 268 * share, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(7),
                Background = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                    GradientStops = { new GradientStop(Color.Parse("#FFE99A"), 0), new GradientStop(Color.Parse("#FFC53D"), .55), new GradientStop(Color.Parse("#F0A019"), 1) }
                }
            }
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        if (_pays)
        {
            row.Children.Add(new Image { Source = StreetFx.Star, Width = 46, Height = 46 });
            row.Children.Add(new StackPanel
            {
                Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    words,
                    bar
                }
            });
        }
        else row.Children.Add(bar);
        row.Children.Add(new Border { Width = 3, Height = 34, Margin = new Thickness(8, 0, 6, 0), Background = StreetGlass.Ink("#332A4D") });
        row.Children.Add(StreetPay.Words($"{_book.Count} / 30", 23, "#FFFFFF"));
        return new Border
        {
            Height = 64, CornerRadius = new CornerRadius(32), Background = StreetGlass.Ink("#0B0915"), BorderBrush = StreetGlass.Ink("#4A3F6B"),
            BorderThickness = new Thickness(3), Padding = new Thickness(_pays ? 8 : 22, 0, 20, 0), Child = row, IsHitTestVisible = false
        };
    }

    private static StreetButton Round(string name, IconKind kind, Action act) =>
        new(name, new IconGlyph { Kind = kind, Size = 24, Foreground = StreetGlass.Ink("#E9DCFF") }, StreetButton.Look.Dark, () => { StreetSfx.Click(); act(); }, 20, 24)
            { Width = 52, Height = 56, Padding = default };

    private static StackPanel Bulbs(DiscoveryBook book, int chapter, double size, double gap)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = gap, HorizontalAlignment = HorizontalAlignment.Center };
        for (int j = 0; j < 6; j++)
            row.Children.Add(new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = book.IsComplete(chapter * 6 + j) ? StreetGlass.Ink(StreetPlan.Chapters[chapter].Light) : StreetGlass.Ink("#665B88") });
        return row;
    }

    private Button Tab(int chapter)
    {
        var own = StreetPlan.Chapters[chapter];
        int lit = StreetPlan.Lit(_book, chapter);
        var sign = new StreetSign(_clock, own.Sign, 45) { Rest = .55, VerticalAlignment = VerticalAlignment.Center };
        sign.Set(sign.Key, lit / 6d);
        var middle = new StackPanel { Spacing = 5, Width = 72, VerticalAlignment = VerticalAlignment.Center, Children = { Bulbs(_book, chapter, 9, 3) } };
        var (got, all) = Score(chapter * 6, 6);
        if (_pays && Math.Max(got, all) > 0)
        {
            var chip = StreetPay.Chip(Math.Max(got, all).ToString(), 17, 20);
            chip.HorizontalAlignment = HorizontalAlignment.Center;
            middle.Children.Add(chip);
        }
        var well = new Panel
        {
            Width = 56, Height = 56, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new Border
                {
                    CornerRadius = new CornerRadius(28), Background = StreetGlass.Ink(own.Deep), BorderBrush = StreetGlass.Ink(own.Light), BorderThickness = new Thickness(3),
                    Child = new Image { Source = StreetEmi.Prize(own.Prize), Width = 46, Height = 46, Stretch = Stretch.Uniform }
                }
            }
        };
        well.Children.Add(_won[chapter] = new Border
            {
                IsVisible = _book.IsChapterComplete(chapter) && chapter != _gate, Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = StreetGlass.Ink("#23B566"), BorderBrush = Brushes.White, BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -6, -6, 0),
                Child = new IconGlyph { Kind = IconKind.Checkmark, Size = 13, Foreground = Brushes.White }
            });
        var frame = new Border
        {
            Width = 204, Height = 74, CornerRadius = new CornerRadius(37), BorderThickness = new Thickness(4), Padding = new Thickness(5, 0, 6, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { sign, middle, well } }
        };
        _tabs[chapter] = (frame, sign);
        var button = new Button { Padding = default, Cursor = new Cursor(StandardCursorType.Hand), Template = new FuncControlTemplate<Button>((_, _) => frame) };
        AutomationProperties.SetName(button, $"{own.Title} {lit}/6, {own.PrizeName}");
        ToolTip.SetTip(button, own.Title);
        button.PointerEntered += (_, _) => { sign.Dance = true; StreetSfx.Note(5 + chapter, .15); };
        button.PointerExited += (_, _) => sign.Dance = false;
        button.GotFocus += (_, _) => Ring(chapter);
        button.LostFocus += (_, _) => Ring(chapter);
        button.Click += (_, _) => { StreetSfx.Click(); Pan(chapter); };
        return button;
    }

    private void Ring(int c)
    {
        bool here = c == _chapter, focus = _tabs[c].Frame.TemplatedParent is Button { IsKeyboardFocusWithin: true } b && b.Classes.Contains(":focus-visible");
        _tabs[c].Frame.BorderBrush = focus ? Brushes.White : StreetGlass.Ink(here ? StreetPlan.Chapters[c].Light : Color.Parse("#4A3F6B"));
        _tabs[c].Frame.Background = StreetGlass.Ink(here ? StreetGlass.Mix(StreetPlan.Chapters[c].Deep, Color.Parse("#120E22"), .2) : Color.Parse("#0F0B1F"));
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
        bool owed = !done || DiscoveryRewards.Pending(_book, _plan.StartSlot(slot)) > 0;
        var word = ExploreArt.T(done ? "again" : "go");
        // A long word gets smaller letters, so the sentence keeps its room.
        double size = StreetText.Fit(word, 22, 128, 30, FontWeight.SemiBold);
        var go = new StreetButton($"{word}  {item.Title}", word, owed ? StreetButton.Look.Main : StreetButton.Look.Dark, Go, size)
            { Height = 56, MinWidth = 118, Margin = new Thickness(14, 0, 0, 0), IsEnabled = _plan.Available(slot) };
        _line.Text = item.Title;
        _line.FontSize = StreetText.Fit(item.Title, 21, 216, 78, FontWeight.Medium);
        _plate.BorderBrush = _beak.Background = StreetGlass.Ink(StreetPlan.ChapterOf(slot).Light);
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
        if (_scene.Busy || _closing || Showing != null || !_plan.Available(_scene.Selected)) return;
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
        map._shut?.Invoke();
        map.Close();
    }

    /// <summary>Stops whatever plays and closes.</summary>
    internal void Leave()
    {
        if (_closing) return;
        _closing = true;
        _clock.Cancel();
        _shut?.Invoke();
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
            // Motion went off in the middle of the way: arrive at once.
            if (StreetClock.Calm) { _scene.Camera = _target ?? _scene.Chapter * StreetScene.W; _target = null; _velocity = 0; }
            else if (_target is { } to)
            {
                _scene.Camera = Ease.Chase(_scene.Camera, to, 7, dt);
                if (Math.Abs(_scene.Camera - to) < .4) { _scene.Camera = to; _target = null; }
            }
            else if (Math.Abs(_velocity) > 30) { _scene.Camera += _velocity * dt; _velocity *= Math.Exp(-4 * dt); }
            else if (_velocity != 0) Pan(_scene.Chapter);
        }
        _scene.Camera = Math.Clamp(_scene.Camera, 0, StreetScene.W * 4);
        _scene.Tick(dt);
        if (Showing != null && _rays is { } rays && !StreetClock.Calm) rays.Angle = _clock.Now * 9 % 360;
        Place();
    }

    private void Place()
    {
        _emiAt.X = _walked - _scene.Camera - 52;
        _emiAt.Y = StreetScene.Track - 26 - 104 * .955;
        double at = StreetScene.XOf(_scene.Selected), home = _scene.Selected / 6 * StreetScene.W, left = Math.Clamp(at - 219, home + 30, home + 1036 - 438), x = at - _scene.Camera;
        _panelAt.X = left - _scene.Camera;
        _beak.RenderTransformOrigin = RelativePoint.Center;
        _beak.Margin = new Thickness(at - left - 9.5, -8, 0, 0);
        bool show = x > 20 && x < StreetScene.W - 20 && !_scene.Busy && Showing == null;
        _panel.IsHitTestVisible = show;
        _panel.Opacity = StreetClock.Calm ? show ? 1 : 0 : Math.Clamp(_panel.Opacity + (show ? .12 : -.2), 0, 1);
        int chapter = _scene.Chapter;
        if (chapter == _chapter) return;
        _chapter = chapter;
        var light = StreetGlass.Ink(StreetPlan.Chapters[chapter].Light);
        _title.Say(StreetPlan.Chapters[chapter].Title, light);
        var (got, all) = Score(chapter * 6, 6);
        _chip.IsVisible = _pays && Math.Max(got, all) > 0;
        _chip.BorderBrush = light;
        _chip.Child = StreetPay.Chip(all > 0 ? $"{got} / {all}" : $"{got}", 20, 28);
        _back.IsEnabled = chapter > 0;
        _on.IsEnabled = chapter < 4;
        for (int c = 0; c < 5; c++) Ring(c);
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
        Over(_near, false);
        _near = near;
        _scene.Cursor = new Cursor(near >= 0 ? StandardCursorType.Hand : StandardCursorType.SizeWestEast);
        if (StreetClock.Calm) _scene.InvalidateVisual();
        if (near < 0) return;
        Over(near, true);
        StreetSfx.Note(near >= StreetScene.Gate ? 5 + near - StreetScene.Gate : StreetSfx.Rung(near), .16);
    }

    private void Over(int hit, bool on)
    {
        if (hit >= StreetScene.Gate) _scene.Arches[hit - StreetScene.Gate].Hover = on;
        else if (hit >= 0) _scene.Stops[hit].Hover = on;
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
        if (hit >= StreetScene.Gate) StreetClock.Play(() => Look(hit - StreetScene.Gate));
        else if (hit >= 0) StreetClock.Play(() => PickStop(hit));
    }

    private void Wheel(object? sender, PointerWheelEventArgs e)
    {
        e.Handled = true;
        if (_scene.Busy || Showing != null || Environment.TickCount64 - _wheel < 420) return;
        _wheel = Environment.TickCount64;
        double way = e.Delta.Y != 0 ? -e.Delta.Y : -e.Delta.X;
        Pan(Near() + Math.Sign(way));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape) { e.Handled = true; if (_shut is { } away) { _shut = null; away(); } else Leave(); return; }
        if (e.Handled || _scene.Busy || Showing != null) return;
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
        if (_scene.Busy || Showing != null) return;
        StreetSfx.Note(StreetSfx.Rung(slot));
        Pan(slot / 6);
        if (slot == _scene.Selected) { await _emi.Hop(18, 340); return; }
        _scene.Selected = slot;
        Choose();
        _scene.Busy = true;
        try { await Walk(StreetScene.XOf(slot)); }
        finally { _scene.Busy = false; }
        _emi.React("up", _book.IsComplete(slot) ? "^_^" : "o_o", 900);
        Place();
    }

    private async Task Walk(double to, double ms = 0)
    {
        double from = _walked, far = Math.Abs(to - from);
        if (far < 2) return;
        if (ms == 0) ms = Math.Clamp(420 * Math.Pow(far / 170, .62), 380, 1700);
        int steps = 0;
        _emi.Walk(true);
        try
        {
            await _clock.Tween(ms, Ease.Both, p =>
            {
                _walked = Ease.Mix(from, to, p);
                int step = (int)(p * far / 85);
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
        var own = StreetPlan.Chapters[c];
        bool all = _book.Count == 30;
        double gate = StreetScene.GateX(c);
        await _clock.Wait(160);
        // The chapter's phrase once more, step by step.
        for (int j = 0; j < 6; j++)
        {
            StreetSfx.Note(StreetSfx.Rung(c * 6 + j));
            Bump(c * 6 + j);
            await _clock.Wait(115);
        }
        await _clock.Tween(380, Ease.Out, p => arch.Glow = arch.Ready = p);
        await Walk(gate - (c == 4 ? 182 : 166), 620);
        _emi.React("up", "o_o", 1600);
        await _clock.Wait(260);
        StreetSfx.Gate();
        var at = new Point(gate - _scene.Camera, 330);
        _fx.Ring(at, 230, own.Light, 12, 760);
        await _clock.Tween(760, Ease.Both, p => { arch.Open = p; arch.Ready = 1 - p; });
        _book.OpenGate(c);
        _won[c].IsVisible = true;
        _fx.Burst(at + new Vector(0, 70), 30, [own.Light, Colors.White], 460, 7, StreetFx.Spark.Tube, 1.2);
        await _clock.Wait(320);
        if (all) StreetSfx.Street();
        await Reveal(c, true);

        var outfit = StreetPlan.Outfit(_book);
        if (outfit != _emi.Outfit)
        {
            await _clock.Tween(240, Ease.In, p => _emi.Squeeze = 1 - p);
            _emi.Wear(outfit);
            StreetSfx.Dress();
            await _clock.Tween(420, Ease.Thud, p => _emi.Squeeze = p);
            _emi.Squeeze = 1;
        }
        _emi.Stand("up");
        _emi.Feel(all ? "\\o/" : "^_^");
        _fx.Burst(new Point(_walked - _scene.Camera, 210), 14, [Colors.White], 340, 8, StreetFx.Spark.Star);
        await _emi.Hop(44, 520);
        await _clock.Wait(650);
        _emi.Settle();
        int first = c < 4 ? Enumerable.Range((c + 1) * 6, 6).FirstOrDefault(i => !_book.IsComplete(i), -1) : -1;
        if (_asked is >= 0 and < 30) first = _asked.Value;
        else if (first < 0) first = Enumerable.Range(0, 30).FirstOrDefault(i => !_book.IsComplete(i), c * 6 + 5);
        Pan(first / 6);
        _scene.Selected = first;
        Choose();
        await Walk(StreetScene.XOf(first), 1250);
        _scene.Busy = false;
        _emi.React("up", all ? "^_^" : "o_o", all ? 4000 : 900);
        if (all) StreetSfx.Last();
        Place();
    }

    // ---- the prize

    /// <summary>A look at the prize behind the glass, any time.</summary>
    internal async Task Look(int c)
    {
        if (_scene.Busy || Showing != null) return;
        StreetSfx.Click();
        Pan(c);
        await Reveal(c, false);
        if (_goSeat.Children.Count > 0) _goSeat.Children[0].Focus();
    }

    private RotateTransform? _rays;

    /// <summary>The prize over the whole window. It stays until someone puts it away.</summary>
    private async Task Reveal(int c, bool won)
    {
        var own = StreetPlan.Chapters[c];
        const double middle = 372, size = 356;
        Showing = own.Prize;
        var done = new TaskCompletionSource();
        var word = ExploreArt.T(!won ? "back" : _book.Count < 30 ? "next" : "finish");
        var button = new StreetButton(word, word, won ? StreetButton.Look.Main : StreetButton.Look.Dark, () => { StreetSfx.Click(); done.TrySetResult(); }, 22)
            { Height = 56, MinWidth = 118 };
        _shut = () => done.TrySetResult();
        _rays = new RotateTransform();
        var grow = new ScaleTransform(1, 1);
        var spot = new TranslateTransform();
        var orb = new ScaleTransform(1, 1);
        Control At(Control what, double top) { what.HorizontalAlignment = HorizontalAlignment.Center; what.VerticalAlignment = VerticalAlignment.Top; what.Margin = new Thickness(0, top, 0, 0); return what; }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 22 };
        if (!won && !_book.IsChapterComplete(c)) { var bulbs = Bulbs(_book, c, 22, 9); bulbs.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(bulbs); }
        row.Children.Add(button);
        var figure = new StreetEmi(_clock, size, own.Prize);
        figure.Stand("up");
        figure.Feel("^_^");
        var name = new StreetText(_clock, 56, FontWeight.Bold) { Width = 1200, Height = 72, Centered = true };
        name.Say(own.PrizeName, Brushes.White);
        _show.Children.Clear();
        _show.Children.Add(new Image
        {
            Source = _beams = Beams(own.Light), Width = 1800, Height = 1800, Opacity = .16, IsHitTestVisible = false, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(StreetScene.W / 2 - 900, middle - 900, -900, -900), RenderTransform = _rays, RenderTransformOrigin = RelativePoint.Center
        });
        _show.Children.Add(At(new Border
        {
            Width = 470, Height = 470, CornerRadius = new CornerRadius(235), BorderThickness = new Thickness(10), BorderBrush = StreetGlass.Ink(own.Light),
            BoxShadow = BoxShadows.Parse("0 0 0 6 #0B0914"), RenderTransform = orb, RenderTransformOrigin = RelativePoint.Center, IsHitTestVisible = false,
            Background = new RadialGradientBrush { GradientStops = { new GradientStop(own.Light, 0), new GradientStop(own.Deep, 1) }, RadiusX = new RelativeScalar(.7, RelativeUnit.Relative), RadiusY = new RelativeScalar(.7, RelativeUnit.Relative) },
            Child = new Border { CornerRadius = new CornerRadius(225), BorderThickness = new Thickness(4), BorderBrush = StreetGlass.Ink("#B0FFFFFF") }
        }, middle - 235));
        _show.Children.Add(At(new Panel
        {
            Width = size, Height = size * 869 / 859, RenderTransformOrigin = RelativePoint.Center, IsHitTestVisible = false,
            RenderTransform = new TransformGroup { Children = { grow, spot } }, Children = { figure }
        }, middle - 184));
        if (won && _book.Count == 30)
        {
            var head = new StreetText(_clock, 46, FontWeight.Bold) { Width = 1200, Height = 60, Centered = true };
            head.Say(ExploreArt.T("all_lit"), StreetGlass.Ink("#FFE08A"));
            _show.Children.Add(At(head, 38));
        }
        _show.Children.Add(At(name, 636));
        _show.Children.Add(At(row, 726));
        // The way out of the whole map stays where it always is.
        var close = Round(Loc.Get("btn_close"), IconKind.Dismiss, Leave);
        At(close, 20).HorizontalAlignment = HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 20, 26, 0);
        _show.Children.Add(close);
        AutomationProperties.SetName(_show, own.PrizeName);
        _show.IsVisible = true;
        double from = won ? StreetScene.GateX(c) - _scene.Camera - StreetScene.W / 2 : 0;
        var fade = _clock.Tween(240, Ease.Out, p => _show.Opacity = p);
        StreetClock.Play(() => fade);
        button.Focus(); // Enter puts it away; a ring only for someone who came by keyboard
        await _clock.Tween(620, Ease.Thud, p =>
        {
            grow.ScaleX = grow.ScaleY = Ease.Mix(won ? .6 : .8, 1, p);
            (spot.X, spot.Y) = (from * (1 - p), won ? 60 * (1 - p) : 0);
            orb.ScaleX = orb.ScaleY = Ease.Mix(.3, 1, p);
        });
        if (won)
        {
            _fx.Burst(new Point(StreetScene.W / 2, middle), 26, [Colors.White], 540, 10, StreetFx.Spark.Star, 1.3);
            _fx.Ring(new Point(StreetScene.W / 2, middle), 430, own.Light, 14, 800);
        }
        try { await done.Task; }
        finally { _shut = null; }
        if (_closing) throw new OperationCanceledException();
        await _clock.Tween(200, Ease.In, p => _show.Opacity = 1 - p);
        _show.IsVisible = false;
        _show.Children.Clear();
        _beams?.Dispose();
        _beams = null;
        _rays = null;
        Showing = null;
        Place();
    }

    // The beams as one picture: turning a shape would have the graphics card draw it anew on every frame.
    private static RenderTargetBitmap Beams(Color light)
    {
        var picture = new RenderTargetBitmap(new PixelSize(900, 900), new Vector(96, 96));
        using var dc = picture.CreateDrawingContext();
        using var place = dc.PushTransform(Matrix.CreateTranslation(450, 450));
        dc.DrawGeometry(StreetGlass.Ink(light), null, StreetScene.Rays(450));
        return picture;
    }
}
