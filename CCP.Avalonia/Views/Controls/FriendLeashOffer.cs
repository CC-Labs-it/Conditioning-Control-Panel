// WPF Controls/Leash/LeashDrawerSection.cs:200-300 (OfferChipFor, the wide Dares tile with its square "?") and
// Explain/LeashExplainer.cs:63.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Dares;
using ConditioningControlPanel.Avalonia.Views.Controls.Leash;
using ConditioningControlPanel.Controls.Dares;
using ConditioningControlPanel.Controls.Leash;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Friends;
using ConditioningControlPanel.Services.Leash;

namespace ConditioningControlPanel.Avalonia.Views.Controls;

internal sealed class FriendLeashOffer : StackPanel
{
    private readonly Friend _friend;
    private readonly ILeashService _service;
    private readonly HashSet<string> _sent;
    private readonly HashSet<string> _pending;
    private readonly Action? _refresh;
    private bool _sending;
    private static readonly HashSet<FriendLeashOffer> Popping = new();
    internal static void StopForPanic() { foreach (var offer in Popping.ToArray()) offer.StopPop(); }
    private BeatLoop? _pop;
    private ScaleTransform? _popScale;
    internal ScaleTransform? PopScale => _popScale;
    private double _popAmount;
    private void StopPop()
    {
        _pop?.Stop(); _pop = null;
        if (_popScale != null) _popScale.ScaleX = _popScale.ScaleY = 1;
        _popScale = null; Popping.Remove(this);
    }
    internal void Pop(Button chip)
    {
        StopPop();
        _popAmount = FriendsDrawer.FeedMotionAmount;
        if (_popAmount <= 0) return;
        chip.RenderTransformOrigin = RelativePoint.Center;
        chip.RenderTransform = _popScale = new ScaleTransform(1, 1);
        _pop = new BeatLoop(chip, seconds => AdvancePop(seconds * 1000));
        _pop.OnParked = StopPop;
        Popping.Add(this);
        _pop.Start();
    }
    internal void AdvancePop(double ms)
    {
        if (_popScale == null) return;
        double p = Math.Clamp(ms / 100, 0, 1);
        double v = ms <= 100 ? 1 - (1 - p) * (1 - p) :
            Math.Exp(-4 * Math.Clamp((ms - 100) / 260, 0, 1)) * Math.Cos(2 * Math.PI * Math.Clamp((ms - 100) / 260, 0, 1));
        _popScale.ScaleX = _popScale.ScaleY = ms >= 360 ? 1 : 1 + 0.18 * _popAmount * v;
        if (ms >= 360) StopPop();
    }
    internal Action<LeashCue> PlayCue = cue => { if (cue == LeashCue.Sent) LeashSound.Sent(DateTime.UtcNow); else LeashSound.Denied(DateTime.UtcNow); };
    internal LeashHolderIntro? Intro { get; private set; }
    private bool _shared;
    private string? _error;

    internal static FriendLeashOffer? Create(Friend friend, Action refresh)
    {
        LeashHead.CheckOfferAccount();
        var service = LeashHead.Service;
        try { return service?.Available == true ? new FriendLeashOffer(friend, service, LeashHead.SentOffers, LeashHead.PendingOffers, refresh) { _shared = true } : null; }
        catch { return null; }
    }
    // Retained for callers that inject their own state.
    internal static FriendLeashOffer? Create(Friend friend, HashSet<string> sent, HashSet<string> pending, Action refresh)
    {
        var service = LeashHead.Service;
        try { return service?.Available == true ? new FriendLeashOffer(friend, service, sent, pending, refresh) : null; }
        catch { return null; }
    }

    /// <summary>--render-all (RenderProof): the offer chip for a sample online friend, on a leash service whose
    /// wire answers nothing, so drawing it never reaches the network or a real account.</summary>
    internal FriendLeashOffer() : this(new Friend("render", "Mia", null, 0, true, FriendPresence.None, false),
        new LeashService(new RenderWire(), () => "render", cutSafety: () => { }), new HashSet<string>()) { }

    private sealed class RenderWire : ILeashApi
    {
        public System.Threading.Tasks.Task<Newtonsoft.Json.Linq.JObject?> CallAsync(string op, Newtonsoft.Json.Linq.JObject body, System.Threading.CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult<Newtonsoft.Json.Linq.JObject?>(null);
    }

