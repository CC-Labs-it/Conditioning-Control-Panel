using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Prizes;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// <c>POST /v2/user/sync</c> for a head that loaded only <c>GET /v2/user/profile</c> (WPF ProfileSyncService.SyncProfileAsync,
    /// cut to what is known): baseline fields, owned consents, adopted skills/progress, cosmetics and claim ack only.
    /// Achievements = server-loaded ∪ local. Gates, all
    /// required: signed in, loaded THIS session (<see cref="MarkLoaded"/>), the 30 s cooldown and the XP watermark.
    /// The post-login failed-read fallback alone may send guarded XP and level without opening the loaded gate.
    /// Also the 120 s heartbeat (is_active from <see cref="ActivityIdleTracker"/> as WPF ProfileSyncService.cs:639, a 401
    /// through AuthRecovery, the reply handed to <see cref="HeartbeatBody"/> / <see cref="HeartbeatIdentityBody"/>) and
    /// the coalesced XP nudge. No periodic push (WPF has none).
    /// </summary>
    public sealed class SyncPush
    {
        public const SyncBody.Field Sent = SyncBody.Field.UnifiedId | SyncBody.Field.Xp | SyncBody.Field.Level
            | SyncBody.Field.DescentEpoch | SyncBody.Field.DescentAuto | SyncBody.Field.Achievements;
        public const SyncBody.Field Privacy = SyncBody.Field.AllowDiscordDm | SyncBody.Field.ShowOnlineStatus
            | SyncBody.Field.ShareProfilePicture | SyncBody.Field.PublicShareAvatar
            | SyncBody.Field.GoonShareAvatar | SyncBody.Field.GoonShareDm;

        /// <summary>Only audiences explicitly chosen here for this account are known; unrelated defaults never leave.</summary>
        public static SyncBody.Field ConsentFields(AppSettings s) =>
            !string.IsNullOrEmpty(s.UnifiedId) && string.Equals(s.ConsentOwnedAccount, s.UnifiedId, StringComparison.Ordinal)
                ? (SyncBody.Field)s.ConsentOwnedFields & Privacy : SyncBody.Field.None;

        /// <summary>WPF's push-on-change privacy handlers. The owned fields are saved even offline and every later
        /// push (the after-load push included) carries them, so no separate retry flag is needed. Adapted from parity/trunk 4f739180ca68a1e45f62c70a78d2bfbd0f1afcc0, owning each field
        /// individually so changing one switch does not overwrite other audiences with fresh-install defaults.</summary>
        public async Task<bool> PushPrivacyAsync(SyncBody.Field field)
        {
            var s = CoreSettings.Current;
            if (!RememberPrivacyChange(s, field)) return false;
            CoreSettings.Save();
            if (!Loaded || !SignedIn(s)) return false;
            if (await PushAsync("privacy", waitForGate: true)) return true;
            Nudge("privacy");
            return false;
        }

        public static bool RememberPrivacyChange(AppSettings s, SyncBody.Field field)
        {
            if (field == SyncBody.Field.None || (field & Privacy) != field) throw new ArgumentOutOfRangeException(nameof(field));
            if (string.IsNullOrEmpty(s.UnifiedId)) return false;
            if (!string.Equals(s.ConsentOwnedAccount, s.UnifiedId, StringComparison.Ordinal)) s.ConsentOwnedFields = 0;
            s.ConsentOwnedAccount = s.UnifiedId;
            s.ConsentOwnedFields |= (long)field;
            return true;
        }

        // settings.json keys of the six privacy switches (AppSettings' serialized names).
        private static readonly (string Key, SyncBody.Field Field)[] PrivacyKeys =
        {
            ("AllowDiscordDm", SyncBody.Field.AllowDiscordDm), ("ShowOnlineStatus", SyncBody.Field.ShowOnlineStatus),
            ("ShareProfilePicture", SyncBody.Field.ShareProfilePicture), ("PublicShareRealAvatar", SyncBody.Field.PublicShareAvatar),
            ("goonShareAvatar", SyncBody.Field.GoonShareAvatar), ("goonShareDiscordDm", SyncBody.Field.GoonShareDm),
        };

        /// <summary>Decision 2026-10-22 (option C, oracle-deep): a settings.json written by WPF (no <c>consentOwnedFields</c>
        /// key, so no consent-aware build ever saved it) with a non-empty UnifiedId and all six privacy switches as JSON bools
        /// hands that account ownership of all six: WPF sent all six on every sync, so the local values are the server's.
        /// Anything else (fresh install, no UnifiedId, any of the six missing or not a bool) seeds nothing and stays scoped (B).</summary>
        public static void SeedFromWpfSettings(AppSettings s, JObject raw)
        {
            if (raw.ContainsKey("consentOwnedFields") || raw.ContainsKey("consentOwnedAccount")) return;
            if (string.IsNullOrEmpty(s.UnifiedId)
                || raw["UnifiedId"] is not JValue { Type: JTokenType.String } id || (string?)id != s.UnifiedId) return;
            var read = SyncBody.Field.None;
            foreach (var (key, field) in PrivacyKeys)
                if (raw[key]?.Type == JTokenType.Boolean) read |= field;
            if (read != Privacy) return;
            s.ConsentOwnedAccount = s.UnifiedId;
            s.ConsentOwnedFields = (long)read;
        }

        public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(120);
        private static readonly TimeSpan NudgeSettle = TimeSpan.FromSeconds(3), NudgeCooldownSlack = TimeSpan.FromSeconds(2);
        private const string ServerUrl = "https://codebambi-proxy.vercel.app";

        private readonly HttpClient _http;
        private readonly HttpMessageHandler? _handler;
        private readonly Func<IEnumerable<string>?> _localAchievements;
        private readonly Func<bool> _inSession;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private string[]? _serverAchievements;   // null: the profile carried none, so achievements are not known
        private Timer? _heartbeat;
        private int _nudgePending;
        private int _sessionVersion;
        private readonly Func<ProfileCosmetics?, ProfileCosmetics>? _sanitizeCosmetics;
        private volatile bool _pendingCosmeticsClear;
        private SyncBody.Field _knownProgress;
        private volatile bool _adopted;
        public bool Adopted => _adopted;
        public const SyncBody.Field AfterAdopt = SyncBody.Field.UnlockedSkills | SyncBody.Field.SkillPoints;
        public Action? LifetimeLifted { get; set; }
        public Action<JObject?>? ApplyLoginStreak { get; set; }
        public Action? ResetDailyQuest { get; set; }
        public Action? ResetWeeklyQuest { get; set; }
        internal Action<AchievementEngine, AppSettings, string>? ResolveStreakBreak { get; set; }
        /// <summary>WPF ProfileSyncService.cs:2208-2220: server reported patreon_is_whitelisted=true on sync;
        /// raised on the UI dispatcher for the requesting account and session only.</summary>
        public Action? WhitelistGranted { get; set; }
        /// <summary>The head's lifetime stores for the stats block (WPF App.Achievements, App.Quests, App.FeatureDayLog).
        /// Null engine: stats stay unknown and are neither merged nor sent.</summary>
        internal Func<AchievementEngine?>? StatsEngine { get; set; }
        internal Func<QuestService?>? StatsQuests { get; set; }
        internal Func<FeatureDayLogService?>? StatsDayLog { get; set; }
        /// <summary>WPF ProfileSyncService.cs:1574-1610 sends the stats block on every sync. Here it is sent once a reply's
        /// stats were merged this session (read-before-write, as companion progress and minutes), with the override ack.</summary>
        private Dictionary<string, object>? StatsPayload(AppSettings s)
        {
            if ((_knownProgress & SyncBody.Field.Stats) == 0 || StatsEngine?.Invoke()?.Progress is not { } progress) return null;
            try { return SyncStats.Build(s, progress, StatsQuests?.Invoke()?.Progress, StatsDayLog?.Invoke()?.BuildWirePayload(400)); }
            catch (Exception ex) { Log.Debug("V2 Sync: stats payload skipped: {Error}", ex.Message); return null; }
        }

        /// <summary>WPF ProfileSyncService.PendingCosmeticsClear: set by an EMPTY Customize save (unequip everything),
        /// cleared once a sync carrying the clear succeeds. In memory, as WPF.</summary>
        public bool PendingCosmeticsClear => _pendingCosmeticsClear;

        /// <summary>Tests only.</summary>
        public Func<DateTime> UtcNow = () => DateTime.UtcNow;

        // Failure backoff (release/6.11.5, WPF ProfileSyncService.NoteSyncFailureForBackoff). Touched only inside _gate.
        public event EventHandler<int>? SyncHealthChanged;
        public int ConsecutiveSyncFailures { get; private set; }

        private bool _hasSyncError;
        private int _backoffFailures;
        private DateTime? _blockedUntilUtc;
        private string? _backoffToken;
        private TimeSpan _backoffOffset;

        /// <summary>WPF ProfileSyncService.IsExpectedCancellation: cancelled or disposed, directly or one level down.</summary>
        internal static bool IsExpectedCancellation(Exception ex) =>
            ex is OperationCanceledException or ObjectDisposedException
            || ex.InnerException is OperationCanceledException or ObjectDisposedException;

        private static bool SaysSuccess(string json)
        {
            try { return JObject.Parse(json)["success"] is JValue { Type: JTokenType.Boolean } ok && (bool)ok; }
            catch (Newtonsoft.Json.JsonException) { return false; }
        }

        /// <summary>0 to 1, drawn anew each time; tests pin it.</summary>
        internal static Func<double> Spread = Random.Shared.NextDouble;
        internal static TimeSpan FirstHeartbeatSpread = TimeSpan.FromSeconds(20);

        private void NoteFailureForBackoff(int? status, string? tokenUsed)
        {
            _hasSyncError = true;
            ConsecutiveSyncFailures++;
            SyncHealthChanged?.Invoke(this, ConsecutiveSyncFailures);
            _backoffFailures++;
            // Row B243: a server outage put every app on the same clock, and they all came back in the same second.
            var wait = SyncFailureBackoff.Delay(_backoffFailures) * (1 - 0.2 * Math.Clamp(Spread(), 0, 1));
            _blockedUntilUtc = UtcNow() + wait;
            (_backoffToken, _backoffOffset) = (tokenUsed, ServerClock.Offset);
            Log.Warning("Profile sync backing off {Seconds:F0}s after failure #{Count} (status {Status})",
                wait.TotalSeconds, _backoffFailures, status?.ToString() ?? "none");
        }

        public PrizesFeed? Prizes { get; set; }
        /// <summary>Head notification after a successful authenticated receipt has queued its prize snapshot.</summary>
        public Action<string>? ReceiptReceived { get; set; }
        public bool Loaded { get; private set; }
        /// <summary>The account whose sync answer has been through the cloud-loadout fill (WPF: the sync precedes
        /// ProfileLoaded). The frame/avatar equip pull waits for it, so it never makes an empty loadout non-empty first.</summary>
        public string? CosmeticsAccount { get; private set; }
        /// <summary>Raised (on the sync's thread) on first load, a changed Studio look or an owed Studio save.</summary>
        public event Action? CosmeticsReady;
        internal int SessionVersion => Volatile.Read(ref _sessionVersion);
        private Descent.DescentCountdownService? _countdown;
        /// <summary>The fuse fed by each successful response's <c>descent_countdown</c> block.</summary>
        public Descent.DescentCountdownService? Countdown
        {
            get => _countdown;
            set
            {
                if (_countdown != null) { _countdown.PhaseChanged -= OnMigrationPhase; _countdown.ZeroReached -= OnMigrationZero; _countdown.ZeroObservedLate -= OnMigrationZero; }
                _countdown = value;
                if (_countdown != null) { _countdown.PhaseChanged += OnMigrationPhase; _countdown.ZeroReached += OnMigrationZero; _countdown.ZeroObservedLate += OnMigrationZero; }
            }
        }
        public Descent.DescentService? DescentReader { get; set; }
        private readonly object _migrationGate = new();
        private Descent.DescentMigrationOffer? _heldMigrationOffer;
        private string? _heldMigrationAccount;
        private int _heldMigrationSession;

        /// <summary>WPF DescentMigrationService.LiveOffer / SpiralWithheld: true while a live offer is held behind a pre-zero fuse.</summary>
        public bool HasLiveMigrationOffer(AppSettings? settings)
        {
            if (settings == null || string.IsNullOrEmpty(settings.UnifiedId)) return false;
            lock (_migrationGate)
                return _heldMigrationOffer != null
                    && _heldMigrationSession == Volatile.Read(ref _sessionVersion)
                    && string.Equals(_heldMigrationAccount, settings.UnifiedId, StringComparison.Ordinal);
        }

        // WPF DescentShowDirector.cs:281-300: hold offers while the fuse is armed ahead of zero.
        private bool MigrationHeld => _countdown is { CeremonyAtUtc: not null, ZeroPassedWhileAway: false } fuse
            && fuse.Phase < Descent.DescentFusePhase.Zero;

        private bool ShouldHoldMigration(bool countdownRead, string? ceremonyAt) => _countdown != null
            && (countdownRead
                ? Descent.DescentCountdownService.ParseCeremonyAt(ceremonyAt) is { } at && at > DateTime.UtcNow
                : MigrationHeld);

        // The sync thread and the fuse release on the UI thread can both apply; ApplyChoice checks then writes.
        // The UI never waits: the save inside can hop to the UI thread, so a busy gate means the sync thread is applying.
        private readonly object _migrationApply = new();
        private bool ApplyRestore(AppSettings s, Descent.DescentMigrationOffer offer, bool wait)
        {
            if (!wait && !Monitor.TryEnter(_migrationApply)) return false;
            if (wait) Monitor.Enter(_migrationApply);
            try
            {
                return Descent.DescentAutoRestore.ApplyChoice(s, Descent.DescentMigrationChoices.Restore, offer,
                    DescentReader?.Current?.Stage, UtcNow(), PersistMigration);
            }
            finally { Monitor.Exit(_migrationApply); }
        }

        private void ClearHeldMigrationOffer() { lock (_migrationGate) { _heldMigrationOffer = null; _heldMigrationAccount = null; } }

        private void OnMigrationPhase(object? sender, Descent.DescentFusePhaseChangedEventArgs e)
        {
            if (e.Current == Descent.DescentFusePhase.Dark || e.Current >= Descent.DescentFusePhase.Zero) ReleaseHeldMigrationOffer();
        }

        private void OnMigrationZero(object? sender, EventArgs e) => ReleaseHeldMigrationOffer();

        private void ReleaseHeldMigrationOffer()
        {
            Descent.DescentMigrationOffer? offer; string? account; int session;
            lock (_migrationGate)
            {
                (offer, account, session) = (_heldMigrationOffer, _heldMigrationAccount, _heldMigrationSession);
                if (offer == null || MigrationHeld) return;
                if (session != Volatile.Read(ref _sessionVersion)) { _heldMigrationOffer = null; _heldMigrationAccount = null; return; }
            }
            var s = CoreSettings.Current;
            if (session != Volatile.Read(ref _sessionVersion) || string.IsNullOrEmpty(s.UnifiedId)
                || !string.Equals(s.UnifiedId, account, StringComparison.Ordinal)) return;
            try
            {
                if (!ApplyRestore(s, offer, wait: false))
                {
                    if (s.DescentMigrationCompleted || Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice)) ClearHeldMigrationOffer();
                    return;
                }
            }
            catch (Exception ex) { Log.Debug("[Descent] Held migration offer could not be applied: {Error}", ex.Message); return; }
            ClearHeldMigrationOffer();
            DescentReader?.NotifySurfaces("descent migration committed");
            Nudge("descent migration");
        }
        /// <summary>WPF DescentMigrationService.StageCeremonyDue: one queued stage released after a successful sync,
        /// at most once per local day (the companion carries the moment). Raised on the UI dispatcher.</summary>
        public Action<int>? StageCeremonyDue { get; set; }
        public DateTime? LastSyncTime { get; private set; }
        private int _syncSuccesses;
        internal Func<TimeSpan, Task> PurchaseRetryDelay = Task.Delay;
        /// <summary>Called when recovery changes the level or XP displayed by the head.</summary>
        public Action? RecoveredProgressionChanged { get; set; }
        /// <summary>Raised on the UI dispatcher when a sync reply changes level or XP.</summary>
        public Action? SyncProgressionChanged { get; set; }

        /// <param name="localAchievements">This install's unlocked achievement ids.</param>
        /// <param name="inSession">The heartbeat's in_session.</param>
        /// <param name="handler">Test seam; null is the real network.</param>
        /// <param name="sanitizeCosmetics">The head's SanitizeOwn (registry + your unlocks); null never sends cosmetics.</param>
        public SyncPush(Func<IEnumerable<string>?> localAchievements, Func<bool> inSession, HttpMessageHandler? handler = null,
            Func<ProfileCosmetics?, ProfileCosmetics>? sanitizeCosmetics = null)
        {
            (_localAchievements, _inSession, _handler, _sanitizeCosmetics) = (localAchievements, inSession, handler, sanitizeCosmetics);
            _http = V2AuthService.Configure(new HttpClient(handler ?? new ServerClockHandler()));   // learns the server clock (release/6.11.5)
        }

        /// <summary>The profile load succeeded: the baseline pushes are allowed against.</summary>
        public void MarkLoaded(IEnumerable<string>? serverAchievements)
        {
            _serverAchievements = serverAchievements?.ToArray();
            Loaded = true;
            RestoreCloudAchievements(CoreSettings.Current, _serverAchievements, Volatile.Read(ref _sessionVersion), CoreSettings.Current.UnifiedId);
        }

        /// <summary>The head's silent union of cloud achievement ids into the local store.</summary>
        public Action<IEnumerable<string>>? RestoreAchievements { get; set; }

        // WPF ProfileSyncService.cs:2099-2118 (restack b164, #3712): the profile and every sync reply carry the
        // account's cloud achievements; union them locally on the UI dispatcher, never into another session.
        private void RestoreCloudAchievements(AppSettings s, IEnumerable<string>? ids, int session, string? account)
        {
            if (ids == null || RestoreAchievements == null) return;
            var cloud = ids.ToArray();
            if (cloud.Length == 0) return;
            _serverAchievements = (_serverAchievements ?? Array.Empty<string>()).Union(cloud).ToArray();
            CoreDispatch.Post(() =>
            {
                if (!Loaded || session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || !SignedIn(s) || s.UnifiedId != account) return;
                try { RestoreAchievements?.Invoke(cloud); }
                catch (Exception ex) { Log.Debug("V2 Sync: cloud achievement restore failed: {Error}", ex.Message); }
            });
        }

        /// <summary>WPF ProfileSyncService.cs:1932-1987 and 2004-2015: the account fields a sync reply carries, each
        /// server-authoritative and adopted only when present. The oopsie season compares with the season key held
        /// BEFORE this reply's own season adopt (WPF reads it ahead of :2147). Does not save. True when anything moved.</summary>
        internal static bool AdoptAccountFields(AppSettings s, JObject reply, DateTime utcNow)
        {
            var changed = false;
            try
            {
                if (reply["oopsie_used_season"] is JValue { Type: JTokenType.String } usedSeason)
                {
                    var used = (string?)usedSeason == EnhancementAnalytics.CurrentSeasonKey(s, utcNow);
                    if (s.SeasonalStreakRecoveryUsed != used)
                    {
                        s.SeasonalStreakRecoveryUsed = used;
                        changed = true;
                        Log.Information("V2 Sync: Oopsie insurance season sync - used={Used} (season={Season})", used, (string?)usedSeason);
                    }
                }
                // The tile and "Fix Day (n)" repaint on the settings change (QuestsTabView.WatchStreakFixCharges).
                if (Whole(reply["oopsie_credits"]) is { } credits && s.StreakFixCharges != credits)
                {
                    Log.Information("V2 Sync: Streak fix charges synced from server: {Old} -> {New}", s.StreakFixCharges, credits);
                    s.StreakFixCharges = credits;
                    changed = true;
                }
                var user = reply["user"] as JObject;
                if (user?["display_name"] is JValue { Type: JTokenType.String } nameToken && (string?)nameToken is { Length: > 0 } name
                    && name != s.UserDisplayName)
                {
                    Log.Information("V2 Sync: display name updated from server: \"{Old}\" -> \"{New}\"", s.UserDisplayName, name);
                    s.UserDisplayName = name;
                    changed = true;
                }
                if (reply["is_season0_og"] is JValue { Type: JTokenType.Boolean } og && s.IsSeason0Og != (bool)og)
                {
                    s.IsSeason0Og = (bool)og;
                    changed = true;
                    Log.Information("V2 Sync: OG status synced from server: {IsOg}", (bool)og);
                }
                // Admin-granted rerolls: either field present sets both, a missing one as 0 (WPF :1982-1987).
                var (daily, weekly) = (Whole(reply["bonus_daily_rerolls"]), Whole(reply["bonus_weekly_rerolls"]));
                if (daily != null || weekly != null)
                {
                    s.BonusDailyRerolls = daily ?? 0;
                    s.BonusWeeklyRerolls = weekly ?? 0;
                    changed = true;
                }
                if (Whole(user?["highest_level_ever"]) is { } highest && highest != s.HighestLevelEver)
                {
                    Log.Information("V2 Sync: highest_level_ever server={Server} local={Local} - using server value", highest, s.HighestLevelEver);
                    s.HighestLevelEver = highest;
                    changed = true;
                }
            }
            catch (Exception ex) { Log.Debug("V2 Sync: account fields skipped: {Error}", ex.Message); }
            return changed;

            static int? Whole(JToken? t) => t is JValue { Type: JTokenType.Integer } v && v.Value<long>() is >= int.MinValue and <= int.MaxValue and var n ? (int)n : null;
        }

        // WPF ProfileSyncService.cs:2149-2165 (restack b164, #4120): the mobile quest ledger stays apart from the
        // desktop counters and takes the server's totals verbatim.
        internal static void AdoptMobileQuestTotals(AppSettings s, JObject reply)
        {
            if (reply["user"] is not JObject user || user["mobile_stats"] is not JObject mobile) return;
            static int Total(JObject o, string key) => o[key]?.Type == JTokenType.Integer ? (int)o[key]! : 0;
            s.MobileQuestDailyCompleted = Total(mobile, "total_daily_quests_completed");
            s.MobileQuestWeeklyCompleted = Total(mobile, "total_weekly_quests_completed");
            s.MobileQuestXP = Total(mobile, "total_xp_from_quests");
        }

        /// <summary>A profile read that carried these fields already took the higher value (WPF reads the
        /// profile before its first sync), so the next pushes may send them. Only companion progress and
        /// conditioning minutes are gated this way; a logout (<see cref="Reset"/>) disarms them again.</summary>
        public void NoteProgressRead(SyncBody.Field fields)
            => _knownProgress |= fields & (SyncBody.Field.CompanionProgress | SyncBody.Field.TotalConditioningMinutes);

        /// <summary>Logout: nothing is pushed until the next load.</summary>
        public void Reset()
        {
            StopHeartbeat();
            Prizes?.Clear();
            Interlocked.Increment(ref _sessionVersion);
            ClearHeldMigrationOffer();
            DescentReader?.Reset();
            Loaded = false;
            CosmeticsAccount = null;
            _adopted = false;
            _knownProgress = SyncBody.Field.None;
            _serverAchievements = null;
            _pendingCosmeticsClear = false;   // never carry one account's unequip into the next
            LastSyncTime = null;
            LastConfirmedPoints = null;
        }

        private static bool SignedIn(AppSettings s) => !s.OfflineMode && !string.IsNullOrEmpty(s.UnifiedId) && CoreAccount.IsLoggedIn;

        /// <summary>The body: known fields only (achievements only when <paramref name="achievements"/> is known, never
        /// shrunk to local-only). Xp is the TOTAL, as WPF sends it.</summary>
        /// <param name="cosmetics">An explicit loadout save (WPF BuildCosmeticsPayload after a load: the sanitized
        /// loadout, the empty one included - that is the unequip-everything clear). Null leaves the key out.</param>
        public static SyncBody Body(AppSettings s, IEnumerable<string>? achievements, ProfileCosmetics? cosmetics = null, SyncBody.Field consent = SyncBody.Field.None, bool adopted = false, SyncBody.Field knownProgress = SyncBody.Field.None, Dictionary<string, object>? stats = null) => new()
        {
            Known = (achievements == null ? Sent & ~SyncBody.Field.Achievements : Sent)
                    | (cosmetics == null ? SyncBody.Field.None : SyncBody.Field.Cosmetics) | (consent & Privacy)
                    | SyncBody.Field.ResetDailyQuest | SyncBody.Field.ResetWeeklyQuest | SyncBody.Field.InstallDate
                    | (adopted ? AfterAdopt : SyncBody.Field.None)
                    | (knownProgress & (SyncBody.Field.CompanionProgress | SyncBody.Field.TotalConditioningMinutes))
                    | (stats == null ? SyncBody.Field.None : SyncBody.Field.Stats | SyncBody.Field.ForceStreakOverride)
                    | (adopted && s.PendingSkillsResetAck ? SyncBody.Field.ForceSkillsReset : SyncBody.Field.None)
                    | (s.LastWebXpClaimId == null ? SyncBody.Field.None : SyncBody.Field.WebXpClaimAck),
            InstallDate = string.IsNullOrWhiteSpace(s.InstallDate) ? null : s.InstallDate,
            WebXpClaimAck = s.LastWebXpClaimId,
            Stats = stats,
            ForceStreakOverride = false,
            CompanionProgress = s.CompanionProgressData,
            TotalConditioningMinutes = s.TotalConditioningMinutes,
            UnlockedSkills = s.UnlockedSkills?.ToList() ?? new List<string>(),
            SkillPoints = s.SkillPoints,
            ForceSkillsReset = false,
            UnifiedId = s.UnifiedId,
            Xp = (int)ProfileAdopt.TotalXp(s),
            Level = s.PlayerLevel,
            DescentEpoch = Descent.DescentEpochs.ClientEpoch,
            DescentAuto = true,
            Achievements = achievements?.Distinct().OrderBy(a => a, StringComparer.Ordinal).ToList(),
            Cosmetics = cosmetics,
            AllowDiscordDm = s.AllowDiscordDm,
            ShowOnlineStatus = s.ShowOnlineStatus,
            ShareProfilePicture = s.ShareProfilePicture,
            PublicShareAvatar = s.PublicShareRealAvatar,
            GoonShareAvatar = s.GoonShareAvatar,
            GoonShareDm = s.GoonShareDiscordDm,
        };

        /// <summary>Request a sync after saving <paramref name="chosen"/>. The legacy sync holds an explicit
        /// clear until delivered. Studio saves have their own durable pending state and equip validation.</summary>
        public Task<bool> PushCosmeticsAsync(ProfileCosmetics chosen)
        {
            _pendingCosmeticsClear = chosen.IsEmpty && !CoreSettings.Current.ProfileStudioPushOwed;
            return PushAsync("cosmetics");
        }

        /// <summary>WPF ProfileSyncService.BuildCosmeticsPayload: an empty loadout goes as an explicit clear
        /// or after adopting the cloud response this session. Before adoption, omit empty fresh-install defaults.
        /// Any failure leaves the key out ("no change" never destroys anything).</summary>
        private ProfileCosmetics? CosmeticsPayload(AppSettings s, bool clear)
        {
            // Only /v2/equip can validate a pending Studio edit, including an explicit clear.
            var look = s.ProfileCosmetics;
            if (_sanitizeCosmetics == null || s.ProfileStudioPushOwed
                || (s.ProfileEquipAccount is { Length: > 0 } owner && owner != s.UnifiedId)) return null;
            try
            {
                var clean = _sanitizeCosmetics(look);
                return !clean.IsEmpty || clear || _adopted ? clean : null;
            }
            catch (Exception ex) { Log.Debug("SyncPush cosmetics payload: {E}", ex.Message); return null; }
        }

        /// <param name="waitForGate">Logout: wait (bounded) for an in-flight push instead of skipping.</param>
        public Task<bool> PushAsync(string reason, bool waitForGate = false) => PushCoreAsync(reason, waitForGate, false);

        /// <summary>The last upload before a sign-out clears the local progress (row B243): the cooldown and the backoff
        /// protect the server from repeats, and skipping here would drop what was earned since the last one.</summary>
        public async Task<bool> PushBeforeLogoutAsync()
        {
            var s = CoreSettings.Current;
            var (id, session) = (s.UnifiedId, Volatile.Read(ref _sessionVersion));
            _finalRetryAfter = null;
            if (await PushCoreAsync("pre-logout", true, false, final: true)) return true;
            // The server takes one sync per 30 s. Only somebody who earned XP since the last one has to wait it out.
            if (_finalRetryAfter is not { } wait || ProfileAdopt.TotalXp(s) <= ProfileAdopt.ActiveXpWatermark(s)) return false;
            await FinalRetryDelay(wait);
            if (session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current) || s.UnifiedId != id) return false;
            return await PushCoreAsync("pre-logout", true, false, final: true);
        }

        private TimeSpan? _finalRetryAfter;
        internal Func<TimeSpan, Task> FinalRetryDelay { get; set; } = Task.Delay;

        /// <summary>The server's own "retry_after" seconds plus one for rounding, never longer than its 30 s cooldown needs.</summary>
        private static TimeSpan RetryAfter(string json)
        {
            var seconds = 30.0;
            try { if (JObject.Parse(json)["retry_after"] is { Type: JTokenType.Integer or JTokenType.Float } t) seconds = t.Value<double>(); }
            catch (Exception ex) { Log.Debug("Sync cooldown reply unreadable: {Error}", ex.Message); }
            return TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 30) + 1);
        }

        // WPF Login.cs:175-181: only the post-login fallback can try without a profile read.
        internal Task<bool> PushAfterFailedReadAsync() => PushCoreAsync("after login", false, true);

        internal Func<Func<bool>, Task<bool>>? ApplyOnUi { get; set; }
        internal int? LastConfirmedPoints { get; private set; }
        internal Task<bool> PushOnExitAsync() => PushCoreAsync("shutdown", false, false, shutdown: true);

        private async Task<bool> PushCoreAsync(string reason, bool waitForGate, bool allowUnread, bool shutdown = false, bool final = false)
        {
            var s = CoreSettings.Current;
            var session = Volatile.Read(ref _sessionVersion);
            if ((!Loaded && !allowUnread) || !SignedIn(s)) { Log.Debug("Profile sync skipped ({Reason}) - not loaded this session or not signed in", reason); return false; }
            if (!await _gate.WaitAsync(waitForGate ? TimeSpan.FromSeconds(5) : TimeSpan.Zero))
            {
                Log.Debug("Profile sync skipped ({Reason}) - another upload is in progress", reason);
                return false;
            }
            var id = s.UnifiedId!;
            string? tokenUsed = null;
            var requestStarted = 0L;
            var flashRunning = false;
            try
            {
                if (session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || !SignedIn(s) || (!Loaded && !allowUnread)) return false;
                if (!final && LastSyncTime is { } last && UtcNow() - last < Cooldown) { Log.Debug("Profile sync skipped - cooldown active"); return false; }
                if (!final && SyncFailureBackoff.ShouldSkip(UtcNow(), _blockedUntilUtc, _backoffToken, s.AuthToken, _backoffOffset, ServerClock.Offset))
                {
                    Log.Debug("Profile sync skipped - backing off after {Failures} failure(s)", _backoffFailures);
                    return false;
                }
                var settings = CoreSettings.Service;
                // A failed-read fallback never reconciles (it refuses a restored backup below).
                if (Loaded && settings?.RestoredFromBackup == true)
                {
                    var idBeforeRead = s.UnifiedId!;
                    var user = await new V2AuthService(() => s, _handler).GetUserProfileAsync(idBeforeRead);
                    if (user == null || !string.Equals(user.UnifiedId, idBeforeRead, StringComparison.Ordinal) || !Loaded || !SignedIn(s) || !ReferenceEquals(settings, CoreSettings.Service)
                        || !ReferenceEquals(s, settings.Current) || !string.Equals(idBeforeRead, s.UnifiedId, StringComparison.Ordinal)) return false;
                    var beforeLevel = s.PlayerLevel;
                    var beforeXp = s.PlayerXP;
                    RecoveredProfileReconcile.Apply(s, user, settings.RestoredSeason, UtcNow());
                    if (s.PlayerLevel != beforeLevel || Math.Abs(s.PlayerXP - beforeXp) >= 0.01)
                    {
                        try { RecoveredProgressionChanged?.Invoke(); }
                        catch (Exception ex) { Log.Warning(ex, "Recovered progression notification failed"); }
                    }
                    if (!settings.TrySaveImmediate(suppressCloudBackup: true)) return false;
                    settings.ClearRestoredFromBackupFlag();
                }
                var totalXp = ProfileAdopt.TotalXp(s);
                var unread = !Loaded;
                // WPF ProfileSyncService.cs:1473-1479,1513-1518: an unreconciled backup or
                // default-looking profile cannot be asserted to the server after a failed read.
                if (unread && (CoreSettings.Service?.RestoredFromBackup == true
                    || (s.PlayerLevel <= 1 && totalXp < ProfileAdopt.MeaningfulProgressXp)
                    || Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice))) return false;
                var watermark = Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice)
                    ? 0 : ProfileAdopt.ActiveXpWatermark(s);
                if (watermark > 0 && totalXp < watermark)
                {
                    Log.Error("[XP watermark] Sync REFUSED — would push {Xp} XP, below the {Watermark} XP last agreed", (int)totalXp, (int)watermark);
                    _hasSyncError = true;
                    ConsecutiveSyncFailures++;
                    SyncHealthChanged?.Invoke(this, ConsecutiveSyncFailures);
                    return false;
                }
                if ((!Loaded && !allowUnread) || !SignedIn(s) || !ReferenceEquals(s, CoreSettings.Current)
                    || session != Volatile.Read(ref _sessionVersion)) return false;
                Prizes?.NoteAccount(id);
                var server = _serverAchievements;
                var clearing = !unread && _pendingCosmeticsClear;
                var cosmetics = unread ? null : CosmeticsPayload(s, clearing);
                StatsDayLog?.Invoke()?.Flush();
                var spAtBuild = s.SkillPoints;
                string body;
                if (unread)
                {
                    // Unknown account fields must not be overwritten by local defaults.
                    var recovery = Body(s, null);
                    recovery.Known &= SyncBody.Field.UnifiedId | SyncBody.Field.Xp | SyncBody.Field.Level
                        | SyncBody.Field.DescentEpoch | SyncBody.Field.DescentAuto | SyncBody.Field.InstallDate;
                    body = JsonConvert.SerializeObject(recovery);
                }
                else body = SerializeBody(s, server?.Concat(_localAchievements() ?? Array.Empty<string>()), cosmetics, ConsentFields(s), _adopted, _knownProgress, StatsPayload(s));
                // WPF ProfileSyncService.cs:1671-1673: the balance as this request was built (the server never takes the
                // body's skill_points; it books level and bubble credits from the level and bubble count sent here), so
                // the reply may set the wallet once nothing was credited while it flew. Only a request that carried both
                // counts can make that promise: before the stats are known no bubble evidence went up, and the reply
                // stays raise-only (the stats guard, named in the hand-back).
                var sent = JObject.Parse(body);
                var sentSp = sent["level"]?.Type == JTokenType.Integer
                    && sent["stats"]?["total_bubbles_popped"]?.Type == JTokenType.Integer
                    ? spAtBuild : (int?)null;
                tokenUsed = s.AuthToken;
                HttpRequestMessage NewRequest()
                {
                    var r = new HttpRequestMessage(HttpMethod.Post, $"{ServerUrl}/v2/user/sync");
                    if (!string.IsNullOrEmpty(tokenUsed)) r.Headers.Add("X-Auth-Token", tokenUsed);
                    r.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    SyncBody.SignRequest(r, id, body);
                    return r;
                }
                Log.Information("Syncing profile ({Reason}) - Level: {Level}, TotalXP: {Xp}", reason, s.PlayerLevel, (int)totalXp);
                using var request = NewRequest();
                requestStarted = System.Diagnostics.Stopwatch.GetTimestamp();
                flashRunning = CoreFlash.IsRunning;
                var response = await _http.SendAsync(request);
                var json = await response.Content.ReadAsStringAsync();
                // A 403 for clock skew: the signature was right, our timestamp was not. Learn the
                // server's time from the body and re-sign ONCE (release/6.11.5).
                if (response.StatusCode == HttpStatusCode.Forbidden
                    && string.Equals(ServerClock.ParseRefusal(json, out var serverTime), "clock_skew", StringComparison.OrdinalIgnoreCase))
                {
                    if (serverTime != null) ServerClock.Observe(serverTime, DateTimeOffset.UtcNow);
                    Log.Warning("V2 Profile sync refused for clock skew; re-signing with server offset {Seconds:F0}s and retrying once", ServerClock.Offset.TotalSeconds);
                    response.Dispose();
                    using var retry = NewRequest();
                    response = await _http.SendAsync(retry);
                    json = await response.Content.ReadAsStringAsync();
                }
                using var _ = response;
                // Signed out (or into another account) while this was in flight: the answer is not ours to apply.
                if ((!Loaded && !allowUnread) || !SignedIn(s) || !ReferenceEquals(s, CoreSettings.Current)
                    || session != Volatile.Read(ref _sessionVersion) || !string.Equals(s.UnifiedId, id, StringComparison.Ordinal))
                {
                    Log.Information("Profile sync response dropped - the account changed while it was in flight");
                    return false;
                }
                if (!response.IsSuccessStatusCode)
                {
                    // Contract D: merged tombstone; the head's recovery re-signs in and reloads.
                    if (V2AuthService.MergedRecovery is { } merged && await merged(response, json))
                    {
                        // WPF records the deferred merge as an error without starting backoff.
                        _hasSyncError = true;
                        ConsecutiveSyncFailures++;
                        SyncHealthChanged?.Invoke(this, ConsecutiveSyncFailures);
                        return false;
                    }
                    // 429, and a 409 no recovery handled: cool down rather than retry on every trigger.
                    if (response.StatusCode is (HttpStatusCode)429 or HttpStatusCode.Conflict)
                    {
                        // WPF retains LastSyncError on 429 and counts it in the finally block.
                        if (response.StatusCode == HttpStatusCode.Conflict || _hasSyncError)
                        {
                            _hasSyncError = true;
                            ConsecutiveSyncFailures++;
                            SyncHealthChanged?.Invoke(this, ConsecutiveSyncFailures);
                        }
                        LastSyncTime = UtcNow();
                        if (final && response.StatusCode == (HttpStatusCode)429) _finalRetryAfter = RetryAfter(json);
                        if (response.StatusCode == HttpStatusCode.Conflict) QueueStreakResolve(s, id, session);
                        Log.Warning("V2 Profile sync refused by server ({Status}), will retry after the cooldown", (int)response.StatusCode);
                        return false;
                    }
                    await AuthRecovery.HandleUnauthorizedAsync(response);
                    Log.Warning("V2 Profile sync failed: {Status} (error body {Bytes} bytes)", (int)response.StatusCode, json.Length);
                    NoteFailureForBackoff((int)response.StatusCode, tokenUsed);
                    if ((int)response.StatusCode is >= 400 and < 500) QueueStreakResolve(s, id, session);
                    return false;
                }
                // Row B242: a wifi login page or a proxy answers 200 too. Only our own reply counts as a landed sync,
                // else the time, the backoff and a pending look reset were all booked for a push nobody received.
                if (!SaysSuccess(json))
                {
                    Log.Warning("V2 Profile sync answered {Status} without our reply ({Bytes} bytes)", (int)response.StatusCode, json.Length);
                    NoteFailureForBackoff(null, tokenUsed);
                    QueueStreakResolve(s, id, session);   // the same as no network at all
                    return false;
                }
                // The exit caller waits on the dispatcher. It only needs delivery, never a late profile mutation.
                if (shutdown) return true;
                bool ApplySuccess()
                {
                    if ((!Loaded && !allowUnread) || !SignedIn(s) || !ReferenceEquals(s, CoreSettings.Current)
                        || session != Volatile.Read(ref _sessionVersion) || s.UnifiedId != id) return false;
                    LastConfirmedPoints = null;
                    LastSyncTime = UtcNow();
                    (_backoffFailures, _blockedUntilUtc) = (0, null);
                    _hasSyncError = false;
                    if (ConsecutiveSyncFailures > 0)
                    {
                        ConsecutiveSyncFailures = 0;
                        SyncHealthChanged?.Invoke(this, 0);
                    }
                    // The clear has reached the server; an empty loadout goes back to meaning "no change" (WPF).
                    if (clearing && cosmetics?.IsEmpty == true) _pendingCosmeticsClear = false;
                    Log.Information("V2 Profile synced successfully ({Bytes} bytes)", json.Length);
                    int? stageDue = null;
                    var countdownApplied = false;
                    var replyStartLevel = s.PlayerLevel;
                    var replyStartXp = s.PlayerXP;
                    try
                    {
                        var reply = JObject.Parse(json);
                        if (reply["skill_points"] is { Type: JTokenType.Integer } points
                            && int.TryParse(points.ToString(), out var confirmed) && confirmed >= 0)
                            LastConfirmedPoints = confirmed;
                        // WPF ProfileSyncService.cs:1874: ownership precedes other response flags.
                        try
                        {
                            Prizes?.Apply(id, id, reply["prizes"]?.ToObject<PrizesBlock>(), "V2 sync");
                            // #4811: Rain's look may also pull here, once a current-account snapshot is held (WPF pulls only after a validate).
                            ReceiptReceived?.Invoke(id);
                        }
                        catch (Exception ex) { Log.Debug("V2 Sync: prize receipt failed: {Error}", ex.Message); }
                        if (reply["user"] is JObject user && user["achievements"] is JArray achievements
                            && achievements.All(a => a.Type == JTokenType.String))
                            RestoreCloudAchievements(s, achievements.Values<string>().Select(a => a!), session, id);
                        AdoptMobileQuestTotals(s, reply);
                        var priorRevision = s.ProfileStudioRevision;
                        if (AdoptFromResponse(s, reply, id, sentSp)) _adopted = true;
                        // WPF ProfileSyncService.cs:1932-2015, ahead of the season adopt in ApplyReplyAck below.
                        AdoptAccountFields(s, reply, UtcNow());
                        // #3898: the loadout fill has run for this account (an answer that carries cosmetics, even null).
                        if (_sanitizeCosmetics != null
                            && (reply["cosmetics"] is JObject || reply["cosmetics"]?.Type == JTokenType.Null)
                            && (CosmeticsAccount != id || s.ProfileStudioRevision != priorRevision || s.ProfileStudioPushOwed))
                        {
                            CosmeticsAccount = id;
                            try { CosmeticsReady?.Invoke(); } catch (Exception ex) { Log.Debug("V2 Sync: CosmeticsReady handler threw: {Error}", ex.Message); }
                        }
                        ClaimWebXp(s, reply, allowUnread, session, id);
                        ApplyQuestResets(s, id, session, reply, unread);
                        ApplyWhitelist(s, id, session, reply, allowUnread);
                        ApplyStats(s, id, session, reply, allowUnread);
                        // WPF ProfileSyncService.cs:2130-2135 runs ack, offer (deferred via PostApply), then countdown.
                        // Read the reply's ceremony_at before ReceiveMigrationOffer so inline handling sees its fuse state.
                        ApplyReplyAck(s, reply, UtcNow());
                        if (s.DescentMigrationCompleted) ClearHeldMigrationOffer();
                        string? ceremonyAt = null;
                        var countdownRead = Countdown != null && Descent.DescentCountdownService.TryReadCeremonyAt(json, out ceremonyAt);
                        if (ReceiveMigrationOffer(s, reply, id, session, countdownRead, ceremonyAt))
                            Nudge("descent migration");
                        if (countdownRead) { countdownApplied = true; Countdown!.ApplyCeremonyAt(ceremonyAt); }
                        // WPF ProfileSyncService.cs:1915 -> DescentMigrationService.TickStageDrip (:390-412).
                        stageDue = Descent.DescentMigration.ReleaseStageCeremony(s, DateTime.Now);
                    }
                    catch (Exception ex) { Log.Debug("V2 Sync: Could not parse server flags: {Error}", ex.Message); }
                    // WPF ProfileSyncService.cs:2284,2621-2634: an accepted reply settles a deferred streak break, after the stats merge.
                    QueueStreakResolve(s, id, session);
                    // WPF ProfileSyncService.cs:2597: repaint even if later reply processing failed.
                    if (s.PlayerLevel != replyStartLevel || Math.Abs(s.PlayerXP - replyStartXp) >= 0.01)
                        CoreDispatch.Post(() =>
                        {
                            if (session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                                || !SignedIn(s) || s.UnifiedId != id) return;
                            try { SyncProgressionChanged?.Invoke(); }
                            catch (Exception ex) { Log.Warning(ex, "Sync progression notification failed"); }
                        });
                    // THE FUSE's cache, off the RAW body (WPF ProfileSyncService.HandleDescentCountdown).
                    if (!countdownApplied && Countdown != null && Descent.DescentCountdownService.TryReadCeremonyAt(json, out var fallbackCeremonyAt))
                        Countdown.ApplyCeremonyAt(fallbackCeremonyAt);
                    if (DescentReader?.HasSeenBlock == true) DescentReader.RequestRefresh("profile synced");
                    CoreSettings.Save();
                    if (stageDue is { } due && StageCeremonyDue is { } speak)
                    {
                        Log.Information("[Descent] Stage {Stage} ceremony released ({Left} still queued).", due, s.DescentPendingStageCeremonies.Count);
                        CoreDispatch.Post(() => { try { speak(due); } catch (Exception ex) { Log.Debug("[Descent] StageCeremonyDue handler threw: {Error}", ex.Message); } });
                    }
                    Interlocked.Increment(ref _syncSuccesses);
                    return true;
                }
                return ApplyOnUi is { } dispatch ? await dispatch(ApplySuccess) : ApplySuccess();
            }
            catch (Exception ex)
            {
                if (ex is OperationCanceledException { InnerException: TimeoutException } && requestStarted != 0)
                    Log.Warning("Profile sync timed out ({Reason}) after {ElapsedMs} ms, flash loop at send={FlashAtSend}, now={FlashNow}",
                        reason, (long)System.Diagnostics.Stopwatch.GetElapsedTime(requestStarted).TotalMilliseconds, flashRunning, CoreFlash.IsRunning);
                else
                    Log.Warning(ex, "Profile sync failed");
                // A late timeout belongs to the request that failed. Do not start a backoff or
                // resolve a streak against the account that signed in while it was outstanding.
                if (session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || s.UnifiedId != id || (requestStarted != 0 && s.AuthToken != tokenUsed)) return false;
                // WPF ProfileSyncService: a shutdown cancellation is not a server failure, but HttpClient.Timeout
                // (a cancellation wrapping a TimeoutException) is a hung proxy and backs off like any other.
                if (!IsExpectedCancellation(ex) || ex.InnerException is TimeoutException)
                    NoteFailureForBackoff(null, tokenUsed ?? s.AuthToken);
                QueueStreakResolve(s, id, session);
                return false;
            }
            finally { _gate.Release(); }
        }

        // WPF ProfileSyncService.cs:1791-1800. The queued action belongs to the request's
        // account and session, even if logout or another login happens before UI dispatch.
        private void ApplyQuestResets(AppSettings s, string account, int session, JObject reply, bool unread)
        {
            bool daily = reply["reset_daily_quest"]?.Type == JTokenType.Boolean && reply.Value<bool>("reset_daily_quest");
            bool weekly = reply["reset_weekly_quest"]?.Type == JTokenType.Boolean && reply.Value<bool>("reset_weekly_quest");
            // WPF ProfileSyncService.cs:2035-2057 settles a deferred break even without stats.
            var stats = (reply["user"] as JObject)?["stats"] as JObject;
            if (!daily && !weekly && ApplyLoginStreak == null) return;
            CoreDispatch.Post(() =>
            {
                if ((!Loaded && !unread) || session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || !SignedIn(s) || s.UnifiedId != account) return;
                ApplyLoginStreak?.Invoke(stats);
                if (!unread && Loaded && daily) ResetDailyQuest?.Invoke();
                if (!unread && Loaded && weekly) ResetWeeklyQuest?.Invoke();
            });
        }

        private void QueueStreakResolve(AppSettings s, string account, int session)
        {
            try
            {
                var engine = StatsEngine?.Invoke();
                var progress = engine?.Progress;
                if (engine == null || progress == null || ResolveStreakBreak == null) return;
                CoreDispatch.Post(() =>
                {
                    if (session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                        || !SignedIn(s) || s.UnifiedId != account || !ReferenceEquals(StatsEngine?.Invoke(), engine)
                        || !ReferenceEquals(engine.Progress, progress)) return;
                    try { ResolveStreakBreak?.Invoke(engine, s, account); }
                    catch (Exception ex) { Log.Warning(ex, "Deferred streak resolve failed"); }
                });
            }
            catch (Exception ex) { Log.Warning(ex, "Deferred streak dispatch failed"); }
        }

        // WPF ProfileSyncService.cs:2208-2220: sticky-true whitelist extends cached premium access
        // (25h > sync interval), saves and notifies Patreon/Lab entitlement, all on the UI dispatcher
        // for the requesting account and session only.
        private void ApplyWhitelist(AppSettings s, string account, int session, JObject reply, bool allowUnread)
        {
            if (reply["patreon_is_whitelisted"]?.Type != JTokenType.Boolean || !reply.Value<bool>("patreon_is_whitelisted")) return;
            var until = UtcNow().AddHours(25);
            CoreDispatch.Post(() =>
            {
                if ((!Loaded && !allowUnread) || session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || !SignedIn(s) || s.UnifiedId != account) return;
                EntitlementTierRule.ExtendPremiumTo(s, until);
                CoreSettings.Save();
                Log.Information("V2 Sync: Whitelisted user - premium access + tier 2 granted via sync");
                try { WhitelistGranted?.Invoke(); }
                catch (Exception ex) { Log.Debug("V2 Sync: whitelist handler threw: {Error}", ex.Message); }
            });
        }

        // WPF ProfileSyncService.cs:1802-1807,2031-2051,2097: the force override, then the stats merge, its save and
        // the day-log rebaseline, on the UI dispatcher for the request's account and session only.
        private void ApplyStats(AppSettings s, string account, int session, JObject reply, bool allowUnread)
        {
            var stats = (reply["user"] as JObject)?["stats"] as JObject;
            var force = reply["force_streak_override"]?.Type == JTokenType.Boolean && reply.Value<bool>("force_streak_override");
            var streak = force ? reply["streak_stats"] as JObject : null;
            var spent = reply["lifetime_points_spent"]?.Type == JTokenType.Integer ? reply.Value<long?>("lifetime_points_spent") : null;
            if (stats == null && streak == null && spent == null) return;
            CoreDispatch.Post(() =>
            {
                if ((!Loaded && !allowUnread) || session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || !SignedIn(s) || s.UnifiedId != account || StatsEngine?.Invoke() is not { } engine) return;
                var quests = StatsQuests?.Invoke();
                try
                {
                    // WPF ProfileSyncService.cs:1919-1922: reconcile before raw stats adoption.
                    if (spent.HasValue) engine.ReconcileLifetimePointsSpent(spent.Value);
                    if (streak != null)
                    {
                        Log.Information("V2 Sync: Force streak override - adopting server streak values");
                        SyncStats.ApplyForceOverride(s, quests?.Progress, streak);
                    }
                    var lifted = stats != null && SyncStats.Merge(s, engine.Progress, quests?.Progress, () => quests?.RecalculateStreak(), stats, force);
                    if (lifted)
                    {
                        // WPF AchievementProgressStreak.SyncCurrentStreak, before the save.
                        s.CurrentStreak = engine.Progress.ConsecutiveDays;
                        s.LastStreakDate = engine.Progress.LastLaunchDate;
                    }
                    if (lifted || streak != null)
                    {
                        CoreSettings.Save();
                        engine.Save();
                        quests?.Save();
                    }
                    if (lifted) StatsDayLog?.Invoke()?.Rebaseline("v2 cloud merge");
                    if (Loaded && (stats != null || streak != null)) _knownProgress |= SyncBody.Field.Stats;
                }
                catch (Exception ex) { Log.Debug("V2 Sync: stats merge failed: {Error}", ex.Message); }
            });
        }

        /// <summary>The profile read's <c>user.stats</c>, merged take-higher into the head's stores exactly as a sync
        /// reply's are (<see cref="ApplyStats"/>), so the push that follows the read already carries the stats block.
        /// WPF sends its stats on that first push and max-merges the reply; this head never uploads stats it has not
        /// reconciled, and a reconciled read is what lets the first reply of a session settle the wallet (WPF
        /// ProfileSyncService.cs:1673, ccp-bugs #1680). Runs inline on the UI thread, queued from any other.</summary>
        public void MergeReadStats(AppSettings s, string account, JObject? stats)
        {
            if (stats == null) return;
            var session = Volatile.Read(ref _sessionVersion);
            CoreDispatch.Post(() =>
            {
                if (!Loaded || session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || !SignedIn(s) || s.UnifiedId != account || StatsEngine?.Invoke() is not { } engine) return;
                var quests = StatsQuests?.Invoke();
                try
                {
                    if (SyncStats.Merge(s, engine.Progress, quests?.Progress, () => quests?.RecalculateStreak(), stats, false))
                    {
                        s.CurrentStreak = engine.Progress.ConsecutiveDays;
                        s.LastStreakDate = engine.Progress.LastLaunchDate;
                        CoreSettings.Save();
                        engine.Save();
                        quests?.Save();
                        StatsDayLog?.Invoke()?.Rebaseline("v2 cloud merge");
                    }
                    _knownProgress |= SyncBody.Field.Stats;
                }
                catch (Exception ex) { Log.Debug("Profile read: stats merge failed: {Error}", ex.Message); }
            });
        }

        private static void PersistMigration()
        {
            if (!CoreSettings.TrySaveImmediate()) throw new IOException("Migration checkpoint was not saved.");
        }

        internal static string SerializeBody(AppSettings s, IEnumerable<string>? achievements,
            ProfileCosmetics? cosmetics = null, SyncBody.Field consent = SyncBody.Field.None,
            bool adopted = false, SyncBody.Field knownProgress = SyncBody.Field.None, Dictionary<string, object>? stats = null)
        {
            var body = JsonConvert.SerializeObject(Body(s, achievements, cosmetics, consent, adopted, knownProgress, stats));
            if (!Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice)) return body;
            var payload = JObject.Parse(body);
            payload["descent_migration"] = new JObject { ["choice"] = s.PendingDescentMigrationChoice };
            return payload.ToString(Formatting.None);
        }

        private bool ReceiveMigrationOffer(AppSettings s, JObject reply, string account, int session, bool countdownRead, string? ceremonyAt)
        {
            if (Descent.DescentAutoRestore.ParseOffer(reply) is not { } offer) return false;
            if (s.DescentMigrationCompleted || Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice))
                return false;
            bool hold;
            lock (_migrationGate)
            {
                if (session != Volatile.Read(ref _sessionVersion)) return false;
                hold = ShouldHoldMigration(countdownRead, ceremonyAt);
                if (hold) (_heldMigrationOffer, _heldMigrationAccount, _heldMigrationSession) = (offer, account, session);
            }
            if (hold) { DescentReader?.NotifySurfaces("descent migration offered"); return false; }
            if (session != Volatile.Read(ref _sessionVersion)) return false;
            if (!ApplyRestore(s, offer, wait: true)) return false;
            ClearHeldMigrationOffer();
            DescentReader?.NotifySurfaces("descent migration committed");
            return true;
        }

        private static void ApplyReplyAck(AppSettings s, JObject reply, DateTime now)
        {
            var ack = reply["descent_migration"] is JObject b
                && b["completed"]?.Type == JTokenType.Boolean && b.Value<bool>("completed");
            if (!Descent.DescentMigrationChoices.IsValid(s.PendingDescentMigrationChoice) || ack)
                ProfileAdopt.ApplySyncResponse(s, reply, now);
            Descent.DescentMigrationAck.Apply(s, reply);
        }

        // All ordinary response handling precedes the local relevel. Until ack, the old server
        // ledger must not resurrect a pending migration, including after a process restart.
        internal static bool ApplyReply(AppSettings s, JObject reply, Descent.DescentStage? stage,
            DateTime now, Action persist)
        {
            ApplyReplyAck(s, reply, now);
            return Descent.DescentAutoRestore.ApplyOffer(s, reply, stage, now, persist);
        }

        // WPF ProfileSyncService.cs:3964. Only successful syncs count, never a 429/409 cooldown stamp.
        public async Task<bool> SyncBeforeRetryAsync()
        {
            var landed = Volatile.Read(ref _syncSuccesses);
            if (!await _gate.WaitAsync(Cooldown)) return false;
            _gate.Release();
            if (Volatile.Read(ref _syncSuccesses) != landed || await PushAsync("purchase-retry")) return true;
            var left = LastSyncTime is { } last ? Cooldown - (UtcNow() - last) : TimeSpan.Zero;
            if (left <= TimeSpan.Zero || left > Cooldown) return false;
            await PurchaseRetryDelay(left + TimeSpan.FromMilliseconds(250));
            return await PushAsync("purchase-retry");
        }

        /// <summary>
        /// WPF SyncProfileAsync:1897-1954, in its order: the force_skills_reset (clear the tree, take the server's points,
        /// or level x PointsPerLevel; ack pending until a response no longer carries the flag), else skill points
        /// wallet-net spend adoption (V2WalletNet, the named lower rule) or MergeMax; the unlocked-skills union (skipped on level_reset, whose own branch unions); then the cloud loadout
        /// into an EMPTY local one only (WPF AdoptCloudCosmetics). Does not save. True when the response carried both
        /// skill_points and unlocked_skills, i.e. the server's skills are now known.
        /// </summary>
        internal bool AdoptFromResponse(AppSettings s, JObject reply, string? syncAccount = null, int? sentSp = null)
        {
            bool Flag(string k) => reply[k]?.Type == JTokenType.Boolean && reply.Value<bool>(k);
            int? points = reply["skill_points"]?.Type == JTokenType.Integer ? reply.Value<int>("skill_points") : null;
            var forceReset = Flag("force_skills_reset");
            if (forceReset && !s.PendingSkillsResetAck)
            {
                var refunded = points ?? s.PlayerLevel * PointsPerLevel;
                Log.Information("V2 Sync: Force skills reset - clearing {Count} skills, setting points to {Points}", s.UnlockedSkills?.Count ?? 0, refunded);
                s.UnlockedSkills = new List<string>();
                global::ConditioningControlPanel.Services.Prizes.SparklesLedger.Write(s, refunded, global::ConditioningControlPanel.Services.Prizes.SparkleSource.SkillTree);
                s.PendingSkillsResetAck = true;
            }
            else if (s.PendingSkillsResetAck && !forceReset)
                s.PendingSkillsResetAck = false;   // the server flag was cleared by our ack
            else if (points is int p)
            {
                // WPF V2WalletNet (#3834): a wallet_net drop adopts a spend made on another device; else raise-only.
                var live = CoreSettings.Current; var account = syncAccount ?? s.UnifiedId;
                if (!string.IsNullOrEmpty(account))
                {
                    var same = string.Equals(live.UnifiedId, account, StringComparison.Ordinal);
                    int? seen = live.WalletNetSeen.TryGetValue(account, out var stored) ? stored : null;
                    var step = global::ConditioningControlPanel.Services.Prizes.V2WalletNet.Decide(same, global::ConditioningControlPanel.Services.Prizes.V2WalletNet.ParseNet(reply["wallet_net"]), seen, p, live.SkillPoints, Flag("level_reset") ? null : sentSp);
                    if (step.NextSp != live.SkillPoints)
                    {
                        Log.Information("V2 Sync: Skill points server={Server}, local={Local} - now {Next}", p, live.SkillPoints, step.NextSp);
                        global::ConditioningControlPanel.Services.Prizes.SparklesLedger.Write(live, step.NextSp, global::ConditioningControlPanel.Services.Prizes.SparkleSource.Synced);
                    }
                    if (same && step.StoreNet is { } net && seen != net)
                        live.WalletNetSeen = new Dictionary<string, int>(live.WalletNetSeen) { [account] = net };
                }
            }
            var skills = reply["unlocked_skills"] as JArray;
            if (skills is { Count: > 0 } && !Flag("level_reset"))
            {
                var local = s.UnlockedSkills ?? new List<string>();
                var add = skills.Values<string>().OfType<string>().Where(k => k.Length > 0 && !local.Contains(k)).Distinct().ToList();
                if (add.Count > 0)
                {
                    Log.Information("V2 Sync: Adding {Count} unlocked skills from server: {Skills}", add.Count, string.Join(", ", add));
                    s.UnlockedSkills = local.Concat(add).ToList();
                }
            }
            try
            {
                // WPF AdoptCloudCosmetics (ProfileSyncService.cs:2845): an unequip still owed to /v2/equip means the
                // echo's frame and avatar are what the player just took off.
                // A revisioned Studio edit from another device supersedes a nonempty local look,
                // including a deliberate clear. No background sync may overwrite an unsent local edit.
                if (_sanitizeCosmetics != null && !s.ProfileEquipPushOwed && !s.ProfileStudioPushOwed && !string.IsNullOrEmpty(syncAccount)
                    && syncAccount == s.UnifiedId && reply["studio_revision"] is JValue { Type: JTokenType.Integer } revision
                    && revision.Value<long>() > 0 && (s.ProfileEquipAccount != syncAccount || revision.Value<long>() > s.ProfileStudioRevision)
                    && (reply["cosmetics"] is JObject || reply["cosmetics"]?.Type == JTokenType.Null))
                {
                    s.ProfileCosmetics = _sanitizeCosmetics(reply["cosmetics"]?.ToObject<ProfileCosmetics>());
                    s.ProfileEquipAccount = syncAccount;
                    s.ProfileStudioRevision = revision.Value<long>();
                }
                else if (_sanitizeCosmetics != null && (reply["studio_revision"] == null
                    || (reply["studio_revision"] is JValue { Type: JTokenType.Integer } first && first.Value<long>() == 0))
                    && reply["cosmetics"] is JObject c && s.ProfileCosmetics.IsEmpty && !s.ProfileEquipPushOwed
                    && !s.ProfileStudioPushOwed && s.ProfileStudioRevision == 0)
                {
                    var clean = _sanitizeCosmetics(c.ToObject<ProfileCosmetics>());
                    if (!clean.IsEmpty)
                    {
                        s.ProfileCosmetics = clean;
                        Log.Information("Adopted cloud profile cosmetics (banner {Banner}, accent {Accent}, {Pins} pinned) into an empty local loadout",
                            clean.BannerId ?? "none", clean.Accent ?? "none", clean.PinnedAchievements.Count);
                    }
                }
            }
            catch (Exception ex) { Log.Debug("AdoptCloudCosmetics skipped: {E}", ex.Message); }
            // WPF ProfileSyncService:2175-2231: time takes higher; a companion's whole record
            // is selected by level, then lifetime XP. Missing fields never arm a defaults push.
            // Own try like the cosmetics block: a malformed record must not skip ApplySyncResponse/ClaimWebXp.
            try
            {
                if (reply["total_conditioning_minutes"] is { Type: JTokenType.Integer or JTokenType.Float } minutes)
                {
                    // Take-higher through ProfileAdopt, whose ConditioningMinutesLifted the head rebaselines on.
                    if (ProfileAdopt.AdoptConditioningMinutes(s, minutes.Value<double>())) LifetimeLifted?.Invoke();
                    _knownProgress |= SyncBody.Field.TotalConditioningMinutes;
                }
                if (reply["companion_progress"] is JObject companions)
                {
                    foreach (var entry in companions.Properties())
                    {
                        if (!int.TryParse(entry.Name, out var id) || entry.Value is not JObject record) continue;
                        var server = record.ToObject<CompanionProgress>();
                        if (server == null) continue;
                        s.CompanionProgressData.TryGetValue(id, out var local);
                        if (local == null || server.Level > local.Level
                            || server.Level == local.Level && server.TotalXPEarned > local.TotalXPEarned)
                            s.CompanionProgressData[id] = server;
                    }
                    _knownProgress |= SyncBody.Field.CompanionProgress;
                }
            }
            catch (Exception ex) { Log.Debug("Companion/time merge skipped: {E}", ex.Message); }
            return points != null && skills != null;
        }

        /// <summary>WPF SyncProfileAsync:1970-1985: a new web XP claim is persisted (and saved) BEFORE its XP is added, so a
        /// crash under-pays once instead of paying twice; skipped on level_reset, whose level/XP overwrite would eat it. The
        /// id then goes back as <c>web_xp_claim_ack</c> on every push.</summary>
        internal void ClaimWebXp(AppSettings s, JObject reply, bool allowUnread = false, int? responseSession = null, string? responseAccount = null)
        {
            if (reply["web_xp"]?["claim"] is not JObject claim || reply["level_reset"]?.Type == JTokenType.Boolean && reply.Value<bool>("level_reset")) return;
            var id = claim["id"]?.Type == JTokenType.String ? (string?)claim["id"] : null;
            var amount = claim["amount"]?.Type == JTokenType.Integer ? (int)claim["amount"]! : 0;
            if (string.IsNullOrEmpty(id) || amount <= 0 || id == s.LastWebXpClaimId) return;
            var account = responseAccount ?? s.UnifiedId;
            var session = responseSession ?? Volatile.Read(ref _sessionVersion);
            CoreDispatch.Post(() =>
            {
                // WPF ProfileSyncService:1970-1985 pays immediately. Keep its id/save/payment together on UI dispatch.
                if ((!Loaded && !allowUnread) || session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || !SignedIn(s) || s.UnifiedId != account || s.LastWebXpClaimId == id) return;
                s.LastWebXpClaimId = id;
                CoreSettings.Save();
                ProgressionBank.AddClaimed(amount);
            });
        }

        /// <summary>WPF SkillTreeService.PointsPerLevel (the force-reset refund when the server sends no balance).</summary>
        private const int PointsPerLevel = 1;

        /// <summary>WPF NudgeSyncSoon: one coalesced push, 3 s out or just past the cooldown.</summary>
        public void Nudge(string reason)
        {
            if (!Loaded) return;
            var s = CoreSettings.Current;
            var account = s.UnifiedId;
            var session = Volatile.Read(ref _sessionVersion);
            var ticket = unchecked(session + 1);
            if (Interlocked.Exchange(ref _nudgePending, ticket) == ticket) return;
            var now = UtcNow();
            var wait = NudgeSettle;
            if (LastSyncTime is { } last && now - last < Cooldown)
                wait = Cooldown - (now - last) + NudgeCooldownSlack;
            if (SyncFailureBackoff.ShouldSkip(now, _blockedUntilUtc, _backoffToken, s.AuthToken, _backoffOffset, ServerClock.Offset)
                && _blockedUntilUtc is { } blocked && blocked - now + NudgeCooldownSlack > wait)
                wait = blocked - now + NudgeCooldownSlack;
            _ = Task.Delay(wait).ContinueWith(async _ =>
            {
                Interlocked.CompareExchange(ref _nudgePending, 0, ticket);
                if (session != Volatile.Read(ref _sessionVersion) || !ReferenceEquals(s, CoreSettings.Current)
                    || s.UnifiedId != account) return;
                await PushAsync(reason);
            }, TaskScheduler.Default);
        }

        /// <summary>A heartbeat reply's body, off the UI thread. It carries the server's effective_tier
        /// (WPF ProfileSyncService hands the same body to EntitlementTierSync.Offer).</summary>
        public Action<string>? HeartbeatBody;

        /// <summary>The response with the identity used for the request. Never log the token.</summary>
        public Action<string, string?, string>? HeartbeatIdentityBody;

        /// <summary>WPF StartHeartbeat: one within the first seconds (spread, row B243), then every 120 s.</summary>
        public void StartHeartbeat()
        {
            DescentReader?.OnSignedIn();
            if (_heartbeat != null) return;
            _heartbeat = new Timer(_ => _ = HeartbeatAsync(), null, FirstHeartbeatSpread * Math.Clamp(Spread(), 0, 1), HeartbeatInterval);
            Log.Information("Heartbeat started (every {Seconds}s)", HeartbeatInterval.TotalSeconds);
        }

        internal bool HeartbeatRunning => Volatile.Read(ref _heartbeat) != null;

        public void StopHeartbeat()
        {
            Interlocked.Exchange(ref _heartbeat, null)?.Dispose();
        }

        /// <summary>WPF's four fields (Core <see cref="SyncBody.Heartbeat"/>); is_active is false only while the
        /// idle tracker says idle (WPF ProfileSyncService.cs:639, <c>App.ActivityTracker?.IsIdle != true</c>).</summary>
        public Task<bool> HeartbeatAsync()
        {
            var s = CoreSettings.Current;
            if (!SignedIn(s)) return Task.FromResult(false);
            var id = s.UnifiedId!;
            var token = s.AuthToken;
            return new V2AuthService(() => s, _handler).SendHeartbeatAsync(id, ActivityIdleTracker.Current?.IsIdle != true, _inSession(), body =>
            {
                HeartbeatBody?.Invoke(body);
                HeartbeatIdentityBody?.Invoke(id, token, body);
            }, () =>
            {
                if (ReferenceEquals(s, CoreSettings.Current) && string.Equals(s.UnifiedId, id, StringComparison.Ordinal)
                    && string.Equals(s.AuthToken, token, StringComparison.Ordinal)) StopHeartbeat();
            });
        }
    }
}
