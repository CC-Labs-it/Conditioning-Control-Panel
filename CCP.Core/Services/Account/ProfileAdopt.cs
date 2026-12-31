using System;
using System.Collections.Generic;
using System.Linq;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Descent;
using Newtonsoft.Json.Linq;
using Serilog;
using static ConditioningControlPanel.Services.V2AuthService;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The pure half of the cloud profile adopt, moved from WPF ProfileSyncService /
    /// V2AuthServiceHead so every head adopts server values by the same rules: the XP watermark,
    /// take-higher level/XP, the season key and the curve epoch. Mutates the settings it is given
    /// and never saves; the caller saves and repaints. The long rationale for each rule stays on
    /// the WPF delegates in ProfileSyncService (#865, #920, B-7, #1270).
    /// </summary>
    public static class ProfileAdopt
    {
        public const double MeaningfulProgressXp = 100;

        /// <summary>WPF ProgressionService.ActiveCurveEpoch, read off the given settings.</summary>
        public static int Epoch(AppSettings s) =>
            s.DescentEpoch == XpCurve.CurveEpochDescent ? XpCurve.CurveEpochDescent : XpCurve.CurveEpochLegacy;

        /// <summary>WPF App.Progression.GetTotalXP(PlayerLevel, PlayerXP).</summary>
        public static double TotalXp(AppSettings s) => XpCurve.GetTotalXP(s.PlayerLevel, s.PlayerXP, Epoch(s));

        internal static void RecordProgress(AppSettings s, string? account, string reason,
            int? serverLevel = null, double? serverTotal = null)
        {
            if (string.IsNullOrEmpty(account) || (s.PlayerLevel <= 1 && s.PlayerXP <= 0)) return;
            var total = TotalXp(s);
            if (serverLevel >= s.PlayerLevel && serverTotal >= total) return;
            var entries = (s.ProgressHistory ?? new List<AppSettings.ProgressSnapshot>()).TakeLast(4).ToList();
            entries.Add(new(DateTime.UtcNow, account, reason, s.PlayerLevel, s.PlayerXP, total, serverLevel, serverTotal));
            s.ProgressHistory = entries;
        }

        /// <summary>The (account, season)-scoped watermark that applies, or 0. V2 identities only.</summary>
        public static double ActiveXpWatermark(AppSettings settings)
        {
            if (settings.LastConfirmedServerXp <= 0) return 0;
            var account = settings.UnifiedId ?? string.Empty;
            if (account.Length == 0) return 0;
            if (!string.Equals(settings.LastConfirmedServerXpAccount ?? string.Empty, account, StringComparison.Ordinal)) return 0;
            var season = settings.CurrentSeason ?? string.Empty;
            if (!string.Equals(settings.LastConfirmedServerXpSeason ?? string.Empty, season, StringComparison.Ordinal)) return 0;
            return settings.LastConfirmedServerXp;
        }

        /// <summary>Record the total client and server now agree on; a client that kept a higher local does not agree.</summary>
        public static void RecordAgreedServerXp(AppSettings settings, double serverTotalXp, double clientTotalXp, string site)
        {
            if (serverTotalXp < MeaningfulProgressXp) return;
            if (string.IsNullOrEmpty(settings.UnifiedId))
            {
                Log.Debug("[XP watermark] {Site}: not arming — legacy identity has no account/season scope", site);
                return;
            }
            if (clientTotalXp > serverTotalXp + 0.01)
            {
                Log.Debug("[XP watermark] {Site}: not recording {Sx} — this client kept a higher local total ({Cx}), so there is no agreement to record",
                    site, (int)serverTotalXp, (int)clientTotalXp);
                return;
            }
            var account = settings.UnifiedId!;
            var season = settings.CurrentSeason ?? string.Empty;
            var previous = ActiveXpWatermark(settings);
            settings.LastConfirmedServerXpAccount = account;
            settings.LastConfirmedServerXpSeason = season;
            settings.LastConfirmedServerXp = serverTotalXp;
            if (previous > 0 && serverTotalXp < previous)
                Log.Information("[XP watermark] {Site}: LOWERED {Old} -> {New} — this client adopted the server's figure, so that is what both sides now agree on. The send-guard follows it down.",
                    site, (int)previous, (int)serverTotalXp);
            else
                Log.Debug("[XP watermark] {Site}: set to {Xp} for account {Account} season {Season}", site, (int)serverTotalXp, account, season);
        }

        /// <summary>Void the watermark (season rollover, logout/account switch).</summary>
        public static void ClearXpWatermark(AppSettings? settings, string reason)
        {
            if (settings == null) return;
            if (settings.LastConfirmedServerXp <= 0 && settings.LastConfirmedServerXpAccount == null) return;
            Log.Information("[XP watermark] cleared ({Reason}) - was {Xp} for season {Season}",
                reason, (int)settings.LastConfirmedServerXp, settings.LastConfirmedServerXpSeason ?? "(none)");
            settings.LastConfirmedServerXp = 0;
            settings.LastConfirmedServerXpAccount = null;
            settings.LastConfirmedServerXpSeason = null;
        }

        /// <summary><c>user.curve_epoch</c>: 0 or 1, anything else (including absent) is null.</summary>
        public static int? ParseCurveEpoch(JToken? token)
        {
            if (token is null || token.Type != JTokenType.Integer) return null;
            var v = token.Value<long>();
            return v == XpCurve.CurveEpochLegacy || v == XpCurve.CurveEpochDescent ? (int)v : null;
        }

        /// <summary>WPF ProfileSyncService.ParseHeartbeatProgression: the heartbeat's <c>progression</c> block, or null
        /// when the body is empty, not JSON, has no block, or its numbers are not numbers or out of range. Pure.</summary>
        public static (int Level, double TotalXp, string? Season)? ParseHeartbeatProgression(string? body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            JObject root;
            try { root = JObject.Parse(body); } catch { return null; }
            if (root["progression"] is not JObject prog) return null;
            // WPF ProfileSyncService.cs:846-849: a level past int range throws; skip it with a Debug log.
            try
            {
                var level = prog["level"]?.Type == JTokenType.Integer ? prog["level"]!.Value<int>() : 0;
                var xp = prog["xp"];
                if (level <= 0 || xp is null || (xp.Type != JTokenType.Integer && xp.Type != JTokenType.Float)) return null;
                var season = prog["current_season"]?.Type == JTokenType.String ? prog["current_season"]!.Value<string>() : null;
                return (level, xp.Value<double>(), season);
            }
            catch (Exception ex)
            {
                Log.Debug("Heartbeat progression read skipped: {Error}", ex.Message);
                return null;
            }
        }

        /// <summary>The re-priced ledger once this install follows the server's curve, or null when nothing moves.</summary>
        public static (int Level, double XpIntoLevel)? CurveEpochReprice(int localEpoch, int? serverEpoch, bool ceremonyPending, int level, double xpIntoLevel)
        {
            if (serverEpoch is null || ceremonyPending) return null;
            if (serverEpoch.Value != XpCurve.CurveEpochLegacy && serverEpoch.Value != XpCurve.CurveEpochDescent) return null;
            if (serverEpoch.Value == localEpoch) return null;
            return XpCurve.RepriceLedger(level, xpIntoLevel, localEpoch, serverEpoch.Value);
        }

        /// <summary>WPF ProfileSyncService.ApplyServerCurveEpoch's settings half. True when the ledger moved.</summary>
        public static bool ApplyCurveEpoch(AppSettings settings, int? serverEpoch)
        {
            if (serverEpoch is null) return false;
            var repriced = CurveEpochReprice(Epoch(settings), serverEpoch,
                DescentMigrationChoices.IsValid(settings.PendingDescentMigrationChoice), settings.PlayerLevel, settings.PlayerXP);
            if (repriced is null) return false;
            settings.DescentEpoch = serverEpoch.Value;
            settings.PlayerLevel = repriced.Value.Level;
            settings.PlayerXP = repriced.Value.XpIntoLevel;
            if (settings.PlayerLevel > settings.HighestLevelEver) settings.HighestLevelEver = settings.PlayerLevel;
            return true;
        }

        /// <summary>WPF ProfileSyncService.cs:427-489: a profile read may adopt a positive
        /// server lead only on a clean, scoped ledger. Does not save or advance the season.</summary>
        public static bool AdoptProfilePoll(AppSettings settings, int serverLevel, double serverTotalXp, string? serverSeason)
        {
            if (settings.OfflineMode || string.IsNullOrEmpty(settings.UnifiedId)) return false;
            if (serverLevel <= 0 || serverTotalXp <= 0 || double.IsNaN(serverTotalXp)) return false;
            if (DescentMigrationChoices.IsValid(settings.PendingDescentMigrationChoice)) return false;
            if (serverSeason != null && !string.Equals(serverSeason, settings.CurrentSeason ?? string.Empty, StringComparison.Ordinal))
                return false;

            var localTotalXp = TotalXp(settings);
            if (serverTotalXp <= localTotalXp + 0.01) return false;
            var watermark = ActiveXpWatermark(settings);
            if (watermark <= 0 || localTotalXp > watermark + 0.01) return false;

            settings.PlayerLevel = serverLevel;
            settings.PlayerXP = XpCurve.GetCurrentLevelXP(serverLevel, serverTotalXp, Epoch(settings));
            RecordAgreedServerXp(settings, serverTotalXp, TotalXp(settings), "profile poll");
            return true;
        }

        /// <summary>True if the string is a "yyyy-MM" month key.</summary>
        public static bool LooksLikeMonthKey(string k) =>
            k.Length == 7 && k[4] == '-' && int.TryParse(k.Substring(0, 4), out _) && int.TryParse(k.Substring(5, 2), out _);

        /// <summary>Adopt only a well-formed server season key strictly after the local one (or when local has none usable).</summary>
        public static bool ShouldAdoptServerSeason(string? serverSeason, string? localSeason)
        {
            if (string.IsNullOrWhiteSpace(serverSeason) || !LooksLikeMonthKey(serverSeason!)) return false;
            if (string.IsNullOrWhiteSpace(localSeason) || !LooksLikeMonthKey(localSeason!)) return true;
            return string.CompareOrdinal(serverSeason!, localSeason!) > 0;
        }

        /// <summary>
        /// The login-path adopt (WPF V2AuthServiceHead.ApplyUserDataToSettings): identity, the linked-tier
        /// grace extension, then level/XP take-higher by TOTAL XP. Does not save.
        /// </summary>
        public static void ApplyUserData(AppSettings settings, V2User user, string? authToken, DateTime nowUtc)
        {
            ApplyIdentity(settings, user, authToken);
            EntitlementTierRule.ExtendGrace(settings, user.PatreonTier, nowUtc);
            if (user.Level <= 0) return;
            var localTotalXp = TotalXp(settings);
            if (user.Xp >= localTotalXp)
            {
                settings.PlayerLevel = user.Level;
                settings.PlayerXP = XpCurve.GetCurrentLevelXP(user.Level, user.Xp, Epoch(settings));
            }
            else
                Log.Information("[V2Auth] Keeping local progress (higher): Local Level {LocalLevel} ({LocalXP} total) > Server Level {ServerLevel} ({ServerXP} total)",
                    settings.PlayerLevel, (int)localTotalXp, user.Level, user.Xp);
        }

        /// <summary>WPF SkillTreeService.OnSeasonReset (:673-704), its settings half: the seasonal streak and quest
        /// latches. StreakFixCharges and the tree are deliberately kept. Does not save.</summary>
        public static void ClearSeasonalLatches(AppSettings settings)
        {
            settings.SeasonalStreakRecoveryUsed = false;
            settings.CurrentStreak = 0;
            settings.LastStreakDate = null;
            settings.DailyQuestStreak = 0;
            settings.LastDailyQuestDate = null;
            settings.LastPerfectWeekStreakAwarded = 0;
        }

        /// <summary>WPF ProfileSyncService.RefuseDescentEraLevelReset: no season reset is legitimate after the Descent
        /// (migrated account, clock past the epoch, or either season key post-Descent). Rationale stays on the WPF delegate.</summary>
        public static bool RefuseDescentEraLevelReset(string? serverSeason, string? localSeason, bool migrationCompleted, DateTime nowUtc) =>
            migrationCompleted || nowUtc >= DescentEpochs.SeasonsEndUtc
            || DescentEpochs.IsPostDescentSeasonKey(serverSeason) || DescentEpochs.IsPostDescentSeasonKey(localSeason);

        /// <summary>WPF sync merge: any server lead is adopted on a clean ledger (local at or under the watermark);
        /// otherwise only a lead over 5000 XP.</summary>
        public static double ServerAheadBand(AppSettings settings, double localTotalXp)
        {
            var watermark = ActiveXpWatermark(settings);
            return watermark > 0 && localTotalXp <= watermark + 0.01 ? 0 : 5000;
        }

        /// <summary>
        /// The <c>/v2/user/sync</c> response: conditioning minutes take-higher, then user level/xp/season
        /// (ProfileSyncService.SyncProfileAsync): curve epoch, season forward, then <c>level_reset</c> (with the
        /// Descent refusal) or the server-ahead adopt, then the agreed watermark. Everything else is ignored.
        /// An accepted level_reset sets SeasonResetPending and raises <see cref="SeasonAdvanced"/> so the shell runs
        /// its silent bookkeeping (WPF ProfileSyncService.cs:2469). Does not save.
        /// </summary>
        public static void ApplySyncResponse(AppSettings settings, JObject response, DateTime nowUtc)
        {
            // WPF ProfileSyncService.cs:2172 reads the response field, independently of user.
            AdoptConditioningMinutes(settings, response.Value<double?>("total_conditioning_minutes"));
            if (response["user"] is not JObject node) return;
            var user = node.ToObject<V2User>()!;
            ApplyCurveEpoch(settings, user.CurveEpoch);
            if (ShouldAdoptServerSeason(user.CurrentSeason, settings.CurrentSeason))
            {
                Log.Information("V2 Sync: season key advanced {Old} -> {New}", settings.CurrentSeason ?? "(none)", user.CurrentSeason);
                settings.CurrentSeason = user.CurrentSeason;
                ClearXpWatermark(settings, "season rollover");
                SeasonAdvanced?.Invoke(settings);
            }
            if (response["level_reset"]?.Type == JTokenType.Boolean && response.Value<bool>("level_reset"))
            {
                if (RefuseDescentEraLevelReset(user.CurrentSeason, settings.CurrentSeason, settings.DescentMigrationCompleted, nowUtc))
                    Log.Warning("[Descent] REFUSED a server level_reset. KEEPING Level {Level}; the server offered Level {ServerLevel} / XP {ServerXp}",
                        settings.PlayerLevel, user.Level, user.Xp);
                else
                {
                    RecordProgress(settings, settings.UnifiedId, "level reset", user.Level, user.Xp);
                    ClearXpWatermark(settings, "admin level_reset");
                    Log.Information("V2 Sync: Level reset by admin — forcing Level {Level}, XP {Xp}", user.Level, user.Xp);
                    settings.PlayerLevel = user.Level;
                    settings.PlayerXP = XpCurve.GetCurrentLevelXP(user.Level, user.Xp, Epoch(settings));
                    settings.HighestLevelEver = user.HighestLevelEver;
                    settings.UnlockedSkills = ((response["unlocked_skills"] as JArray)?.Values<string>().OfType<string>() ?? Enumerable.Empty<string>())
                        .Union(settings.UnlockedSkills ?? new List<string>()).ToList();
                    // WPF ProfileSyncService.cs:2250 -> SkillTreeService.OnSeasonReset (:673-704): the seasonal streak and
                    // quest latches go; the tree and the fix charges stay. Its trailing push is refused by WPF's own
                    // sync gate (the reply is still being handled), so the next ordinary sync carries the cleared streak.
                    ClearSeasonalLatches(settings);
                    // WPF ProfileSyncService.cs:2469: a level_reset IS the reset. One-shot from the server, so no loop.
                    settings.SeasonResetPending = true;
                    SeasonAdvanced?.Invoke(settings);
                }
            }
            else if (user.Level > 0)
            {
                var localTotalXp = TotalXp(settings);
                if (user.Xp > localTotalXp + ServerAheadBand(settings, localTotalXp))
                {
                    Log.Information("V2 Sync: Server XP higher — adopting Level {ServerLevel} XP {ServerXp} (local was {LocalXp})",
                        user.Level, user.Xp, (int)localTotalXp);
                    settings.PlayerLevel = user.Level;
                    settings.PlayerXP = XpCurve.GetCurrentLevelXP(user.Level, user.Xp, Epoch(settings));
                }
                // WPF ProfileSyncService.cs:2314-2357: level 1 is too empty to trust, even with XP.
                else if (localTotalXp > user.Xp + 75000 && user.Level > 1)
                {
                    RecordProgress(settings, settings.UnifiedId, "server lower", user.Level, user.Xp);
                    Log.Warning("[Anti-cheat] V2 Sync: Server clamped XP to Level {Level}, XP {Xp} (local level {LocalLevel}, total {Local})",
                        user.Level, user.Xp, settings.PlayerLevel, localTotalXp);
                    settings.PlayerLevel = user.Level;
                    settings.PlayerXP = XpCurve.GetCurrentLevelXP(user.Level, user.Xp, Epoch(settings));
                }
            }
            RecordAgreedServerXp(settings, user.Xp, TotalXp(settings), "V2 sync");
        }

        /// <summary>
        /// The read-before-write adopt (WPF ProfileSyncService.ReadServerProfileBeforePushAsync) after the curve
        /// epoch: level/XP take-higher, the season key forward only (clearing the watermark), and the watermark
        /// when the server's season is the one we sync under. Returns true when the season advanced.
        /// Conditioning minutes are opt-in for Avalonia, which rebaselines on ConditioningMinutesLifted.
        /// WPF keeps its own merge and rebaseline (ProfileSyncService.cs:2172-2187).
        /// </summary>
        public static bool AdoptReadBeforeWrite(AppSettings settings, V2User user, bool adoptConditioningMinutes = false)
        {
            if (adoptConditioningMinutes) AdoptConditioningMinutes(settings, user.TotalConditioningMinutes);
            var localTotalXp = TotalXp(settings);
            var keepSeason = settings.CurrentSeason;
            var seasonAdvances = ShouldAdoptServerSeason(user.CurrentSeason, keepSeason);
            var serverTotalXp = (double)user.Xp;
            if (user.Level > 0 && serverTotalXp >= localTotalXp)
            {
                settings.PlayerLevel = user.Level;
                settings.PlayerXP = XpCurve.GetCurrentLevelXP(user.Level, serverTotalXp, Epoch(settings));
            }
            if (seasonAdvances)
            {
                Log.Information("Read-before-write: season key advanced {Old} -> {New}",
                    string.IsNullOrEmpty(keepSeason) ? "(none)" : keepSeason, user.CurrentSeason);
                settings.CurrentSeason = user.CurrentSeason;
                ClearXpWatermark(settings, "season rollover (read-before-write)");
                SeasonAdvanced?.Invoke(settings);
            }
            var scopedSeason = settings.CurrentSeason ?? string.Empty;
            if (string.Equals(user.CurrentSeason ?? string.Empty, scopedSeason, StringComparison.Ordinal))
                RecordAgreedServerXp(settings, serverTotalXp, TotalXp(settings), "read-before-write");
            else
                Log.Debug("Read-before-write: server season {SS} is not the scope we sync under ({LS}) — not recording a watermark",
                    string.IsNullOrEmpty(user.CurrentSeason) ? "(none)" : user.CurrentSeason,
                    string.IsNullOrEmpty(scopedSeason) ? "(none)" : scopedSeason);
            return seasonAdvances;
        }
        /// <summary>A confirmed server season advanced during profile sync, or a level_reset was accepted: the
        /// head runs its silent season bookkeeping (WPF NudgeSeasonRecap / TryPresentSeasonRecap).</summary>
        public static event Action<AppSettings>? SeasonAdvanced;
        internal static void RaiseSeasonAdvanced(AppSettings settings) => SeasonAdvanced?.Invoke(settings);

        /// <summary>Raised after a cloud merge lifted <see cref="AppSettings.TotalConditioningMinutes"/>. The head
        /// re-baselines its FeatureDayLog here, as WPF ProfileSyncService.cs:2187 does, so the gain is not credited
        /// to today (the "1,000-minute day" bug).</summary>
        public static event Action<AppSettings>? ConditioningMinutesLifted;

        // WPF ProfileSyncService: cloud minutes can lift the local total, never reduce it. True when it lifted.
        internal static bool AdoptConditioningMinutes(AppSettings settings, double? cloudMinutes)
        {
            if (cloudMinutes is not { } minutes || !double.IsFinite(minutes)
                || minutes <= settings.TotalConditioningMinutes) return false;
            settings.TotalConditioningMinutes = minutes;
            ConditioningMinutesLifted?.Invoke(settings);
            return true;
        }
    }
}
