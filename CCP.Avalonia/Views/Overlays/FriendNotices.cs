using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Safety;
using MotionLevel = ConditioningControlPanel.Models.MotionLevel;
namespace ConditioningControlPanel.Avalonia.Views.Overlays;
internal sealed class NoticeLook
{
    public string Line = "";
    public string? Word, ActionLabel, AvatarUrl;
    public bool Pink;
    public Action<object?>? Act, Open, Left, Missed;
    /// <summary>WPF FriendNotices.cs:29,278: drawn in place of the avatar when set.</summary>
    public Func<Control>? Icon;
}
// WPF Windows/Friends/FriendNotices.cs:64-188,202-393: passive stack, timers, placement and cards.
// Core owns coalescing, caps and timers.
internal sealed class FriendNotices : Window
{
    internal static FriendNotices? Current { get; private set; }
    private static bool _closing;
    internal readonly FriendNoticeStack Stack = new();
    private readonly Dictionary<FriendNotice, NoticeLook> _looks = new();
    private readonly Dictionary<FriendNotice, (ScaleTransform Bar, TextBlock Ago)> _drawn = new();
    private readonly Dictionary<FriendNotice, Border> _cards = new();
    private readonly StackPanel _column = new();
    // A dismissed card fades on the beat before it leaves the column (WPF FriendNotices.cs:174).
    private readonly Dictionary<Border, (double Start, double Ms, long At)> _fades = new();
    private readonly BeatLoop _beat;
    private Window? _anchor;
    private double _lastT;
    private Border? _enterCard;
    private TranslateTransform? _enterShift;
    private MotionLevel _enterLevel;
    private bool _enterFolded;
    private double _enterMs;
    private long _enterStarted;
    /// <summary>WPF FriendNotices.cs:174: 140 ms; Gentle visuals only lengthen it.</summary>
    internal static double DismissFadeMs => GentleVisuals.FadeMs(140);
    private static readonly IBrush LilacBar = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0xCC, 0xB9, 0x9C, 0xFF));
    private static readonly IBrush PinkBar = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0x5F, 0xB4));
    internal static readonly BoxShadows CardShadow = BoxShadows.Parse("0 5 18 0 #80000000");
    /// <summary>WPF FriendNotices.cs:348: the time bar is lilac, pink only for a pink poke, both at 0xCC.</summary>
    internal static IBrush BarBrush(NoticeKind kind, bool pink) => kind == NoticeKind.Poke && pink ? PinkBar : LilacBar;
    /// <summary>--render-all (RenderProof): the corner stack with one poke on it, as FriendsLanding.ShowPoke words it
    /// ("poked you:" and the "hi" preset's word, the Poke back pill), sent forty seconds ago with a third of its six-second
    /// bar run down, settled (no entrance). The live stack is the private constructor, which Present uses.</summary>
    internal FriendNotices() : this(live: true)
    {
        var at = DateTimeOffset.UtcNow.AddSeconds(-40);
        var poke = new FriendNotice(NoticeKind.Poke, "sample", "Mira", at, 6000);
        var (up, _) = Stack.Add(poke);
        Stack.Tick(2000);
        _looks[up] = new NoticeLook
        {
            Line = Loc.Get("friends_notice_poked"),
            Word = Loc.Get("friends_poke_hi"),
            ActionLabel = Loc.Get("friends_notice_poke_back"),
            Act = _ => { },
        };
        Rebuild();
    }
    // The live stack: empty until Present hands it a notice. The flag only tells it from the render constructor.
    private FriendNotices(bool live) {
        _ = live;
        WindowDecorations = WindowDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        Topmost = true;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Content = _column;
        PointerEntered += (_, _) => Stack.Paused = true;
        PointerExited += (_, _) => Stack.Paused = false;
        SizeChanged += (_, _) => Place();
        ScalingChanged += (_, _) => Dispatcher.UIThread.Post(Place, DispatcherPriority.Normal);
        Opened += (_, _) => {
            if (TryGetPlatformHandle() is { } handle)
                Win32Overlay.SetOverrideRedirect(this, handle.Handle, passive: true);
        };
        // Lifetimes count real elapsed time on the window's shared beat (P40, AmbientBeatLoopsTests).
        _beat = new BeatLoop(this, t =>
        {
            if (_enterCard != null)
            {
                _enterMs = Math.Max(0, BeatLoop.Time.GetElapsedTime(_enterStarted).TotalMilliseconds);
                StepEnter(0);
            }
            StepFades(null);
            Tick((t - _lastT) * 1000);
            _lastT = t;
        });
        Closed += (_, _) => { _beat.Stop(); if (ReferenceEquals(Current, this)) Current = null; };
    }
    internal static void Present(Window? anchor, FriendNotice notice, NoticeLook look) {
        if (_closing) return;
        try {
            var w = Current ??= new FriendNotices(live: true);
            w._anchor = anchor ?? w._anchor;
            var (up, folded) = w.Stack.Add(notice);
            foreach (var evicted in w.Stack.TakeEvicted()) w.Leave(evicted, false, true);
            w._looks[up] = look;
            w.Rebuild(up, folded);
            if (!w.IsVisible) { w.Show(); w._beat.Start(); }
            w.Place();
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Friend notice presentation failed"); }
    }
    internal static void CloseAll(bool fold = false) {
        if (_closing) return;
        var w = Current;
        Current = null;
        if (w == null) return;
        _closing = true;
        try {
            if (fold) foreach (var n in new List<FriendNotice>(w.Stack.All)) w.Leave(n, false, true);
            w.Stack.Clear();
            w.Close();
        }
        finally { _closing = false; }
    }
    internal void Advance(double ms) { StepEnter(ms); StepFades(ms); Tick(ms); }
    private void Tick(double ms) {
        var gone = Stack.Tick(ms);
        foreach (var n in Stack.Visible)
            if (_drawn.TryGetValue(n, out var d)) { d.Bar.ScaleX = n.Fraction; d.Ago.Text = Ago(n); }
        foreach (var n in gone) Leave(n, false, true);
        if (gone.Count > 0) AfterRemoval();
    }
    private void Leave(FriendNotice n, bool acted, bool missed) {
        if (!_looks.Remove(n, out var look) || acted) return;
        try { look.Left?.Invoke(n.Payload); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Friend notice left"); }
        if (missed) try { look.Missed?.Invoke(n.Payload); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Friend notice missed"); }
    }
    internal void Dismiss(FriendNotice n, bool acted, bool open = false) {
        if (!_looks.TryGetValue(n, out var look) || !Stack.Remove(n)) return;
        Leave(n, acted, false);
        var card = _cards.GetValueOrDefault(n);
        if (card != null && AmbientFxCanvas.Env.Level != MotionLevel.Off)
        {
            if (ReferenceEquals(_enterCard, card)) { _enterCard = null; _enterShift = null; }
            card.IsHitTestVisible = false;
            _fades[card] = (card.Opacity, 0, BeatLoop.Time.GetTimestamp());
        }
        else AfterRemoval();
        try { if (acted) look.Act?.Invoke(n.Payload); else if (open) look.Open?.Invoke(n.Payload); }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Friend notice action"); }
    }
    private void StepFades(double? elapsed) {
        var completed = false;
        var length = DismissFadeMs;
        foreach (var (card, fade) in new List<KeyValuePair<Border, (double Start, double Ms, long At)>>(_fades))
        {
            var ms = elapsed.HasValue ? fade.Ms + Math.Max(0, elapsed.Value) : BeatLoop.Time.GetElapsedTime(fade.At).TotalMilliseconds;
            card.Opacity = fade.Start * Math.Max(0, 1 - ms / length);
            if (ms >= length) { _fades.Remove(card); _column.Children.Remove(card); completed = true; }
            else _fades[card] = (fade.Start, ms, fade.At);
        }
        if (completed && IsVisible) AfterRemoval();
    }
    private void AfterRemoval() { if (Stack.All.Count == 0 && _fades.Count == 0) Close(); else Rebuild(); }
    private void Place() {
        // WPF Windows/Friends/FriendNotices.cs:204-225: closed anchors fall back; placement never escapes.
        try {
            if (!IsVisible) return;
            var screen = (_anchor is { PlatformImpl: not null } anchor ? Screens.ScreenFromWindow(anchor) : null) ?? Screens.Primary;
            if (screen == null) return;
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            var (x, y) = FriendNoticeRules.Place(area.X / scale, area.Y / scale,
                area.Width / scale, area.Height / scale, Bounds.Width, Bounds.Height);
            Position = new PixelPoint((int)Math.Round(x * scale), (int)Math.Round(y * scale));
        }
        catch (Exception ex) { Serilog.Log.Debug(ex, "Friend notice place"); }
    }
    private static string Ago(FriendNotice n) { var (key, arg) = FriendNoticeRules.Ago(n.At, DateTimeOffset.UtcNow); return string.Format(Loc.Get(key), arg); }
    private void Rebuild(FriendNotice? fresh = null, bool folded = false) {
        _enterCard = null;
        _enterShift = null;
        _column.Children.Clear();
        _drawn.Clear();
        _cards.Clear();
        foreach (var n in Stack.Visible) {
            var look = _looks[n];
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            // WPF FriendNotices.cs:278 and LandingChrome.cs:35-77: proxy picture over initials.
            var avatar = look.Icon?.Invoke() ?? KnockCard.BuildAvatar(n.Name, look.AvatarUrl, 34);
            avatar.VerticalAlignment = VerticalAlignment.Top;
            grid.Children.Add(avatar);
            var words = new StackPanel { Margin = new Thickness(10, 0, 4, 0) };
            // WPF FriendNotices.cs:283-325: time beside the name; only the word and count are accented.
            var ago = new TextBlock { Text = Ago(n), FontSize = 10.5, Foreground = FriendsDrawer.Muted,
                Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var headRow = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(ago, Dock.Right);
            headRow.Children.Add(ago);
            headRow.Children.Add(new TextBlock { Text = n.Name, FontFamily = FriendsDrawer.Display,
                FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = FriendsDrawer.Text,
                TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(headRow);
            var line = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 0), Foreground = FriendsDrawer.Muted };
            line.Inlines!.Add(new Run(look.Line));
            if (!string.IsNullOrEmpty(look.Word))
                line.Inlines.Add(new Run(" " + look.Word) { FontWeight = FontWeight.SemiBold,
                    Foreground = look.Pink ? FriendsDrawer.Pink : FriendsDrawer.Mint });
            if (n.Count > 1)
                line.Inlines.Add(new Run(FriendNoticeRules.CountSuffix(n.Count)) {
                    FontWeight = FontWeight.SemiBold, Foreground = FriendsDrawer.Gold });
            words.Children.Add(line);
            if (look.ActionLabel != null && look.Act != null)
            {
                // WPF FriendNotices.cs:327-330, 414-438: a plain mint pill, 102A22 SemiBold Display 12, padding 12,4,
                // radius 8, left, with no hover change and no lift (its template has neither).
                var act = NoticePill(new TextBlock { Text = look.ActionLabel, FontFamily = FriendsDrawer.Display, FontSize = 12, FontWeight = FontWeight.SemiBold },
                    FriendsDrawer.Mint, ActionInk, "friend-notice-action");
                act.HorizontalAlignment = HorizontalAlignment.Left;
                act.Margin = new Thickness(0, 7, 0, 0);
                act.Click += (_, e) => { e.Handled = true; Dismiss(n, true); };
                words.Children.Add(act);
            }
            Grid.SetColumn(words, 1);
            grid.Children.Add(words);
            // WPF FriendNotices.cs:343-351: the 9 pt chrome cross, Muted, padding 5, on the same plain pill.
            var close = NoticePill(new IconGlyph { Kind = IconKind.Dismiss, Size = 9, Foreground = FriendsDrawer.Muted }, Brushes.Transparent, FriendsDrawer.Muted, "friend-notice-close");
            close.Padding = new Thickness(5);
            close.VerticalAlignment = VerticalAlignment.Top;
            ToolTip.SetTip(close, Loc.Get("friends_notice_close"));
            AutomationProperties.SetName(close, Loc.Get("friends_notice_close"));
            close.Click += (_, e) => { e.Handled = true; Dismiss(n, false); };
            Grid.SetColumn(close, 2);
            grid.Children.Add(close);
            var bar = new ScaleTransform(n.Fraction, 1);
            var body = new StackPanel();
            body.Children.Add(grid);
            // WPF :344-352: a 2 px rounded bar, lilac (pink for a pink poke) at 0xCC.
            body.Children.Add(new Border { Height = 2, Margin = new Thickness(0, 9, 0, 0), CornerRadius = new CornerRadius(1),
                Background = BarBrush(n.Kind, look.Pink), RenderTransform = bar,
                RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative) });
            var card = new Border { Width = 300, Padding = new Thickness(11, 10, 9, 8),
                Margin = new Thickness(16, 0, 0, 8), Background = new SolidColorBrush(Color.Parse("#F2221641")),
                BorderBrush = FriendsDrawer.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Child = body, RenderTransform = new TranslateTransform(), Cursor = FriendsDrawer.Hand(),
                BoxShadow = CardShadow };   // WPF :366-379: hand cursor, DropShadow blur 18, depth 5, 0.5
            // WPF card.MouseLeftButtonUp (FriendNotices.cs:386): left button only.
            card.PointerReleased += (_, e) =>
            {
                if (!e.Handled && e.InitialPressMouseButton == MouseButton.Left) Dismiss(n, false, true);
            };
            _column.Children.Add(card);
            if (ReferenceEquals(n, fresh)) Enter(card, folded);
            _drawn[n] = (bar, ago);
            _cards[n] = card;
        }
        foreach (var card in _fades.Keys) _column.Children.Add(card);
        if (Stack.Hidden > 0) _column.Children.Add(new TextBlock {
            Text = string.Format(Loc.Get("friends_notice_more"), Stack.Hidden), Foreground = FriendsDrawer.Muted,
            FontFamily = FriendsDrawer.Display, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0),   // WPF :250-256
            HorizontalAlignment = HorizontalAlignment.Right });
    }
    // WPF FriendNotices.cs:101-108,395-411: a new card fades and slides in; a repeat only nudges.
    // Off: no motion. Reduced: fade only, no repeat nudge. Gentle visuals keep the 300 ms rise floor.
    private void Enter(Border card, bool folded) {
        var level = AmbientFxCanvas.Env.Level;
        if (level == MotionLevel.Off || (folded && level != MotionLevel.Full)) return;
        _enterCard = card;
        _enterShift = (TranslateTransform)card.RenderTransform!;
        _enterLevel = level;
        _enterFolded = folded;
        _enterMs = 0;
        _enterStarted = BeatLoop.Time.GetTimestamp();
        StepEnter(0);
    }
    private void StepEnter(double elapsedMs) {
        if (_enterCard == null || _enterShift == null) return;
        _enterMs += Math.Max(0, elapsedMs);
        var full = _enterLevel == MotionLevel.Full;
        var slideMs = _enterFolded ? 220.0 : 260.0;
        var riseMs = (double)GentleVisuals.RiseMs(full ? 200 : 140);
        if (full)
        {
            var start = _enterFolded ? -6.0 : 28.0;
            var ease = FloatingWord.BackOut(Math.Min(1, _enterMs / slideMs), _enterFolded ? 0.6 : 0.4);
            _enterShift.X = start * (1 - ease);
        }
        if (!_enterFolded) _enterCard.Opacity = Math.Min(1, _enterMs / riseMs);
        if (_enterMs >= Math.Max(full ? slideMs : 0, _enterFolded ? 0 : riseMs)) { _enterCard = null; _enterShift = null; }
    }

    private static readonly IBrush ActionInk = new global::Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(0x10, 0x2A, 0x22));

    /// <summary>WPF FriendNotices.Pill (:414-438): a radius 8 face, its background the same at rest, hover and press,
    /// centred content, a hand, never focusable; no lift.</summary>
    private static Button NoticePill(Control content, IBrush bg, IBrush fg, string tag)
    {
        var b = new Button
        {
            Content = content, Background = bg, Foreground = fg, BorderThickness = new Thickness(0), BorderBrush = Brushes.Transparent,
            CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 4, 12, 4), Tag = tag, Focusable = false,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        foreach (var state in new[] { "PointerOver", "Pressed" })
            (b.Resources["ButtonBackground" + state], b.Resources["ButtonForeground" + state], b.Resources["ButtonBorderBrush" + state]) = (bg, fg, Brushes.Transparent);
        return b;
    }
}
