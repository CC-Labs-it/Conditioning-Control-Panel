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
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>The bar under a guided page: the sign being lit, its name, the chapter's six bulbs and the buttons.</summary>
internal sealed class StreetBar : Viewbox
{
    internal const double W = 980, H = 132, Lip = 12;
    private readonly StreetClock _clock;
    private readonly TranslateTransform _slide = new();
    private readonly ScaleTransform _bump = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 4) };
    private readonly TextBlock _count;
    private readonly StackPanel _score;
    private readonly ScaleTransform _countBump = new();

    internal Panel Body { get; }
    internal StreetSign Sign { get; }
    internal StreetText Title { get; }
    internal StreetBulbs Bulbs { get; }
    /// <summary>One click area over each small tube: any sign of the chapter can be opened again from here.</summary>
    internal IReadOnlyList<Button> Stops => _stops;
    internal string Hint => _hint.Text ?? "";
    internal TextBlock HintLine => _hint;
    private readonly Button[] _stops = new Button[6];
    private readonly TextBlock _hint = new()
    {
        FontFamily = StreetText.Face, FontSize = 15, LineHeight = 17, FontWeight = FontWeight.Medium, Foreground = StreetGlass.Ink("#F1EBFF"),
        TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false
    };
    internal Control Counter => _score;
    internal IReadOnlyList<Control> Buttons => _buttons.Children;

    internal StreetBar(StreetClock clock, Color light)
    {
        _clock = clock;
        Stretch = Stretch.Uniform;
        StretchDirection = StretchDirection.DownOnly;
        Sign = new StreetSign(clock, "pop", 100) { RenderTransform = _bump, RenderTransformOrigin = RelativePoint.Center, Margin = new Thickness(14, 0, 0, 4), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        Title = new StreetText(clock, 32) { Height = 42, HorizontalAlignment = HorizontalAlignment.Stretch };
        Bulbs = new StreetBulbs(clock, light);
        _count = StreetPay.Words("", 21, "#FFD86A");
        _score = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(14, 0, 0, 0), RenderTransform = _countBump, RenderTransformOrigin = RelativePoint.Center };
        _score.Children.Add(_count);
        var middle = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 4), Spacing = 2,
            Children = { Title, _hint, new StackPanel { Orientation = Orientation.Horizontal, Height = 30, Children = { new Panel { Children = { Bulbs, Taps() } }, _score } } }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("158,*,Auto"), Height = H, VerticalAlignment = VerticalAlignment.Top };
        Grid.SetColumn(middle, 1);
        Grid.SetColumn(_buttons, 2);
        row.Children.Add(Sign);
        // The main buttons come first under Tab, the small tubes after them.
        row.Children.Add(_buttons);
        row.Children.Add(middle);
        AutomationProperties.SetLiveSetting(_hint, AutomationLiveSetting.Polite);
        var plate = new Border
        {
            Height = H, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(28), BorderThickness = new Thickness(3),
            BoxShadow = BoxShadows.Parse("0 7 0 0 #0B0818, inset 0 3 0 0 #1CFFFFFF")
        };
        StreetGlass.Coat(plate, light);
        Body = new Panel
        {
            Width = W, Height = H + Lip, RenderTransform = _slide,
            Children =
            {
                plate,
                new Wall(Sign, light) { Height = H, VerticalAlignment = VerticalAlignment.Top }, row
            }
        };
        Child = Body;
    }

    /// <summary>What this step is about, under its name.</summary>
    internal void Explain(string text)
    {
        _hint.Text = text;
        _hint.IsVisible = text.Length > 0;
        AutomationProperties.SetHelpText(this, text);
    }

    private StackPanel Taps()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        for (int j = 0; j < 6; j++)
        {
            int n = j;
            var tap = _stops[j] = new Button
            {
                Width = 29, Height = 30, Padding = default, Cursor = new Cursor(StandardCursorType.Hand),
                Template = new FuncControlTemplate<Button>((_, _) => new Border { Background = Brushes.Transparent })
            };
            tap.PointerEntered += (_, _) => Bulbs.Hover(n);
            tap.PointerExited += (_, _) => Bulbs.Hover(-1);
            tap.GotFocus += (_, _) => { if (tap.Classes.Contains(":focus-visible")) Bulbs.Hover(n); };
            tap.LostFocus += (_, _) => Bulbs.Hover(-1);
            row.Children.Add(tap);
        }
        return row;
    }

    /// <summary>The lit sign throws its light on the bar's bricks.</summary>
    private sealed class Wall : Control
    {
        private readonly StreetSign _sign;
        private readonly Color _light;
        internal Wall(StreetSign sign, Color light)
        {
            _sign = sign;
            _light = light;
            IsHitTestVisible = false;
            sign.Changed += InvalidateVisual;
        }
        public override void Render(DrawingContext dc)
        {
            using var round = dc.PushClip(new RoundedRect(new Rect(Bounds.Size), 28));
            StreetGlass.Bricks(dc, Bounds.Size, new Point(78, 50), 80 + 260 * _sign.Lit, _light, .32 * _sign.Lit);
        }
    }

    internal void Score(string text, bool stars)
    {
        _count.Text = text;
        if (stars && _score.Children.Count == 1) _score.Children.Insert(0, new Image { Source = StreetFx.Star, Width = 29, Height = 29 });
        AutomationProperties.SetName(_score, text);
    }

    internal void BumpScore() => StreetClock.Play(() => _clock.Tween(260, Ease.Line, p => Squash(_countBump, .15 * Ease.Settle(p))));
    internal void BumpSign(double much, double ms) => StreetClock.Play(() => _clock.Tween(ms, Ease.Line, p => Squash(_bump, much * Ease.Settle(p))));
    private static void Squash(ScaleTransform t, double w) { t.ScaleX = 1 + w; t.ScaleY = 1 + w * (w < 0 ? .4 : .8); }

    internal Task Rise() => _clock.Tween(420, Ease.Thud, p => _slide.Y = 150 * (1 - p));

    /// <summary>Seats a new set of buttons. They spring in one after another.</summary>
    internal void Seat(params Control[] buttons)
    {
        _buttons.Children.Clear();
        for (int i = 0; i < buttons.Length; i++)
        {
            int n = i;
            var seat = new Panel { VerticalAlignment = VerticalAlignment.Center, Children = { buttons[i] } };
            _buttons.Children.Add(seat);
            if (StreetClock.Calm) continue;
            var pop = new ScaleTransform(.6, .6);
            seat.RenderTransform = pop;
            seat.Opacity = 0;
            StreetClock.Play(async () =>
            {
                await _clock.Wait(n * 70);
                await _clock.Tween(340, Ease.Thud, p => { pop.ScaleX = pop.ScaleY = .6 + .4 * p; seat.Opacity = Math.Clamp(p * 3, 0, 1); });
            });
        }
    }
}

