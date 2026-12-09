using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Video;

namespace ConditioningControlPanel.Avalonia.Views.Overlays;

/// <summary>
/// The "via Scrolller" mark and end card on a playing mandatory video (WPF VideoService.Browser.cs:158,650-730,
/// VideoService.FloatingInstances.cs:700-727, player.css:153-203, player.js:196-239,589-665), keyed on the picked
/// source (the URL, while VLC plays its cached file). A press on a clip from a known subreddit opens that
/// subreddit: at once on a floating window, at the clip's end (or its duration cap) on a full-screen one, which
/// shows a tick on every screen's badge and outro card meanwhile. Strict, Lockdown, Chaos, DtRH and OfflineMode
/// refuse the link at the press and again before it opens.
/// </summary>
internal sealed partial class MandatoryVideoOverlay
{
    /// <summary>Test seam: the opener (WPF BrowserLauncher.TryOpenUrl).</summary>
    internal static Func<string, bool> CreditOpener = ExternalOpener.Open;
    internal Func<string, ScrolllerCacheMeta?> CreditLookup = ScrolllerItemIndex.MetaFor;
    /// <summary>Test seam: schedules the remaining post-picture outro hold (defaults to DispatcherTimer.RunOnce).</summary>
    internal Func<Action, TimeSpan, IDisposable> ArmCreditOutroTimer { get; set; } =
        (fire, delay) => DispatcherTimer.RunOnce(fire, delay);

    private readonly List<ScrolllerCreditBadge> _creditBadges = new();
    private readonly List<Button> _creditButtons = new();
    private readonly List<(CreditOutroCard Card, ScrolllerCreditBadge Badge, Button Button)> _creditOutros = new();
    private string? _queuedCreditPath;
    private bool _creditOutroShown, _creditOutroHolding, _creditLinkOpened;
    private long? _creditOutroShownTs;
    private long _creditOutroPausedMs;
    private long _creditLinkCancelGeneration;
    private IDisposable? _creditOutroTimer;

    private void CancelPendingCreditLinks() => Interlocked.Increment(ref _creditLinkCancelGeneration);
    /// <summary>The picked source of the clip on screen (see <see cref="Services.MandatoryVideoScheduler.ShowingPath"/>).</summary>
    private string _source = "";

    internal bool CreditOutroShown => _creditOutroShown;
    internal bool CreditOutroHolding => _creditOutroHolding;
    internal IReadOnlyList<CreditOutroCard> CreditOutros => _creditOutros.Select(x => x.Card).ToList();

    internal static ScrolllerCreditBadge CreditFor(string path, Func<string, ScrolllerCacheMeta?>? lookup = null)
    {
        var credit = new ScrolllerCreditBadge();
        credit.SetShown(HasCredit(path, lookup));
        return credit;
    }

    internal static bool HasCredit(string path, Func<string, ScrolllerCacheMeta?>? lookup = null) =>
        ScrolllerCreditRules.IsScrolllerMedia(path) || ScrolllerCreditRules.LinkFor((lookup ?? ScrolllerItemIndex.MetaFor)(path)?.Sub) != null;

    private bool CreditLinkAllowed() => !(_strict || Scheduler.IsStrict)
        && CoreSettings.Current?.OfflineMode != true
        && ScrolllerCreditRules.CanOpenLink(
            CoreSettings.Current?.StrictLockEnabled == true,
            global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow.LockdownActive,
            global::ConditioningControlPanel.Avalonia.Views.Chaos.ChaosRunHost.IsActive
            || global::ConditioningControlPanel.Avalonia.Views.Games.GameWindow.IsDtrhRunning);

    private string? CreditSub(string path)
    {
        var sub = CreditLookup(path)?.Sub;
        if (ScrolllerCreditRules.LinkFor(sub) != null) return sub;
        return ScrolllerCreditRules.SubFromId(path);
    }

    private string? CreditLink(string path) => ScrolllerCreditRules.LinkFor(CreditSub(path));

    internal Button CreditButton(string path, FloatingInstance? instance = null) => CreditButton(path, instance, out _);

