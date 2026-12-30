using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using ConditioningControlPanel.Controls.Dares;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Dares;

namespace ConditioningControlPanel.Avalonia.Views.Dialogs.Dares;

/// <summary>WPF Dialogs/Dares/DareDebtCard.cs: one card, three choices (Pay, Renounce, Close CCP). It never
/// starts anything on its own: a Lockdown stake walks through its consent prompts first, and only "Start it"
/// on the last one sends StartLockdown (:173-213). Panic closes it (PanicSurfaces "dares-cards"), and the
/// "dares" row cancels a start already on the wire.</summary>
public sealed class DareDebtCard : Window
{
    private static DareDebtCard? _open;
    internal static DareDebtCard? Open => _open;
    /// <summary>WPF :93: a debt card is on screen (the landing does not stack a second one).</summary>
    internal static bool IsUp => _open != null;

    /// <summary>Does this PC start CCP with the OS? Swappable for the suite.</summary>
    internal static Func<bool> RunsAtStartup { get; set; } = () => CoreSettings.Current.RunOnStartup;

    /// <summary>WPF :42-46: Close CCP takes the panel's own exit (refused in Lockdown).</summary>
    internal static Action CloseApp { get; set; } = () =>
    {
        try { Views.Windows.MainShellWindow.Current?.RequestExit(); }
        catch (Exception ex) { Serilog.Log.Warning(ex, "[Dares] close CCP failed"); }
    };

    private readonly IDaresService _svc;
    private readonly DareBet _bet;
    private readonly StackPanel _body;
    private StackPanel _inner = new();
    private Panel _slip = new Grid();
    private readonly Queue<string> _consent = new();
    private bool _busy, _closed;
    /// <summary>The last Pay press that reached the service. Test seam.</summary>
    internal Task<DareActResult>? LastPay { get; private set; }

    internal static void CloseForPanic()
    {
        try { _open?.Close(); } catch (InvalidOperationException) { }
    }

    /// <summary>Render constructor (--render-all): a sample Lock debt on a service that refuses every press.</summary>
    internal DareDebtCard() : this(DareRenderSample.Service, DareRenderSample.Debt) { }

    private DareDebtCard(IDaresService svc, DareBet bet)
    {
        _svc = svc;
        _bet = bet;
        _body = DareLook.Shell(this, 580, "dares-debt-card");   // WPF :50
        Closed += (_, _) => { _closed = true; _consent.Clear(); };
        BuildCard();
    }

    /// <summary>The launch card on the startup ladder: the task ends when the card has closed.</summary>
    public static Task ShowModal(Window? owner, DareBet bet)
    {
        var w = Make(bet);
        if (w == null) return Task.CompletedTask;
        if (owner is { IsVisible: true })
        {
            try { return w.ShowDialog(owner); }
            catch (InvalidOperationException ex)
            {
                // WPF DareDebtCard.cs:62: the owner is closing, so the ladder moves on.
                Serilog.Log.Debug("[Dares] debt card: {E}", ex.Message);
                w.Close();
                return Task.CompletedTask;
            }
        }
        var done = new TaskCompletionSource();
        w.Closed += (_, _) => done.TrySetResult();
        w.Show();
        return done.Task;
    }

    /// <summary>WPF DareDebtCard.Present: the strip's Pay opens the card beside the panel, not over it.</summary>
    public static void Present(Window? owner, DareBet bet)
    {
        var w = Make(bet);
        if (w == null) return;
        try { if (owner is { IsVisible: true }) w.Show(owner); else w.Show(); }
        catch (InvalidOperationException) { w.Show(); }
    }

    private static DareDebtCard? Make(DareBet bet)
    {
        if (App.Dares is not { } svc) return null;
        CloseForPanic();
        var w = new DareDebtCard(svc, bet);
        _open = w;
        w.Closed += (_, _) => { if (ReferenceEquals(_open, w)) _open = null; };
        return w;
    }

