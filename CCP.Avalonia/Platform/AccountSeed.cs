using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Net.Http;
using Avalonia.Threading;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services.Startup;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Super;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Avalonia.Platform;

/// <summary>Seeds <see cref="CoreAccount"/> from Core's <see cref="ProviderSubscription"/>s and <see cref="DiscordAccount"/>,
/// tokens via CoreSecrets. FAIL CLOSED: a provider that cannot be built seeds nothing; CoreAccount turns a throw into "no".
/// Cloud load (unit 6), then the known-fields-only push and heartbeat (unit 7c, Core <see cref="SyncPush"/>); no Rich Presence.</summary>
internal static class AccountSeed
{
    internal static ProviderSubscription? Patreon { get; private set; }
    internal static ProviderSubscription? SubscribeStar { get; private set; }
    internal static DiscordAccount? Discord { get; private set; }
    internal static Func<MainShellWindow?> RecoveryShell = () => MainShellWindow.Current;

    /// <summary>True when the last <see cref="Seed"/> granted the local sandbox whitelist (see
    /// <see cref="SandboxWhitelistRequested"/>). Always false in a Release build.</summary>
    internal static bool SandboxWhitelisted { get; private set; }

    /// <summary>Decision 2026-10-12 (docs/avalonia-decisions.html): a sandboxed DEBUG run (CCP_USERDATA_DIR honoured,
    /// so SandboxNet is active and there is no network or real account) with CCP_SANDBOX_WHITELIST=1 is treated as a
    /// whitelisted account: premium + Lab, as the server whitelist would grant. Only `kc start` sets the variable;
    /// headless tests do not, so they keep testing the gates. Release builds compile this out: shipped builds keep the paywall.</summary>
    internal static bool SandboxWhitelistRequested()
    {
#if DEBUG
        return SandboxNet.Active && Environment.GetEnvironmentVariable("CCP_SANDBOX_WHITELIST") == "1";
#else
        return false;
#endif
    }

    /// <param name="make">Tests only: builds the provider for a prefix.</param>
    /// <param name="makeDiscord">Tests only: builds the Discord account.</param>
    /// <param name="intakePass">Tests only: isolates the entitlement subscriptions.</param>
    internal static bool Seed(Func<string, ProviderSubscription>? make = null, Func<ProviderSubscription, DiscordAccount>? makeDiscord = null,
        IntakePassService? intakePass = null)
    {
        LastKnownUnifiedId = null;
        PrizeOwnership.Seed();
        make ??= prefix => new ProviderSubscription(prefix);
        makeDiscord ??= peer => new DiscordAccount(() => peer);
        ProviderSubscription patreon, substar;
        DiscordAccount discord;
        try { patreon = make("patreon"); substar = make("substar"); discord = makeDiscord(patreon); }
        catch (Exception ex)
        {
            Log.Warning(ex, "Account providers unavailable: signed out, no entitlement");
            return false;
        }
        (Patreon, SubscribeStar, Discord) = (patreon, substar, discord);
        Services.GoonGame.GoonAvatarCache.OwnDiscordProvider = () => (discord.IsAuthenticated && !string.IsNullOrEmpty(discord.UserId), discord.Avatar, discord.GetAvatarUrl(128));
        BindSuperTierEvents(patreon, substar);
        // New providers, new reading state: no lower reading waiting for its second look, no focus read throttled.
        (Readings, FocusRefresh, _lastLowerLogged) = (new EntitlementReadings(), new EntitlementTierMonitor(), null);
        patreon.PeerDisplayName = () => discord.CustomDisplayName; // WPF PatreonService

        // WPF App.IsLoggedIn / UserDisplayName / the PatreonService gates.
        CoreAccount.IsLoggedInProvider = () => patreon.IsAuthenticated || discord.IsAuthenticated
            || substar.IsAuthenticated || !string.IsNullOrEmpty(CoreAccount.UnifiedUserId);
        CoreAccount.DisplayNameProvider = () =>
        {
            var s = CoreSettings.Current;
            if (s.OfflineMode && !string.IsNullOrWhiteSpace(s.OfflineUsername)) return s.OfflineUsername;
            return s.UserDisplayName ?? patreon.DisplayName ?? discord.CustomDisplayName ?? discord.DisplayName ?? substar.DisplayName;
        };
        SandboxWhitelisted = SandboxWhitelistRequested();
        var sandbox = SandboxWhitelisted;
        CoreAccount.IsWhitelistedProvider = () => sandbox || patreon.IsWhitelisted;
        CoreAccount.CurrentTierProvider = () => patreon.CurrentTier;
        CoreAccount.PatreonAccessTokenProvider = () => patreon.GetAccessToken(); // WPF App.xaml.cs:671
        CoreAccount.HasPremiumAccessProvider = () => sandbox || ProviderSubscription.HasPremiumAccess(patreon, substar, CoreSettings.Current);
        CoreAccount.HasLabAccessProvider = () => sandbox || ProviderSubscription.HasLabAccess(patreon, substar, CoreSettings.Current);
        // WPF App.xaml.cs:487-488: TierGate's seam reads the same gates (Patreon.HasPremiumAccess there).
        CoreEntitlement.HasPremiumProvider = () => CoreAccount.HasPremiumAccess;
        CoreEntitlement.HasLabProvider = () => CoreAccount.HasLabAccess;
        CoreProgram.HasPremiumProvider = () => CoreAccount.HasPremiumAccess; // WPF App.xaml.cs:426
        // WPF App.xaml.cs:561-562 (ProfileSync rename/delete), with its "no unified id" precondition.
        CoreAccount.ChangeDisplayNameProvider = name => CoreSettings.Current.UnifiedId is { Length: > 0 } id
            ? NewV2().ChangeDisplayNameAsync(id, name) : null;
        CoreAccount.DeleteAccountProvider = () => CoreSettings.Current.UnifiedId is { Length: > 0 } id
            ? NewV2().DeleteAccountAsync(id) : null;
        // WPF App.xaml.cs:416-419: contract D's swap seams, one owner (MergedAccountRecoveryHead).
        MergedAccountRecoveryHead.Seed();
        // WPF ProfileSyncService.HandleUnauthorizedAsync (StartHeartbeat on success) / TryProviderRevalidateAsync.
        AuthRecovery.Recovered = () => { if (Sync is { Loaded: true } sync) sync.StartHeartbeat(); };
        AuthRecovery.ProviderRevalidate = async () =>
        {
            if (patreon.IsAuthenticated) { await patreon.ValidateSubscriptionAsync(forceRefresh: true); return true; }
            if (discord.IsAuthenticated) { await discord.ValidateAndRefreshUserAsync(forceRefresh: true); return true; }
            return false;   // invite-code / email sessions have no provider to mint from
        };
        // WPF App.xaml.cs:3124: the weekly intake pass re-evaluates (and refunds a pre-premium spend)
        // on either provider's TierChanged. Here, because this is where the providers now exist.
        (intakePass ?? App.IntakePass).AttachEntitlementSources(
            h => { patreon.TierChanged += h; substar.TierChanged += h; },
            h => { patreon.TierChanged -= h; substar.TierChanged -= h; });
        return true;
    }