    private Button CreditButton(string path, FloatingInstance? instance, out ScrolllerCreditBadge mark)
    {
        mark = CreditFor(path, CreditLookup);
        var badge = mark;
        // WPF player.css:165-166,169-171 fades the badge and its hover over 600 ms.
        badge.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(GentleVisuals.FadeMs(600)) } };
        var label = badge.Child!;
        badge.Child = null;
        var tick = IconGlyph.Of(IconKind.Checkmark, IconVariant.Regular, null, 11);
        tick.Foreground = Brushes.White;
        tick.Margin = new Thickness(3, 0, 0, 0);
        tick.VerticalAlignment = VerticalAlignment.Center;
        tick.IsVisible = false;
        badge.Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, tick } };
        var clickable = CreditLink(path) != null && CreditLinkAllowed();
        // WPF player.css:169-171: no button chrome, a hand, and only the badge brightens on hover.
        // Never focusable, so the video window keeps its keys (the Esc door), as the video buttons.
        var button = new Button
        {
            Content = badge, Padding = new Thickness(0), BorderThickness = new Thickness(0), Focusable = false,
            Margin = new Thickness(0, 0, MandatoryVideoControls.MarginDip, MandatoryVideoControls.MarginDip),
            Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, IsVisible = badge.Shown,
            IsHitTestVisible = clickable, Cursor = clickable ? new Cursor(StandardCursorType.Hand) : null,
            Template = new FuncControlTemplate<Button>((b, _) => new ContentPresenter
                { Background = Brushes.Transparent, [!ContentPresenter.ContentProperty] = b[!ContentControl.ContentProperty] }),
        };
        AutomationProperties.SetName(button, ScrolllerCreditRules.Mark);
        if (clickable)
        {
            button.PointerEntered += (_, _) => badge.Opacity = 1;
            button.PointerExited += (_, _) => badge.Opacity = ScrolllerCreditBadge.ShownOpacity;
        }
        button.Click += (_, _) => CreditPressed(path, instance);
        if (instance == null)
        {
            _creditBadges.Add(badge);
            _creditButtons.Add(button);
            if (_queuedCreditPath == path) SetCreditQueued(badge, true);
        }
        else
        {
            instance.CreditBadge = badge;
            instance.CreditButton = button;
        }
        return button;
    }

    /// <summary>Builds the "via Scrolller" end card for a credited clip, or null for an uncredited local clip.</summary>
    private CreditOutroCard? BuildCreditOutro(string path, ScrolllerCreditBadge badge, Button button, FloatingInstance? instance)
    {
        if (!HasCredit(path, CreditLookup)) return null;
        var card = new CreditOutroCard(CreditSub(path), () => CreditPressed(path, instance));
        card.SetClickable(CreditLink(path) != null && CreditLinkAllowed());
        if (instance == null)
        {
            if (_queuedCreditPath == path) card.SetQueued(true);
            _creditOutros.Add((card, badge, button));
            if (_creditOutroShown)
            {
                badge.SetShown(false);
                button.IsHitTestVisible = false;
                card.Show(CreditLink(path) != null && CreditLinkAllowed(), _queuedCreditPath == path);
            }
        }
        else
        {
            instance.OutroCard = card;
        }
        return card;
    }

    internal void CreditPressed(string path, FloatingInstance? instance = null)
    {
        var link = CreditLink(path);
        if (!Scheduler.IsPlaying || link == null || !CreditLinkAllowed()) return;
        if (instance == null ? path != _source : instance.Closed || !_floaters.Contains(instance) || instance.Clip != path) return;
        if (!Floating && instance == null)
        {
            if (_creditLinkOpened) return;
            _queuedCreditPath = path;
            foreach (var badge in _creditBadges) SetCreditQueued(badge, true);
            foreach (var outro in _creditOutros) outro.Card.SetQueued(true);
            return;
        }
        PostCreditLink(link, instance);
    }

    /// <summary>WPF VideoService.Browser.cs:650-655: start laying the end card over the clip's last seconds.</summary>
    internal void UpdatePrimaryCreditOutro(long positionMs, long playedMs, long durationMs)
    {
        if (_creditOutroShown || _gracePaused || PrimaryPaused || !HasCredit(_source, CreditLookup)) return;
        var capMs = CoreSettings.Current.VideoMaxDurationSeconds * 1000L;
        if (!CreditOutroTimingRules.ShouldStart(positionMs, playedMs, durationMs, capMs, CreditOutroTimingRules.OutroMs)) return;
        ShowPrimaryCreditOutro();
    }

    private void ShowPrimaryCreditOutro()
    {
        if (_creditOutroShown) return;
        _creditOutroShown = true;
        _creditOutroShownTs = Time.GetTimestamp();
        _creditOutroPausedMs = 0;
        var clickable = CreditLink(_source) != null && CreditLinkAllowed();
        var queued = _queuedCreditPath == _source;
        foreach (var (card, badge, button) in _creditOutros)
        {
            badge.SetShown(false);   // WPF player.js:225: corner badge fades out when the end card appears
            button.IsHitTestVisible = false;
            card.Show(clickable, queued);
        }
    }

    /// <summary>
    /// WPF OnBrowserMediaEnded (VideoService.Browser.cs:714-730) + player.js:638-666: the primary clip's
    /// picture ended. Uncredited clips finish at once. Credited clips open any queued link now, stop further
    /// attention spawns and guards, and hold the end card for whatever remains of <see cref="CreditOutroTimingRules.OutroMs"/>.
    /// </summary>
    internal void OnPrimaryPictureEnded()
    {
        if (!Scheduler.IsPlaying || _closing) return;
        if (!HasCredit(_source, CreditLookup)) { OnNaturalVideoEnd(); return; }
        if (_creditOutroHolding) return;
        OpenQueuedCreditLink();
        _spawnTimes.Clear();
        long? shownElapsedMs = _creditOutroShownTs is { } ts
            ? Math.Max(0, (long)Time.GetElapsedTime(ts).TotalMilliseconds - _creditOutroPausedMs)
            : null;
        if (!_creditOutroShown) ShowPrimaryCreditOutro();
        var remainingMs = CreditOutroTimingRules.RemainingOutroMs(shownElapsedMs, CreditOutroTimingRules.OutroMs);
        if (remainingMs <= 0) { OnNaturalVideoEnd(); return; }
        _creditOutroHolding = true;
        var generation = EscapeGeneration;
        _creditOutroTimer?.Dispose();
        _creditOutroTimer = ArmCreditOutroTimer(() =>
        {
            if (generation != EscapeGeneration) return;
            _creditOutroTimer = null;
            if (Scheduler.IsPlaying && !_closing)
            {
                _creditOutroHolding = false;
                OnNaturalVideoEnd();
            }
        }, TimeSpan.FromMilliseconds(remainingMs));
    }

    /// <summary>WPF VideoService.FloatingInstances.cs:700-705: start the end card over a joined floating clip.</summary>
    private void ShowFloatingCreditOutro(FloatingInstance f)
    {
        if (f.Closed || f.OutroShown || f.OutroCard == null) return;
        f.OutroShown = true;
        f.OutroShownTs = Time.GetTimestamp();
        f.OutroPausedMs = 0;
        if (f.CreditBadge != null) f.CreditBadge.SetShown(false);
        if (f.CreditButton != null) f.CreditButton.IsHitTestVisible = false;
        f.OutroCard.Show(CreditLink(f.Clip) != null && CreditLinkAllowed(), queued: false);
    }

    /// <summary>WPF player.js:638-666 for a joined floating clip: hold any remaining end-card time before closing.</summary>
    internal void OnFloatingPictureEnded(FloatingInstance f)
    {
        if (f.Closed || f.OutroHolding) return;
        if (f.OutroCard == null)
        {
            CloseInstance(f, "clip ended", watchedToEnd: true, animate: true);
            return;
        }
        long? shownElapsedMs = f.OutroShownTs is { } ts
            ? Math.Max(0, (long)Time.GetElapsedTime(ts).TotalMilliseconds - f.OutroPausedMs)
            : null;
        if (!f.OutroShown) ShowFloatingCreditOutro(f);
        var remainingMs = CreditOutroTimingRules.RemainingOutroMs(shownElapsedMs, CreditOutroTimingRules.OutroMs);
        if (remainingMs <= 0)
        {
            CloseInstance(f, "clip ended", watchedToEnd: true, animate: true);
            return;
        }
        f.OutroHolding = true;
        f.OutroTimer?.Dispose();
        f.OutroTimer = ArmCreditOutroTimer(() =>
        {
            if (f.Closed) return;
            f.OutroTimer = null;
            if (!_closing && Scheduler.IsPlaying)
            {
                f.OutroHolding = false;
                CloseInstance(f, "clip ended", watchedToEnd: true, animate: true);
            }
        }, TimeSpan.FromMilliseconds(remainingMs));
    }

    private void DisableCreditLinksOnLock()
    {
        _queuedCreditPath = null;
        foreach (var badge in _creditBadges) SetCreditQueued(badge, false);
        foreach (var button in _creditButtons) { button.IsHitTestVisible = false; button.Cursor = null; }
        foreach (var outro in _creditOutros)
        {
            outro.Card.SetClickable(false);
            outro.Card.SetQueued(false);
        }
        foreach (var f in _floaters)
        {
            if (f.CreditBadge != null) SetCreditQueued(f.CreditBadge, false);
            if (f.CreditButton != null) { f.CreditButton.IsHitTestVisible = false; f.CreditButton.Cursor = null; }
            if (f.OutroCard != null)
            {
                f.OutroCard.SetClickable(false);
                f.OutroCard.SetQueued(false);
            }
        }
    }

    private static void SetCreditQueued(ScrolllerCreditBadge badge, bool queued)
    {
        if (badge.Child is StackPanel { Children.Count: > 1 } panel && panel.Children[1] is IconGlyph tick)
            tick.IsVisible = queued;
    }

    private void ResetCreditBadges()
    {
        _queuedCreditPath = null;
        foreach (var badge in _creditBadges) SetCreditQueued(badge, false);
        _creditBadges.Clear();
        _creditButtons.Clear();
        ResetCreditOutro();
    }

    private void ResetCreditOutro()
    {
        _creditOutroTimer?.Dispose();
        _creditOutroTimer = null;
        _creditOutroShown = _creditOutroHolding = _creditLinkOpened = false;
        _creditOutroShownTs = null;
        _creditOutroPausedMs = 0;
        foreach (var (card, _, _) in _creditOutros) card.HideImmediate();
        _creditOutros.Clear();
    }

    internal void OpenQueuedCreditLink()
    {
        var path = _queuedCreditPath;
        _queuedCreditPath = null;
        if (!Scheduler.IsPlaying || path == null || path != _source || !CreditLinkAllowed()) return;
        if (CreditLink(path) is { } link)
        {
            if (!Floating) _creditLinkOpened = true;
            PostCreditLink(link);
        }
    }

    private void PostCreditLink(string link, FloatingInstance? instance = null)
    {
        var panicBefore = PanicAftermath.PanicCount;
        var cancelBefore = Volatile.Read(ref _creditLinkCancelGeneration);
        var primaryFloating = instance == null && Floating;
        var generation = EscapeGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (PanicAftermath.PanicCount != panicBefore
                || Volatile.Read(ref _creditLinkCancelGeneration) != cancelBefore) return;
            if (instance != null && (instance.Closed || !_floaters.Contains(instance) || !Scheduler.IsPlaying)) return;
            if (primaryFloating && (generation != EscapeGeneration || !Scheduler.IsPlaying || _closing)) return;
            if (!CreditLinkAllowed()) return;
            CreditOpener(link);
        });
    }

    /// <summary>
    /// WPF Resources/web/player/index.html:33-40 + player.css:179-203: dimmed scrim (click-through) with
    /// centered "via / Scrolller / r/&lt;sub&gt; / scrolller.com/r/&lt;sub&gt;" card. Only the centered card accepts
    /// pointer input, and only when clickable (valid subreddit, outside locks, not OfflineMode).
    /// </summary>
    internal sealed class CreditOutroCard : Panel
    {
        internal const int FadeMs = 500;

        internal Border Scrim { get; }
        internal Border Card { get; }
        internal TextBlock ViaLine { get; }
        internal TextBlock MarkLine { get; }
        internal TextBlock SubLine { get; }
        internal TextBlock SiteLine { get; }
        internal IconGlyph Tick { get; }
        private readonly StackPanel _siteRow;

        public bool Shown { get; private set; }
        public bool Clickable { get; private set; }

        public CreditOutroCard(string? sub, Action onPress)
        {
            IsVisible = false;
            Opacity = 0;
            Background = null;

            Scrim = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(184, 0, 0, 0)),
                IsHitTestVisible = false,
            };

            ViaLine = Line("via", 0.7);
            MarkLine = Line("Scrolller", 1.0, FontWeight.ExtraBold);
            SubLine = Line(sub != null ? "r/" + sub : "", 1.0);
            SubLine.IsVisible = sub != null;
            SiteLine = Line(sub != null ? "scrolller.com/r/" + sub : "scrolller.com", 1.0);
            Tick = IconGlyph.Of(IconKind.Checkmark, IconVariant.Regular, null, 12);
            Tick.Foreground = Brushes.White;
            Tick.Margin = new Thickness(4, 0, 0, 0);
            Tick.VerticalAlignment = VerticalAlignment.Center;
            Tick.IsVisible = false;
            Tick.IsHitTestVisible = false;
            _siteRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Opacity = 0.65,
                IsHitTestVisible = false,
                Children = { SiteLine, Tick },
            };

            Card = new Border
            {
                Background = Brushes.Transparent,
                Focusable = false,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    IsHitTestVisible = false,
                    Children = { ViaLine, MarkLine, SubLine, _siteRow },
                },
            };
            Card.PointerPressed += (_, e) =>
            {
                if (!Shown || !Clickable) return;
                e.Handled = true;
                onPress();
            };

            Children.Add(Scrim);
            Children.Add(Card);
            ApplySize(0, 0);
            SizeChanged += (_, e) => ApplySize(e.NewSize.Width, e.NewSize.Height);
            AutomationProperties.SetName(this, sub != null ? $"{ScrolllerCreditRules.Mark} r/{sub}" : ScrolllerCreditRules.Mark);
        }

        internal void SetClickable(bool clickable)
        {
            Clickable = clickable;
            Card.IsHitTestVisible = Shown && clickable;
            Card.Cursor = clickable ? new Cursor(StandardCursorType.Hand) : null;
            SiteLine.TextDecorations = clickable ? TextDecorations.Underline : null;
        }

        internal void SetQueued(bool queued) => Tick.IsVisible = queued;

        internal void Show(bool clickable, bool queued)
        {
            Shown = true;
            SetClickable(clickable);
            SetQueued(queued);
            Transitions = new Transitions
            {
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(GentleVisuals.FadeMs(FadeMs)) },
            };
            IsVisible = true;
            Opacity = 1;
        }

        internal void HideImmediate()
        {
            Shown = false;
            Transitions = null;
            Opacity = 0;
            IsVisible = false;
            SetClickable(false);
            SetQueued(false);
        }

        private void ApplySize(double width, double height)
        {
            var size = width > 0 && height > 0 ? Math.Clamp(Math.Min(width, height) * 0.024, 12, 26) : 18;
            Card.Padding = new Thickness(size * 1.6, size);
            ViaLine.FontSize = SubLine.FontSize = size;
            MarkLine.FontSize = size * 2.6;
            SiteLine.FontSize = size * 0.85;
            SubLine.Margin = new Thickness(0, size * 0.3, 0, 0);
            _siteRow.Margin = new Thickness(0, size * 0.6, 0, 0);
        }

        private static TextBlock Line(string text, double opacity, FontWeight weight = FontWeight.Normal) => new()
        {
            Text = text,
            Opacity = opacity,
            FontWeight = weight,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false,
        };
    }
}
