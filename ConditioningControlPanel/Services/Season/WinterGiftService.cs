using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Startup.Conversion;

namespace ConditioningControlPanel.Services.Season;

/// <summary>
/// EMI'S GIFT A DAY (owner 2026-12-01, brief handoff-1201/WINTER-BRIEF.md lane 5): the panel's present.
/// Holds today's server status, refreshes it at the UTC day turn, and opens the gift.
///
/// <para>Asks the server ONLY while <see cref="WinterSeason.IsOn"/> and signed in, so nothing calls out
/// before the season. WALLET RULE (AGENTS.md): the server books the gift; the receipt's balance is a
/// credit, never a debit, so it only ever RAISES the wallet (<see cref="V2WalletAdoption.Decide"/> with
/// <c>fromBuy: false</c>), the account re-checked on the UI thread, written through
/// <see cref="SparklesLedger.Write"/> as <see cref="SparkleSource.Gift"/>, which flies the stars to the
/// wallet (<see cref="SparkleFlightDirector"/>).</para>
/// </summary>
public static class WinterGiftService
{
    /// <summary>Refresh at least this often while the season runs and the server answered.</summary>
    public static readonly TimeSpan MaxPoll = TimeSpan.FromHours(1);
    /// <summary>Retry after no answer.</summary>
    public static readonly TimeSpan RetryPoll = TimeSpan.FromMinutes(20);
    /// <summary>A beat after the server's UTC midnight so its clock has turned too.</summary>
    public static readonly TimeSpan DayTurnSlack = TimeSpan.FromSeconds(20);

    private static WinterGiftApi _api = new();
    private static DispatcherTimer? _timer;
    private static bool _started, _fetching, _claiming;

    /// <summary>Outside the winter look the server is asked this seldom, and only inside the Year One window.</summary>
    public static readonly TimeSpan OffSeasonPoll = TimeSpan.FromHours(6);

    /// <summary>The last status the server gave. Null = not asked yet or no answer.</summary>
    public static WinterGiftStatus? Status { get; private set; }

    /// <summary>The anniversary gift this account was handed (the claim's own answer, or a status that still owes its
    /// card). Kept for the launch so an open card can redraw; null on every ordinary day.</summary>
    public static YearOnePresent? YearOne { get; private set; }

    /// <summary>The Year One card has not been shown on this PC yet (<see cref="YearOneCard"/> opens it).</summary>
    public static bool YearOneCardOwed { get; private set; }

    public static bool Claiming => _claiming;

    /// <summary>Something the present shows may have changed. Raised on the UI thread.</summary>
    public static event Action? Changed;

    /// <summary>The last claim failed (raised on the UI thread with the reason).</summary>
    public static event Action<string>? ClaimFailed;

    // ------------------------------------------------------------------ pure rules

    /// <summary>The present is on the bar: season look on, signed in, the server flag on and today a gift day
    /// (open, or already opened today).</summary>
    public static bool ShouldShow(bool seasonOn, bool signedIn, WinterGiftStatus? s)
        => seasonOn && signedIn && s is { On: true } && (s.Open || s.Claimed);

    /// <summary>The present wiggles: unopened today, ambient loops allowed (stands down while the engine or a
    /// session runs), Gentle visuals off, motion not Off.</summary>
    public static bool ShouldWiggle(WinterGiftStatus? s, bool ambientAllowed, bool gentle, MotionLevel level)
        => s is { On: true, Open: true } && ambientAllowed && !gentle && level != MotionLevel.Off;

    /// <summary>When to ask again: just after the UTC day turns, never later than <see cref="MaxPoll"/>.</summary>
    public static TimeSpan NextPoll(WinterGiftStatus? s)
    {
        if (s == null) return RetryPoll;
        if (!s.On || s.NextInMs <= 0) return MaxPoll;
        var turn = TimeSpan.FromMilliseconds(s.NextInMs) + DayTurnSlack;
        return turn < MaxPoll ? turn : MaxPoll;
    }

    /// <summary>The balance to write for a claim receipt, or null for none (raise only, same account).</summary>
    public static int? WalletAfterClaim(bool sameAccount, WinterGiftClaimOutcome o, int localSp)
    {
        if (!o.Ok || o.Credited <= 0 || o.Sp is not int sp) return null;
        return V2WalletAdoption.Decide(sameAccount, fromBuy: false, sp, localSp, out var next) ? next : null;
    }

    /// <summary>Ask the server at all: signed in, and either the winter look is on or a Year One card may be owed
    /// (the gift days and the weeks after them, whatever the look switch says).</summary>
    public static bool ShouldAsk(bool seasonOn, bool signedIn, DateTime utcNow)
        => signedIn && (seasonOn || YearOneRules.InWindow(utcNow));

    public static bool SignedIn => BackRoomApi.AppIdentity() != null;

    public static bool Visible => ShouldShow(WinterSeason.IsOn, SignedIn, Status);

    public static bool Wiggles => ShouldWiggle(Status, MotionFx.AllowAmbientLoops, Safety.GentleVisuals.On, MotionFx.Level);

    // ------------------------------------------------------------------ the app's one

    /// <summary>Called by the present when it is first mounted. Idempotent.</summary>
    internal static void Start()
    {
        if (_started) return;
        _started = true;
        WinterSeason.Changed += OnSeasonChanged;
        try { if (App.Settings != null) App.Settings.CurrentReplaced += OnAccountMaybeChanged; } catch { }
        try { if (App.ProfileSync != null) App.ProfileSync.ProfileLoaded += (_, _) => OnAccountMaybeChanged(); } catch { }
        Refresh();
    }

    /// <summary>For tests.</summary>
    internal static void UseApi(WinterGiftApi api) => _api = api;