    private static Action? _attachSuperTierEvents, _detachSuperTierEvents;

    private static void BindSuperTierEvents(ProviderSubscription patreon, ProviderSubscription substar)
    {
        _detachSuperTierEvents?.Invoke();
        _attachSuperTierEvents = _detachSuperTierEvents = null;
        SuperAccess.TierEventsHooked = false;
        // WPF App.xaml.cs:560: a tier or identity change refreshes every Super lane.
        SuperAccess.TierEventsHook = raiseAll =>
        {
            EventHandler<PatreonTier> tier = (_, _) => raiseAll();
            EventHandler identity = (_, _) => raiseAll();
            _attachSuperTierEvents = () => { patreon.TierChanged += tier; substar.TierChanged += tier; CoreAccount.UnifiedIdentityChanged += identity; };
            _detachSuperTierEvents = () => { patreon.TierChanged -= tier; substar.TierChanged -= tier; CoreAccount.UnifiedIdentityChanged -= identity; };
            _attachSuperTierEvents();
            return true;
        };
        SuperAccess.HookTierEvents();
    }

    // A test can borrow the account seed without leaving its subscriptions or latch behind.
    internal static Action CaptureSuperTierEvents()
    {
        var attach = _attachSuperTierEvents;
        var detach = _detachSuperTierEvents;
        var hook = SuperAccess.TierEventsHook;
        var hooked = SuperAccess.TierEventsHooked;
        return () =>
        {
            _detachSuperTierEvents?.Invoke();
            attach?.Invoke();
            _attachSuperTierEvents = attach;
            _detachSuperTierEvents = detach;
            SuperAccess.TierEventsHook = hook;
            SuperAccess.TierEventsHooked = hooked;
        };
    }

    /// <summary>WPF App.ReauthenticateAfterMergedSwapAsync: mint a fresh token from an existing provider.</summary>
    internal static Task<bool> ReauthenticateAfterMergedSwapAsync() => MergedAccountRecoveryHead.ReauthenticateAsync();

    /// <summary>WPF App.xaml.cs:844 + MainWindow.Login.cs:354 (_lastKnownUnifiedId): the stored unified id at launch,
    /// refreshed on every logout, kept after an expired session clears it, so a later sign-in to a different account still wipes the old account's local progression (LoginDialog.ClearIfOtherAccount).</summary>
    internal static string? LastKnownUnifiedId { get; set; }

    /// <summary>WPF App.xaml.cs:2267 restore: the unified id persisted from the previous session. Unlike WPF,
    /// only when something can still prove it (an auth token, or a signed-in provider): with no Secret Service
    /// the token is gone after a restart, so the identity is not restored except for a pending merged swap.</summary>
    internal static void RestoreSession()
    {
        var id = CoreSettings.Current.UnifiedId;
        if (string.IsNullOrEmpty(id)) return;
        LastKnownUnifiedId = id; // WPF App.xaml.cs:2073, taken before session validation can clear the stored id
        if (!CoreSettings.Current.MergedSignInPending && string.IsNullOrEmpty(CoreSettings.Current.AuthToken)
            && Patreon?.IsAuthenticated != true && Discord?.IsAuthenticated != true && SubscribeStar?.IsAuthenticated != true)
        {
            ProfileEquipSync.ExpireAccount(id);
            Log.Information("Stored UnifiedUserId not restored: no auth token and no signed-in provider");
            return;
        }
        CoreAccount.UnifiedUserId = id;
        Log.Information("Restored UnifiedUserId from settings: {Id}", id);
    }

