// PORTED from ConditioningControlPanel/Controls/Friends/FriendsDrawer.Folds.cs:25-221: the shared fold
// chrome (one header line that opens and folds a section) and the small round x. Core FriendsFold holds
// the rules and the memory. The leash and dares folds, the badge pop and the open rise-in wait for
// their own sections.
using System;
using System.Collections.Generic;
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

namespace ConditioningControlPanel.Avalonia.Views.Controls;

public sealed partial class FriendsDrawer
{
    /// <summary>The header just pressed: its chevron turns instead of snapping.</summary>
    private string? _foldTurned;

    /// <summary>One header line: chevron, title, something on the right (a count), and an optional
    /// extra button beside it. The whole line toggles (WPF FoldHead).</summary>
    private Control FoldHead(string name, string title, string titleTag, bool open, Action toggle, Control? right = null, Control? extra = null)
    {
        var g = new Grid { Margin = new Thickness(2, 6, 2, 2), Tag = "friends-fold:" + name, ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var inner = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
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
        if (right != null)
        {
            right.VerticalAlignment = VerticalAlignment.Center;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(right, 2);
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
}
