using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Controls.Dares;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Dares;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs.Dares;

/// <summary>WPF Dialogs/Dares/DareSlipWindow.cs: the slip, one sentence that writes itself one blank at a time. Only the
/// blank in hand shows its options in the tray; a tap on a fill opens it again. Send hands the slip to the service; a dare
/// comes back as Writing with the /bet write line. Panic closes it at once (PanicSurfaces "dares-cards", stricter than WPF).</summary>
public sealed class DareSlipWindow : Window
{
    private static DareSlipWindow? _open;
    internal static DareSlipWindow? Open => _open;

    private readonly IDaresService _svc;
    private readonly IReadOnlyList<DareFriend> _friends;
    private readonly IReadOnlyDictionary<string, int>? _tiers;
    private readonly DareDraft _d = new();
    private readonly StackPanel _body;
    private readonly StackPanel _sentence = new() { MinHeight = 176 };
    private readonly StackPanel _tray = new() { Margin = new Thickness(0, 16, 0, 0), MinHeight = 150 };
    private readonly HashSet<DareStep> _filled = new();
    private readonly Control _slip;
    private readonly Panel _paper;
    private bool _sending;
    private DareCreateOutcome? _result;

    /// <summary>WPF :372: Basic or Prime on this account (a Lockdown stake on my side needs it). Swappable for the suite.</summary>
    internal static Func<bool> IAmSub { get; set; } = () => TierGate.HasPremium;

    /// <summary>Render constructor (--render-all): a slip to Moth on the sample service, which refuses every send.</summary>
    internal DareSlipWindow() : this(DareRenderSample.Service, DareRenderSample.Moth, new[] { DareRenderSample.Moth }, null) { }

    internal DareSlipWindow(IDaresService svc, DareFriend? who, IReadOnlyList<DareFriend> friends, IReadOnlyDictionary<string, int>? tiers)
    {
        (_svc, _friends, _tiers) = (svc, friends, tiers);
        if (who != null) { _d.Who = who; _d.WhoTier = TierOf(who.Id); }
        _body = DareLook.Shell(this, 660, "dares-slip-window");
        _slip = DareLook.Slip(DareLook.SlipHead(Loc.Get("dares_slip_title"), "dares_help_numbers", Leave), _sentence, out _paper);
        if (DareIntro.Seen()) ShowComposer();
        else _body.Children.Add(DareIntro.Build(ShowComposer));
    }

    /// <summary>WPF :62-75: does nothing while the server is dark; one slip at a time, a second open replaces the first.</summary>
    public static void Present(Window? owner, DareFriend? who, IReadOnlyList<DareFriend> friends, IReadOnlyDictionary<string, int>? tiers = null)
    {
        var svc = App.Dares;
        if (svc == null) return;
        try { if (!svc.Snapshot.Available) return; } catch { return; }
        Platform.DareHead.UserPressed();
        CloseForPanic();
        var w = new DareSlipWindow(svc, who, friends, tiers);
        _open = w;
        w.Closed += (_, _) => { if (ReferenceEquals(_open, w)) _open = null; };
        try { if (owner is { IsVisible: true }) w.Show(owner); else w.Show(); }
        catch (InvalidOperationException) { w.Show(); }
    }

    /// <summary>Stricter than WPF (its slip stays up through a panic): an unsent slip closes now, no fade.</summary>
    internal static void CloseForPanic()
    {
        try { _open?.Close(); } catch (InvalidOperationException) { }
    }

    internal DareDraft Draft => _d;

    private void ShowComposer()
    {
        _body.Children.Clear();
        _body.Children.Add(_slip);
        _body.Children.Add(_tray);
        Render();
    }

    private void Leave() => DareLook.FadeOutThen(this, Close);

    private void Press(Action change)
    {
        FriendsSfx.Click();
        change();
        Render();
    }

    private void Render()
    {
        var cur = _result == null ? DareSlipRules.Current(_d) : null;
        _sentence.Children.Clear();
        var view = DareLook.Sentence(DareSlipRules.Sentence(_d, Loc.Get), _d.Who?.Name, current: cur,
            onChip: _result == null ? s => Press(() => DareSlipRules.Edit(_d, s)) : null);
        _sentence.Children.Add(view);
        // WPF :103-115: a fill that just landed pops in; the rest stay still.
        foreach (var el in view.GetLogicalDescendants().OfType<Control>())
            if (el.Tag is string tag && tag.StartsWith("dares-chip:", StringComparison.Ordinal)
                && Enum.TryParse<DareStep>(tag["dares-chip:".Length..], out var step) && !_filled.Contains(step)) DareLook.PopIn(el);
        _filled.Clear();
        _filled.UnionWith(Enum.GetValues<DareStep>().Where(s => DareSlipRules.IsFilled(_d, s)));
        RenderTray(cur);
    }