    /// <summary>WPF App.ValidateRestoredSessionAsync (Core <see cref="V2AuthService.ValidateRestoredSessionAsync"/>), run after
    /// the providers validated, then the cloud profile load that follows it. WPF's provider init paths load the profile when
    /// a provider authenticated, and this path loads it when the session validated; either way it loads here.</summary>
    /// <param name="v2">Tests only.</param>
    internal static async Task ValidateRestoredSessionAsync(V2AuthService? v2 = null)
    {
        var id = CoreAccount.UnifiedUserId;
        var settings = CoreSettings.Current;
        var sync = Sync;
        var session = sync?.SessionVersion;
        bool SameSession() => ReferenceEquals(settings, CoreSettings.Current) && !settings.OfflineMode
            && CoreAccount.UnifiedUserId == id && ReferenceEquals(sync, Sync) && sync?.SessionVersion == session;
        if (string.IsNullOrEmpty(id) || settings.UnifiedId != id || !SameSession()) return;
        // A pending merge: a provider mints the token (WPF App.xaml.cs:4690,4757); when none can, restore-session does (WPF :4805).
        var unproven = CoreSettings.Current.MergedSignInPending && !await MergedAccountRecoveryHead.ReauthenticateAsync();
        if (!SameSession() || settings.UnifiedId != id) return;
        await RestoreAndLoadAsync(v2 ?? NewV2(), id, settings, sync, SameSession, unproven, retry: true);
    }

    /// <summary>The restore answered nothing useful (no network yet, a wifi page, a busy server). Row B240: the whole
    /// step runs again, not only the profile read, else the session would sync nothing until the next launch.</summary>
    private static async Task RetryRestoreAsync(V2AuthService v2, string id, AppSettings settings, SyncPush sync, Func<bool> sameSession, bool unproven)
    {
        var token = settings.AuthToken;
        for (var delay = 1; ; delay = Math.Min(delay * 2, 60))
        {
            await Task.Delay(TimeSpan.FromSeconds(delay * (0.8 + Random.Shared.NextDouble() * 0.4)));
            if (!sameSession() || sync.Loaded || settings.UnifiedId != id || settings.AuthToken != token) return;
            if (await RestoreAndLoadAsync(v2, id, settings, sync, sameSession, unproven, retry: false) == V2AuthService.RestoreOutcome.Kept) continue;
            if (sync.Loaded && sameSession()) sync.Nudge("after session recovery");
            return;
        }
    }

    private static async Task<V2AuthService.RestoreOutcome> RestoreAndLoadAsync(V2AuthService v2, string id, AppSettings settings,
        SyncPush? sync, Func<bool> SameSession, bool unproven, bool retry)
    {
        var outcome = V2AuthService.RestoreOutcome.Validated;
        // If a provider already authenticated, it validated the session (and owns the load in WPF).
        if (unproven || (Patreon?.IsAuthenticated != true && Discord?.IsAuthenticated != true))
        {
            Log.Information("Validating restored session");
            outcome = await v2.ValidateRestoredSessionAsync(id, SameSession);
            // Anything but Kept from here on: the session is another one now, so nobody may try this one again.
            if (!SameSession()) return V2AuthService.RestoreOutcome.Cleared;
            if (outcome == V2AuthService.RestoreOutcome.Cleared && settings.UnifiedId == null)
            {
                ProfileEquipSync.ExpireAccount(id);
                CoreAccount.UnifiedUserId = null;
                settings.MergedSignInPending = false;
                CoreSettings.Save();
            }
            if (outcome == V2AuthService.RestoreOutcome.TokenCleared && ProfileEquipSync.StudioAccount == null)
            {
                ProfileEquipSync.ExpireAccount(id);
                CoreSettings.Save(suppressCloudBackup: true);
            }
            if (outcome == V2AuthService.RestoreOutcome.Kept && retry && sync is { Loaded: false } && settings.UnifiedId == id)
                _ = RetryRestoreAsync(v2, id, settings, sync, SameSession, unproven);
            if (outcome != V2AuthService.RestoreOutcome.Validated) return outcome;
            if (settings.UnifiedId != id) return outcome;
            if (unproven && !string.IsNullOrEmpty(CoreSettings.Current.AuthToken)) { CoreSettings.Current.MergedSignInPending = false; CoreSettings.Save(); }
        }
        // Unlike a new sign-in, a restored session had no second chance to start the heartbeat
        // or refresh paid access when the first profile GET timed out. Keep read-before-write.
        var token = settings.AuthToken;
        var transient = false;
        if (await LoadProfileAsync(v2, () => transient = true) || !transient || sync == null || sync.Loaded
            || !SameSession() || settings.UnifiedId != id || string.IsNullOrEmpty(token) || settings.AuthToken != token) return outcome;
        Log.Information("[Entitlement] Restored profile read interrupted, scheduling recovery");
        _ = RetryProfileReadAsync(sync, id, sync.SessionVersion, v2);
        return outcome;
    }

    /// <summary>
    /// WPF ProfileSyncService.LoadProfileAsync's V2 read-before-write (ReadServerProfileBeforePushAsync), READ-ONLY:
    /// GET /v2/user/profile, follow the curve epoch, offer a tier rise, adopt take-higher (Core <see cref="ProfileAdopt"/>).
    /// Then, as WPF LoadProfileAsync does after the read, the heartbeat and the push (<see cref="Sync"/>; unseeded = none).
    /// </summary>
    /// <param name="v2">Tests only.</param>
    internal static Task<bool> LoadProfileAsync(V2AuthService? v2 = null) => LoadProfileAsync(v2, null);

    private static async Task<bool> LoadProfileAsync(V2AuthService? v2, Action? transientFailure)
    {
        var uid = CoreSettings.Current.UnifiedId;
        var settings = CoreSettings.Current;
        var questsReset = false;
        try
        {
            questsReset = ClaimLocalQuests(uid);
            if (!await LoadProfileCoreAsync(v2 ?? NewV2(), transientFailure) || CoreSettings.Current.UnifiedId != uid) return false;
            LoadedProfileUid = uid;
            ProfileLoaded?.Invoke();
            return true;
        }
        catch (Exception ex)
        {
            // Fire-and-forget from the login dialog and inside an async void Post at startup: never throw.
            Log.Warning(ex, "Profile load failed");
            return false;
        }
        finally
        {
            // WPF MainWindow.Login.cs:189-195: a wiped quest file is generated after the load, even a failed one,
            // and never for a replacement session.
            if (questsReset && ReferenceEquals(settings, CoreSettings.Current) && settings.UnifiedId == uid)
            {
                try { App.Quests?.CheckAndGenerateQuests(); }
                catch (Exception ex) { Log.Warning(ex, "Quest generation after an account switch failed"); }
            }
        }
    }