    internal FriendLeashOffer(Friend friend, ILeashService service, HashSet<string> sent, HashSet<string>? pending = null, Action? refresh = null)
    {
        _friend = friend; _service = service; _sent = sent; _pending = pending ?? new(); _refresh = refresh;
        Margin = new Thickness(0, 0, 0, 6);
        AttachedToVisualTree += (_, _) => { _service.SnapshotChanged += Changed; _service.ReceiptsChanged += Changed; if (_shared) LeashHead.OffersChanged += Changed; Draw(); };
        DetachedFromVisualTree += (_, _) => { StopPop(); _service.SnapshotChanged -= Changed; _service.ReceiptsChanged -= Changed; if (_shared) LeashHead.OffersChanged -= Changed; };
        Draw();
    }
    private void Changed(LeashSnapshot _) => Draw();
    private void Changed()
    {
        if (_shared && !Current()) { _refresh?.Invoke(); return; }
        Draw();
    }
    private LeashUiRules.OfferChip State()
    {
        try
        {
            var snap = _service.Snapshot;
            return LeashUiRules.OfferState(_service.Available, snap.Holding.Any(h => h.Who.Id == _friend.Id),
                _sent.Contains(_friend.Id), _friend.Online, _friend.Presence.LastSeen, DateTimeOffset.UtcNow, snap.Holding.Count);
        }
        catch { return LeashUiRules.OfferChip.Hidden; }
    }
    private void Draw()
    {
        bool popping = _pop != null;
        StopPop();
        Children.Clear();
        var state = State();
        if (state == LeashUiRules.OfferChip.Hidden) return;
        var word = Loc.Get(state switch
        {
            LeashUiRules.OfferChip.Sent => "leash_offer_sent",
            LeashUiRules.OfferChip.Holding => "leash_offer_holding",
            _ => "leash_offer",
        });
        // WPF LeashDrawerSection.cs:218-281: a wide tile in the card's one family (the Dares paint box), its (?) joined on
        // as a square segment of the same height: no ovals (owner 2026-11-18).
        var accent = AccentFor(state);
        var label = Print(_error ?? word, 16, DareLook.CardInkBrush, bold: true);
        label.Tag = "leash-offer-label";
        var words = new WrapPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 1) };
        words.Children.Add(label);
        if (state == LeashUiRules.OfferChip.Sent)
        {
            try
            {
                // How far the offer got: arrived, seen (the answer ends it and the chip moves on).
                if (LeashUiRules.OfferStep(_service.ReceiptsSupported, _service.SentTo(_friend.Id)) is { } step)
                {
                    var w = Print("  ·  " + Loc.Get(LeashUiRules.StepKey(step)), 14, DareLook.PrintBrush, bold: false);
                    w.Tag = "leash-offer-step:" + step.ToString().ToLowerInvariant();
                    words.Children.Add(w);
                }
            }
            catch { }
        }
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        content.Children.Add(DareLook.Block(IconKind.Link, accent));
        Grid.SetColumn(words, 1);
        content.Children.Add(words);
        // Offered or held is done, so it sits pressed in (ON IS PRESSED IN) at full strength; only a friend away too
        // long fades (and a refused send, which WPF disables in place).
        bool done = state is LeashUiRules.OfferChip.Sent or LeashUiRules.OfferChip.Holding;
        var chip = DareLook.PressTile(content, accent, done, "leash-offer", word);
        chip.VerticalAlignment = VerticalAlignment.Stretch;
        chip.IsEnabled = !_sending && !_pending.Contains(_friend.Id) && _error == null && state == LeashUiRules.OfferChip.Offer;
        if (done)
        {
            chip.Opacity = 1;
            chip.PropertyChanged += (_, e) => { if (e.Property == Visual.OpacityProperty && chip.Opacity != 1) chip.Opacity = 1; };
        }
        if (state == LeashUiRules.OfferChip.Greyed) ToolTip.SetTip(chip, Loc.Get("leash_offer_greyed"));
        chip.Click += async (_, _) =>
        {
            Pop(chip);
            if (LeashIntroRule.ShouldExplain(CoreSettings.Current, LeashIntroSide.Holder)) ShowIntro(true);
            else await Send();
        };
        // WPF :273-279 + LeashLook.WireHelp: the square (?) in the same paint, its tooltip, tag and the holder explainer.
        var q = Print("?", 18, DareLook.CardInkBrush, bold: true);
        q.HorizontalAlignment = HorizontalAlignment.Center;
        var help = DareLook.PressTile(q, accent, false, "leash-help:offer", Loc.Get("leash_help"), new Thickness(11, 0, 11, 0));
        help.VerticalAlignment = VerticalAlignment.Stretch;
        help.Margin = new Thickness(3, 0, 0, 0);
        ToolTip.SetTip(help, Loc.Get("leash_help"));
        help.Click += (_, e) => { e.Handled = true; ShowIntro(false); };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Tag = "leash-offer-chip:" + state.ToString().ToLowerInvariant() };
        row.Children.Add(chip); Grid.SetColumn(help, 1); row.Children.Add(help); Children.Add(row);
        if (popping) Pop(chip);
    }

    /// <summary>WPF DareLook.Tick (Controls/Dares/DareLook.cs:54): an offer sent.</summary>
    internal static readonly Color SentAccent = Color.FromRgb(0x1F, 0xA8, 0x77);
    /// <summary>WPF DareLook.Gold (:60): an offer to make, or a leash held.</summary>
    internal static readonly Color OfferAccent = Color.FromRgb(0xB0, 0x7A, 0x00);

    /// <summary>WPF :220-225: the tile's hue by state; a friend away too long wears the Camera Off tone.</summary>
    internal static Color AccentFor(LeashUiRules.OfferChip state) => state switch
    {
        LeashUiRules.OfferChip.Sent => SentAccent,
        LeashUiRules.OfferChip.Greyed => DareLook.ToneColor(DareTone.CameraOff),
        _ => OfferAccent,
    };

    /// <summary>WPF DareLook.Words (:235): print on one line, ellipsis past the edge, centred.</summary>
    private static TextBlock Print(string text, double size, IBrush fg, bool bold) => new()
    {
        Text = text, FontFamily = DareLook.PrintFont, FontSize = size, Foreground = fg,
        FontWeight = bold ? FontWeight.Bold : FontWeight.Medium, TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
    };
    private void ShowIntro(bool offer)
    {
        if (Intro != null) { Intro.Activate(); return; }
        Intro = new LeashHolderIntro(_friend.Name, offer ? async () =>
        {
            if (!Current() || _sending || _pending.Contains(_friend.Id) || State() != LeashUiRules.OfferChip.Offer) return;
            if (LeashIntroRule.Record(CoreSettings.Current, LeashIntroMoment.OfferSent)) CoreSettings.Save();
            await Send();
        } : null);
        var intro = Intro;
        intro.Closed += (_, _) => { if (ReferenceEquals(Intro, intro)) Intro = null; };
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner?.IsVisible == true) intro.Show(owner); else intro.Show();
    }

    private bool Current()
    {
        if (!_shared) return true;
        LeashHead.CheckOfferAccount();
        return ReferenceEquals(_service, LeashHead.Service) && ReferenceEquals(_sent, LeashHead.SentOffers);
    }
    private async System.Threading.Tasks.Task Send()
    {
        if (!Current() || _sending || State() != LeashUiRules.OfferChip.Offer || !_pending.Add(_friend.Id)) return;
        if (_shared) LeashHead.OfferChanged();
        _sending = true; Draw();
        LeashSendStatus status;
        try { status = (await _service.OfferAsync(_friend.Id)).Status; }
        catch { status = LeashSendStatus.Failed; }
        // WPF LeashDrawerSection.cs:281-282: Sent on a good answer, Denied on too fast, do not disturb or a failure.
        if (LeashUiRules.IsGood(status)) { _sent.Add(_friend.Id); PlayCue(LeashCue.Sent); }
        else if (status is LeashSendStatus.TooFast or LeashSendStatus.Dnd or LeashSendStatus.Failed) PlayCue(LeashCue.Denied);
        if (!LeashUiRules.IsGood(status)) _error = Loc.Get(LeashUiRules.ResultKey(status));
        _pending.Remove(_friend.Id); _sending = false; Draw();
        if (_shared && Current()) LeashHead.OfferChanged();
        if (LeashUiRules.IsGood(status)) _refresh?.Invoke();
    }
}