/// <summary>Six small tubes, one for each sign of the chapter.</summary>
internal sealed class StreetBulbs : Control
{
    private readonly StreetClock _clock;
    private readonly Color _light;
    private readonly bool[] _lit = new bool[6];
    private readonly double[] _bump = new double[6];
    private int _here = -1, _near = -1;

    internal StreetBulbs(StreetClock clock, Color light)
    {
        _clock = clock;
        _light = light;
        Width = 6 * 29;
        Height = 30;
        IsHitTestVisible = false;
    }

    internal Point At(int j) => new(14 + j * 29, 15);
    internal int Lit => _lit.Count(x => x);

    internal void Set(DiscoveryBook book, int slot)
    {
        for (int j = 0; j < 6; j++) _lit[j] = book.IsComplete(slot / 6 * 6 + j);
        _here = slot % 6;
        InvalidateVisual();
    }

    internal void Hover(int j)
    {
        if (_near == j) return;
        _near = j;
        InvalidateVisual();
    }

    internal void Light(int j)
    {
        _lit[j] = true;
        StreetClock.Play(() => _clock.Tween(520, Ease.Line, p => { _bump[j] = .5 * Ease.Settle(p); InvalidateVisual(); }));
        InvalidateVisual();
    }

    public override void Render(DrawingContext dc)
    {
        for (int j = 0; j < 6; j++)
        {
            double big = 1 + _bump[j] + (j == _near ? .18 : 0), w = 11.5 * big, h = 5.5 * big;
            var at = At(j);
            Rect Box(double more) => new(at.X - w - more, at.Y - h - more, (w + more) * 2, (h + more) * 2);
            void Pill(IBrush ink, double more) => dc.DrawRectangle(ink, null, Box(more), h + more, h + more);
            if (j == _here || j == _near) Pill(StreetGlass.Ink("#88FFFFFF"), 4);
            else if (_lit[j]) Pill(StreetGlass.Ink(StreetGlass.Fade(_light, .28)), 5);
            Pill(StreetGlass.Dark, 2);
            Pill(_lit[j] ? StreetGlass.Ink(_light) : StreetGlass.Dead, 0);
            dc.DrawRectangle(_lit[j] ? StreetGlass.White : StreetGlass.Shine, null, new Rect(at.X - w + 4, at.Y - 1.5, w * 2 - 8, 3), 1.5, 1.5);
        }
    }
}