    /// <summary>WPF ProfileSyncService.cs:828-833 (restack b164, #3916): the local quest file is checked against its
    /// owner before any cloud read, so another account's quest progress never carries over. True when it was wiped.</summary>
    internal static bool ClaimLocalQuests(string? uid)
    {
        if (string.IsNullOrEmpty(uid) || CoreSettings.Current.OfflineMode || App.Quests is not { } quests) return false;
        var owner = quests.Progress.OwnerUnifiedId;
        quests.EnsureOwnedBy(uid);
        return !string.IsNullOrEmpty(owner) && owner != uid;
    }

    // WPF MainWindow.Login.cs:155-187. The failed-read fallback has its own guards.
    internal static async Task PostLoginAsync(Func<Task<bool>>? load = null, AchievementEngine? achievements = null)
    {
        var uid = CoreSettings.Current.UnifiedId;
        Sync?.StartHeartbeat();
        await Task.Delay(500);
        if (CoreSettings.Current.UnifiedId != uid || string.IsNullOrEmpty(uid)) return;
        achievements ??= App.Achievements;
        if (achievements != null) achievements.SuppressPopups = true;
        try
        {
            load ??= () => LoadProfileAsync();
            var loaded = await load();
            if (!loaded && CoreSettings.Current.UnifiedId == uid)
                loaded = await load();
            // WPF Login.cs:170-181 calls sync even after a failed read.
            if (CoreSettings.Current.UnifiedId == uid && Sync is { } sync)
            {
                if (loaded || sync.Loaded) await sync.PushAsync("after login");
                else
                {
                    var session = sync.SessionVersion;
                    await sync.PushAfterFailedReadAsync();
                    _ = RetryProfileReadAsync(sync, uid, session);
                }
            }
        }
        finally
        {
            if (achievements != null) achievements.SuppressPopups = false;
        }
    }

    private static async Task RetryProfileReadAsync(SyncPush sync, string uid, int session, V2AuthService? restored = null)
    {
        var settings = CoreSettings.Current;
        var token = settings.AuthToken;
        var delay = 1;
        while (ReferenceEquals(Sync, sync) && sync.SessionVersion == session && !sync.Loaded
            && ReferenceEquals(CoreSettings.Current, settings) && settings.UnifiedId == uid && !settings.OfflineMode)
        {
            await Task.Delay(TimeSpan.FromSeconds(delay));
            if (!ReferenceEquals(Sync, sync) || sync.SessionVersion != session || sync.Loaded
                || !ReferenceEquals(CoreSettings.Current, settings) || settings.UnifiedId != uid || settings.OfflineMode) return;
            if (restored != null && (settings.AuthToken != token || CoreAccount.UnifiedUserId != uid)) return;
            var transient = false;
            if (await LoadProfileAsync(restored, () => transient = true))
            {
                if (ReferenceEquals(Sync, sync) && sync.SessionVersion == session && settings.UnifiedId == uid)
                    sync.Nudge("after profile recovery");
                return;
            }
            if (restored != null && !transient) return;
            delay = Math.Min(delay * 2, 60);
        }
    }

    /// <summary>The sync configuration used by desktop startup and account tests.</summary>
    internal static SyncPush NewSync(Func<IEnumerable<string>?> unlocked, Func<bool> running, HttpMessageHandler? http = null)
        => new(unlocked, running, http, Views.Windows.MainShellWindow.SanitizeOwnWardrobe)
        {
            // A minutes lift rebaselines the day log once, through ProfileAdopt.ConditioningMinutesLifted
            // (RebaselineDayLogAfterCloudMerge), for the profile read and the sync reply alike.
            ApplyLoginStreak = stats => LoginStreakHead.ProfileLoaded(CoreSettings.Current.UnifiedId!, stats),
            ResetDailyQuest = () => App.Quests?.ForceRegenerateDailyQuest(),
            ResetWeeklyQuest = () => App.Quests?.ForceRegenerateWeeklyQuest(),
            // WPF ProfileSyncService.cs:1574-1610,2031-2051: the lifetime stats block both ways.
            StatsEngine = () => App.Achievements,
            ResolveStreakBreak = (engine, settings, id) => LoginStreakHead.Resolve(engine, settings),
            StatsQuests = () => App.Quests,
            StatsDayLog = () => App.FeatureDayLog,
            Prizes = PrizeOwnership.Feed,
            // WPF ProfileSyncService.cs:2099-2118: cloud achievements are restored silently (restack b164, #3712).
            RestoreAchievements = ids => App.Achievements?.RestoreCloudAchievements(ids),
            // WPF ProfileSyncService.cs:1983-1994: sync whitelist enables Patreon/Lab access for non-Patreon logins.
            WhitelistGranted = () => Patreon?.SetWhitelistStatus(true),
            SyncProgressionChanged = () => ProfileLoaded?.Invoke(),
            ReceiptReceived = PrizeOwnership.SyncReceipt,
            Countdown = App.DescentCountdown,
            DescentReader = App.Descent,
            // WPF DescentMigrationService.RaiseStageCeremonyDue (:421-440): the companion carries the moment,
            // scripted copy, no sound, no AI badge.
            StageCeremonyDue = stage => Views.AvatarTube.AvatarTubeWindow.Live?.GigglePriority(
                StageDripLine(stage), playSound: false, aiGenerated: false),
        };