    private static Button Tile(DareTone tone, string label, string? tipKey, string? shutKey, bool pressed, Action onClick, string tag, bool upsell = false) =>
        DareLook.Tile(DareLook.Disc(tone, upsell), label, DareLook.ToneColor(tone), tipKey == null ? null : Loc.Get(tipKey),
            shutKey == null ? null : Loc.Get(shutKey), pressed, onClick, tag, upsell);

    private static Button Chip(string label, string? tip, Action onClick, string tag) => DareLook.Choice(label, DareLook.TileEdge, tip, onClick, tag);

    private void RenderTray(DareStep? cur)
    {
        _tray.Children.Clear();
        if (_result != null) { RenderResult(); return; }
        if (cur is not { } step) { RenderSend(); return; }
        _tray.Children.Add(DareLook.Ask(Loc.Get(DareSlipRules.AskKey(step, _d.Type)), DareSlipRules.HelpFor(step, _d)));
        var tiles = new WrapPanel { Tag = "dares-tray:" + step };
        _tray.Children.Add(tiles);
        DaresMe me; try { me = _svc.Snapshot.Me; } catch { me = DaresSnapshot.Dark.Me; }
        switch (step)
        {
            case DareStep.Who:
                foreach (var f in _friends)
                    tiles.Children.Add(DareLook.Tile(DareLook.Face(f.Name, f.AvatarUrl, 46), f.Name, null, f.Name, null, _d.Who?.Id == f.Id,
                        () => Press(() => DareSlipRules.SetWho(_d, f, TierOf(f.Id))), "dares-who:" + f.Id));
                if (_friends.Count == 0) tiles.Children.Add(DareLook.Words(Loc.Get("dares_no_friends"), 18, wrap: true));
                break;
            case DareStep.How:
                foreach (var t in new[] { DareType.Cant, DareType.Duel })
                    tiles.Children.Add(Tile(t == DareType.Duel ? DareTone.Duel : DareTone.Cant, Loc.Get(DareSlipRules.TileKey(t)), t == DareType.Duel ? "dares_tip_duel" : "dares_tip_cant",
                        null, _d.Type == t, () => Press(() => DareSlipRules.SetType(_d, t)), "dares-tile:" + DareGrammar.Wire(t)));
                break;
            case DareStep.What:
                foreach (var k in DareSlipRules.Kinds(_d.Type))
                    tiles.Children.Add(Tile(DareSlipRules.ToneOf(k), Loc.Get(DareSlipRules.TileKey(k)), DareSlipRules.TipOf(k), DareSlipRules.KindShut(k, me),
                        _d.Pending is DareKind pk && pk == k, () => Press(() => DareSlipRules.PickKind(_d, k)), "dares-tile:" + DareGrammar.Wire(k)));
                if (_d.Pending is DareKind kind)
                    AddRow("dares-targets", DareSlipRules.TargetsFor(_d.Type, kind).Select(t => Chip(kind == DareKind.Session ? Loc.Get(DareSlipRules.TargetLabelKey(t)) : t,
                        Loc.Get(DareSlipRules.TipOf(kind)), () => Press(() => DareSlipRules.PickTarget(_d, t)), "dares-target:" + t)));
                break;
            case DareStep.When:
                foreach (var w in Enum.GetValues<DareDeadline>())
                    tiles.Children.Add(Chip(Loc.Get(DareSlipRules.WhenKey(w)), Loc.Get("dares_tip_when"), () => Press(() => DareSlipRules.SetDeadline(_d, w)), "dares-when:" + DareGrammar.Wire(w)));
                break;
            case DareStep.Mine:
            case DareStep.Theirs:
                foreach (var k in DareSlipRules.StakeKinds)
                {
                    var (lk, why) = DareSlipRules.StakeLock(k, step, me, IAmSub(), _d.WhoTier);
                    var upsell = lk == DareTileLock.Upsell;
                    tiles.Children.Add(Tile(DareSlipRules.ToneOf(k), Loc.Get(DareSlipRules.TileKey(k)), upsell ? why : DareSlipRules.TipOf(k), lk == DareTileLock.Shut ? why : null,
                        _d.Pending is DareStakeKind sk && sk == k, upsell ? OpenUpgrade : () => Press(() => DareSlipRules.PickStakeKind(_d, k)), "dares-stake:" + DareGrammar.Wire(k), upsell));
                }
                if (_d.Pending is DareStakeKind stake) AddAmounts(stake, step);
                break;
            default:
                foreach (var on in new[] { true, false })
                    tiles.Children.Add(Tile(on ? DareTone.CameraOn : DareTone.CameraOff, Loc.Get(on ? "dares_tile_camera_on" : "dares_tile_camera_off"),
                        on ? "dares_tip_camera_on" : "dares_tip_camera_off", null, _d.Camera == on, () => Press(() => DareSlipRules.SetCamera(_d, on)), on ? "dares-camera:on" : "dares-camera:off"));
                _tray.Children.Add(CameraHow());
                break;
        }
    }

