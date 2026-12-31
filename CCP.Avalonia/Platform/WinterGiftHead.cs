using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Season;
using ConditioningControlPanel.Services.Startup.Conversion;
using AmbientEnv = ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>
/// WPF Services/Season/WinterGiftService.cs on this head: today's gift status, refreshed at the UTC day turn,
/// and the claim. The wire and the rules are Core's (<see cref="WinterGiftApi"/>, <see cref="WinterGiftRules"/>).
/// Asks only while <see cref="WinterSeason.IsOn"/> and signed in. WALLET RULE: the server books the gift and the
/// receipt only ever raises the wallet, the account re-checked on the UI thread (<see cref="AdoptWallet"/>).
/// Everything here runs on the UI thread.
/// </summary>
internal static class WinterGiftHead
{
    private static WinterGiftApi _api = new();
    private static DispatcherTimer? _timer;
    private static bool _stopped;   // app exit: a refresh still in flight must not make the poll timer again
    private static bool _started, _fetching, _claiming;

    /// <summary>The last status the server gave. Null = not asked yet or no answer.</summary>
    internal static WinterGiftStatus? Status { get; private set; }

    /// <summary>WPF :44: the anniversary gift this account was handed (the claim's own answer, or a status that still
    /// owes its card). Null on every ordinary day.</summary>
    internal static YearOnePresent? YearOne { get; private set; }

    /// <summary>The Year One card has not been shown on this PC yet. Nothing opens it on this head yet (no holiday card).</summary>
    internal static bool YearOneCardOwed { get; private set; }

    internal static bool Claiming => _claiming;

    /// <summary>Something the present shows may have changed. Raised on the UI thread.</summary>
    internal static event Action? Changed;

    /// <summary>The last claim failed (raised on the UI thread with the reason).</summary>
    internal static event Action<string>? ClaimFailed;

    /// <summary>The UTC clock for the Year One window (tests swap it).</summary>
    internal static Func<DateTime> UtcNow = () => DateTime.UtcNow;

    internal static bool SignedIn => BackRoomApi.AppIdentity() != null;

    internal static bool Visible => WinterGiftRules.ShouldShow(WinterSeason.IsOn, SignedIn, Status);

    internal static bool Wiggles => WinterGiftRules.ShouldWiggle(Status,
        WinterSeason.AllowAmbientLoopsProvider?.Invoke() ?? true, GentleVisuals.On, AmbientEnv.Level);

    /// <summary>WPF Start: called by the present when it is first mounted. Idempotent.</summary>
    internal static void Start()
    {
        if (_started) return;
        _started = true;
        _stopped = false;
        WinterSeason.Changed += OnSeasonChanged;
        try { if (CoreSettings.Service is { } svc) svc.CurrentReplaced += OnAccountMaybeChanged; } catch { }
        AccountSeed.ProfileLoaded += OnAccountMaybeChanged;
        Refresh();
    }

    /// <summary>App exit: the poll timer and the static hooks <see cref="Start"/> wired go.</summary>
    internal static void Stop()
    {
        _stopped = true;
        _timer?.Stop();
        _timer = null;
        if (!_started) return;
        _started = false;
        WinterSeason.Changed -= OnSeasonChanged;
        try { if (CoreSettings.Service is { } svc) svc.CurrentReplaced -= OnAccountMaybeChanged; } catch { }
        AccountSeed.ProfileLoaded -= OnAccountMaybeChanged;
    }

    /// <summary>For tests: the wire, and a clean slate between tests.</summary>
    internal static void UseApi(WinterGiftApi api) => _api = api;

    internal static void Reset()
    {
        _timer?.Stop();
        _stopped = false;
        Status = null;
        YearOne = null;
        _fetching = _claiming = YearOneCardOwed = false;
    }

    private static void OnSeasonChanged() => OnUi(() => { Raise(); if (WinterSeason.IsOn && Status == null) Refresh(); });

    private static void OnAccountMaybeChanged() => OnUi(() => { Status = null; YearOne = null; YearOneCardOwed = false; Raise(); Refresh(); });

    internal static void Refresh() => OnUi(() => _ = RefreshAsync());

    internal static void Claim() => OnUi(() => _ = ClaimAsync());

    /// <summary>WPF Refresh: ask the server for today's status (signed in, and the season on or inside the Year One window).</summary>
    internal static async Task RefreshAsync()
    {
        if (_fetching) return;
        if (!WinterGiftRules.ShouldAsk(WinterSeason.IsOn, SignedIn, UtcNow())) { Schedule(WinterGiftRules.MaxPoll); Raise(); return; }
        _fetching = true;
        try
        {
            var api = _api;
            var s = await Task.Run(() => api.StatusAsync());
            if (s != null) Status = s;
            if (s?.YearOne is { } owed) NoteYearOne(owed);
            Schedule(s == null ? WinterGiftRules.RetryPoll : WinterSeason.IsOn ? WinterGiftRules.NextPoll(s) : WinterGiftRules.OffSeasonPoll);
        }
        catch (Exception ex) { Serilog.Log.Debug("Winter gift status: {E}", ex.Message); Schedule(WinterGiftRules.RetryPoll); }
        finally { _fetching = false; Raise(); }
    }