    /// <summary>WPF DescentMigrationService.cs:432-434, verbatim: the line is English in every language there,
    /// so it is here too (2026-12-09, owner 1 to 1).</summary>
    internal static string StageDripLine(int stage) =>
        $"Stage {ConditioningControlPanel.Services.Descent.DescentStageCopy.RomanNumeral(stage)}. You walked this once already. Walk it again with me.";

    /// <summary>The push, seeded by the app at startup only: unseeded (every test that does not set it) nothing is pushed.</summary>
    internal static SyncPush? Sync;

    // Capture before the first dialog or network request. The settings instance
    // can survive a logout, and the same account can sign back in during a wait.
    internal static Func<bool> CaptureSession()
    {
        var settings = CoreSettings.Current;
        var id = settings.UnifiedId;
        var active = CoreAccount.UnifiedUserId;
        var sync = Sync;
        var version = sync?.SessionVersion;
        return () => ReferenceEquals(settings, CoreSettings.Current) && settings.UnifiedId == id
            && CoreAccount.UnifiedUserId == active && ReferenceEquals(sync, Sync) && sync?.SessionVersion == version;
    }

    /// <summary>WPF ProfileSyncService.ProfileLoaded: a profile load succeeded (the welcome-back sheet's second look).</summary>
    internal static event Action? ProfileLoaded;
    internal static string? LoadedProfileUid; // WPF ProfileSync.HasLoadedProfile, scoped to this account

    /// <summary>Tests only: the client every default-path load and restore uses.</summary>
    internal static Func<V2AuthService> NewV2 = () => new V2AuthService();

    /// <summary>A confirmed reading ended a grace window: the same repaint as a tier change, with no
    /// celebration, which is why it is not TierChanged (WPF EntitlementTierSync.GraceClosed).</summary>
    internal static event Action? GraceClosed;

    /// <summary>WPF EntitlementTierSync.TierRaised: a live rise, with the new tier (1 or 2), raised BEFORE the
    /// provider's TierChanged so the shell can arm the immediate card and the profile-bubble fanfare.</summary>
    internal static event Action<int>? TierRaised;

    /// <summary>WPF EntitlementTierSync.ReadingApplied: raised after a reading moved the lower tier the server
    /// reported (<c>ServerTierSeen</c> stored or cleared again), for the lapse rows. A close raises
    /// <see cref="GraceClosed"/> instead.</summary>
    internal static event Action? TierReadingApplied;

    /// <summary>Tests only: the clock every reading and the focus throttle read.</summary>
    internal static Func<DateTime> UtcNow = () => DateTime.UtcNow;

    private static EntitlementReadings Readings = new();
    private static int? _lastLowerLogged;

    /// <summary>WPF EntitlementTierSync.OnAppFocused's throttle (20 s, one read at a time). Core keeps only the
    /// throttle: the reading it fetches lands through <see cref="ApplyTierReading"/> like every other.</summary>
    private static EntitlementTierMonitor FocusRefresh = new();

    /// <summary>
    /// WPF EntitlementTierSync.OnAppFocused + RefreshAsync: the shell came to the front, so the profile is read
    /// again (at most once per <see cref="EntitlementTierMonitor.FocusCheckGap"/>, one read in flight) and its
    /// effective_tier goes through <see cref="ApplyTierReading"/>: a rise unlocks now, a lower reading starts or
    /// confirms the grace close, exactly as the profile load and the heartbeat do; then its Patreon fields go
    /// through <see cref="ApplyPatreonReading"/>. Buy on the site, click back into the app, unlocked about a
    /// second later. Call on the UI thread; never throws.
    /// </summary>
    /// <param name="v2">Tests only.</param>
    internal static async Task OnAppFocusedAsync(V2AuthService? v2 = null)
    {
        try
        {
            await FocusRefresh.OnAppFocusedAsync(CoreSettings.Current, UtcNow(), async id =>
            {
                var node = await (v2 ?? NewV2()).GetUserProfileNodeAsync(id);
                // A late answer for an account that signed out or switched while it ran lands nowhere.
                if (node == null || CoreSettings.Current.UnifiedId != id) return;
                ApplyTierReading(EntitlementTierRule.ParseTier(node["effective_tier"]), "focus");
                ApplyPatreonReading(PatreonActiveRule.Parse(node), "focus");
                ApplyProfileExtras(ConditioningControlPanel.Services.Startup.Conversion.ProfileExtras.Parse(node));
            });
        }
        catch (Exception ex) { Log.Debug("[Entitlement] focus refresh failed: {Error}", ex.Message); }
    }

    /// <summary>Raised on the UI thread after a focus read's conversion fields were applied (the member hello row).</summary>
    internal static event Action? ProfileExtrasApplied;

    /// <summary>WPF EntitlementTierSync.RefreshAsync -> ProfileExtras.Apply: the same focus read carries the free
    /// member flag, paid_until and post grants (no second request). Only what the server sent moves; a change saves
    /// and re-reads the Daily Gift. Never throws.</summary>
    internal static void ApplyProfileExtras(ConditioningControlPanel.Services.Startup.Conversion.ProfileExtrasReading? reading)
    {
        try
        {
            var s = CoreSettings.Current;
            if (reading == null || string.IsNullOrEmpty(s.UnifiedId) || string.IsNullOrEmpty(s.AuthToken)) return;
            if (ConditioningControlPanel.Services.Startup.Conversion.ProfileExtras.Apply(s, reading))
            {
                CoreSettings.Save();
                App.DailyFree?.NotifyInputsChanged();
            }
            ProfileExtrasApplied?.Invoke();
        }
        catch (Exception ex) { Log.Debug("[Entitlement] profile extras failed: {Error}", ex.Message); }
    }

