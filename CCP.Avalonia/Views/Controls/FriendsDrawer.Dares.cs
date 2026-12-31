// PORTED from WPF Controls/Friends/FriendsDrawer.Dares.cs: the Dares strip under the feed. Folded it shows
// the one row on top (the most pressing open bet, else the newest settled one); open it lists every bet,
// newest first. A settled row with nothing left to press wears an x that dismisses it. Answer and Pay open
// the offer and debt cards (panic closes both via PanicSurfaces "dares-cards"); Tick, I did it, Cancel act
// in place. The menu's Dare door opens the slip (WPF :40-64); panic closes it with the cards.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using ConditioningControlPanel.Avalonia.Views.Dialogs.Dares;
using ConditioningControlPanel.Controls.Dares;
using ConditioningControlPanel.Controls.Friends;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Dares;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Safety;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

public sealed partial class FriendsDrawer
{
    /// <summary>The Dares service this drawer draws (WPF :27). Swappable for the suite.</summary>
    internal static Func<IDaresService?> DaresSource { get; set; } = () => App.Dares;

    // WPF :29: one persistent panel refilled on Changed, so a ticking count never rebuilds the list under the pointer.
    private readonly StackPanel _daresBox = new() { Tag = "dares-strip", IsVisible = false };
    private IDaresService? _daresLive;

    private static DaresSnapshot DaresSnap() { try { return DaresSource()?.Snapshot ?? DaresSnapshot.Dark; } catch { return DaresSnapshot.Dark; } }
    private static IDaresService? DaresSvc() { try { return DaresSource(); } catch { return null; } }

    /// <summary>WPF :40-54: "Dare" leads the menu in the house pink; shut, with the date, while a renounce ban runs.</summary>
    private static void DressDareItem(MenuItem mi)
    {
        (mi.Foreground, mi.FontWeight) = (Pink, FontWeight.SemiBold);
        mi.Icon = new IconGlyph { Kind = IconKind.Mail, Size = 18, Foreground = Pink };
        var snap = DaresSnap();
        if (!DareCardRules.CanDare(snap, ServerClock.UtcNow) && snap.Me.BannedUntil is DateTimeOffset until)
        {
            mi.IsEnabled = false;
            ToolTip.SetShowOnDisabled(mi, true);
            ToolTip.SetTip(mi, Loc.GetF("dares_banned_until", until.ToLocalTime().ToString("ddd d MMM HH:mm")));
        }
        else ToolTip.SetTip(mi, Loc.Get("dares_menu_tip"));
    }

