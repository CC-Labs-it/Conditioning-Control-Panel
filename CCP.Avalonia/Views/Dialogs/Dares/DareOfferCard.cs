using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using ConditioningControlPanel.Controls.Dares;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Dares;
using ConditioningControlPanel.Services.Startup;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs.Dares;

/// <summary>WPF Dialogs/Dares/DareOfferCard.cs: an offer behind its Inbox row, Accept or Pass. A Lockdown
/// I would owe states its consent here (:80-88); nothing is staked before Accept. Panic closes it
/// (PanicSurfaces "dares-cards").</summary>
public sealed class DareOfferCard : Window, IPassiveStartupSurface
{
    private static DareOfferCard? _open;
    internal static DareOfferCard? Open => _open;

    /// <summary>WPF :26: how long an accepted card stays after its stamp lands.</summary>
    internal static readonly TimeSpan AcceptedLinger = TimeSpan.FromMilliseconds(1200);

    private readonly IDaresService _svc;
    private readonly string _betId;
    private readonly StackPanel _body;
    private Panel _paper = new Grid();
    private bool _busy, _closed, _leaving;

    internal static void CloseForPanic()
    {
        try { _open?.Close(); } catch (InvalidOperationException) { }
    }

    /// <summary>Render constructor (--render-all): a sample offer on a service that refuses every press.</summary>
    internal DareOfferCard() : this(DareRenderSample.Service, DareRenderSample.Offer) { }

    private DareOfferCard(IDaresService svc, DareBet bet)
    {
        _svc = svc;
        _betId = bet.Id;
        _body = DareLook.Shell(this, 640, "dares-offer-card");
        Closed += (_, _) => _closed = true;
        // WPF :42-43: the first-time introduction comes before the first offer.
        if (DareIntro.Seen()) Build(bet);
        else _body.Children.Add(DareIntro.Build(() => Build(Find(_svc, _betId) ?? bet)));
    }

    public static void Present(Window? owner, string betId)
    {
        var svc = App.Dares;
        var bet = Find(svc, betId);
        if (svc == null || bet == null || !bet.IsOfferToMe) return;
        CloseForPanic();
        var w = new DareOfferCard(svc, bet);
        _open = w;
        w.Closed += (_, _) => { if (ReferenceEquals(_open, w)) _open = null; };
        try { if (owner is { IsVisible: true }) w.Show(owner); else w.Show(); }
        catch (InvalidOperationException) { w.Show(); }
    }

    internal static DareBet? Find(IDaresService? svc, string id)
    {
        try { return svc?.Snapshot.Bets.FirstOrDefault(b => b.Id == id); } catch { return null; }
    }

    /// <summary>WPF :75-108: the slip as it reads from my side, its notes on the desk, Accept or Pass.</summary>
    private void Build(DareBet bet)
    {
        _body.Children.Clear();
        var sentence = DareLook.Sentence(DareSlipRules.Sentence(bet, Loc.Get), bet.Friend.Name);
        _body.Children.Add(DareLook.Slip(DareLook.SlipHead(Loc.GetF("dares_offer_title", bet.Friend.Name), "dares_help_numbers", Leave),
            sentence, out _paper));
        if (DareCardRules.OfferNeedsConsent(bet))
        {
            // WPF main :83-85: one consent line whatever LockdownDisablePanicKey says; every key is held
            // while any Lockdown runs (VoicePanicReach.PanicKeyRuns), so the panic key never ends one.
            _body.Children.Add(Note(IconKind.LockClosed, Loc.GetF("dares_offer_consent", bet.MyStake.Amount),
                "dares_help_lockdown", "dares-offer-consent", 16));
        }
        if (bet.Camera) _body.Children.Add(Note(IconKind.Eye, Loc.Get("dares_offer_camera"), "dares_help_camera", null, 10));
        var buttons = new WrapPanel { Margin = new(0, 18, 0, 0), Tag = "dares-offer-buttons" };
        buttons.Children.Add(DareLook.Act(Loc.Get("dares_accept"), null, true, () => _ = AnswerAsync(DareOp.Accept), "dares-accept"));
        buttons.Children.Add(DareLook.Act(Loc.Get("dares_pass"), null, false, () => _ = AnswerAsync(DareOp.Pass), "dares-pass"));
        _body.Children.Add(buttons);
    }