    private void AddRow(string tag, IEnumerable<Button> chips)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 2, 0, 0), Tag = tag };
        foreach (var chip in chips) { row.Children.Add(chip); DareLook.PopIn(chip); }
        _tray.Children.Add(row);
    }

    // WPF :220-244: an amount above the balance is greyed, never hidden, and says the balance.
    private void AddAmounts(DareStakeKind k, DareStep side)
    {
        int? balance; try { balance = _svc.Sparkles; } catch { balance = null; }
        AddRow("dares-amounts", DareGrammar.AmountsFor(k).Select(a =>
        {
            var chip = Chip(DareSlipRules.StakeText(new DareStake(k, a), 0, Loc.Get), Loc.Get(DareSlipRules.TipOf(k)),
                () => Press(() => DareSlipRules.PickAmount(_d, a, balance)), "dares-amount:" + a);
            if (DareSlipRules.AmountCovered(k, side, a, balance)) return chip;
            var have = Loc.GetF("dares_sp_have", balance!.Value);
            (chip.IsEnabled, chip.Tag) = (false, "dares-amount:" + a + ":short");
            ToolTip.SetShowOnDisabled(chip, true);
            ToolTip.SetTip(chip, have);
            AutomationProperties.SetHelpText(chip, have);
            return chip;
        }));
    }

    /// <summary>WPF :250-268: we look a few times a second and add up the time; seen 60% = pass; it runs on this PC.</summary>
    internal static Control CameraHow()
    {
        var missed = new HashSet<int> { 4, 11, 12, 20, 27 };
        var ticks = new UniformGrid { Rows = 1, Columns = 30, Height = 16, MinWidth = 150, VerticalAlignment = VerticalAlignment.Center, Tag = "dares-camera-ticks" };
        for (var i = 0; i < 30; i++)
            ticks.Children.Add(new Border { Margin = new Thickness(1, 0), CornerRadius = new CornerRadius(2), BorderBrush = DareLook.MutedBrush,
                Background = missed.Contains(i) ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0x2F, 0xD3, 0x9A)), BorderThickness = new Thickness(missed.Contains(i) ? 1 : 0) });
        Control Row(Control lead, string key)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            lead.Margin = new Thickness(0, 0, 10, 0);
            var t = DareLook.Words(Loc.Get(key), 18, wrap: true);   // WPF HowRow :662
            t.Margin = default;
            Grid.SetColumn(t, 1);
            g.Children.Add(lead);
            g.Children.Add(t);
            return g;
        }
        // WPF :253-262: the strip fills the row and the pass line sits after it.
        Control Pass()
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            var t = DareLook.Words(Loc.Get("dares_cam_pass"), 18);
            t.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(t, 1);
            g.Children.Add(ticks);
            g.Children.Add(t);
            return g;
        }
        var rows = new StackPanel { Margin = new Thickness(14, 12), Spacing = 10, Children =
            { Row(DareLook.Icon(IconKind.Eye, 24, DareLook.ChalkBrush), "dares_cam_look"), Pass(), Row(DareLook.Icon(IconKind.Desktop, 24, DareLook.ChalkBrush), "dares_cam_local") } };
        return new Grid { MaxWidth = 540, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0), Tag = "dares-camera-how", Children =
            { new Rectangle { Fill = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)), Stroke = DareLook.MutedBrush, StrokeThickness = 1, StrokeDashArray = new() { 4, 3 }, RadiusX = 10, RadiusY = 10 }, rows } };
    }

    private void RenderSend()
    {
        var send = DareLook.Act(Loc.Get("dares_send"), null, true, () => _ = SendAsync(), "dares-send", hot: true);
        send.IsEnabled = !_sending;
        var row = new WrapPanel { Children = { send } };
        if (DareSlipRules.ToSlip(_d) is { } slip && DareSlipRules.HasDare(slip))
        {
            var note = DareLook.Words(Loc.Get("dares_send_dare_note"), 17, DareLook.MutedBrush, wrap: true);
            note.VerticalAlignment = VerticalAlignment.Top;   // WPF :283
            (note.MaxWidth, note.Margin) = (320, new Thickness(4, 12, 0, 8));
            row.Children.Add(note);
        }
        _tray.Children.Add(row);
        DareLook.PopIn(send);
    }

    /// <summary>WPF :291-316: sends the slip and words the answer. Internal for the suite.</summary>
    internal async Task<DareCreateOutcome?> SendAsync()
    {
        if (_sending || _d.Who == null || DareSlipRules.ToSlip(_d) is not { } slip) return null;
        _sending = true;
        Render();
        DareCreateOutcome r;
        try { r = await _svc.CreateAsync(_d.Who.Id, slip); }
        catch { r = new DareCreateOutcome(DareCreateStatus.TryLater); }
        _sending = false;
        if (DareCardRules.IsGood(r.Status))
        {
            FriendsSfx.Sent();
            _result = r;
            _paper.Children.Add(DareLook.Stamp(Loc.Get("dares_stamp_sent"), false));
            Render();
        }
        else
        {
            FriendsSfx.Denied();
            Render();
            _tray.Children.Add(DareLook.Words(Loc.Get(DareCardRules.CreateKey(r.Status)), 18, DareLook.WarnBrush, "dares-send-result", wrap: true));
        }
        return r;
    }

    private void RenderResult()
    {
        var r = _result!;
        _tray.Children.Add(DareLook.Words(Loc.Get(DareCardRules.CreateKey(r.Status)), 21, DareLook.ChalkBrush, "dares-send-result", wrap: true));
        if (r.Status == DareCreateStatus.Writing && !string.IsNullOrEmpty(r.WriteCode))
        {
            var cmd = DareCardRules.WriteLine(r.WriteCode!);
            var text = new TextBox { Text = cmd, IsReadOnly = true, BorderThickness = default, Background = Brushes.Transparent, Foreground = DareLook.ChalkBrush,
                FontFamily = new FontFamily("Consolas, Courier New"), FontSize = 14,   // WPF FriendsLook.Mono
                VerticalAlignment = VerticalAlignment.Center, Tag = "dares-write-line" };
            AutomationProperties.SetName(text, cmd);
            var box = new Border { Background = new SolidColorBrush(Color.FromArgb(0x4D, 0, 0, 0)), BorderBrush = DareLook.MutedBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7), VerticalAlignment = VerticalAlignment.Top, Child = text };
            Button? copy = null;
            copy = Chip(Loc.Get("dares_copy"), null, async () =>
            {
                try
                {
                    if (GetTopLevel(this)?.Clipboard is not { } clip) return;
                    await clip.SetTextAsync(cmd);
                    // WPF DareLook.SetChoiceText :911: the chip says Copied, keeping its look.
                    if (copy!.GetLogicalDescendants().OfType<TextBlock>().FirstOrDefault() is { } word) word.Text = Loc.Get("dares_copied");
                    AutomationProperties.SetName(copy, Loc.Get("dares_copied"));
                    FriendsSfx.Click();
                }
                catch { } // clipboard busy; the line is still selectable
            }, "dares-copy");
            copy.Margin = new Thickness(10, 2, 0, 0);
            Grid.SetColumn(copy, 1);
            _tray.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 6), Children = { box, copy } });
        }
        var done = DareLook.Act(Loc.Get("dares_close"), null, false, Leave, "dares-done");
        done.Margin = new Thickness(0, 10, 0, 0);
        _tray.Children.Add(done);
    }

    /// <summary>WPF :376-387: the locked Lockdown tile opens the upgrade card (Reconnect for a patron whose grant died).
    /// Stricter: the shell's door refuses itself while a Lockdown runs (MainShellWindow.Patreon.cs:142, P05).</summary>
    private void OpenUpgrade()
    {
        FriendsSfx.Click();
        try { (Owner as MainShellWindow ?? MainShellWindow.Current)?.BtnGateUnlock_Click(null, new global::Avalonia.Interactivity.RoutedEventArgs()); }
        catch (Exception ex) { Serilog.Log.Debug("[Dares] upgrade door: {E}", ex.Message); }
    }

    private int? TierOf(string id) => _tiers != null && _tiers.TryGetValue(id, out var t) ? t : null;
}
