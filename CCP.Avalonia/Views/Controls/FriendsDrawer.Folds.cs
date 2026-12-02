// PORTED from ConditioningControlPanel/Controls/Friends/FriendsDrawer.Folds.cs:25-221: the shared fold
// chrome (one header line that opens and folds a section) and the small round x. Core FriendsFold holds
// the rules and the memory. The leash fold (FillLeashFold, ToggleLeash) is WPF Folds.cs:225-301. The
// dares fold, the badge pop and the open rise-in wait for their own sections.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Leash;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

public sealed partial class FriendsDrawer
{
    /// <summary>The header just pressed: its chevron turns instead of snapping.</summary>
    private string? _foldTurned;

    /// <summary>One header line: chevron, title, an optional summary and bubble, something on the right
    /// (a count), and an optional extra button beside it. The whole line toggles (WPF FoldHead).</summary>
    private Control FoldHead(string name, string title, string titleTag, bool open, Action toggle,
        string? summary = null, int badge = 0, Control? right = null, Control? extra = null)
    {
        var g = new Grid { Margin = new Thickness(2, 6, 2, 2), Tag = "friends-fold:" + name, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var inner = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto") };
        var turn = new RotateTransform(open ? 90 : 0);
        var chevron = new Path
        {
            Data = Geometry.Parse("M0,0 L4,4 L0,8"), Stroke = Dim, StrokeThickness = 1.6, StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round, Width = 6, Height = 9, Margin = new Thickness(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new RelativePoint(0.35, 0.5, RelativeUnit.Relative),
            RenderTransform = turn, Tag = "friends-fold-chevron",
        };
        inner.Children.Add(chevron);
        var t = Tagged(Label(title, 10, Dim, Mono), titleTag);
        Grid.SetColumn(t, 1);
        inner.Children.Add(t);
        if (!string.IsNullOrWhiteSpace(summary))
        {
            var s = Tagged(Label(summary, 11.5, Lilac, Display), "friends-fold-summary");
            (s.Margin, s.VerticalAlignment, s.TextTrimming) = (new Thickness(8, 0, 4, 0), VerticalAlignment.Center, TextTrimming.CharacterEllipsis);
            Grid.SetColumn(s, 2);
            inner.Children.Add(s);
        }
        if (badge > 0)
        {
            var b = new Border
            {
                Background = Pink, CornerRadius = new CornerRadius(999), MinWidth = 16, Height = 16, Padding = new Thickness(4, 0),
                Margin = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Center, Tag = "friends-fold-badge",
                Child = new TextBlock
                {
                    Text = FriendsFeedRules.BadgeText(badge), FontFamily = Display, FontWeight = FontWeight.SemiBold, FontSize = 10.5,
                    Foreground = Rgb(0x2A, 0x06, 0x1A), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Grid.SetColumn(b, 3);
            inner.Children.Add(b);
        }
        if (right != null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(right, 4);
            inner.Children.Add(right);
        }

        var btn = Pill(inner, Brushes.Transparent, Text, "friends-fold-toggle:" + name);
        (btn.Padding, btn.HorizontalAlignment, btn.HorizontalContentAlignment) = (new Thickness(6, 3, 6, 3), HorizontalAlignment.Stretch, HorizontalAlignment.Stretch);
        HoverInk(btn, Text);
        ToolTip.SetTip(btn, Loc.Get(open ? "friends_fold_close" : "friends_fold_open"));
        AutomationProperties.SetName(btn, title);
        btn.Click += (_, _) => { Platform.FriendsSfx.Click(); _foldTurned = name; toggle(); };
        g.Children.Add(btn);
        if (extra != null)
        {
            extra.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(extra, 1);
            g.Children.Add(extra);
        }

        // In and out: the chevron turns both ways when its own header was the one pressed.
        if (_foldTurned == name)
        {
            _foldTurned = null;
            if (AmbientFxCanvas.Env.AllowTransitions)
                _ = new Animation
                {
                    Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut(),
                    Children =
                    {
                        new KeyFrame { Cue = new Cue(0), Setters = { new Setter(RotateTransform.AngleProperty, open ? 0d : 90d) } },
                        new KeyFrame { Cue = new Cue(1), Setters = { new Setter(RotateTransform.AngleProperty, open ? 90d : 0d) } },
                    },
                }.RunAsync(chevron);
        }
        return g;
    }

    /// <summary>A small round x: hide the feed preview (WPF XButton).</summary>
    private static Button XButton(string tag, string tip)
    {
        var x = new Path
        {
            Data = Geometry.Parse("M0,0 L7,7 M7,0 L0,7"), Stroke = Muted, StrokeThickness = 1.5, StrokeLineCap = PenLineCap.Round,
            Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var b = Pill(x, Brushes.Transparent, Muted, tag);
        (b.Width, b.Height, b.Padding, b.CornerRadius) = (22, 22, new Thickness(6), new CornerRadius(999));
        HoverInk(b, Muted);
        ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, tip);
        return b;
    }

    /// <summary>WPF Pill hover: HoverBrush wash, ink unchanged (Fluent reads these per button).</summary>
    private static void HoverInk(Button b, IBrush ink)
    {
        foreach (var state in new[] { "PointerOver", "Pressed" })
            (b.Resources["ButtonBackground" + state], b.Resources["ButtonForeground" + state], b.Resources["ButtonBorderBrush" + state]) = (Hover, ink, Brushes.Transparent);
    }

    /// <summary>The out of a clear: the rows fade and slide right over 170 ms, then
    /// <paramref name="then"/> redraws. At once under Motion Off (WPF FadeAway).</summary>
    private static void FadeAway(IReadOnlyList<Control> rows, Action then)
    {
        var k = FeedMotionAmount;
        if (k <= 0 || rows.Count == 0) { then(); return; }
        var left = rows.Count;
        foreach (var r in rows)
        {
            r.IsHitTestVisible = false;
            r.RenderTransform = new TranslateTransform();
            var a = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(170), FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(TranslateTransform.XProperty, 0d), new Setter(OpacityProperty, r.Opacity) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(TranslateTransform.XProperty, 14 * k), new Setter(OpacityProperty, 0d) } },
                },
            };
            a.RunAsync(r).ContinueWith(_ => { if (--left == 0) then(); }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private readonly StackPanel _leashFold = new() { Tag = "leash-fold", IsVisible = false };
    private readonly Border _leashBody = new();
    /// <summary>Whether the leash showed open on the last fill, and the live offers it saw.</summary>
    private bool _leashShownOpen;
    private IReadOnlyList<string> _leashLiveOffers = Array.Empty<string>();

    /// <summary>The leash's bubble as drawn (0 = none). The suite reads it.</summary>
    internal int LeashBadge { get; private set; }
    internal Control LeashFold => _leashFold;

    /// <summary>WPF FillLeashFold (Folds.cs:244-283). The section stays in the tree, listening.</summary>
    private void FillLeashFold()
    {
        if (LeashSection == null) return;
        // Only the head is redrawn: re-parenting the body would re-attach the section, which renders and calls back here.
        if (_leashFold.Children.Count == 0) _leashFold.Children.Add(_leashBody);
        else if (_leashFold.Children[0] != _leashBody) _leashFold.Children.RemoveAt(0);
        // WPF adds the fold only signed in (RenderList), and it goes when the section is empty.
        if (_svc?.Available != true || !LeashSection.HasCards)
        {
            (_leashFold.IsVisible, LeashBadge) = (false, 0);
            return;
        }
        _leashFold.IsVisible = true;
        var snap = LeashSection.Current;
        var leash = LeashSection.Service;
        var keys = FriendsFold.LeashKeys(snap, id => leash?.SentTo(id) ?? Array.Empty<LeashSentItem>());
        var state = FriendsFold.State;
        if (state.LeashSeen == null) FriendsFold.Update(s => s.LeashSeen = keys.Distinct().ToList());
        // An incoming offer opens the fold by itself; the stored switch stays the player's own.
        _leashLiveOffers = FriendsFold.LiveOfferKeys(snap, ServerClock.UtcNow);
        bool open = _leashShownOpen = FriendsFold.LeashShownOpen(state.LeashOpen, _leashLiveOffers, FriendsFold.OffersFoldedOver);
        if (open && _isOpen)
        {
            var fresh = keys.Where(k => !state.LeashSeen!.Contains(k)).Distinct().ToList();
            if (fresh.Count > 0) FriendsFold.Update(s => s.LeashSeen!.AddRange(fresh));
        }
        LeashBadge = open ? 0 : FriendsFold.LeashUnseen(keys, state.LeashSeen);
        var summary = string.Join("  ·  ", FriendsFold.LeashSummary(snap).Select(p => Loc.GetF(p.Key, p.Arg)));
        _leashFold.Children.Insert(0, FoldHead("leash", Loc.Get("friends_leash_section"), "friends-section", open, ToggleLeash, summary: open ? null : summary, badge: LeashBadge));
        _leashBody.IsVisible = open;
        if (open && _isOpen) LeashSection.NoteOnScreen();
    }

    /// <summary>WPF ToggleLeash (Folds.cs:291-301): folding an open a live offer did folds over that
    /// offer (memory only) and leaves the stored switch alone unless the player had it on.</summary>
    internal void ToggleLeash()
    {
        if (_leashShownOpen)
        {
            foreach (var k in _leashLiveOffers) FriendsFold.OffersFoldedOver.Add(k);
            if (FriendsFold.State.LeashOpen) FriendsFold.Update(s => s.LeashOpen = false);
        }
        else FriendsFold.Update(s => s.LeashOpen = true);
        FillLeashFold();
    }
}
