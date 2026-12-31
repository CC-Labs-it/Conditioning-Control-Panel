using System;
using System.Collections.Generic;
using ConditioningControlPanel.Models;

namespace ConditioningControlPanel.Services
{
    /// <summary>
    /// The settings half of WPF <c>MainWindow.ClearProgressionData</c> (logout, account switch,
    /// account deletion): zeroes local progression, quest/usage streaks, season/OG and voids the XP
    /// watermark. Identity fields are untouched; the caller saves and resets quests/achievements.
    /// </summary>
    public static class ProgressionClear
    {
        public static void Apply(AppSettings s, bool clearMigration = false)
        {
            // The sign-in and sync replies restore minutes and companion records by taking the
            // higher value, and cosmetics only into an empty loadout. Never seed that merge with A's data.
            if (clearMigration)
            {
                s.TotalConditioningMinutes = 0;
                s.CompanionProgressData = new();
                s.ProfileCosmetics = new();
                s.ProfileEquipAccount = null;
                s.ProfileStudioRevision = 0;
                s.ProfileStudioPushOwed = false;
                s.ProfileEquipUpdatedMs = 0;
                s.ProfileEquipPushOwed = false;
            }
            // Progression
            s.PlayerXP = 0;
            s.PlayerLevel = 1;
            Prizes.SparklesLedger.Write(s, 0, Prizes.SparkleSource.Reset);
            s.UnlockedSkills = new List<string>();
            s.SeasonalStreakRecoveryUsed = false;
            s.StreakFixCharges = 0; // per-account, server-authoritative balance
            s.HighestLevelEver = 0;

            // WPF retains this state. Avalonia clears it with its locally applied migration ledger.
            if (clearMigration)
            {
                // Migration state belongs to the account whose ledger was just cleared. A pending
                // choice cannot survive without that ledger; the server can re-offer on the next login.
                s.PendingDescentMigrationChoice = null;
                s.DescentEpoch = 0;
                s.DescentMigrationCompleted = false;
                s.DescentMigrationChoice = null;
                s.DescentMigrationOffered = false;
                s.DescentCycleXpBonus = 1.0;
                s.DescentCycle = 0;
                s.DescentAnchorUtc = null;
                s.DescentVeteranArchive = false;
                s.DescentPreMigrationLevel = 0;
                s.DescentPreMigrationLifetimeXp = 0;
                s.DescentPendingStageCeremonies = new List<int>();
                s.DescentLastStageDripDate = null;
            }

            // Quest streak. The Perfect Week latch goes with it: leaving it standing means an
            // incoming account whose cloud streak happens to equal the old account's latch has
            // its milestone silently eaten (the latch is a "already paid for THIS streak" mark
            // and it belongs to the account being cleared).
            s.DailyQuestStreak = 0;
            s.LastDailyQuestDate = null;
            s.LastPerfectWeekStreakAwarded = 0;

            // Mobile quest ledger mirror — per-account, server-authoritative; the next
            // account's sync re-adopts its own figures.
            s.MobileQuestDailyCompleted = 0;
            s.MobileQuestWeeklyCompleted = 0;
            s.MobileQuestXP = 0;

            // Streak shields
            s.StreakShieldsRemaining = 0;
            s.LastStreakShieldResetDate = null;
            s.StreakShieldUsedDates = new List<DateTime>();

            // Usage streaks
            s.CurrentStreak = 0;
            s.LastStreakDate = null;
            s.HighestStreak = 0;

            // Usage stats
            s.NightTimeUsageCount = 0;
            s.EarlyMorningUsageCount = 0;

            // Rerolls
            s.FreeRerollsUsedToday = 0;
            s.LastRerollResetDate = null;

            // Season / OG
            s.IsSeason0Og = false;
            s.CurrentSeason = null;
            s.PatreonTier = 0;
            s.GraceClosedTier = null;
            s.GraceClosedAtUtc = null;
            s.InviteGrantUntil = null; // an invite week is the old account's, never the next one's
            // Same for what the server said about the old account: none of it follows to the next one.
            s.ServerTierSeen = null;
            s.PatreonMember = false;
            s.PostGrants = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            s.ServerPaidUntil = null;
            s.PassEndsUtc = null;

            // This is the ONLY deliberate "yes, really zero me" surface in the app (logout,
            // account switch, account deletion), so it is the one place allowed to void the
            // server-confirmed XP watermark. Everything above just zeroed local progression;
            // leaving the watermark standing would make the sync service refuse to push the
            // new account's numbers as a regression of the old account's. (#865)
            ProfileAdopt.ClearXpWatermark(s, "explicit progression clear (logout / account switch)");
        }
    }
}
