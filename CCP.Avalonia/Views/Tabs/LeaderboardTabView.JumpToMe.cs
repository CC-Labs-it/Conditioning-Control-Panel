using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.VisualTree;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Views.Tabs;

/// <summary>
/// PORTED from ConditioningControlPanel/MainWindow/MainWindow.Leaderboard.cs:90-712, "Jump to me".
///
/// In the loaded slice the roster glides (520 ms, cubic ease-out) until your row sits CENTRED in the viewport, then
/// the row flares; outside it the roster glides to the last row (480 ms), rubber-bands 18 px past the end and springs
/// back, then the sticky you-bar, its rank number and its delta arrow flare, and the status line says
/// "You're #N of M, outside the top 200" (or <c>label_your_rank_unavailable</c>). Every piece of motion is written
/// by one <see cref="BeatLoop"/> on the shared beat, never an Avalonia Animation on a transform (AGENTS.md trap).
///
/// What WPF does with a DropShadowEffect is drawn here with the house glow: a BoxShadow on the row's card and on the
/// you-bar (never an Effect on a tile), and for the two small you-bar glyphs a glow baked once onto a sibling layer
/// whose opacity the flare moves, stripped on landing. Motion Off: the scroll lands at once and nothing flares, as WPF's
/// <c>MotionFx.AllowTransitions</c> gates PulseElement and AnimateScrollOffset.
/// </summary>
public partial class LeaderboardTabView
{
    /// <summary>How far the roster is dragged past its last row, in DIPs, before it springs back (WPF :492).</summary>
    internal const double BounceOvershootPx = 18;

    /// <summary>Bumped by every jump; stale callbacks compare against it and bail (WPF _lbFxGeneration).</summary>
    private int _jumpGeneration;

    private BeatLoop? _jumpScroll, _jumpBounce;
    private readonly List<BeatLoop> _jumpPulses = new();
    /// <summary>Every visual carrying a temporary glow, transform or effect, with the undo for it (WPF _lbFxDecorated).</summary>
    private readonly List<(Control Target, Action Undo)> _jumpDecorated = new();
    private (ScrollViewer Scroller, bool ClipWas)? _jumpClip;

    /// <summary>Tests: the last status line the jump wrote, and what the jump did (centred / bounced / status).</summary>
    internal string? LastJumpOutcome { get; private set; }

    private void BtnJumpToMe_Click(object? sender, RoutedEventArgs e) => JumpToMe();

