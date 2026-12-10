// WPF FriendsDrawer.Juice.cs:34-89,136-151: the open spring with staggered rows, a card or the add box
// rising in, breathing online dots and the avatar hop. Pop, sparks and shockwave are LinkBurst (Link.cs).
// Every move reads FeedMotionAmount: Full plays it, Reduced at half the size, Off leaves everything at rest.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Controls.Friends;
using ConditioningControlPanel.Services.Friends;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

public sealed partial class FriendsDrawer
{
    private readonly OrderedDictionary<string, Control> _rows = new();
    private readonly Dictionary<string, Control> _avatars = new();
    private FriendsSnapshot _last = FriendsSnapshot.Empty;
    private BeatLoop? _breath;
    private readonly HashSet<Action> _loops = new();

    /// <summary>WPF Juice.cs:34-56: up from the chip with a little overshoot, then the rows stagger in.</summary>
    private void PlayEntrance()
    {
        double k = FeedMotionAmount;
        if (k <= 0) { Opacity = 1; RenderTransform = null; return; }
        RenderTransformOrigin = new RelativePoint(0, 1, RelativeUnit.Relative);
        var (scale, slide) = (new ScaleTransform(), new TranslateTransform());
        RenderTransform = new TransformGroup { Children = { scale, slide } };
        var ease = new Theme.BackEaseOutAmplitude { Amplitude = 0.45 * k };
        double ms = 220 / Math.Max(k, 0.5) * (k < 1 ? 0.8 : 1);
        Play(this, Math.Max(ms, 160), t =>
        {
            double e = ease.Ease(Math.Min(t / ms, 1));
            scale.ScaleX = scale.ScaleY = 1 - 0.06 * k * (1 - e);
            slide.Y = 14 * k * (1 - e);
            Opacity = Math.Min(t / 160, 1);
        });
        StaggerIn(new List<Control>(_rows.Values));
    }

    /// <summary>WPF MotionFx.StaggerIn: 40 ms apart (capped at six), a 220 ms fade and a 10 px, 260 ms rise.</summary>
    private void StaggerIn(IReadOnlyList<Control> items)
    {
        if (!AmbientFxCanvas.Env.AllowTransitions) return;
        for (int i = 0; i < items.Count; i++)
        {
            var (item, slide, delay) = (items[i], new TranslateTransform(), 40.0 * Math.Min(i, 6));
            item.RenderTransform = slide;
            Play(item, delay + 260, t =>
            {
                double p = Math.Max(0, t - delay);
                item.Opacity = QuadOut(p / 220);
                slide.Y = 10 * (1 - QuadOut(p / 260));
            });
        }
    }

    private static double QuadOut(double p) { p = Math.Clamp(p, 0, 1); return 1 - (1 - p) * (1 - p); }

    /// <summary>Steps <paramref name="step"/> (elapsed ms) on a BeatLoop and settles it at <paramref name="total"/>,
    /// also when the owner is parked, leaves the tree, or the drawer closes.</summary>
    private void Play(Control owner, double total, Action<double> step, Action? onDone = null)
    {
        if (TopLevel.GetTopLevel(this) is not { PlatformImpl: not null })
        {
            step(total);
            onDone?.Invoke();
            return;
        }
        BeatLoop? beat = null;
        Action? cancel = null;
        bool settled = false;
        void Finish(bool completed)
        {
            if (settled) return;
            settled = true;
            beat?.Stop();
            if (cancel != null) _loops.Remove(cancel);
            owner.DetachedFromVisualTree -= Detached;
            step(total);
            if (completed) onDone?.Invoke();
        }
        void Detached(object? s, VisualTreeAttachmentEventArgs e) => Finish(false);
        cancel = () => Finish(false);
        beat = new BeatLoop(owner, s => { if (s * 1000 >= total) Finish(true); else step(s * 1000); }) { OnParked = cancel };
        _loops.Add(cancel);
        owner.DetachedFromVisualTree += Detached;
        beat.Start();
    }

    private void StopLoops()
    {
        foreach (var cancel in _loops.ToArray()) cancel();
        _loops.Clear();
    }