    /// <summary>WPF Swap (:190-196): the answer in 21, wrapped, chalk when it went (warn when not), 18 above and 10 under.</summary>
    private static TextBlock Result(string line, global::Avalonia.Media.IBrush? fg)
    {
        var t = DareLook.Words(line, 21, fg, "dares-offer-result", wrap: true);
        t.Margin = new global::Avalonia.Thickness(0, 18, 0, 10);
        return t;
    }

    /// <summary>WPF :110-128: a line on the desk under the slip, an icon, the words, its (?).</summary>
    private static Control Note(IconKind icon, string text, string helpKey, string? tag, double top)
    {
        var g = new Grid { ColumnDefinitions = new("Auto,*,Auto"), Margin = new(0, top, 0, 0) };
        var i = DareLook.Icon(icon, 24, DareLook.ChalkBrush);
        i.VerticalAlignment = VerticalAlignment.Top;
        i.Margin = new(0, 1, 10, 0);
        g.Children.Add(i);
        var t = DareLook.Words(text, 18, null, tag, wrap: true);
        t.Margin = default;
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        var h = DareLook.Help(helpKey, DareLook.MutedBrush);
        h.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(h, 2);
        g.Children.Add(h);
        return g;
    }

    /// <summary>WPF :119-149: Accept or Pass, worded. Internal for the suite.</summary>
    internal async Task<DareActResult> AnswerAsync(DareOp op)
    {
        if (_busy || _closed) return DareActResult.TryLater;
        // A Sparkles stake I cannot cover is worded here, never sent.
        if (op == DareOp.Accept && Find(_svc, _betId) is { } bet && !DareCardRules.CanCover(bet, _svc.Sparkles))
        {
            FriendsSfx.Denied();
            var line = Loc.Get(DareCardRules.ActKey(DareActResult.Short));
            if (!_body.Children.Any(c => c.Tag as string == "dares-offer-short"))
            {
                // WPF ShortNote :178-179: 19, wrapped, 16 above.
                var shortLine = DareLook.Words(line, 19, DareLook.WarnBrush, "dares-offer-short", wrap: true);
                shortLine.Margin = new(0, 16, 0, 0);
                _body.Children.Insert(_body.Children.Count - 1, shortLine);
            }
            if (_body.Children[^1] is Panel row)
            {
                // WPF :174-187: Pass stays, Accept goes quiet and still says why on hover.
                var accept = row.Children[0];
                accept.IsEnabled = false;
                ToolTip.SetShowOnDisabled(accept, true);
                ToolTip.SetTip(accept, line);
            }
            return DareActResult.Short;
        }
        _busy = true;
        DareActResult r;
        Platform.DareHead.UserPressed();
        try { r = await _svc.ActAsync(_betId, op); }
        catch { r = DareActResult.TryLater; }
        _busy = false;
        StartupLadder.Inbox.Remove(Platform.DaresLanding.OfferKey(_betId));
        if (_closed) return r;
        _body.Children.Remove(_body.Children.First(c => c.Tag as string == "dares-offer-buttons"));
        if (r == DareActResult.Done)
        {
            if (op == DareOp.Accept) FriendsSfx.Accepted(); else FriendsSfx.Dismiss();
            _paper.Children.Add(DareLook.Stamp(Loc.Get(op == DareOp.Accept ? "dares_stamp_on" : "dares_stamp_passed"), grey: op != DareOp.Accept));
            _body.Children.Add(Result(Loc.Get(op == DareOp.Accept ? "dares_offer_on" : "dares_offer_passed"), null));
            // WPF :152-165: the stamp lands, a beat, then the card steps out on its own.
            if (op == DareOp.Accept) DispatcherTimer.RunOnce(Leave, TimeSpan.FromMilliseconds(DareLook.StampLandMs) + AcceptedLinger);
        }
        else
        {
            FriendsSfx.Denied();
            _body.Children.Add(Result(Loc.Get(DareCardRules.ActKey(r)), DareLook.WarnBrush));
        }
        _body.Children.Add(DareLook.Act(Loc.Get("dares_close"), null, false, Leave, "dares-done"));
        return r;
    }

    private void Leave()
    {
        if (_leaving || _closed) return;
        _leaving = true;
        DareLook.FadeOutThen(this, Close);
    }
}