    /// <summary>WPF EntitlementTierSync.OfferPatreon: a fresh server Patreon confirmation (patreon_is_active +
    /// patreon_confirmed_at) re-stamps the 14-day grace from that moment, whatever the tier verdict said, so a
    /// Discord sign-in patron keeps access. It only ever lengthens a window, so it can never end access; the
    /// tier path above owns every lowering. Never throws.</summary>
    internal static void ApplyPatreonReading(PatreonActiveReading? reading, string source)
    {
        try
        {
            var s = CoreSettings.Current;
            if (reading == null || string.IsNullOrEmpty(s.UnifiedId) || string.IsNullOrEmpty(s.AuthToken)) return;
            var before = EffectiveTierNow();
            if (!PatreonActiveRule.Restamp(s, reading, UtcNow())) return;
            Log.Information("[Entitlement] {Source}: Patreon confirmed active at {At:u}, grace now {Until:u}",
                source, reading.ConfirmedAtUtc, s.PatreonPremiumValidUntil);
            CoreSettings.Save();
            // Access came back (a lapsed grace): the same repaint a rise gets.
            var after = EffectiveTierNow();
            if (after <= before) return;
            CheckoutWatch.Disarm();   // WPF EntitlementTierSync.OfferPatreon
            Patreon?.NotifyEntitlementRaised(after >= 2 ? Models.PatreonTier.Level2 : Models.PatreonTier.Level1);
        }
        catch (Exception ex) { Log.Debug("[Entitlement] patreon reading failed ({Source}): {Error}", source, ex.Message); }
    }

    /// <summary>WPF EntitlementTierSync.HoldGraceClose: the window closes after a session or a game,
    /// never during, because a close switches premium features off. Anything unreadable holds.</summary>
    private static bool HoldGraceClose()
    {
        try
        {
            return CoreSession.IsSessionRunning || CoreEngine.IsRunning || LockdownService.Current?.IsActive == true
                || Views.Windows.PanicSurfaces.AnyOwnsTheScreen();
        }
        catch { return true; }
    }

    /// <summary>WPF EntitlementTierSync.EffectiveTierNow: 2 Prime, 1 Basic (an invite week is not a plan), else 0.</summary>
    private static int EffectiveTierNow()
    {
        if (CoreAccount.HasLabAccess) return 2;
        return CoreAccount.HasPremiumAccess && !ProviderSubscription.IsInviteWeekOnly(Patreon, SubscribeStar, CoreSettings.Current) ? 1 : 0;
    }

    // A queued heartbeat can arrive after logout or a new sign-in, even for the same id.
    internal static void ApplyHeartbeatTier(string id, string? token, string body)
    {
        var s = CoreSettings.Current;
        if (s.OfflineMode || s.UnifiedId != id || string.IsNullOrEmpty(token) || s.AuthToken != token) return;
        ApplyTierReading(EntitlementTierRule.ParseHeartbeatTier(body), "heartbeat");
        // WPF ProfileSyncService.cs:836-845: the same body also feeds the clean-ledger adopt and the invite week.
        if (ProfileAdopt.ParseHeartbeatProgression(body) is { } p)
            App.AdoptServerProgression(p.Level, p.TotalXp, p.Season, null, () => MainShellWindow.Current);
        ApplyHeartbeatInviteGrant(Services.Invites.InviteRules.ParseHeartbeatGrant(body));
    }

    /// <summary>WPF InviteGrantSync.ApplyOnUi: a week redeemed on another device opens here; an already
    /// recorded week still gets its end-of-week timer.</summary>
    private static void ApplyHeartbeatInviteGrant(DateTime? grantUntilUtc)
    {
        var s = CoreSettings.Current;
        if (!Services.Invites.InviteRules.ApplyGrant(s, grantUntilUtc, DateTime.UtcNow))
        {
            if (grantUntilUtc != null && !Views.Controls.Invites.InvitePanel.ExpiryArmed) Views.Controls.Invites.InvitePanel.ArmExpiry();
            return;
        }
        Log.Information("[Invites] heartbeat: invite week opens premium until {Until:u}", s.InviteGrantUntil);
        CoreSettings.Save();
        Views.Controls.Invites.InvitePanel.ArmExpiry();
        Patreon?.NotifyEntitlementRaised(PatreonTier.Level1);
    }