    /// <summary>WPF :56-64: opens the slip with this friend filled in. Internal for the suite.</summary>
    internal void OpenDareSlip(Friend f)
    {
        FriendsSfx.Click();
        var friends = _svc?.Snapshot?.Friends ?? Array.Empty<Friend>();
        DareSlipWindow.Present(OwnerWindow(), new DareFriend(f.Id, f.Name, f.AvatarUrl), friends.Select(x => new DareFriend(x.Id, x.Name, x.AvatarUrl)).ToList(),
            friends.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First().Tier));
        CloseRequested?.Invoke();
    }

    private void AddDares()
    {
        var svc = DaresSvc();
        if (!ReferenceEquals(svc, _daresLive))
        {
            UnhookDares();
            _daresLive = svc;
            if (_daresLive != null) _daresLive.Changed += OnDaresChanged;
        }
        (_daresBox.Parent as Panel)?.Children.Remove(_daresBox);
        _list.Children.Add(_daresBox);
        FillDares();
    }

    private void UnhookDares()
    {
        if (_daresLive != null) _daresLive.Changed -= OnDaresChanged;
        _daresLive = null;
    }

    private void OnDaresChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnDaresChanged); return; }
        if (_daresLive == null || TopLevel.GetTopLevel(this) is not { PlatformImpl: not null }) return;
        try { if (IsVisible || AsPage) FillDares(); }
        catch (Exception ex) { Serilog.Log.Debug("[Dares] strip repaint failed: {E}", ex.Message); }
    }

    /// <summary>Bet ids in the strip, top to bottom. The suite reads it.</summary>
    internal IReadOnlyList<string> DareRowIds => _daresBox.Children.OfType<Control>()
        .Select(e => e.Tag as string).Where(t => t != null && t.StartsWith("dares-row:", StringComparison.Ordinal))
        .Select(t => t!.Substring("dares-row:".Length)).ToList();

    internal Control DaresStrip => _daresBox;

    /// <summary>The strip folded (one row) or open (every bet, newest first). Internal for the suite (WPF :93).</summary>
    internal bool DaresListOpen => FriendsFold.State.DaresOpen;

    /// <summary>Opens or folds the strip (the header, and "N more" under the folded row, WPF :96-102).</summary>
    internal void ToggleDares()
    {
        FriendsFold.Update(s => s.DaresOpen = !s.DaresOpen);
        FillDares();
        if (DaresListOpen)
            RiseIn(_daresBox.Children.OfType<Control>().Where(e => e.Tag is string t && t.StartsWith("dares-row:", StringComparison.Ordinal)));
    }

    /// <summary>A settled bet leaves the strip for good on this PC. Internal for the suite (WPF :105-114).</summary>
    internal void DismissDare(string betId, Control? row = null)
    {
        void Go()
        {
            FriendsFold.Update(s => { if (!s.DaresDismissed.Contains(betId)) s.DaresDismissed.Add(betId); });
            FillDares();
        }
        if (row == null) Go();
        else FadeAway(new[] { row }, Go);
    }

    private void FillDares()
    {
        _daresBox.Children.Clear();
        var snap = DaresSnap();
        var fold = FriendsFold.State;
        var dismissed = new HashSet<string>(fold.DaresDismissed, StringComparer.Ordinal);
        var all = FriendsFold.DaresChrono(snap, dismissed);
        bool banned = snap.Me.BannedUntil is DateTimeOffset until && until > ServerClock.UtcNow;
        if (!snap.Available || (all.Count == 0 && !banned)) { _daresBox.IsVisible = false; return; }
        _daresBox.IsVisible = true;

        bool listOpen = fold.DaresOpen;
        IReadOnlyList<DareBet> bets = listOpen
            ? all
            : FriendsFold.DareFolded(snap, dismissed) is { } top ? new[] { top } : Array.Empty<DareBet>();
        int open = all.Count(b => !FriendsFold.CanDismiss(b));
        var count = Label(open.ToString(), 10, Dim, Mono);
        _daresBox.Children.Add(FoldHead("dares", Loc.Get("dares_section"), "friends-section", listOpen, ToggleDares, right: count));
        if (banned)
        {
            var b = Wrap(Label(Loc.GetF("dares_banned_until", snap.Me.BannedUntil!.Value.ToLocalTime().ToString("ddd d MMM HH:mm")), 11.5, Gold, Display));   // WPF :136-137
            (b.Margin, b.Tag) = (new Thickness(8, 0, 8, 4), "dares-banned");
            _daresBox.Children.Add(b);
        }
        bool preview = DaresSvc()?.IsPreview == true;
        foreach (var bet in bets) _daresBox.Children.Add(DareRow(bet, preview));

        var rest = all.Count - bets.Count;
        if (!listOpen && rest > 0)
        {
            var more = FeedLink(Loc.GetF("friends_feed_more", rest), "dares-more");
            more.Margin = new Thickness(8, 0, 0, 2);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.Click += (_, _) => { FriendsSfx.Click(); ToggleDares(); };
            _daresBox.Children.Add(more);
        }
    }

    private Control DareRow(DareBet bet, bool preview)
    {
        var state = DareCardRules.RowState(bet);
        var row = new Border
        {
            CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 1),
            Background = state is DareRowState.Offer or DareRowState.IOwe ? new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0x5F, 0xB4)) : Brushes.Transparent,
            Tag = "dares-row:" + bet.Id,
        };
        ToolTip.SetTip(row, string.Join("\n", DareSlipRules.Sentence(bet, Loc.Get).Select(l => l.Plain)));
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("30,*,Auto") };
        // WPF FriendsDrawer.Dares.cs:175 FriendsLook.Avatar: a proxy path or a full https picture, through this
        // drawer's own avatar door (PaintPhotoAsync: the proxy base or https only, the KnockCard fetch seam, the cache).
        var av = Avatar(bet.Friend.Name, 28, null, null, bet.Friend.AvatarUrl);
        av.VerticalAlignment = VerticalAlignment.Top;
        g.Children.Add(av);

        var mid = new StackPanel { Margin = new Thickness(8, 0, 6, 0) };
        var top = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, FontFamily = Display };
        top.Inlines!.Add(new global::Avalonia.Controls.Documents.Run(bet.Friend.Name) { Foreground = Text, FontWeight = FontWeight.Medium });
        top.Inlines.Add(new global::Avalonia.Controls.Documents.Run(" · " + Loc.Get(DareCardRules.RowStateKey(state))) { Foreground = StateBrush(state) });
        if (bet.Debt?.EndedEarly == true)
            top.Inlines.Add(new global::Avalonia.Controls.Documents.Run(" · " + Loc.Get("dares_ended_early")) { Foreground = Gold });
        mid.Children.Add(top);

        // What it is about, short: a small handwritten fill, the kind's icon and colour (WPF :148).
        int.TryParse(bet.What.Kind == DareKind.Dare ? bet.What.Target : null, out var wn);
        var what = DareLook.Fill(new DareSeg(DareSegKind.Chip, DareSlipRules.WhatText(bet.Type, bet.What, wn, Loc.Get), DareStep.What,
            DareSlipRules.ToneOf(bet.What.Kind), DareSlipRules.TipOf(bet.What.Kind)), small: true);
        what.Margin = new Thickness(0, 4, 0, 0);
        mid.Children.Add(what);

        if (state == DareRowState.Running) mid.Children.Add(Progress(bet));
        else if (DareCardRules.CameraSettled(bet) is { } final)   // WPF :157
            mid.Children.Add(CameraLine(Loc.GetF(final.Key, final.Args), final.Below, null));
        if (state is DareRowState.IOwe or DareRowState.TheyOwe)
        {
            var stake = state == DareRowState.IOwe ? bet.MyStake : bet.TheirStake;
            mid.Children.Add(OweRow(Loc.Get(state == DareRowState.IOwe ? "dares_i_owe" : "dares_they_owe"),
                new DareSeg(DareSegKind.Chip, DareSlipRules.StakeText(stake, stake.DareNumber, Loc.Get), DareStep.Mine,
                    DareSlipRules.ToneOf(stake.Kind), DareSlipRules.TipOf(stake.Kind))));
        }
        Grid.SetColumn(mid, 1);
        g.Children.Add(mid);

        var buttons = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        void Add(string key, IBrush bg, IBrush fg, Action act, string tag, string? tip = null)
        {
            var b = Pill(Loc.Get(key), bg, fg, tag, bg);
            (b.Padding, b.Margin) = (new Thickness(9, 3, 9, 3), new Thickness(0, 0, 0, 3));
            if (b.Content is TextBlock t) t.FontSize = 11.5;
            if (tip != null) ToolTip.SetTip(b, Loc.Get(tip));
            b.Click += (_, _) => { PlayLinkFx(b, false, Pink); act(); };
            buttons.Children.Add(b);
        }
        if (state == DareRowState.Offer)
            Add("dares_answer", Mint, MintInk, () => DareOfferCard.Present(OwnerWindow(), bet.Id), "dares-answer");
        // Pay opens the debt card: a Lockdown stake starts only after its consent there (WPF DareDebtCard.cs:173-213).
        if (state == DareRowState.IOwe && bet.Debt?.State == DareDebtState.Owed)
            Add(DareCardRules.PayKey(bet.MyStake.Kind), Mint, MintInk, () => DareDebtCard.Present(OwnerWindow(), bet), "dares-pay");
        if (DareCardRules.ShowsTick(bet))
            Add("dares_tick", Mint, MintInk, () => _ = DareActAsync(bet.Id, DareOp.Tick), "dares-tick", "dares_tick_tip");
        if (DareCardRules.ShowsDidIt(bet))
            Add("dares_pay_dare", Mint, MintInk, () => _ = DareActAsync(bet.Id, DareOp.DidIt), "dares-did-it");
        if (DareCardRules.ShowsCancel(bet))
            Add("dares_cancel", Raised, Text, () => _ = DareActAsync(bet.Id, DareOp.Cancel), "dares-cancel");
        if (DareCardRules.ShowsSettleNow(bet, preview))
            Add("dares_settle_now", Gold, new SolidColorBrush(Color.FromRgb(0x2A, 0x1C, 0x04)), () => _ = SettleNowAsync(bet.Id), "dares-settle-now", "dares_settle_now_tip");
        if (buttons.Children.Count == 0 && FriendsFold.CanDismiss(bet))
        {
            var x = XButton("dares-dismiss", Loc.Get("dares_dismiss"));
            x.Click += (_, _) => { FriendsSfx.Click(); DismissDare(bet.Id, row); };
            buttons.Children.Add(x);
            buttons.VerticalAlignment = VerticalAlignment.Top;
        }
        Grid.SetColumn(buttons, 2);
        g.Children.Add(buttons);
        row.Child = g;
        AttachHover(row, false);   // WPF :243 AttachSheen
        return row;
    }

    /// <summary>WPF :201: "I owe [fill]", the template's words around a small handwritten fill of the stake.</summary>
    private static Control OweRow(string template, DareSeg stake)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0), Tag = "dares-owe" };
        int at = template.IndexOf("{0}", StringComparison.Ordinal);
        string before = at < 0 ? template : template[..at], after = at < 0 ? "" : template[(at + 3)..];
        if (before.Trim().Length > 0) { var b = Label(before.Trim(), 11.5, Text, Display); b.Margin = new Thickness(0, 0, 5, 0); row.Children.Add(b); }
        row.Children.Add(DareLook.Fill(stake, small: true));
        if (after.Trim().Length > 0) { var a = Label(after.Trim(), 11.5, Text, Display); a.Margin = new Thickness(5, 0, 0, 0); row.Children.Add(a); }
        return row;
    }

    private static IBrush StateBrush(DareRowState s) => s switch
    {
        DareRowState.Offer or DareRowState.IOwe => Pink,
        DareRowState.Running or DareRowState.Won or DareRowState.Paid or DareRowState.TheyOwe => Mint,
        DareRowState.Lost or DareRowState.Renounced => Red,
        _ => Dim,
    };

    /// <summary>WPF :205: a running bet's bar(s) and time left. A "can't" has one bar, a duel both against the leader.</summary>
    private static Control Progress(DareBet bet)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 0), Tag = "dares-progress" };
        var c = DareLook.ToneColor(DareSlipRules.ToneOf(bet.What.Kind));
        if (bet.Type == DareType.Duel)
        {
            var (me, them) = DareCardRules.DuelBars(bet.MyCount, bet.TheirCount);
            sp.Children.Add(BarRow(Loc.Get("dares_mark_me"), me, bet.MyCount.ToString(), c));
            sp.Children.Add(BarRow(FriendsDrawerRules.Initials(bet.Friend.Name), them, bet.TheirCount.ToString(), ((ISolidColorBrush)Lilac).Color));
        }
        else if (DareCardRules.CountsUp(bet.What.Kind))
            sp.Children.Add(BarRow(null, DareCardRules.CantFraction(bet), DareCardRules.CantCount(bet) + " / " + bet.What.Target, c));
        else
            sp.Children.Add(Label(Loc.Get(bet.What.Kind == DareKind.Dare ? "dares_run_dare" : "dares_run_session"), 11, Dim));
        var (key, args) = DareCardRules.Left(bet.EndsAt - ServerClock.UtcNow);
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        left.Children.Add(new IconGlyph { Kind = IconKind.Clock, Size = 15, Foreground = Muted, Margin = new Thickness(0, 0, 4, 0) });
        left.Children.Add(Label(Loc.GetF(key, args), 10.5, Dim, Mono));
        if (bet.Camera)
        {
            var eye = DareLook.Icon(IconKind.Eye, 16, Mint);
            eye.Margin = new Thickness(8, 0, 0, 0);
            ToolTip.SetTip(eye, Loc.Get("dares_help_camera"));
            global::Avalonia.Automation.AutomationProperties.SetName(eye, Loc.Get("dares_help_camera"));
            left.Children.Add(eye);
        }
        sp.Children.Add(left);
        // WPF :267: my own camera share under the bar, amber with one hint below the pass bar.
        if (DareCardRules.CameraRunning(bet) is { } cam)
            sp.Children.Add(CameraLine(Loc.GetF(cam.Key, cam.Args), cam.Below, cam.Below ? Loc.Get(DareCardRules.CameraHintKey) : null));
        return sp;
    }

    /// <summary>WPF :273: "camera 41% (needs 60%)" in the strip's mono, and the hint under it when there is one.</summary>
    private static Control CameraLine(string text, bool below, string? hint)
    {
        var brush = below ? Gold : Mint;
        var box = new StackPanel { Margin = new Thickness(0, 3, 0, 0), Tag = below ? "dares-camera-seen:below" : "dares-camera-seen:ok" };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var eye = DareLook.Icon(DareLook.ToneIcon(below ? DareTone.CameraOff : DareTone.CameraOn), 15, brush);
        eye.Margin = new Thickness(0, 0, 4, 0);
        row.Children.Add(eye);
        row.Children.Add(Label(text, 10.5, brush, Mono));
        box.Children.Add(row);
        if (hint != null)
        {
            var h = Wrap(Label(hint, 11, Text, Display));
            h.Margin = new Thickness(19, 1, 0, 0);
            box.Children.Add(h);
        }
        return box;
    }

    internal static Control BarRow(string? label, double fraction, string count, Color c)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 1) };
        if (label != null) g.Children.Add(new TextBlock { Text = label, FontSize = 10, Foreground = Muted, FontFamily = Mono, Width = 24 });
        // WPF DareLook.Bar: a rounded track with the kind's colour filled to the fraction.
        // WPF DareLook.cs:1033 sizes from the number (clamped), so no culture-formatted "0,5*" string here.
        var f = Math.Clamp(fraction, 0, 1);
        var bar = new Grid { ColumnDefinitions = { new ColumnDefinition(f, GridUnitType.Star), new ColumnDefinition(1 - f, GridUnitType.Star) }, Height = 6, VerticalAlignment = VerticalAlignment.Center, Tag = "dares-bar" };
        // WPF DareLook.Bar (:1025): the track is the kind's own colour at 0x2A.
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.FromArgb(0x2A, c.R, c.G, c.B)), [Grid.ColumnSpanProperty] = 2 });
        bar.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(c) });
        Grid.SetColumn(bar, 1);
        g.Children.Add(bar);
        var n = Label(count, 10.5, Text, Mono);
        n.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(n, 2);
        g.Children.Add(n);
        return g;
    }

    /// <summary>WPF :262: one press on a strip row (Tick, I did it, Cancel), worded when it did not go. Internal for the suite.</summary>
    internal async Task<DareActResult> DareActAsync(string betId, DareOp op)
    {
        if (DaresSvc() is not { } svc) return DareActResult.Off;
        var panicBefore = PanicAftermath.PanicCount;
        DareActResult r;
        Platform.DareHead.UserPressed();
        try { r = await svc.ActAsync(betId, op); }
        catch { r = DareActResult.TryLater; }
        if (PanicAftermath.PanicCount != panicBefore) return r;
        if (r == DareActResult.Done) Platform.FriendsSfx.Accepted();
        else
        {
            Platform.FriendsSfx.Denied();
            Say(Loc.Get(DareCardRules.ActKey(r)), false);
        }
        FillDares();
        return r;
    }

    private async Task SettleNowAsync(string betId)
    {
        if (DaresSvc() is not { IsPreview: true } svc) return;
        var panicBefore = PanicAftermath.PanicCount;
        try { await svc.SettleNowAsync(betId); }
        catch (Exception ex) { Serilog.Log.Debug("[Dares] settle now: {E}", ex.Message); }
        if (PanicAftermath.PanicCount != panicBefore) return;
        FillDares();
    }
}