    /// <summary>WPF BtnJumpToMe_Click (:108-170).</summary>
    internal void JumpToMe()
    {
        try
        {
            // Every click owns the FX outright: kill whatever the previous one left running.
            CancelJumpToMeFx();

            if (_roster.ItemsSource is not IEnumerable<object> items)
            {
                // No slice loaded at all (offline, or the fetch failed): the cached server rank is still worth reporting.
                SetLeaderboardStatus(OutsideBoardMessage());
                LastJumpOutcome = "status";
                return;
            }

            var myId = CoreAccount.UnifiedUserId;
            LeaderboardRow? me = null;
            if (!string.IsNullOrEmpty(myId))
                me = items.OfType<LeaderboardRow>().FirstOrDefault(x => !string.IsNullOrEmpty(x.UnifiedId) && x.UnifiedId == myId);

            var serverRank = _page?.YourRank ?? 0;
            var inRange = serverRank > 0 && serverRank <= LeaderboardClient.FetchLimit;

            // #693 fallback: a server row that ships a blank unified_id for the local user is found by canonical Rank.
            if (me == null && inRange)
                me = items.OfType<LeaderboardRow>().FirstOrDefault(x => x.Rank == serverRank);

            if (me != null)
            {
                JumpToMyRow(me);
                LastJumpOutcome = "centred";
                return;
            }

            // The wording goes up regardless of which FX plays: the motion is additive.
            SetLeaderboardStatus(OutsideBoardMessage());
            LastJumpOutcome = "status";

            // Only a rank genuinely past the fetch limit earns the bounce.
            if (serverRank > LeaderboardClient.FetchLimit)
            {
                BounceToBoardEnd();
                LastJumpOutcome = "bounced";
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Jump-to-me failed");
        }
    }

    private void SetLeaderboardStatus(string text)
    {
        if (this.FindControl<TextBlock>("TxtLeaderboardStatus") is { } status) status.Text = text;
    }

    /// <summary>WPF OutsideBoardMessage (:722-739): only a rank past FetchLimit earns the outside-the-board wording.</summary>
    internal string OutsideBoardMessage()
    {
        var rank = _page?.YourRank;
        if (rank is not > 0) return Loc.Get("label_your_rank_unavailable");
        var total = _page?.YourTotal;
        if (rank.Value <= LeaderboardClient.FetchLimit)
            return total is > 0
                ? Loc.GetF("label_your_rank_0_of_1", rank.Value, total.Value)
                : Loc.GetF("label_your_rank_0", rank.Value);
        return total is > 0
            ? Loc.GetF("label_rank_outside_board_3", rank.Value, total.Value, LeaderboardClient.FetchLimit)
            : Loc.GetF("label_rank_outside_board_2", rank.Value, LeaderboardClient.FetchLimit);
    }

    /// <summary>Accent of the board on screen: gold for All-Time, the mod accent otherwise (WPF LeaderboardAccentColor).</summary>
    private Color JumpAccent() => IsAllTimeMode ? Color.FromRgb(0xFF, 0xD7, 0x00)
        : Color.TryParse(CoreMods.AccentColorHex, out var c) ? c : Color.Parse("#FF69B4");

    private ScrollViewer? RosterScroller() => _roster.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private static double MaxOffset(ScrollViewer sv) => Math.Max(0, sv.Extent.Height - sv.Viewport.Height);

    // ---------------- in the slice: centred glide + row flare ----------------

    /// <summary>WPF JumpToMyRow (:268-308).</summary>
    private void JumpToMyRow(LeaderboardRow me)
    {
        _roster.SelectedItem = me;
        var sv = RosterScroller();
        if (sv == null) { _roster.ScrollIntoView(me); PulseMyRow(me, _jumpGeneration); return; }

        var start = sv.Offset.Y;
        // ScrollIntoView only realises the container; its minimal scroll is undone below before a frame renders.
        _roster.ScrollIntoView(me);
        _roster.UpdateLayout();
        var target = TryMeasureCenteredOffset(sv, me);
        if (target == null)
        {
            // Still not realised: settle without the glide rather than visibly jumping twice.
            _roster.UpdateLayout();
            if (TryMeasureCenteredOffset(sv, me) is { } late) sv.Offset = sv.Offset.WithY(late);
            PulseMyRow(me, _jumpGeneration);
            return;
        }
        sv.Offset = sv.Offset.WithY(start);
        var gen = _jumpGeneration;
        AnimateScrollOffset(sv, start, target.Value, .52, () => PulseMyRow(me, gen));
    }

    /// <summary>WPF TryMeasureCenteredOffset (:323-338): where the scroller has to sit for the row to land in the middle
    /// of the viewport, clamped to the real extent; null while the container is not realised and measured.</summary>
    internal double? TryMeasureCenteredOffset(ScrollViewer sv, object item)
    {
        try
        {
            if (_roster.ContainerFromItem(item) is not Control row) return null;
            if (!row.IsVisible || row.Bounds.Height <= 0 || sv.Viewport.Height <= 0) return null;
            if (row.TranslatePoint(new Point(0, 0), sv) is not { } at) return null;
            var wanted = Math.Max(0, (sv.Viewport.Height - row.Bounds.Height) / 2.0);
            var offset = sv.Offset.Y + (at.Y - wanted);
            return Math.Max(0, Math.Min(offset, MaxOffset(sv)));
        }
        catch { return null; }
    }

    /// <summary>WPF PulseMyRow (:367-389): focus and flare the realised row (glow 34, pop 1.2 %).</summary>
    private void PulseMyRow(LeaderboardRow me, int gen)
    {
        try
        {
            if (gen != _jumpGeneration) return;
            if (_roster.ContainerFromItem(me) is not ListBoxItem row) return;
            row.Focus();
            var card = row.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "LbRowCard");
            Pulse(row, card, JumpAccent(), glow: 34, pop: .012, gen, me);
        }
        catch (Exception ex) { Log.Debug(ex, "Jump-to-me row pulse failed"); }
    }

    // ---------------- outside the slice: bounce off the end + flare the you-bar ----------------

