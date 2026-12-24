using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>
/// Home's piece of the street: the six signs of one chapter on a wire, EMI beside the next one, and Go. A tutorial
/// finished since the last look lights up here first, then EMI walks on.
/// </summary>
internal sealed class StreetStrip : Viewbox
{
    private const double W = 836, H = 77, Wire = 65, Big = 60;

    private sealed class Post
    {
        internal int Slot;
        internal string Key = "pop";
        internal double X, FromX, Scale = .62, Lit, Glow, Drop, Sway, Bump = 1, Up;
        internal bool Hover;
        internal required Button Hit;
    }

    private sealed class Scene(Action<DrawingContext> draw) : Control
    {
        public override void Render(DrawingContext dc) => draw(dc);
    }

    private readonly StreetClock _clock;
    private readonly Scene _scene;
    private readonly StreetFx _fx;
    private readonly StreetEmi _emi;
    private readonly StreetText _title;
    private readonly ContentControl _pay = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StreetButton _go, _map, _swap;
    private readonly Post[] _posts;
    private readonly TranslateTransform _emiAt = new();
    private DiscoveryBook? _book;
    private DiscoveryPlan? _plan;
    private readonly HashSet<int> _fresh = new();
    private int _pick = -1, _chapter;
    private double _bead = -1, _idle;
    private bool _busy, _won, _tapping;

    internal event Action<int>? Go;
    internal event Action<int?>? Map;
    internal event Action? Swap;
    internal int Pick => _pick;
    internal bool Busy => _busy;
    internal StreetClock Clock => _clock;
    internal StreetButton GoButton => _go;

    internal StreetStrip()
    {
        Stretch = Stretch.Uniform;
        StretchDirection = StretchDirection.DownOnly;
        _clock = new StreetClock(this);
        _scene = new Scene(Draw) { Width = W, Height = H, IsHitTestVisible = false };
        _fx = new StreetFx(_clock) { Width = W, Height = H };
        _emi = new StreetEmi(_clock, 62);
        _title = new StreetText(_clock, 23) { Width = 232, Height = 34 };
        _go = new StreetButton(ExploreArt.T("show"), ExploreArt.T("go"), StreetButton.Look.Main, Start, 22) { Padding = new Thickness(12, 4 + 22 * .26, 12, 4), MinWidth = 84, Height = 47 };
        _map = Icon(IconKind.Map, ExploreArt.T("street"), () => Map?.Invoke(_pick < 0 ? null : _pick));
        _swap = Icon(IconKind.ArrowShuffle, ExploreArt.T("swap"), () => { if (!_busy) Swap?.Invoke(); });
        _posts = new Post[6];
        var canvas = new Canvas { Width = W, Height = H };
        canvas.Children.Add(_plate);
        Paint();
        canvas.Children.Add(_scene);
        for (int j = 0; j < 6; j++) canvas.Children.Add((_posts[j] = Sign(j)).Hit);
        var walker = new Panel { Width = 62, Height = 63, RenderTransform = _emiAt, IsHitTestVisible = false, Children = { _emi } };
        Canvas.SetTop(walker, 1);
        canvas.Children.Add(walker);
        Put(_title, 340, 17);
        Put(_pay, 578, 20);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { _go, _map, _swap } };
        Canvas.SetRight(buttons, 9);
        Canvas.SetTop(buttons, 9);
        canvas.Children.Add(buttons);
        canvas.Children.Add(_fx);
        Child = canvas;
        _clock.Frame += Tick;
        AttachedToVisualTree += (_, _) => _clock.Open();
        DetachedFromVisualTree += (_, _) => { _busy = _tapping = false; _clock.Dispose(); };

