using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Controls.Preview;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;

namespace ConditioningControlPanel.Avalonia.Views.Windows.Street;

/// <summary>
/// One guided stop. The page stays the real page: what the player does there arrives here as charge, and here it
/// becomes light. The shell decides where the buttons lead.
/// </summary>
internal sealed class StreetStep : IDisposable
{
    internal sealed record Doors(Action Skip, Action Home, Action Next, Action<int> Gate, Action Street, Action<bool> Rate, Action<int> Jump, Func<int, string> NameOf);

    private readonly DiscoveryBook _book;
    private readonly Discovery _item;
    private readonly int _slot;
    private readonly Doors _doors;
    private readonly StreetClock _clock;
    private readonly Border _seat;
    private readonly Panel _root;
    private readonly StreetChapter _chapter;
    private readonly int _reward;
    private Func<bool>? _undo;
    private Control? _undoButton;
    private double _sent;
    private bool _over, _going, _onScreen, _seated;
    private FeatureButton? _switch;

    internal StreetBar Bar { get; }
    internal StreetStage Stage { get; }
    internal StreetClock Clock => _clock;
    internal bool Finished { get; private set; }
    internal double Sent => _sent;

    internal StreetStep(Border seat, Panel root, DiscoveryBook book, Discovery item, int slot, Doors doors, bool follows)
    {
        (_seat, _root, _book, _item, _slot, _doors) = (seat, root, book, item, slot, doors);
        _chapter = StreetPlan.ChapterOf(slot);
        _reward = DiscoveryRewards.Pending(book, slot);
        _clock = new StreetClock(root);
        Bar = new StreetBar(_clock, _chapter.Light);
        Stage = new StreetStage(_clock, Bar, _chapter.Light, StreetPlan.Outfit(book));
        _clock.Open();
        Bar.Sign.Set(StreetPlan.Sign(item), 0);
        Bar.Bulbs.Set(book, slot);
        Score();
        Bar.Title.Say(StreetPlan.Name(item), Brushes.White);
        ToolTip.SetTip(Bar.Title, item.Title);
        Bar.Explain(item.Title);
        for (int j = 0; j < 6; j++)
        {
            int stop = slot / 6 * 6 + j;
            var tap = Bar.Stops[j];
            var name = doors.NameOf(stop);
            AutomationProperties.SetName(tap, name);
            AutomationProperties.SetItemStatus(tap, stop == slot ? "selected" : book.IsComplete(stop) ? ExploreArt.T("done") : "");
            ToolTip.SetTip(tap, name);
            tap.Click += (_, _) =>
            {
                StreetSfx.Click();
                if (stop != slot) doors.Jump(stop);
            };
        }
        seat.ZIndex = 5;
        seat.Child = Bar;
        root.Children.Add(Stage);
        Ask(false);
        if (follows) { Bar.BumpSign(.14, 460); Quiet(Stage.Emi.Hop(16, 320)); }
        else Quiet(Bar.Rise());
    }

    private static void Quiet(Task task) => StreetClock.Play(() => task);

    private void Score()
    {
        // Stars show only where they can be earned. Everywhere else the count is the reward.
        bool stars = _reward > 0;
        Bar.Score(stars ? DiscoveryRewards.Balance(_book).ToString() : $"{_book.Count} / 30", stars);
    }

    private static StreetButton Words(string key, StreetButton.Look look, Action act, double size = 18) => Named(ExploreArt.T(key), look, act, size);
    private static StreetButton Named(string text, StreetButton.Look look, Action act, double size = 21) =>
        new(text, text, look, () => { StreetSfx.Click(); act(); }, size) { Height = look == StreetButton.Look.Quiet ? 42 : 60 };

    private void Ask(bool finish)
    {
        var seats = new List<Control>();
        if (_reward > 0) seats.Add(StreetPay.Chip("+" + _reward, 22, 30));
        if (finish) seats.Add(Words("finish", StreetButton.Look.Main, () => Asked?.Invoke(), 22));
        seats.Add(Words("skip", StreetButton.Look.Quiet, _doors.Skip));
        seats.Add(Words("later", StreetButton.Look.Quiet, _doors.Home));
        Bar.Seat(seats.ToArray());
    }

    /// <summary>The Done button of a stop where looking around is the whole task.</summary>
    internal event Action? Asked;
    internal void OfferDone() => Ask(true);

    internal void Unavailable()
    {
        Bar.Title.Say(ExploreArt.T("paused"), Brushes.White);
        Bar.Explain("");
        Ask(false);
    }

    internal void Aim(Control target, ScrollViewer? host, EffectPreview? preview)
    {
        if (_over || Finished) return;
        // A start time, a ramp or a sound has nothing to show on the screen by itself.
        _onScreen = (target as EffectPreview ?? preview) is { PageWideEnough: true } && _item.Rack is not ("ramp" or "scheduler" or "mindwipe") && _item.Key != "sound";
        Stage.Aim(target, host, preview, _onScreen ? ExploreArt.T("screen_preview") : null);
        if (_onScreen)
        {
            _switch = _root.GetVisualDescendants().OfType<FeatureButton>().FirstOrDefault(x => x.Feature == _item.Rack && x.IsEffectivelyVisible);
            if (_switch != null) _switch.IsCheckedChanged += Switched;
            EngineChanged();
        }
        Stage.Emi.React("up", "o_o", 800);
    }