    private static void OnSeasonChanged() => OnUi(() => { Raise(); if (WinterSeason.IsOn && Status == null) Refresh(); });

    private static void OnAccountMaybeChanged() => OnUi(() => { Status = null; YearOne = null; YearOneCardOwed = false; Raise(); Refresh(); });

    /// <summary>Ask the server for today's status (only while the season is on and signed in).</summary>
    public static void Refresh()
    {
        OnUi(async () =>
        {
            if (_fetching) return;
            if (!ShouldAsk(WinterSeason.IsOn, SignedIn, DateTime.UtcNow)) { Schedule(MaxPoll); Raise(); return; }
            _fetching = true;
            try
            {
                var s = await Task.Run(() => _api.StatusAsync());
                if (s != null) Status = s;
                if (s?.YearOne is { } owed) NoteYearOne(owed);
                Schedule(s == null ? RetryPoll : WinterSeason.IsOn ? NextPoll(s) : OffSeasonPoll);
            }
            catch (Exception ex) { App.Logger?.Debug("Winter gift status: {E}", ex.Message); Schedule(RetryPoll); }
            finally { _fetching = false; Raise(); }
        });
    }

    /// <summary>Open today's gift: the server books it, the wallet takes the receipt, the stars fly.</summary>
    public static void Claim()
    {
        OnUi(async () =>
        {
            if (_claiming || Status is not { On: true, Open: true }) return;
            _claiming = true;
            Raise();
            try
            {
                var (o, account) = await Task.Run(() => _api.ClaimAsync());
                if (!o.Ok)
                {
                    App.Logger?.Information("Winter gift claim refused: {Reason}", o.Reason);
                    if (o.Reason == "closed" || o.Reason == "disabled" || o.Reason == "signin") { Status = null; Refresh(); }
                    ClaimFailed?.Invoke(o.Reason ?? "bad");
                    return;
                }
                if (Status is { } cur) Status = cur with { Open = false, Claimed = true };
                // An ordinary day's claim holds no anniversary gift: one whose card was already shown must not turn the
                // holiday card over again, while one still owed (a set earned by subscribing) keeps waiting for its card.
                if (o.YearOne is { } gift && account != null && string.Equals(BackRoomApi.AppIdentity()?.UnifiedId, account, StringComparison.Ordinal))
                    NoteYearOne(gift);
                else if (!YearOneCardOwed)
                    YearOne = null;
                // The jingle first, then the stars (the sounds lane listens).
                try { SeasonCues.RaiseGiftOpened(); } catch { }
                AdoptWallet(account, o);
            }
            catch (Exception ex)
            {
                App.Logger?.Debug("Winter gift claim: {E}", ex.Message);
                ClaimFailed?.Invoke("unreachable");
            }
            finally { _claiming = false; Raise(); }
        });
    }

    /// <summary>The server handed over an anniversary gift whose card it still owes. A card this PC already showed
    /// to this account is not owed again (the server only never heard); the set's grants are asked for at once,
    /// because "Wear them" needs them on this PC.</summary>
    private static void NoteYearOne(YearOnePresent p)
    {
        var account = BackRoomApi.AppIdentity()?.UnifiedId;
        if (account == null) return;
        YearOne = p;
        if (YearOneRules.CardOwed(App.Settings?.Current?.InboxStamps, account, p)) YearOneCardOwed = true;
        else { YearOneCardOwed = false; SendSeen(); }
        try
        {
            if (p.Set && App.Ownership?.IsGranted("cos." + YearOneRules.Frame) != true)
                PrizeCounter.PrizeCounterHostService.RefreshWalletInBackground(force: true);
        }
        catch (Exception ex) { App.Logger?.Debug("Year One grants: {E}", ex.Message); }
    }

    /// <summary>The Year One card is on screen (or its inbox row was waved away): stamped on this PC, and the server
    /// is told so no other device offers it again.</summary>
    public static void YearOneShown()
    {
        OnUi(() =>
        {
            if (YearOne is not { } p) return;
            YearOneCardOwed = false;
            try
            {
                var account = BackRoomApi.AppIdentity()?.UnifiedId;
                if (account != null && App.Settings?.Current is { } s)
                {
                    var stamps = s.InboxStamps;
                    if (ConversionRules.Stamp(stamps, YearOneRules.StampKey, YearOneRules.StampValue(account, p)))
                    {
                        s.InboxStamps = stamps;
                        App.Settings.Save();
                    }
                }
            }
            catch (Exception ex) { App.Logger?.Debug("Year One stamp: {E}", ex.Message); }
            SendSeen();
        });
    }

    private static void SendSeen()
    {
        var api = _api;
        _ = Task.Run(async () =>
        {
            try { await api.SeenAsync().ConfigureAwait(false); }
            catch (Exception ex) { App.Logger?.Debug("Year One seen: {E}", ex.Message); }
        });
    }

    private static void AdoptWallet(string? account, WinterGiftClaimOutcome o)
    {
        if (App.Settings?.Current is not { } s) return;
        // The account is checked AGAIN here: the player may be somebody else by the time the reply lands.
        var same = account != null && string.Equals(BackRoomApi.AppIdentity()?.UnifiedId, account, StringComparison.Ordinal);
        var before = s.SkillPoints;
        if (WalletAfterClaim(same, o, before) is not int next) return;
        SparklesLedger.Write(s, next, SparkleSource.Gift);
        App.Settings.Save();
        SparklePointRewards.PublishCredit(before, next, SparklePointSource.Place);
    }

    private static void Schedule(TimeSpan wait)
    {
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
        catch (Exception ex) { App.Logger?.Debug("Winter gift listener: {E}", ex.Message); }
    }

    private static void OnUi(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d == null) return;
        if (d.CheckAccess()) a(); else d.BeginInvoke(a);
    }
}
