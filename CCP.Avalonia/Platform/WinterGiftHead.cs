using System;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Prizes;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Season;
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
    private static bool _started, _fetching, _claiming;

    /// <summary>The last status the server gave. Null = not asked yet or no answer.</summary>
    internal static WinterGiftStatus? Status { get; private set; }

    internal static bool Claiming => _claiming;

    /// <summary>Something the present shows may have changed. Raised on the UI thread.</summary>
    internal static event Action? Changed;

    /// <summary>The last claim failed (raised on the UI thread with the reason).</summary>
    internal static event Action<string>? ClaimFailed;

    internal static bool SignedIn => BackRoomApi.AppIdentity() != null;

    internal static bool Visible => WinterGiftRules.ShouldShow(WinterSeason.IsOn, SignedIn, Status);

    internal static bool Wiggles => WinterGiftRules.ShouldWiggle(Status,
        WinterSeason.AllowAmbientLoopsProvider?.Invoke() ?? true, GentleVisuals.On, AmbientEnv.Level);

    /// <summary>WPF Start: called by the present when it is first mounted. Idempotent.</summary>
    internal static void Start()
    {
        if (_started) return;
        _started = true;
        WinterSeason.Changed += OnSeasonChanged;
        try { if (CoreSettings.Service is { } svc) svc.CurrentReplaced += OnAccountMaybeChanged; } catch { }
        AccountSeed.ProfileLoaded += OnAccountMaybeChanged;
        Refresh();
    }

    /// <summary>For tests: the wire, and a clean slate between tests.</summary>
    internal static void UseApi(WinterGiftApi api) => _api = api;

    internal static void Reset()
    {
        _timer?.Stop();
        Status = null;
        _fetching = _claiming = false;
    }

    private static void OnSeasonChanged() => OnUi(() => { Raise(); if (WinterSeason.IsOn && Status == null) Refresh(); });

    private static void OnAccountMaybeChanged() => OnUi(() => { Status = null; Raise(); Refresh(); });

    internal static void Refresh() => OnUi(() => _ = RefreshAsync());

    internal static void Claim() => OnUi(() => _ = ClaimAsync());

    /// <summary>WPF Refresh: ask the server for today's status (only while the season is on and signed in).</summary>
    internal static async Task RefreshAsync()
    {
        if (_fetching) return;
        if (!WinterSeason.IsOn || !SignedIn) { Schedule(WinterGiftRules.MaxPoll); Raise(); return; }
        _fetching = true;
        try
        {
            var api = _api;
            var s = await Task.Run(() => api.StatusAsync());
            if (s != null) Status = s;
            Schedule(s == null ? WinterGiftRules.RetryPoll : WinterGiftRules.NextPoll(s));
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