    /// <summary>WPF :95-103: the desk heading and an empty lockcard; <see cref="_inner"/> is its inside.</summary>
    private void Frame(string title, string? help)
    {
        _body.Children.Clear();
        _body.Children.Add(DareLook.DeskHead(title, help));
        _slip = DareLook.LockCard(out _inner);
        _body.Children.Add(_slip);
    }

    /// <summary>WPF :100-107: "You lost to Moth. You owe" and the stake in its fill.</summary>
    private void OweLine()
    {
        var stake = _bet.MyStake;
        var seg = new DareSeg(DareSegKind.Chip, DareSlipRules.StakeText(stake, stake.Kind == DareStakeKind.Dare ? stake.DareNumber : 0, Loc.Get),
            DareStep.Mine, DareSlipRules.ToneOf(stake.Kind), DareSlipRules.TipOf(stake.Kind));
        _inner.Children.Add(DareLook.Line(Loc.GetF("dares_debt_lost", _bet.Friend.Name), DareLook.Fill(seg), 21, DareLook.CardInkBrush, 44));
    }

    private void BuildCard()
    {
        Frame(Loc.Get("dares_debt_title"), null);
        OweLine();
        if (_bet.Debt?.RetryUsed == true) _inner.Children.Add(Line(Loc.Get("dares_debt_retry"), DareLook.WarnOnCardBrush, "dares-debt-retry"));
        var soft = Line(Loc.Get("dares_debt_soft"), DareLook.CardInkBrush, "dares-debt-soft");
        soft.Opacity = 0.7;
        _inner.Children.Add(soft);
        var row = new WrapPanel { Margin = new(0, 14, 0, 0), Tag = "dares-debt-buttons" };
        row.Children.Add(DareLook.Act(Loc.Get(DareCardRules.PayKey(_bet.MyStake.Kind)), null, true, OnPay, "dares-pay"));
        // WPF :127-131: Renounce carries its (?).
        var renounce = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        renounce.Children.Add(DareLook.Act(Loc.Get("dares_renounce"), Loc.Get("dares_renounce_sub"), false, () => _ = ActAsync(DareOp.Renounce), "dares-renounce", onCard: true));
        var help = DareLook.Help("dares_help_renounce", DareLook.CardInkBrush);
        help.Margin = new(-6, 0, 12, 10);
        renounce.Children.Add(help);
        row.Children.Add(renounce);
        row.Children.Add(DareLook.Act(Loc.Get("dares_close_ccp"), Loc.Get("dares_close_ccp_sub"), false, OnCloseApp, "dares-close-ccp", onCard: true));
        _inner.Children.Add(row);
    }

    private void OnPay()
    {
        FriendsSfx.Click();
        _consent.Clear();
        foreach (var s in DareCardRules.ConsentSteps(_bet.MyStake.Kind, RunsAtStartup())) _consent.Enqueue(s);
        NextConsentOrPay();
    }

    /// <summary>WPF :159-191: the consent prompts one at a time; "Not now" goes back to the card.</summary>
    private void NextConsentOrPay()
    {
        if (_closed) return;
        if (_consent.Count == 0) { LastPay = ActAsync(DareCardRules.PayOp(_bet.MyStake.Kind)); return; }
        if (_consent.Dequeue() == "lockdown")
        {
            Frame(Loc.Get("dares_ld_title"), "dares_help_lockdown");
            // WPF main :160-163: the real Lockdown holds every key, the panic key included, whatever
            // LockdownDisablePanicKey says (VoicePanicReach.PanicKeyRuns), so the consent says no panic key for everyone.
            var list = new StackPanel { Tag = "dares-consent-lockdown" };
            list.Children.Add(Bullet(Loc.GetF("dares_ld_length", _bet.MyStake.Amount)));
            list.Children.Add(Bullet(Loc.Get("dares_ld_phrase")));
            list.Children.Add(Bullet(Loc.Get("dares_ld_early")));
            _inner.Children.Add(list);
        }
        else
        {
            Frame(Loc.Get("dares_ld_startup_title"), null);
            var body = DareLook.Words(Loc.Get("dares_ld_startup_body"), 20, DareLook.CardInkBrush, "dares-consent-startup", wrap: true);
            body.Margin = default;   // WPF :178
            _inner.Children.Add(body);
        }
        var row = new WrapPanel { Margin = new(0, 16, 0, 0) };
        row.Children.Add(DareLook.Act(Loc.Get("dares_ld_sure"), null, true, () => { FriendsSfx.Click(); NextConsentOrPay(); }, "dares-consent-yes"));
        row.Children.Add(DareLook.Act(Loc.Get("dares_not_now"), null, false, () => { FriendsSfx.Dismiss(); _consent.Clear(); BuildCard(); }, "dares-consent-no", onCard: true));
        _inner.Children.Add(row);
        DareLook.CardIn(_slip);
    }