        void Put(Control c, double x, double y) { Canvas.SetLeft(c, x); Canvas.SetTop(c, y); canvas.Children.Add(c); }
    }

    private static StreetButton Icon(IconKind kind, string name, Action act) =>
        new(name, new IconGlyph { Kind = kind, Size = 22, Foreground = StreetGlass.Ink("#E9DCFF") }, StreetButton.Look.Dark,
            () => { StreetSfx.Click(); act(); }, 20, 15) { Width = 42, Height = 47, Padding = new Thickness(0) };

    private Post Sign(int j)
    {
        var hit = new Button
        {
            Width = 40, Height = 58, Background = Brushes.Transparent, BorderThickness = default, Padding = default,
            Cursor = new Cursor(StandardCursorType.Hand),
            Template = new FuncControlTemplate<Button>((_, _) => new Border { Background = Brushes.Transparent })
        };
        var post = new Post { Hit = hit };
        hit.PointerEntered += (_, _) => { post.Hover = true; StreetSfx.Note(StreetSfx.Rung(post.Slot), .2); };
        hit.PointerExited += (_, _) => post.Hover = false;
        hit.GotFocus += (_, _) => post.Hover = true;
        hit.LostFocus += (_, _) => post.Hover = false;
        hit.Click += (_, _) => { if (!_busy) Map?.Invoke(post.Slot); };
        return post;
    }

    /// <summary>Shows where EMI is. <paramref name="fresh"/> are signs finished since Home was last on screen.</summary>
    internal void Show(DiscoveryBook book, DiscoveryPlan plan, int pick, IReadOnlyCollection<int> fresh, bool walk = false)
    {
        bool same = _book == book && !_won && pick >= 0 && _pick >= 0 && fresh.Count == 0;
        // A page change refreshes twice. What is playing already ends on the right sign.
        if (_busy && !walk && fresh.Count == 0 && _book == book) return;
        _clock.Cancel();
        _busy = _tapping = false;
        _book = book;
        _plan = plan;
        _emi.Walk(false);
        _emi.Lean = 0;
        _emi.Wear(StreetPlan.Outfit(book));
        _emi.Settle();
        _idle = 0;
        _bead = -1;
        foreach (var post in _posts) { post.Drop = 0; post.Bump = 1; }
        _swap.IsVisible = pick >= 0 && book.Count < 29;
        if (same && walk && pick != _pick) { StreetClock.Play(() => MoveTo(pick)); return; }

        int last = fresh.Count > 0 ? fresh.Max() : -1, from = last >= 0 ? last : pick;
        _fresh.Clear();
        if (last >= 0) _fresh.UnionWith(fresh.Where(i => i / 6 == last / 6));
        if (from < 0) { Win(); return; }
        bool settled = same && pick == _pick;
        Won(false);
        _pick = from;
        _chapter = from / 6;
        Dress();
        Stand(from % 6, true);
        Say(from, !settled);
        if (last >= 0) StreetClock.Play(() => Arrive(pick));
        else if (!settled)
            foreach (var (post, j) in _posts.Select((p, j) => (p, j)))
                StreetClock.Play(async () =>
                {
                    post.Drop = -70;
                    await _clock.Wait(j * 45);
                    await _clock.Tween(340, Ease.Thud, p => post.Drop = -70 * (1 - p));
                });
        Redraw();
    }

    private bool IsLit(int slot) => _book!.IsComplete(slot) && !_fresh.Contains(slot);

    private readonly Border _plate = new()
    {
        Width = W, Height = H, CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(2, 2, 2, 5)
    };

    /// <summary>The strip wears its chapter's light: frame and wall in that colour lift it off the purple panels around it
    /// (owner, 2026-12-24). Painted once per chapter, never per frame.</summary>
    private void Paint()
    {
        var light = StreetPlan.Chapters[_chapter].Light;
        Color Tint(double share)
        {
            var ink = Color.Parse("#130E24");
            byte Of(byte a, byte b) => (byte)Math.Round(a + (b - a) * share);
            return Color.FromRgb(Of(ink.R, light.R), Of(ink.G, light.G), Of(ink.B, light.B));
        }
        _plate.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Tint(.34), 0), new GradientStop(Tint(.2), .55), new GradientStop(Tint(.28), 1) }
        }.ToImmutable();
        _plate.BorderBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(light, 0), new GradientStop(Tint(.6), 1) }
        }.ToImmutable();
    }

    private void Dress()
    {
        Paint();
        for (int j = 0; j < 6; j++)
        {
            var post = _posts[j];
            post.Slot = _chapter * 6 + j;
            var item = _plan!.At(post.Slot);
            post.Key = StreetPlan.Sign(item);
            post.Lit = post.Glow = IsLit(post.Slot) ? 1 : 0;
            AutomationProperties.SetName(post.Hit, item.Title);
            ToolTip.SetTip(post.Hit, StreetPlan.Name(item));
        }
    }

    // The next sign takes more room, with EMI on its right.
    private double _emiX, _emiFrom;
    private void Stand(int next, bool now)
    {
        double x = 16;
        _emiFrom = _emiX;
        for (int j = 0; j < 6; j++)
        {
            var post = _posts[j];
            post.FromX = post.X;
            if (j == next) { post.X = x + 36; _emiX = x + 93; x += 120; }
            else { post.X = x + 20; x += 40; }
            if (!now) continue;
            post.FromX = post.X;
            post.Scale = j == next ? 1 : .62;
        }
        if (now) _emiFrom = _emiX;
        foreach (var post in _posts)
        {
            Canvas.SetLeft(post.Hit, post.X - post.Hit.Width / 2);
            Canvas.SetTop(post.Hit, 0);
        }
        Slide(now ? 1 : 0);
    }

    private double _slide = 1;
    private void Slide(double p)
    {
        _slide = p;
        _emiAt.X = Ease.Mix(_emiFrom, _emiX, Ease.Both(p)) - 31;
    }
    private double At(Post post) => Ease.Mix(post.FromX, post.X, Ease.Thud(_slide));

    private void Say(int slot, bool drop)
    {
        var item = _plan!.At(_plan.StartSlot(slot));
        int pay = DiscoveryRewards.Pending(_plan.StartSlot(slot));
        _title.Width = pay > 0 ? 232 : 290;
        _title.Say(StreetPlan.Name(item), Brushes.White, drop);
        ToolTip.SetTip(_go, item.Title);
        _pay.Content = pay > 0 ? StreetPay.Chip("+" + pay) : null;
        _go.IsEnabled = _plan.Available(slot);
    }

    private void Won(bool on)
    {
        _won = on;
        _go.IsVisible = !on;
        foreach (var post in _posts) post.Hit.IsVisible = !on;
        Canvas.SetLeft(_title, on ? 190 : 340);
    }

    /// <summary>All thirty: the last sign stays, the wire turns gold and the way in is the street itself.</summary>
    private void Win()
    {
        _pick = -1;
        _chapter = 4;
        bool finished = _book!.Count == 30;
        Won(true);
        _pay.Content = null;
        _posts[0].Key = finished ? "finale" : "c5";
        _title.Width = 480;
        _title.Say(ExploreArt.T(finished ? "all_lit" : "paused"), StreetGlass.Ink("#FFE08A"));
        _emiAt.X = 112;
        StreetClock.Play(async () => await _clock.Tween(900, Ease.Out, p => { _posts[0].Lit = finished ? p : 0; Redraw(); }));
    }

    // EMI walks to the next sign. A new chapter changes the six signs on the way.
    private async Task MoveTo(int slot)
    {
        _busy = true;
        _pick = slot;
        Say(slot, true);
        if (slot / 6 != _chapter)
        {
            await _clock.Tween(200, Ease.In, p => { foreach (var post in _posts) post.Drop = -76 * p; });
            _chapter = slot / 6;
            Dress();
            Stand(slot % 6, true);
            await Task.WhenAll(_posts.Select(async (post, j) =>
            {
                await _clock.Wait(j * 45);
                await _clock.Tween(340, Ease.Thud, p => post.Drop = -76 * (1 - p));
            }));
        }
        else
        {
            Stand(slot % 6, false);
            _emi.Walk(true);
            StreetSfx.Note(3, .13);
            await _clock.Tween(520, Ease.Line, Slide);
            _emi.Walk(false);
        }
        _emi.React("idle", "^_^", 700);
        _idle = 0;
        _busy = false;
        Redraw();
    }

    private async Task Arrive(int next)
    {
        _busy = true;
        await _clock.Wait(320);
        foreach (int slot in _fresh.OrderBy(i => i).ToArray())
        {
            var post = _posts[slot % 6];
            int parts = NeonTile.Street(post.Key).Parts.Count;
            post.Lit = 0;
            for (int k = 1; k <= parts; k++)
            {
                double from = post.Lit, to = (double)k / parts;
                StreetSfx.Note(StreetSfx.Rung(slot) - parts + k, .24);
                await _clock.Tween(120, Ease.Out, p => post.Lit = Ease.Mix(from, to, p));
            }
            _fresh.Remove(slot);
            var light = StreetPlan.ChapterOf(slot).Light;
            var at = new Point(At(post), 32);
            Bump(post);
            _fx.Burst(at, 12, [light, Colors.White, light], 190, 4, StreetFx.Spark.Tube, .6);
            _fx.Ring(at, 52, light, 5);
            _emi.React("up", "^_^", 900);
            await _emi.Hop(8, 340);
        }
        if (next < 0) { _busy = false; Win(); return; }
        if (next != _pick) await MoveTo(next);
        _busy = false;
        Redraw();
    }

    private void Bump(Post post) => StreetClock.Play(() => _clock.Tween(460, Ease.Line, p => post.Bump = 1 + .22 * Ease.Settle(p)));

    /// <summary>Home was left: nothing waits here to go on later.</summary>
    internal void Rest()
    {
        _clock.Cancel();
        _busy = _tapping = false;
        _bead = -1;
        _emi.Settle();
    }

    private void Start()
    {
        if (_busy || _pick < 0) return;
        int slot = _pick;
        _clock.Cancel();
        _tapping = false;
        StreetClock.Play(async () =>
        {
            _busy = true;
            var post = _posts[slot % 6];
            StreetSfx.Click();
            _emi.Stand("up");
            _emi.Feel("^_^");
            _ = _clock.Tween(410, Ease.Line, p => _go.Squash(.09 * Ease.Settle(p)));
            _ = _emi.Hop(8, 340);
            await _clock.Tween(340, Ease.Line, p => _bead = p);
            _bead = -1;
            StreetSfx.Note(StreetSfx.Rung(slot));
            post.Lit = 1;
            Bump(post);
            _fx.Ring(new Point(At(post), 32), 46, StreetPlan.ChapterOf(slot).Light, 5, 360);
            await _clock.Wait(200);
            _busy = false;
            _emi.Settle();
            Go?.Invoke(slot);
        });
    }

    // Now and then EMI leans over and taps the dark sign, and it nearly comes on.
    private async Task Tap()
    {
        var post = _posts[_pick % 6];
        _tapping = true;
        _emi.Stand("smug");
        _emi.Feel("0_o");
        await _clock.Tween(260, Ease.Out, p => _emi.Lean = -9 * p);
        double from = post.Lit;
        await _clock.Tween(140, Ease.Out, p => post.Lit = Ease.Mix(from, .12, p));
        Bump(post);
        await _clock.Tween(380, Ease.Out, p => post.Lit = Ease.Mix(.12, .9, p));
        await _clock.Tween(280, Ease.Both, p => _emi.Lean = -9 * (1 - p));
        _emi.React("idle", "^_^", 900);
        await _clock.Tween(500, Ease.Both, p => post.Lit = Ease.Mix(.9, .5, p));
        _tapping = false;
    }

    private void Tick(double dt)
    {
        if (_book == null) return;
        for (int j = 0; j < 6 && !_won; j++)
        {
            var post = _posts[j];
            bool lit = IsLit(post.Slot), next = post.Slot == _pick;
            post.Glow = StreetClock.Calm ? lit ? 1 : 0 : Ease.Chase(post.Glow, lit ? 1 : 0, 7, dt);
            post.Scale = StreetClock.Calm ? next ? 1 : .62 : Ease.Chase(post.Scale, next ? 1 : .62, 11, dt);
            post.Sway = StreetClock.Calm ? 0 : Ease.Chase(post.Sway, post.Hover ? 1 : 0, 9, dt);
            post.Up = Ease.Chase(post.Up, post.Hover ? 1 : 0, 14, dt);
            if (_busy || _tapping) continue;
            if (lit) post.Lit = 1;
            else if (next) post.Lit = StreetClock.Calm ? .5 : Ease.Chase(post.Lit, .5 + .2 * Math.Sin(_clock.Now * 1.5), 8, dt);
            else post.Lit = StreetClock.Calm ? 0 : Ease.Chase(post.Lit, 0, 9, dt);
        }
        if (!_busy && !_tapping && !_won && !StreetClock.Calm && _pick >= 0 && (_idle += dt) > 9)
        {
            _idle = 0;
            StreetClock.Play(Tap);
        }
        Redraw();
    }

    private void Redraw() => _scene.InvalidateVisual();

    private void Draw(DrawingContext dc)
    {
        if (_book == null) return;
        var light = StreetPlan.Chapters[_chapter].Light;
        using var round = dc.PushClip(new RoundedRect(new Rect(2, 2, W - 4, H - 7), 19));
        var wall = new Size(W, H);
        static Geometry Run(double a, double b) => StreetGlass.Path([new Point(a, Wire), new Point(b, Wire)]);
        if (_won)
        {
            StreetGlass.Bricks(dc, wall, new Point(90, 30), 330, light, .3);
            StreetGlass.Tube(dc, Run(12, W - 12), 5.5);
            if (_book.Count == 30) StreetGlass.Tube(dc, Run(12, W - 12), 5.5, light);
            NeonTile.DrawStreet(dc, _posts[0].Key, 62, 31, 62, _posts[0].Lit, _clock.Now, StreetClock.Calm ? 0 : .5);
        }
        else
        {
            foreach (var post in _posts) StreetGlass.Bricks(dc, wall, new Point(At(post), 36), 54, light, .34 * post.Glow);
            var pole = StreetGlass.Line(StreetGlass.Dead, 4);
            foreach (var post in _posts) dc.DrawLine(pole, new Point(At(post), Wire), new Point(At(post), Wire - 13 - 9 * post.Scale));
            StreetGlass.Tube(dc, Run(12, W - 12), 5.5);
            for (int j = 0; j < 6; j++)
            {
                if (_posts[j].Glow < .01) continue;
                double from = j == 0 ? 12 : At(_posts[j - 1]);
                StreetGlass.Tube(dc, Run(from, Ease.Mix(from, At(_posts[j]), _posts[j].Glow)), 5.5, light);
            }
            if (!StreetClock.Calm && _pick >= 0)
            {
                double end = At(_posts[_pick % 6]), u = _clock.Now * .2 % 1.25;
                if (_bead >= 0) StreetGlass.Bead(dc, new Point(Ease.Mix(12, end, Ease.Both(_bead)), Wire), 5.5, light);
                else if (u < 1) StreetGlass.Bead(dc, new Point(Ease.Mix(12, end, u), Wire), 3.4 * Math.Min(1, Math.Min(u * 8, (1 - u) * 8)), light);
            }
            foreach (var post in _posts.OrderBy(p => p.Slot == _pick))
            {
                double size = Big * post.Scale * post.Bump * (1 + .13 * post.Up), foot = 60;
                double bob = post.Slot == _pick && !StreetClock.Calm ? 1.5 * (1 - Math.Cos(_clock.Now * 2.4)) : 0;
                NeonTile.DrawStreet(dc, post.Key, At(post), foot - size / 2 + post.Drop - bob - 4 * post.Up, size, post.Lit, _clock.Now, post.Sway);
            }
        }
        StreetGlass.Plug(dc, new Point(12, Wire), 8, Color.Parse("#5C5380"));
        StreetGlass.Plug(dc, new Point(W - 12, Wire), 8, Color.Parse("#5C5380"));
    }
}