    /// <summary>WPF BounceToBoardEnd (:398-431).</summary>
    private void BounceToBoardEnd()
    {
        try
        {
            var sv = RosterScroller();
            var gen = _jumpGeneration;
            if (sv == null) { PulseYouBar(gen); return; }
            var start = sv.Offset.Y;
            var end = MaxOffset(sv);
            if (end - start < 1) { PlayOverscrollBounce(sv, gen); return; }
            AnimateScrollOffset(sv, start, end, .48, () =>
            {
                // The extent firms up as rows realise on the way down: re-assert the end before bouncing off it.
                _roster.UpdateLayout();
                sv.Offset = sv.Offset.WithY(MaxOffset(sv));
                PlayOverscrollBounce(sv, gen);
            });
        }
        catch (Exception ex) { Log.Debug(ex, "Jump-to-me bounce failed"); }
    }

    /// <summary>WPF PlayOverscrollBounce (:442-489): a scroller clamps its own offset, so the rubber band is faked by
    /// translating the presented content (0 -> -18 by 110 ms cubic out, back to 0 by 620 ms elastic out), with the
    /// scroller clipping for the duration.</summary>
    private void PlayOverscrollBounce(ScrollViewer sv, int gen)
    {
        try
        {
            if (gen != _jumpGeneration) return;
            var content = sv.Content as Control ?? sv.GetVisualDescendants().OfType<ItemsPresenter>().FirstOrDefault();
            if (content == null) { PulseYouBar(gen); return; }

            _jumpClip ??= (sv, sv.ClipToBounds);
            sv.ClipToBounds = true;
            var slide = new TranslateTransform();
            var oldTransform = content.RenderTransform;
            content.RenderTransform = slide;
            _jumpDecorated.Add((content, () => content.RenderTransform = oldTransform));

            _jumpBounce = new BeatLoop(this, t =>
            {
                slide.Y = BounceY(t);
                if (t < .62) return;
                _jumpBounce?.Stop(); _jumpBounce = null;
                if (gen != _jumpGeneration) return;
                Strip(content);
                RestoreClip();
                PulseYouBar(gen);
            }, pauseWhenInactive: false);
            _jumpBounce.Start();
        }
        catch (Exception ex) { Log.Debug(ex, "Jump-to-me overscroll bounce failed"); }
    }

    /// <summary>The bounce's keyframe track at <paramref name="t"/> seconds (WPF :460-466).</summary>
    internal static double BounceY(double t)
    {
        if (t <= 0) return 0;
        if (t <= .11) return -BounceOvershootPx * Ease.CubicOut(t / .11);
        if (t >= .62) return 0;
        return -BounceOvershootPx + BounceOvershootPx * Ease.ElasticOut((t - .11) / .51, 2, 5);
    }

    /// <summary>WPF PulseYouBar (:500-518): the bar glows 30, the rank number glows 20 and pops 22 %, the delta glows 12
    /// and pops 16 %.</summary>
    private void PulseYouBar(int gen)
    {
        try
        {
            if (gen != _jumpGeneration) return;
            var bar = this.FindControl<Border>("YouBar");
            if (bar is not { IsVisible: true }) return;
            var accent = JumpAccent();
            Pulse(bar, bar, accent, glow: 30, pop: 0, gen, null);
            if (this.FindControl<TextBlock>("TxtYouRankNumber") is { } rank) Pulse(rank, null, accent, glow: 20, pop: .22, gen, null);
            if (this.FindControl<TextBlock>("TxtYouDelta") is { } delta) Pulse(delta, null, accent, glow: 12, pop: .16, gen, null);
        }
        catch (Exception ex) { Log.Debug(ex, "Jump-to-me you-bar pulse failed"); }
    }

    // ---------------- shared FX primitives ----------------

    /// <summary>The flare's glow strength (0..1 of <c>glow</c>) and its opacity at <paramref name="t"/> seconds: a double
    /// pulse over 980 ms (WPF PulseElement :567-578: keys at 0, 130, 340, 520 and 980 ms).</summary>
    internal static (double Blur, double Opacity) PulseAt(double t, double glow)
    {
        double blur, opacity;
        if (t <= 0) return (0, 0);
        if (t <= .13) { var p = Ease.QuadOut(t / .13); blur = glow * p; opacity = .95 * p; }
        else if (t <= .34) { var p = Ease.QuadInOut((t - .13) / .21); blur = glow + (glow * .3 - glow) * p; opacity = .95 + (.40 - .95) * p; }
        else if (t <= .52) { var p = Ease.QuadOut((t - .34) / .18); blur = glow * .3 + (glow - glow * .3) * p; opacity = .40 + (.95 - .40) * p; }
        else if (t < .98) { var p = Ease.QuadIn((t - .52) / .46); blur = glow * (1 - p); opacity = .95 * (1 - p); }
        else return (0, 0);
        return (blur, opacity);
    }