    /// <summary>WPF Line (:134-140): a wrapped 17 print line, 8 above.</summary>
    private static TextBlock Line(string text, global::Avalonia.Media.IBrush fg, string tag)
    {
        var t = DareLook.Words(text, 17, fg, tag, wrap: true);
        t.Margin = new global::Avalonia.Thickness(0, 8, 0, 0);
        return t;
    }

    /// <summary>WPF :190-203: one consent line, a 7 px ink disc and the words in print at line height 30.</summary>
    private static Control Bullet(string text)
    {
        var g = new Grid { ColumnDefinitions = new("Auto,*"), Margin = new(0, 3, 0, 3) };
        g.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = DareLook.InkBrush, VerticalAlignment = VerticalAlignment.Top, Margin = new(2, 11, 12, 0) });
        var t = DareLook.Words(text, 21, DareLook.CardInkBrush, wrap: true);
        t.Margin = default;
        t.LineHeight = 30;
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return g;
    }

    /// <summary>WPF :210-246: Pay, I did it, Start Lockdown or Renounce, worded. Internal for the suite.</summary>
    internal async Task<DareActResult> ActAsync(DareOp op)
    {
        if (_busy || _closed) return DareActResult.TryLater;
        _busy = true;
        DareActResult r;
        Platform.DareHead.UserPressed();
        try { r = await _svc.ActAsync(_bet.Id, op); }
        catch { r = DareActResult.TryLater; }
        _busy = false;
        if (_closed) return r;
        if (r != DareActResult.Done)
        {
            FriendsSfx.Denied();
            BuildCard();
            _inner.Children.Add(Line(Loc.Get(DareCardRules.ActKey(r)), DareLook.WarnOnCardBrush, "dares-debt-result"));
            return r;
        }
        // The Lockdown takes the screen now; the card steps out of its way at once.
        if (op == DareOp.StartLockdown) { Close(); return r; }
        FriendsSfx.Accepted();
        var key = op == DareOp.Renounce ? "dares_debt_renounced" : DareCardRules.PaidKey(_bet.MyStake.Kind);
        var text = key == "dares_debt_done" ? Loc.Get(key) : Loc.GetF(key, _bet.Friend.Name);
        Frame(Loc.Get("dares_debt_title"), null);
        OweLine();
        _slip.Children.Add(DareLook.Stamp(Loc.Get(op == DareOp.Renounce ? "dares_stamp_renounced" : "dares_stamp_paid"), grey: op == DareOp.Renounce));
        {
            var done = Line(text, DareLook.GoodOnCardBrush, "dares-debt-result");
            done.FontSize = 20;   // WPF :236
            _inner.Children.Add(done);
        }
        var close = DareLook.Act(Loc.Get("dares_close"), null, false, () => DareLook.FadeOutThen(this, Close), "dares-done", onCard: true);
        close.Margin = new(0, 14, 0, 0);   // WPF :239
        _inner.Children.Add(close);
        return r;
    }

    private void OnCloseApp()
    {
        Serilog.Log.Information("[Dares] debt card: Close CCP");
        Close();
        // After the dialog returns, so the ladder sees it gone before the exit runs.
        Dispatcher.UIThread.Post(() => CloseApp());
    }
}