    private static string Say(string key) => ExploreArt.T(key).Replace("{0}", Loc.Get("label_start"));
    private void Switched(object? sender, RoutedEventArgs e) => EngineChanged();

    /// <summary>START or the page's own switch was pressed: only what is still missing stays on the bar.</summary>
    internal void EngineChanged()
    {
        if (_over || (Finished ? !_seated : !_onScreen)) return;
        Bar.Explain(Finished ? After() : CoreSession.IsEngineRunning ? _item.Title : _item.Title + "\n" + Say("look_preview"));
    }

    // The effect is only on the preview so far: what is still missing before it is on the real screen.
    private string After() => string.Join("\n", new[]
    {
        _onScreen && !CoreSession.IsEngineRunning ? Say(_switch?.IsChecked == false ? "then_switch" : "then_start") : null,
        DiscoveryRewards.PaysAtSignIn(_book) ? ExploreArt.T("sign_in") : null
    }.Where(line => line != null));

    /// <summary>How far the player's own move has gone, 0 to 1. The sign follows in six steps.</summary>
    internal void Charge(double amount)
    {
        if (_over || Finished) return;
        Stage.Touch();
        int step = (int)(Math.Clamp(amount, 0, 1) * 6 + .001);
        if (step / 6d <= _sent) return;
        _sent = step / 6d;
        if (_item.Key == "pop") StreetSfx.Note(StreetSfx.Rung(_slot) + step / 2 - 1, .3, 50);
        else StreetSfx.Charge(step);
        double lit = _sent;
        Stage.Send(() =>
        {
            if (_over || Finished) return;
            Quiet(Bar.Sign.To(lit, 200));
            Bar.BumpSign(.07, 300);
            Stage.Emi.React("idle", "^_^", 600);
        });
    }

    /// <param name="pay">What the step brought. A real account hears it from the server, while the party already runs.</param>
    internal void Finish(bool fresh, Task<int> pay, Func<bool>? undo)
    {
        if (_over || Finished) return;
        Finished = true;
        _undo = undo;
        Stage.Light();
        StreetClock.Play(() => Party(fresh, pay));
    }

    /// <summary>The slider is still in use: only what Undo gives back changes.</summary>
    internal void Again(Func<bool>? undo)
    {
        _undo = undo;
        if (_undoButton != null) _undoButton.IsVisible = undo != null;
    }

    private async Task Party(bool fresh, Task<int> pay)
    {
        var light = _chapter.Light;
        double k = Stage.Scale;
        if (!StreetClock.Calm) await _clock.Wait(_sent >= .99 ? 300 : 60);
        _ = Bar.Sign.To(1, 160);
        Bar.Sign.Dance = true;
        Bar.BumpSign(.2, 620);
        if (Stage.Middle(Bar.Sign) is { } at)
        {
            Stage.Fx.Ring(at, (fresh ? 170 : 90) * k, light, 11 * k, 560);
            if (fresh) Stage.Fx.Ring(at, 105 * k, Colors.White, 4 * k, 420);
            Stage.Fx.Burst(at, fresh ? 26 : 9, [light, light, Colors.White, _chapter.Deep], (fresh ? 430 : 240) * k, 6 * k, StreetFx.Spark.Tube, .9, 560);
        }
        StreetSfx.Finish(fresh);
        int beat = 0, first = _slot / 6 * 6;
        for (int j = first; j < first + 6; j++)
            if (_book.IsComplete(j)) StreetSfx.Note(StreetSfx.Rung(j), .27, 120 + 90 * beat++);
        Stage.Emi.Stand("up");
        Stage.Emi.Feel("^_^");
        _ = Hop(38, 460);
        await _clock.Wait(330);
        Bar.Bulbs.Light(_slot % 6);
        if (Stage.Middle(Bar.Bulbs) is { } bulbs)
            Stage.Fx.Ring(bulbs + new Vector(Bar.Bulbs.At(_slot % 6).X - Bar.Bulbs.Width / 2, 0) * k, 34 * k, light, 4 * k, 320);
        if (!pay.IsCompleted) await Task.WhenAny(pay, Task.Delay(3000));
        if (_over) return;
        int earned = pay.IsCompletedSuccessfully ? pay.Result : 0;
        if (!pay.IsCompleted) StreetClock.Play(async () =>
        {
            // A slow line: the number still moves when the answer comes.
            if (await pay <= 0 || _over) return;
            Score();
            Bar.BumpScore();
        });
        if (earned > 0 && Stage.Middle(Bar.Sign) is { } from && Stage.Middle(Bar.Counter, .2) is { } to)
        {
            int before = Math.Max(0, DiscoveryRewards.Balance(_book) - earned), n = StreetClock.Calm ? 1 : Math.Min(9, 5 + _slot / 6), hit = 0;
            Stage.Fx.Word(to + new Vector(118, 4) * k, "+" + earned, Color.Parse("#FFE27A"), 40 * k);
            await Stage.Fx.Fly(from, to, n, _ =>
            {
                hit++;
                Bar.Score((before + earned * hit / n).ToString(), true);
                Bar.BumpScore();
                StreetSfx.Star();
            }, 14 * k, 620);
        }
        else
        {
            Score();
            Bar.BumpScore();
            await _clock.Wait(420);
        }
        SeatDone(fresh);
        Stage.Emi.React("idle", "^_^", 1200);
        Bar.Sign.Dance = false;
    }