    /// <summary>WPF EntitlementTierSync.ApplyOnUi: THE one server tier reading path of this head, from the
    /// profile load, a heartbeat or the focus refresh. A rise unlocks, a tier renews its grace, and the same
    /// lower reading 90 s later closes it. Never throws.</summary>
    internal static void ApplyTierReading(int? serverTier, string source)
    {
        try
        {
            var s = CoreSettings.Current;
            // WPF ApplyOnUi: any reading with a tier, for a signed-in account, is the server's answer this run.
            if (serverTier.HasValue && !string.IsNullOrEmpty(s.UnifiedId) && !string.IsNullOrEmpty(s.AuthToken))
                EntitlementRefresh.NoteAnswered(s.UnifiedId);
            var before = EffectiveTierNow();
            var seenBefore = s.ServerTierSeen;
            var reading = Readings.Apply(s, serverTier, HoldGraceClose, UtcNow());
            if (reading.Dirty) CoreSettings.Save();
            if (s.ServerTierSeen != seenBefore && !reading.Closed)
            {
                try { TierReadingApplied?.Invoke(); }
                catch (Exception ex) { Log.Debug("[Entitlement] reading listener failed: {Error}", ex.Message); }
            }
            // WPF: a lower reading keeps the stored tier for its second look (and while a session or a game
            // holds the close); logged once per value.
            if (reading.Verdict == EntitlementVerdict.Lower && !reading.Closed && _lastLowerLogged != serverTier)
            {
                _lastLowerLogged = serverTier;
                Log.Information("[Entitlement] {Source}: server tier {Server} below stored {Local}", source, serverTier, s.PatreonTier);
            }
            if (reading.Rose || reading.Closed) _lastLowerLogged = null;
            if (reading.Closed)
            {
                Log.Information("[Entitlement] {Source}: server tier {Server} closed the grace window", source, serverTier);
                GraceClosed?.Invoke();
                return;
            }
            // A rise, or a renewal that brought back a lapsed window: the doors have to repaint.
            var after = EffectiveTierNow();
            if (!reading.Rose && after <= before) return;
            var tier = reading.Rose ? serverTier!.Value : after;
            Log.Information("[Entitlement] {Source}: access now tier {Tier}", source, tier);
            if (reading.Rose)
            {
                // A new purchase: the rise's own fanfare, before TierChanged lands (WPF EntitlementTierSync).
                try { TierRaised?.Invoke(tier); }
                catch (Exception ex) { Log.Warning(ex, "[Entitlement] TierRaised handler failed"); }
            }
            Patreon?.NotifyEntitlementRaised(tier >= 2 ? Models.PatreonTier.Level2 : Models.PatreonTier.Level1);
        }
        catch (Exception ex) { Log.Warning(ex, "[Entitlement] apply failed ({Source})", source); }
    }

