using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Prizes;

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
    public static readonly TimeSpan MaxPoll = WinterGiftRules.MaxPoll;
    public static readonly TimeSpan RetryPoll = WinterGiftRules.RetryPoll;
    public static readonly TimeSpan DayTurnSlack = WinterGiftRules.DayTurnSlack;

    private static WinterGiftApi _api = new();
    private static DispatcherTimer? _timer;
    private static bool _started, _fetching, _claiming;

    /// <summary>The last status the server gave. Null = not asked yet or no answer.</summary>
    public static WinterGiftStatus? Status { get; private set; }

    public static bool Claiming => _claiming;

    /// <summary>Something the present shows may have changed. Raised on the UI thread.</summary>
    public static event Action? Changed;

    /// <summary>The last claim failed (raised on the UI thread with the reason).</summary>
    public static event Action<string>? ClaimFailed;

    // ------------------------------------------------------------------ pure rules (CCP.Core WinterGiftRules)

    public static bool ShouldShow(bool seasonOn, bool signedIn, WinterGiftStatus? s) => WinterGiftRules.ShouldShow(seasonOn, signedIn, s);

    public static bool ShouldWiggle(WinterGiftStatus? s, bool ambientAllowed, bool gentle, MotionLevel level)
        => WinterGiftRules.ShouldWiggle(s, ambientAllowed, gentle, level);

    public static TimeSpan NextPoll(WinterGiftStatus? s) => WinterGiftRules.NextPoll(s);

    public static int? WalletAfterClaim(bool sameAccount, WinterGiftClaimOutcome o, int localSp)
        => WinterGiftRules.WalletAfterClaim(sameAccount, o, localSp);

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

    private static void OnAccountMaybeChanged() => OnUi(() => { Status = null; Raise(); Refresh(); });

    /// <summary>Ask the server for today's status (only while the season is on and signed in).</summary>
    public static void Refresh()
    {
        OnUi(async () =>
        {
            if (_fetching) return;
            if (!WinterSeason.IsOn || !SignedIn) { Schedule(MaxPoll); Raise(); return; }
            _fetching = true;
            try
            {
                var s = await Task.Run(() => _api.StatusAsync());
                if (s != null) Status = s;
                Schedule(s == null ? RetryPoll : NextPoll(s));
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