    /// <summary>WPF Claim: the server books today's gift, the wallet takes the receipt. One claim in flight at a
    /// time, and none once today's is opened, so a second click never sends a second claim.</summary>
    internal static async Task ClaimAsync()
    {
        if (_claiming || Status is not { On: true, Open: true }) return;
        _claiming = true;
        Raise();
        try
        {
            var api = _api;
            var (o, account) = await Task.Run(() => api.ClaimAsync());
            if (!o.Ok)
            {
                Serilog.Log.Information("Winter gift claim refused: {Reason}", o.Reason);
                if (o.Reason is "closed" or "disabled" or "signin") { Status = null; Refresh(); }
                ClaimFailed?.Invoke(o.Reason ?? "bad");
                return;
            }
            if (Status is { } cur) Status = cur with { Open = false, Claimed = true };
            // An ordinary day's claim holds no anniversary gift: one whose card was already shown must not come back,
            // while one still owed (a set earned by subscribing) keeps waiting for its card.
            if (o.YearOne is { } gift && account != null && string.Equals(BackRoomApi.AppIdentity()?.UnifiedId, account, StringComparison.Ordinal))
                NoteYearOne(gift);
            else if (!YearOneCardOwed)
                YearOne = null;
            // The jingle first, then the wallet (the sounds lane listens).
            try { SeasonCues.RaiseGiftOpened(); } catch { }
            AdoptWallet(account, o);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug("Winter gift claim: {E}", ex.Message);
            ClaimFailed?.Invoke("unreachable");
        }
        finally { _claiming = false; Raise(); }
    }

    /// <summary>WPF NoteYearOne (:174): the server handed over a gift whose card it still owes. A card this PC already
    /// showed to this account is not owed again (the server only never heard); the set's grants are asked for at once.</summary>
    private static void NoteYearOne(YearOnePresent p)
    {
        var account = BackRoomApi.AppIdentity()?.UnifiedId;
        if (account == null) return;
        YearOne = p;
        if (YearOneRules.CardOwed(CoreSettings.Current.InboxStamps, account, p)) YearOneCardOwed = true;
        else { YearOneCardOwed = false; SendSeen(); }
        try
        {
            if (p.Set && !PrizeOwnership.IsGranted("cos." + YearOneRules.Frame)) SparkleWalletBootRead.Refresh(force: true);
        }
        catch (Exception ex) { Serilog.Log.Debug("Year One grants: {E}", ex.Message); }
    }

    /// <summary>WPF YearOneShown (:195): the Year One card is on screen (or its row was waved away): stamped on this
    /// PC, and the server is told so no other device offers it again.</summary>
    internal static void YearOneShown() => OnUi(() =>
    {
        if (YearOne is not { } p) return;
        YearOneCardOwed = false;
        try
        {
            var account = BackRoomApi.AppIdentity()?.UnifiedId;
            if (account != null && ConversionRules.Stamp(CoreSettings.Current.InboxStamps, YearOneRules.StampKey, YearOneRules.StampValue(account, p)))
                CoreSettings.Save();
        }
        catch (Exception ex) { Serilog.Log.Debug("Year One stamp: {E}", ex.Message); }
        SendSeen();
    });

    private static void SendSeen()
    {
        var api = _api;
        _ = Task.Run(async () =>
        {
            try { await api.SeenAsync().ConfigureAwait(false); }
            catch (Exception ex) { Serilog.Log.Debug("Year One seen: {E}", ex.Message); }
        });
    }

    // The receipt is the server balance, adopted only upward: a replayed receipt for the same day moves nothing.
    private static void AdoptWallet(string? account, WinterGiftClaimOutcome o)
    {
        var s = CoreSettings.Current;
        // The account is checked AGAIN here: the player may be somebody else by the time the reply lands.
        var same = account != null && string.Equals(BackRoomApi.AppIdentity()?.UnifiedId, account, StringComparison.Ordinal);
        var before = s.SkillPoints;
        if (WinterGiftRules.WalletAfterClaim(same, o, before) is not int next) return;
        SparklesLedger.Write(s, next, SparkleSource.Gift);
        CoreSettings.Save();
        SparklePointRewards.PublishCredit(before, next, SparklePointSource.Place);
    }

    private static void Schedule(TimeSpan wait)
    {
        if (_stopped) return;
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Normal);
            _timer.Tick += (_, _) => { _timer!.Stop(); Refresh(); };
        }
        _timer.Stop();
        _timer.Interval = wait < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : wait;
        _timer.Start();
    }

    private static void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Serilog.Log.Debug("Winter gift listener: {E}", ex.Message); }
    }

    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a(); else Dispatcher.UIThread.Post(a);
    }
}