    /// <summary>The pop's scale at <paramref name="t"/> seconds: up to 1 + pop by 130 ms, back to 1 by 520 ms (BackEase
    /// out, amplitude .6).</summary>
    internal static double PopAt(double t, double pop)
    {
        if (pop <= 0 || t <= 0 || t >= .52) return 1;
        if (t <= .13) return 1 + pop * Ease.QuadOut(t / .13);
        return 1 + pop - pop * Ease.BackOut((t - .13) / .39, .6);
    }

    /// <summary>WPF PulseElement (:543-611). The glow goes on <paramref name="glowOn"/> as a BoxShadow when it is a
    /// Border, otherwise (the small you-bar glyphs) as a baked glow on the glyph's sibling layer; the pop scales
    /// <paramref name="target"/> about its centre. Everything is stripped on landing. A row recycled onto another
    /// subject mid-flare (<paramref name="item"/>) is stripped at once.</summary>
    private void Pulse(Control target, Border? glowOn, Color accent, double glow, double pop, int gen, object? item)
    {
        // Interaction-length motion: survives Reduced, dropped entirely at Off.
        if (!AmbientFxCanvas.Env.AllowTransitions) return;

        // A glyph's glow (WPF PulseElement's DropShadowEffect on the TextBlock, MainWindow.Leaderboard.cs:543-611) is
        // baked once at the pulse's peak radius onto the glyph's sibling glow layer (<name>Glow in the markup) and only
        // its opacity rides the beat: a live Effect would re-blur every beat (P82, AmbientBeatLoopsTests ratchet).
        Image? glowLayer = null;
        var oldShadow = glowOn?.BoxShadow ?? default;
        if (glowOn == null)
        {
            if (target is TextBlock text && target.Name is { } name && this.FindControl<Image>(name + "Glow") is { } layer)
            {
                var bake = GlowBake.Text(text, new ImmutableSolidColorBrush(accent),
                    new DropShadowEffect { Color = accent, OffsetX = 0, OffsetY = 0, BlurRadius = glow, Opacity = 1 }, glow);
                if (bake != null)
                {
                    glowLayer = layer;
                    GlowBake.Swap(layer, bake, glow);
                    layer.Opacity = 0;
                    _jumpDecorated.Add((target, () => { layer.Opacity = 0; GlowBake.Swap(layer, null, 0); layer.RenderTransform = null; }));
                }
            }
        }
        else _jumpDecorated.Add((glowOn, () => glowOn.BoxShadow = oldShadow));

        ScaleTransform? scale = null, glowScale = null;
        if (pop > 0)
        {
            var (oldTransform, oldOrigin) = (target.RenderTransform, target.RenderTransformOrigin);
            scale = new ScaleTransform(1, 1);
            target.RenderTransformOrigin = RelativePoint.Center;
            target.RenderTransform = scale;
            _jumpDecorated.Add((target, () => { target.RenderTransform = oldTransform; target.RenderTransformOrigin = oldOrigin; }));
            if (glowLayer != null)
            {
                // The glow pops with its glyph (WPF scales the element that carries the effect).
                glowScale = new ScaleTransform(1, 1);
                glowLayer.RenderTransformOrigin = RelativePoint.Center;
                glowLayer.RenderTransform = glowScale;
            }
        }

        BeatLoop? loop = null;
        loop = new BeatLoop(target, t =>
        {
            bool recycled = item != null && !ReferenceEquals(target.DataContext, item);
            if (t >= .98 || recycled || gen != _jumpGeneration)
            {
                loop!.Stop();
                _jumpPulses.Remove(loop);
                if (gen == _jumpGeneration) { Strip(target); if (glowOn != null) Strip(glowOn); }
                return;
            }
            var (blur, opacity) = PulseAt(t, glow);
            if (glowLayer != null) glowLayer.Opacity = opacity;
            else if (glowOn != null)
                glowOn.BoxShadow = new BoxShadows(new BoxShadow
                {
                    Blur = blur,
                    Color = Color.FromArgb((byte)Math.Round(255 * Math.Clamp(opacity, 0, 1)), accent.R, accent.G, accent.B),
                });
            if (scale != null) scale.ScaleX = scale.ScaleY = PopAt(t, pop);
            if (glowScale != null) glowScale.ScaleX = glowScale.ScaleY = PopAt(t, pop);
        }, pauseWhenInactive: false);
        _jumpPulses.Add(loop);
        loop.Start();
    }