    // A pending migration owns its ledger until the sync ack, also across login/reload.
    internal static void ApplyLoginUserData(ConditioningControlPanel.Models.AppSettings s, V2AuthService.V2User user, string? token, DateTime now)
    {
        if (ConditioningControlPanel.Services.Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice))
        {
            var highest = s.HighestLevelEver;
            V2AuthService.ApplyIdentity(s, user, token);
            s.HighestLevelEver = Math.Max(highest, s.HighestLevelEver);
            EntitlementTierRule.ExtendGrace(s, user.PatreonTier, now);
        }
        else ProfileAdopt.ApplyUserData(s, user, token, now);
    }

    private static async Task<bool> LoadProfileCoreAsync(V2AuthService v2, Action? transientFailure)
    {
        var s = CoreSettings.Current;
        var id = s.UnifiedId;
        var syncAtRead = Sync;
        var session = syncAtRead?.SessionVersion;
        ProfileEquipSync.PrepareAccount(id);
        if (s.OfflineMode || string.IsNullOrEmpty(id)) return false;
        PrizeOwnership.Feed.NoteAccount(id);
        var streakGeneration = LoginStreakHead.ProfileGeneration;
        var tokenAtRead = s.AuthToken;
        var accountAtRead = CoreAccount.UnifiedUserId;
        bool CurrentRead() => ReferenceEquals(s, CoreSettings.Current) && s.UnifiedId == id && !s.OfflineMode
            && s.AuthToken == tokenAtRead && CoreAccount.UnifiedUserId == accountAtRead
            && streakGeneration == LoginStreakHead.ProfileGeneration
            && ReferenceEquals(Sync, syncAtRead) && syncAtRead?.SessionVersion == session;
        var user = await v2.GetUserProfileAsync(id, transientFailure, CurrentRead);
        if (user == null)
        {
            Log.Warning("Profile load failed, cached access tier {Tier}, Studio premium gate={Premium}",
                EffectiveTierNow(), TierGate.HasPremium);
            return false;
        }
        // The request may finish after logout or an account/settings switch (or a streak profile clear).
        if (!CurrentRead()) return false;
        // WPF ProfileSyncService: the profile read seeds ownership before the garage opens (#3854).
        PrizeOwnership.Feed.Apply(id, user.UnifiedId, user.Prizes, "V2 profile");
        LoginStreakHead.ProfileLoaded(id, user.Stats);
        ProfileAdopt.ApplyCurveEpoch(s, user.CurveEpoch);
        ApplyTierReading(EntitlementTierRule.ParseTier(user.EffectiveTierRaw), "profile");
        // WPF ProfileSyncService read-before-write: the Patreon confirmation keeps a Discord sign-in's grace alive.
        ApplyPatreonReading(new PatreonActiveReading(user.PatreonIsActive,
            ConditioningControlPanel.Services.Invites.InviteRules.ParseUtc(user.PatreonConfirmedAtRaw), user.PatreonTier), "profile");
        // WPF ProfileSyncService.cs:1310-1323 boot heal: sticky-true whitelist, even when the defaults guard blocks the push.
        if (user.PatreonIsWhitelisted)
        {
            EntitlementTierRule.ExtendPremiumTo(s, UtcNow().AddHours(25));
            Patreon?.SetWhitelistStatus(true);
            Log.Information("Boot heal: whitelisted user, premium access applied via read-only fetch");
        }
        Log.Information("[Entitlement] Profile server tier {ServerTier}, effective access tier {AccessTier}, Studio premium gate={Premium}",
            EntitlementTierRule.ParseTier(user.EffectiveTierRaw), EffectiveTierNow(), TierGate.HasPremium);
        var (preLevel, preLevelXp) = (s.PlayerLevel, s.PlayerXP);
        if (!ConditioningControlPanel.Services.Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice))
            ProfileAdopt.AdoptReadBeforeWrite(s, user, adoptConditioningMinutes: true);
        CoreSettings.Save();
        // WPF ProfileSyncService RaiseProfileLoadedIfProgressionChanged("read-before-write"): a read that
        // moved level or XP repaints before the push, whether or not the push then succeeds.
        if (s.PlayerLevel != preLevel || Math.Abs(s.PlayerXP - preLevelXp) > 0.01)
        {
            try { ProfileLoaded?.Invoke(); }
            catch (Exception ex) { Log.Warning(ex, "Profile read notification failed"); }
        }
        Log.Information("Profile load: Level {Level} ({Xp} XP into level) after adopt", s.PlayerLevel, (int)s.PlayerXP);
        if (Sync is { } sync)
        {
            sync.MarkLoaded(user.Achievements);
            // The read above lifted conditioning minutes take-higher (WPF ProfileSyncService:3205-3217).
            if (user.TotalConditioningMinutes.HasValue) sync.NoteProgressRead(SyncBody.Field.TotalConditioningMinutes);
            // The read's lifetime stats, reconciled take-higher, so the push below carries the bubble count and its
            // reply settles the wallet from the first sync of the session (WPF ProfileSyncService.cs:1673).
            sync.MergeReadStats(s, id, user.Stats);
            sync.StartHeartbeat();
            await sync.PushAsync("after load");
        }
        return true;
    }

    /// <summary>Signs a provider out (WPF AccountService.LogoutProvider).</summary>
    internal static void LogoutProvider(string? provider)
    {
        switch (provider)
        {
            case "patreon": Patreon?.Logout(); break;
            case "discord": Discord?.Logout(); break;
            case "substar": SubscribeStar?.Logout(); break;
        }
    }

    /// <summary>
    /// WPF BtnQuickLogout_Click + the identity half of ClearAccountData (MainWindow.Login.cs:320-410):
    /// every provider out, identity and the rotated auth token (#455) cleared. Tokens and identity ONLY.
    /// Order (unit 7c): pre-logout push if loaded -> stop heartbeat -> providers and identity -> progression clear
    /// (Core <see cref="ProgressionClear"/> + achievements, WPF ClearProgressionData) -> the loaded flag reset.
    /// </summary>
    /// <param name="accountDeleted">WPF BtnDeleteProfile_Click: the account is gone server-side, so nothing is pushed
    /// and the quest file goes too (ClearAccountData(wipeQuestProgress: true)).</param>
    internal static async Task Logout(bool accountDeleted = false)
    {
        var settings = CoreSettings.Current;
        var account = CoreAccount.UnifiedUserId;
        var localId = settings.UnifiedId;
        var owner = Sync;
        var session = owner?.SessionVersion;
        bool StillSigningOut() => ReferenceEquals(settings, CoreSettings.Current) && settings.UnifiedId == localId
            && CoreAccount.UnifiedUserId == account && ReferenceEquals(Sync, owner) && owner?.SessionVersion == session;
        // WPF ClearAccountData: the VR home bridge serves this account's pictures, words and stats, so it closes first,
        // while the account is still known (it tells the website bridge: null).
        App.Vr?.SignedOut();
        var relay = Views.Tabs.RemoteControlTabView.Relay;
        if (relay.IsValueCreated) await relay.Value.StopAsync();
        if (!StillSigningOut()) return;
        if (!accountDeleted && Sync is { Loaded: true } sync) await sync.PushAsync("pre-logout", waitForGate: true);
        if (!StillSigningOut()) return;
        Sync?.StopHeartbeat();
        SecretStore.ClearFailed = false;
        Patreon?.Logout();
        Discord?.Logout();
        SubscribeStar?.Logout();
        // WPF MainWindow.Login.cs:278-284 (restack b164, #3916): a plain logout keeps the day's quest progress,
        // stamped with its owner so a different account's next load wipes it (ClaimLocalQuests).
        if (!accountDeleted) App.Quests?.StampOwner(CoreAccount.UnifiedUserId ?? CoreSettings.Current.UnifiedId);
        LastKnownUnifiedId = CoreAccount.UnifiedUserId ?? CoreSettings.Current.UnifiedId ?? LastKnownUnifiedId;
        ProfileEquipSync.LeaveAccount(CoreSettings.Current.UnifiedId ?? LastKnownUnifiedId, accountDeleted);
        if (!accountDeleted) ProfileAdopt.RecordProgress(CoreSettings.Current, LastKnownUnifiedId, "sign-out");
        else CoreSettings.Current.ProgressHistory?.RemoveAll(entry => entry?.Account == LastKnownUnifiedId);
        CoreAccount.UnifiedUserId = null;
        CoreSettings.Current.MergedSignInPending = false;
        var s = CoreSettings.Current;
        s.UnifiedId = null;
        s.AuthToken = null;
        s.UserDisplayName = null;
        s.HasLinkedDiscord = false;
        s.HasLinkedPatreon = false;
        ProgressionClear.Apply(s, clearMigration: true);
        if (accountDeleted) App.Quests?.ResetProgress();
        CoreSettings.Save();
        LoginStreakHead.ClearProfile();
        App.Achievements?.Reset();
        App.SwitchDayLog(null);
        // SyncPush.Reset clears its Prizes feed (seeded with PrizeOwnership.Feed); unseeded, clear it here.
        if (Sync is { } push) push.Reset();
        else PrizeOwnership.Feed.Clear();
    }

    /// <summary>All three validate at once, as WPF starts them (App.xaml.cs). Never throws.</summary>
    internal static Task InitializeAsync() => Task.WhenAll(
        Patreon?.InitializeAsync() ?? Task.CompletedTask,
        SubscribeStar?.InitializeAsync() ?? Task.CompletedTask,
        Discord?.InitializeAsync() ?? Task.CompletedTask);
}