    private async Task Hop(double height, double ms) { try { await Stage.Emi.Hop(height, ms); } catch (OperationCanceledException) { } }

    /// <summary>What the main button offers next (the shell fills in the coming stop's name).</summary>
    internal string? Coming { get; set; }

    private void SeatDone(bool fresh)
    {
        _seated = true;
        Bar.Explain(After());
        bool gate = fresh && _book.IsChapterComplete(_slot / 6);
        var text = gate ? ExploreArt.T("open_gate") : Coming is { } name ? ExploreArt.T("next_up").Replace("{0}", name) : ExploreArt.T("see_street");
        StreetButton main = null!;
        main = Named(text, gate || Coming == null ? StreetButton.Look.Gold : StreetButton.Look.Main, () =>
        {
            if (_going) return;
            _going = true;
            StreetSfx.Note(StreetSfx.Rung(_slot) + 1, .24, 40);
            StreetClock.Play(async () =>
            {
                _ = Hop(22, 300);
                await _clock.Tween(240, Ease.Line, p => main.Squash(.12 * Ease.Settle(p)));
                if (gate) _doors.Gate(_slot / 6);
                else if (Coming != null) _doors.Next();
                else _doors.Street();
            });
        });
        main.MaxWidth = 296;
        // A long name goes on two lines. The button has room for that, not for a wider bar.
        var label = new TextBlock { Text = text, FontFamily = StreetText.Face, FontSize = 21, FontWeight = FontWeight.SemiBold };
        label.Measure(Size.Infinity);
        if (label.DesiredSize.Width > main.MaxWidth - 44)
        {
            (label.FontSize, label.LineHeight, label.MaxLines) = (17, 19, 2);
            (label.TextWrapping, label.TextTrimming, label.TextAlignment) = (TextWrapping.Wrap, TextTrimming.CharacterEllipsis, TextAlignment.Center);
            main.Content = label;
            main.Padding = new Thickness(18, 10, 18, 6);
        }
        StreetButton like = null!, nope = null!;
        void Rate(bool liked)
        {
            _doors.Rate(liked);
            Paint();
            if (!liked) return;
            StreetSfx.Note(12, .22);
            if (Stage.Middle(like) is { } at) Stage.Fx.Burst(at, 9, [Color.Parse("#FF5FB0"), Color.Parse("#FFB3D9")], 170 * Stage.Scale, 5 * Stage.Scale, StreetFx.Spark.Dot, .5);
            Stage.Emi.React("pet", "^_^", 900);
        }
        void Paint()
        {
            int choice = _book.Preference(_slot);
            like.Pick(choice > 0, "#FF5FB0");
            nope.Pick(choice < 0, "#FFFFFF");
        }
        like = Icon("liked", IconKind.Heart, () => Rate(true));
        nope = Icon("disliked", IconKind.Dismiss, () => Rate(false));
        Paint();
        _undoButton = Icon("undo", IconKind.History, () => { if (_undo?.Invoke() == true) _doors.Home(); else Again(null); });
        _undoButton.IsVisible = _undo != null;
        Bar.Seat(main, _undoButton, like, nope, Words("home", StreetButton.Look.Quiet, _doors.Home));
    }

    private static StreetButton Icon(string key, IconKind kind, Action act)
    {
        var glyph = new IconGlyph { Kind = kind, Size = 24, Foreground = StreetGlass.Ink("#BDB1D8"), Variant = IconVariant.Regular };
        var button = new StreetButton(ExploreArt.T(key), glyph, StreetButton.Look.Quiet, () => { StreetSfx.Click(); act(); }) { Width = 42, Height = 42, Padding = default };
        button.PropertyChanged += (_, e) =>
        {
            if (e.Property != global::Avalonia.Controls.Primitives.TemplatedControl.ForegroundProperty) return;
            glyph.Foreground = button.Foreground;
        };
        return button;
    }

    public void Dispose()
    {
        if (_over) return;
        _over = true;
        if (_switch != null) _switch.IsCheckedChanged -= Switched;
        _clock.Dispose();
        _root.Children.Remove(Stage);
        if (ReferenceEquals(_seat.Child, Bar)) _seat.Child = null;
    }
}