    /// <summary>WPF Juice.cs:63-89: every online dot in the list breathes 0.45 to 1 over 1.8 s, ambient (Full only).</summary>
    private void StartAmbient()
    {
        StopAmbient();
        if (!_isOpen || !AmbientFxCanvas.Env.AllowAmbientLoops) return;
        var dots = new List<Control>();
        foreach (var av in _avatars.Values)
            if (av is Grid g) foreach (var c in g.Children) if (c is Ellipse { Tag: "friends-dot-on" } e) dots.Add(e);
        if (dots.Count == 0) return;
        _breath = new BeatLoop(this, t => { foreach (var d in dots) d.Opacity = 0.45 + 0.55 * BeatLoop.Breath(t, 1.8); });
        _breath.Start();
    }

    private void StopAmbient() { _breath?.Stop(); _breath = null; }

    /// <summary>WPF Juice.cs:136-151: a friend came online, their avatar hops once and throws 8 mint sparks.</summary>
    private void HopAvatar(string friendId)
    {
        double k = FeedMotionAmount;
        if (k <= 0 || !_avatars.TryGetValue(friendId, out var av)) return;
        var hop = new TranslateTransform();
        av.RenderTransform = hop;
        Play(av, 560, t => hop.Y = t <= 170 ? -10 * k * QuadOut(t / 170) : -10 * k * (1 - WpfBounce.EaseOut(Math.Clamp((t - 170) / 390, 0, 1), 2, 3)));
        PlayLinkFx(av, false, Mint, 8);
    }

    /// <summary>WPF's BounceEase (System.Windows.Media.Animation.BounceEase.EaseInCore), so the hop lands as WPF
    /// Juice.cs:146-151 does with Bounces = 2, Bounciness = 3; Avalonia's fixed BounceEaseOut has other bounces.
    /// EaseIn(t): the bounces are arcs whose lengths shrink by the ratio b, summing to
    /// S = (1 - b^n) / (1 - b) + b^n / 2 units; at u = t·S the arc index is i = floor(log_b(u·(b - 1) + 1)), its span
    /// [(1 - b^i) / ((1 - b)·S), (1 - b^(i+1)) / ((1 - b)·S)], its height (1/b)^(n - i), and the value is that arc:
    /// -(h / r²)·(t - mid - r)·(t - mid + r). EaseOut(t) = 1 - EaseIn(1 - t).</summary>
    internal static class WpfBounce
    {
        internal static double EaseIn(double t, int bounces, double bounciness)
        {
            double n = Math.Max(0.0, bounces);
            double b = bounciness;
            if (b < 1.0 || Math.Abs(b - 1.0) < 1e-12) b = 1.001;
            double pow = Math.Pow(b, n);
            double oneMinusB = 1.0 - b;
            double sumOfUnits = (1.0 - pow) / oneMinusB + pow * 0.5;
            double unitAtT = t * sumOfUnits;
            double bounceAtT = Math.Log(-unitAtT * (1.0 - b) + 1.0, b);
            double start = Math.Floor(bounceAtT);
            double end = start + 1.0;
            double startTime = (1.0 - Math.Pow(b, start)) / (oneMinusB * sumOfUnits);
            double endTime = (1.0 - Math.Pow(b, end)) / (oneMinusB * sumOfUnits);
            double midTime = (startTime + endTime) * 0.5;
            double timeRelativeToPeak = t - midTime;
            double radius = midTime - startTime;
            double amplitude = Math.Pow(1.0 / b, n - start);
            return -amplitude / (radius * radius) * (timeRelativeToPeak - radius) * (timeRelativeToPeak + radius);
        }

        internal static double EaseOut(double t, int bounces, double bounciness) => 1.0 - EaseIn(1.0 - t, bounces, bounciness);
    }

    private void OnSnapshot(FriendsSnapshot snap)
    {
        var hop = FriendsDrawerRules.CameOnline(_last, snap);
        Render();
        // After layout, so the sparks start from the avatar's centre.
        if (hop.Count > 0) Dispatcher.UIThread.Post(() => { foreach (var id in hop) HopAvatar(id); });
    }
}