    /// <summary>Strip every temporary decoration on one visual (WPF ClearFxDecoration / StripFxDecoration).</summary>
    private void Strip(Control target)
    {
        for (int i = _jumpDecorated.Count - 1; i >= 0; i--)
        {
            if (!ReferenceEquals(_jumpDecorated[i].Target, target)) continue;
            try { _jumpDecorated[i].Undo(); } catch { }
            _jumpDecorated.RemoveAt(i);
        }
    }

    private void RestoreClip()
    {
        if (_jumpClip is { } clip) clip.Scroller.ClipToBounds = clip.ClipWas;
        _jumpClip = null;
    }

    /// <summary>WPF CancelJumpToMeFx (:637-659): the generation bump makes every in-flight callback a no-op.</summary>
    private void CancelJumpToMeFx()
    {
        _jumpGeneration++;
        try
        {
            _jumpScroll?.Stop(); _jumpScroll = null;
            _jumpBounce?.Stop(); _jumpBounce = null;
            foreach (var p in _jumpPulses) p.Stop();
            _jumpPulses.Clear();
            RestoreClip();
            for (int i = _jumpDecorated.Count - 1; i >= 0; i--) { try { _jumpDecorated[i].Undo(); } catch { } }
            _jumpDecorated.Clear();
        }
        catch (Exception ex) { Log.Debug(ex, "Jump-to-me FX teardown failed"); }
    }

    /// <summary>WPF AnimateScrollOffset (:667-712): glide the roster's offset with a cubic ease-out and call
    /// <paramref name="onArrived"/> once it lands. At motion Off the glide becomes a jump.</summary>
    private void AnimateScrollOffset(ScrollViewer sv, double from, double to, double seconds, Action? onArrived)
    {
        var gen = _jumpGeneration;
        void Land()
        {
            try
            {
                if (gen != _jumpGeneration) return;
                sv.Offset = sv.Offset.WithY(to);
                onArrived?.Invoke();
            }
            catch (Exception ex) { Log.Debug(ex, "Leaderboard scroll animation landing failed"); }
        }
        if (Math.Abs(to - from) < .5 || !AmbientFxCanvas.Env.AllowTransitions) { Land(); return; }
        sv.Offset = sv.Offset.WithY(from);
        _jumpScroll = new BeatLoop(this, t =>
        {
            if (gen != _jumpGeneration) { _jumpScroll?.Stop(); return; }
            if (t >= seconds) { _jumpScroll?.Stop(); _jumpScroll = null; Land(); return; }
            sv.Offset = sv.Offset.WithY(from + (to - from) * Ease.CubicOut(t / seconds));
        }, pauseWhenInactive: false);
        _jumpScroll.Start();
    }

    /// <summary>The WPF easing functions the jump uses, as their documented formulas.</summary>
    internal static class Ease
    {
        public static double QuadIn(double p) => p * p;
        public static double QuadOut(double p) => 1 - (1 - p) * (1 - p);
        public static double QuadInOut(double p) => p < .5 ? QuadIn(p * 2) / 2 : .5 + QuadOut(p * 2 - 1) / 2;
        public static double CubicOut(double p) => 1 - Math.Pow(1 - p, 3);

        /// <summary>WPF ElasticEase, EaseOut.</summary>
        public static double ElasticOut(double p, int oscillations, double springiness)
        {
            static double In(double t, int osc, double spring)
            {
                var expo = spring == 0 ? t : (Math.Exp(spring * t) - 1) / (Math.Exp(spring) - 1);
                return expo * Math.Sin((Math.PI * 2 * osc + Math.PI / 2) * t);
            }
            return 1 - In(1 - Math.Clamp(p, 0, 1), oscillations, Math.Max(0, springiness));
        }

        /// <summary>WPF BackEase, EaseOut.</summary>
        public static double BackOut(double p, double amplitude)
        {
            var t = 1 - Math.Clamp(p, 0, 1);
            return 1 - (t * t * t - t * Math.Max(0, amplitude) * Math.Sin(Math.PI * t));
        }
    }
}
