using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using ConditioningControlPanel.Models;
using Serilog;

namespace ConditioningControlPanel.Services;

/// <summary>
/// The head-free half of WPF <c>AchievementService</c>: owns the progress object and its
/// <see cref="AchievementStore"/>, unlocks, the dirty flag and the <see cref="Unlocked"/> event.
/// Timers, Track* counters, haptics, popups and dispatcher marshalling stay in the head.
///
/// <para><see cref="Unlocked"/> is raised synchronously on the caller's thread; the WPF wrapper
/// marshals it to the UI thread exactly as it did before (DispatcherHelper.RunOnUI).</para>
/// </summary>
internal sealed class AchievementEngine
{
    private readonly AchievementStore _store;
    private readonly Func<bool> _canUnlockExclusive;
    private volatile bool _isDirty;

    public AchievementEngine(AchievementStore store, Func<bool>? canUnlockExclusive = null)
    {
        _store = store;
        _canUnlockExclusive = canUnlockExclusive ?? (() => CanUnlockExclusive);
        Progress = store.Load();
        Progress.AltTabPressedThisSession = false; // WPF AchievementService.cs:145
        ResetContinuousSpiral(); // WPF AchievementService.cs:85-86: a saved run never resumes.
    }

    // WPF Services/Progression/AchievementService.cs:642-680. Keep the <=10s boundary (including clock rollback).
    public void TrackPanicPressed(DateTime? now = null)
    {
        Progress.LastPanicPressTime = now ?? DateTime.Now;
        IsDirty = true;
    }

    public void TrackSessionStart()
    {
        Progress.ResetSessionTracking();
        Progress.TotalSessionsStarted++;
        CheckRelapse();
        _isDirty = true;
    }

    public void TrackSessionAbandoned()
    {
        Progress.TotalSessionsAbandoned++;
        _isDirty = true;
    }

    public void CheckRelapse(DateTime? now = null)
    {
        if (Progress.LastPanicPressTime is { } last && ((now ?? DateTime.Now) - last).TotalSeconds <= 10)
            TryUnlock("relapse");
    }

    public void CheckEffectCombinations(AppSettings settings)
    {
        if (!Progress.HasSystemOverload && settings.BubblesEnabled && settings.BouncingTextEnabled && settings.SpiralEnabled)
        {
            Progress.HasSystemOverload = true;
            IsDirty = true;
            TryUnlock("system_overload");
        }
        if (!Progress.HasTotalLockdown && settings.StrictLockEnabled && !settings.PanicKeyEnabled && settings.PinkFilterEnabled)
        {
            Progress.HasTotalLockdown = true;
            IsDirty = true;
            TryUnlock("total_lockdown");
        }
    }

    // WPF AchievementService.cs:905-969. The caller supplies the session-start settings.
    public void TrackSessionComplete(string sessionName, double durationMinutes, bool noPanicEnabled, bool strictLockEnabled)
    {
        Progress.CompletedSessions.Add(sessionName);
        if (durationMinutes > Progress.LongestSessionMinutes) Progress.LongestSessionMinutes = durationMinutes;
        if (durationMinutes >= 180) TryUnlock("deep_sleep");
        if (noPanicEnabled)
        {
            Progress.CompletedSessionWithNoPanic = true;
            TryUnlock("what_panic_button");
        }
        var name = sessionName.ToLowerInvariant();
        if (name.Contains("distant doll")) TryUnlock("sofa_decor");
        if (name.Contains("good girls") && strictLockEnabled)
        {
            Progress.CompletedGoodGirlsWithStrictLock = true;
            TryUnlock("look_but_dont_touch");
        }
        if (name.Contains("morning drift") && DateTime.Now.Hour is >= 6 and < 9)
        {
            Progress.CompletedMorningDriftInMorning = true;
            TryUnlock("morning_glory");
        }
        if (name.Contains("gamer girl") && !Progress.AltTabPressedThisSession)
        {
            Progress.CompletedGamerGirlNoAltTab = true;
            TryUnlock("player_2_disconnected");
        }
        IsDirty = true;
    }

    // WPF GamificationBridge.cs:531-562.
    public void RemoteSessionStarted()
    {
        Progress.RemoteCommandsThisSession = 0;
        TryUnlockExclusive("hand_over_control");
    }

    public void RemoteSessionEnded() => Progress.RemoteCommandsThisSession = 0;

    public void TrackRemoteCommand()
    {
        Progress.RemoteCommandsThisSession++;
        if (Progress.RemoteCommandsThisSession >= AchievementRules.PuppetStringsRemoteCommands) TryUnlockExclusive("puppet_strings");
    }

    public AchievementProgress Progress { get; private set; }

    /// <summary>Set by any mutation; cleared by a save; re-armed by a failed write.</summary>
    public bool IsDirty { get => _isDirty; set => _isDirty = value; }

    /// <summary>
    /// When true, TryUnlock still records achievements but does not raise <see cref="Unlocked"/>.
    /// Used during post-login sync to silently restore cloud achievements.
    /// </summary>
    public bool SuppressPopups { get; set; }

    public event EventHandler<Achievement>? Unlocked;

    /// <summary>
    /// <see cref="AchievementStore.Write"/> holds the lock and lands the bytes atomically. A failed
    /// write re-arms the dirty flag so the next autosave tick retries.
    /// </summary>
    private void Write()
    {
        if (!_store.Write(() => Progress)) _isDirty = true;
    }

    // WPF AchievementService.cs:855-859.
    public void TrackAltTab()
    {
        Progress.AltTabPressedThisSession = true;
        _isDirty = true;
    }

    // WPF AchievementService.cs:814-818.
    public void TrackXPEarned(double amount)
    {
        Progress.TotalXPEarned += amount;
        _isDirty = true;
    }

    public void TrackSkillPointsSpent(int amount)
    {
        if (amount <= 0) return;
        Progress.LifetimeSkillPointsSpent += amount;
        _isDirty = true;
        if (Progress.LifetimeSkillPointsSpent >= AchievementRules.WindowShoppingPointsSpent) TryUnlock("window_shopping");
    }

    public void ReconcileLifetimePointsSpent(long serverValue)
    {
        if (serverValue <= Progress.LifetimeSkillPointsSpent) return;
        Progress.LifetimeSkillPointsSpent = serverValue;
        _isDirty = true;
        if (Progress.LifetimeSkillPointsSpent >= AchievementRules.WindowShoppingPointsSpent) TryUnlock("window_shopping");
    }

    public void Save()
    {
        _isDirty = false;
        Write();
    }

    /// <summary>The head's 30s autosave tick: write off the calling thread, only when dirty.</summary>
    public Task SaveIfDirtyAsync()
    {
        if (!_isDirty) return Task.CompletedTask;
        _isDirty = false;
        return Task.Run(Write);
    }

    /// <summary>Fresh, empty progress, persisted at once (logout).</summary>
    public void Reset()
    {
        Progress = new AchievementProgress();
        Save();
    }

    /// <summary>WPF ProfileSyncService.cs:2099-2118: union cloud ids directly, including
    /// ids from newer catalogs, save once, and never announce a historical unlock.</summary>
    public void RestoreCloudAchievements(System.Collections.Generic.IEnumerable<string> ids)
    {
        var changed = false;
        foreach (var id in ids)
        {
            if (string.IsNullOrEmpty(id) || Progress.IsUnlocked(id)) continue;
            Progress.Unlock(id);
            changed = true;
        }
        if (changed) Save();
    }

    private static readonly ConcurrentDictionary<string, byte> _alreadyUnlockedNoted = new();

    /// <summary>True the first time an already-held achievement is re-asked for in this run.</summary>
    internal static bool FirstAlreadyUnlockedNote(string achievementId) =>
        _alreadyUnlockedNoted.TryAdd(achievementId, 0);

    /// <summary>Unlock, persist immediately, then raise <see cref="Unlocked"/> once unless suppressed.</summary>
    public bool TryUnlock(string achievementId)
    {
        if (Progress.IsUnlocked(achievementId))
        {
            // Once per id per run. Minute trackers and every bubble pop re-ask for an achievement
            // they already hold, which wrote a line a second and pushed the useful lines out of
            // bug reports (#1268 #1269).
            if (FirstAlreadyUnlockedNote(achievementId))
                Log.Debug("Achievement {Id} already unlocked (further repeats not logged)", achievementId);
            return false;
        }

        Log.Debug("TryUnlock called for: {Id}", achievementId);

        if (!Achievement.All.TryGetValue(achievementId, out var achievement))
        {
            Log.Warning("Unknown achievement ID: {Id}", achievementId);
            return false;
        }

        Progress.Unlock(achievementId);
        Save(); // Save immediately on unlock

        Log.Information("🏆 Achievement unlocked: {Name} (ID: {Id}){Suppressed}", achievement.Name, achievementId,
            SuppressPopups ? " (popup suppressed)" : "");

        if (SuppressPopups) return true;

        try
        {
            Unlocked?.Invoke(this, achievement);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to fire achievement event");
        }

        return true;
    }

    /// <summary>
    /// Whether the current user may EARN patron-exclusive achievements. Gates only new earns via
    /// <see cref="TryUnlockExclusive"/>; cloud restore uses the ungated <see cref="TryUnlock"/>, so a
    /// user who earned an exclusive and later downgraded keeps it.
    /// </summary>
    public static bool CanUnlockExclusive => CoreEntitlement.HasPremium;

    /// <summary>Unlock every level milestone at or below <paramref name="level"/> (was WPF
    /// AchievementService.CheckLevelAchievements; both heads call this one).</summary>
    public void CheckLevelAchievements(int level)
    {
        foreach (var (id, milestone) in AchievementRules.LevelMilestones)
            if (level >= milestone) TryUnlock(id);
    }

    /// <summary>WPF AchievementService.cs:345-357: retroactive launch streak awards.</summary>
    public void CheckDailyMaintenance()
    {
        if (Progress.ConsecutiveDays >= AchievementRules.DailyMaintenanceConsecutiveDays)
            TryUnlock("daily_maintenance");
        if (Progress.ConsecutiveDays >= AchievementRules.ThirtyDayDollConsecutiveDays)
            TryUnlock("thirty_day_doll");
    }

    /// <summary>A bubble-count answer: the correct-answer streak (mathematicians_nightmare) and the totals.</summary>
    public void TrackBubbleCountResult(bool correct)
    {
        if (correct)
        {
            Progress.BubbleCountCorrectStreak++;
            if (Progress.BubbleCountCorrectStreak > Progress.BubbleCountBestStreak)
                Progress.BubbleCountBestStreak = Progress.BubbleCountCorrectStreak;
            if (Progress.BubbleCountCorrectStreak >= AchievementRules.MathematiciansNightmareStreak)
                TryUnlock("mathematicians_nightmare");
        }
        else
        {
            Progress.BubbleCountCorrectStreak = 0;
        }
        TrackBubbleCountGameResult(correct);
    }

    /// <summary>WPF TrackBubblesPopped: batch count, unlock, persist; return every 100-bubble milestone
    /// crossed so the head credits points and presents one notification.</summary>
    public int TrackBubblesPopped(int count)
    {
        if (count <= 0) return 0;
        int before = Progress.TotalBubblesPopped;
        Progress.TotalBubblesPopped += count;
        IsDirty = true;
        if (before < AchievementRules.PopTheThoughtBubbles && Progress.TotalBubblesPopped >= AchievementRules.PopTheThoughtBubbles)
            TryUnlock("pop_the_thought");
        Save();
        return Progress.TotalBubblesPopped / 100 - before / 100;
    }

    /// <summary>WPF AchievementService.TrackVideoWatched: minutes to the total, screen_time at 10 h.
    /// Returns the minutes so the caller can credit quests (WPF App.Quests.TrackVideoMinutes).</summary>
    public double TrackVideoWatched(double seconds)
    {
        if (seconds <= 0) return 0;
        var minutes = seconds / 60.0;
        Progress.TotalVideoMinutes += minutes;
        _isDirty = true;
        Save();
        if (Progress.TotalVideoMinutes >= AchievementRules.ScreenTimeVideoMinutes) TryUnlock("screen_time");
        return minutes;
    }

    /// <summary>An ambient pop reached a 100-pop milestone (the lifetime total); the head shows WPF's popup.</summary>
    public event Action<int>? BubbleMilestone;

    /// <summary>WPF AchievementService.cs:378-413 ambient credit; milestone presentation stays in the head.</summary>
    public void TrackBubblePopped()
    {
        Progress.TotalBubblesPopped++;
        IsDirty = true;
        if (Progress.TotalBubblesPopped >= AchievementRules.PopTheThoughtBubbles) TryUnlock("pop_the_thought");
        if (Progress.TotalBubblesPopped % 100 == 0)
        {
            var settings = CoreSettings.Current;
            var previous = settings.SkillPoints;
            global::ConditioningControlPanel.Services.Prizes.SparklesLedger.Write(settings, settings.SkillPoints + 1, global::ConditioningControlPanel.Services.Prizes.SparkleSource.BubbleMilestone);
            CoreSettings.Save();
            SparklePointRewards.PublishCredit(previous, settings.SkillPoints, SparklePointSource.BubbleMilestone);
            // WPF ShowBubbleMilestoneNotification (AchievementService.cs:593): a failing popup never undoes the credit.
            try { BubbleMilestone?.Invoke(Progress.TotalBubblesPopped); }
            catch (Exception ex) { Serilog.Log.Debug("bubble milestone handler: {E}", ex.Message); }
        }
        if (Progress.TotalBubblesPopped % 50 == 0) Save();
    }

    /// <summary>WPF AchievementService.TrackFlashImage: one more image shown, retinal_burn at 5000.
    /// The caller credits quests (WPF App.Quests.TrackFlashImage).</summary>
    public void TrackFlashImage()
    {
        Progress.TotalFlashImages++;
        _isDirty = true;
        if (Progress.TotalFlashImages >= AchievementRules.RetinalBurnFlashImages) TryUnlock("retinal_burn");
    }

    /// <summary>WPF GamificationBridge.OnKeywordTriggerFired: count every fire; magic_word and pavlov (exclusive) at their thresholds.</summary>
    public void TrackKeywordTrigger()
    {
        Progress.KeywordTriggersFired++;
        _isDirty = true;
        TryUnlockExclusive("magic_word");
        if (Progress.KeywordTriggersFired >= AchievementRules.PavlovKeywordTriggers) TryUnlockExclusive("pavlov");
    }

    /// <summary>WPF GamificationBridge.OnGazePopped: one bubble popped by gaze, hands_free (exclusive) at 50.</summary>
    public void TrackGazePop()
    {
        Progress.GazePops++;
        _isDirty = true;
        if (Progress.GazePops >= AchievementRules.HandsFreeGazePops) TryUnlockExclusive("hands_free");
    }

    /// <summary>WPF GamificationBridge.cs:79,441-469: Deeper editor save increments EnhancementsBuilt,
    /// unlocks not_a_video_editor, and unlocks mad_scientist at 5+ rules.</summary>
    public void TrackEnhancementSaved(int ruleCount)
    {
        Progress.EnhancementsBuilt++;
        _isDirty = true;
        TryUnlock("not_a_video_editor");
        if (ruleCount >= AchievementRules.MadScientistRules) TryUnlock("mad_scientist");
    }

    /// <summary>WPF AchievementService.TrackSkillPointsEarned:823: the lifetime Sparkles-earned stat.</summary>
    public void TrackSkillPointsEarned(int amount)
    {
        if (amount <= 0) return;
        Progress.TotalSkillPointsEarned += amount;
        _isDirty = true;
    }

    /// <summary>WPF Services/GamificationBridge.cs:361-380: count every send, then check milestones.</summary>
    public void TrackCompanionMessage()
    {
        Progress.CompanionMessages++;
        IsDirty = true;
        TryUnlock("pleased_to_meet_you");
        if (Progress.CompanionMessages >= AchievementRules.PillowTalkMessages) TryUnlock("pillow_talk");
    }

    /// <summary>WPF AchievementService.TrackTimeBasedProgress :226-238, the achievement half of a pink
    /// filter tick: minutes to the total, rose_tinted_reality at 10 h. The caller credits quests.</summary>
    public void TrackPinkFilterMinutes(double minutes)
    {
        if (minutes <= 0) return;
        Progress.TotalPinkFilterMinutes += minutes;
        _isDirty = true;
        if (Progress.TotalPinkFilterMinutes >= AchievementRules.RoseTintedPinkFilterMinutes) TryUnlock("rose_tinted_reality");
    }

    /// <summary>WPF AchievementService.TrackTimeBasedProgress:473-485, lifetime Deeper player time.</summary>
    public void TrackDeeperMinutes(double minutes)
    {
        if (minutes <= 0) return;
        Progress.DeeperMinutes += minutes;
        _isDirty = true;
        if (Progress.DeeperMinutes >= AchievementRules.PermanentResidentDeeperMinutes) TryUnlock("permanent_resident");
    }

    /// <summary>WPF TrackTimeBasedProgress :249-275, the spiral tick: total and continuous minutes,
    /// spiral_eyes at 20 continuous, threadbare at 10 h. The caller credits quests.</summary>
    public void TrackSpiralMinutes(double minutes)
    {
        if (minutes <= 0) return;
        Progress.TotalSpiralMinutes += minutes;
        Progress.ContinuousSpiralMinutes += minutes;
        _isDirty = true;
        if (Progress.ContinuousSpiralMinutes >= 20) TryUnlock("spiral_eyes");
        if (Progress.TotalSpiralMinutes >= AchievementRules.ThreadbareSpiralMinutes) TryUnlock("threadbare");
    }

    /// <summary>WPF TrackTimeBasedProgress :252: the spiral is off, so the continuous run restarts.</summary>
    public void ResetContinuousSpiral()
    {
        if (Progress.ContinuousSpiralMinutes == 0) return;
        Progress.ContinuousSpiralMinutes = 0;
        _isDirty = true;
    }

    /// <summary>WPF AchievementService.TrackLockCardCompletion :508-544 minus its quest and Chaster
    /// calls (the head makes those): count + immediate save, word_perfect, typing_tutor, obedience_reflex.</summary>
    public void TrackLockCardCompletion(double seconds, int errors, int phrases)
    {
        Progress.TotalLockCardsCompleted++;
        _isDirty = true;
        Log.Information("Lock card tracked. Total lock cards completed: {Count}", Progress.TotalLockCardsCompleted);
        Save();
        if (Progress.TotalLockCardsCompleted >= AchievementRules.WordPerfectLockCards) TryUnlock("word_perfect");
        if (errors == 0)
        {
            Progress.HasPerfectLockCard = true;
            TryUnlock("typing_tutor");
        }
        if (phrases >= 3 && seconds < 15)
        {
            if (seconds < Progress.FastestLockCardSeconds) Progress.FastestLockCardSeconds = seconds;
            TryUnlock("obedience_reflex");
        }
    }

    /// <summary>WPF AchievementService.TrackMindWipeDuration: clean_slate at 60 s of continuous loop.</summary>
    public void TrackMindWipeDuration(double seconds)
    {
        Progress.ContinuousMindWipeSeconds = seconds;
        _isDirty = true;
        if (seconds >= 60) TryUnlock("clean_slate");
    }

    /// <summary>WPF AchievementService.TrackBubbleCountGameStarted.</summary>
    public void TrackBubbleCountGameStarted()
    {
        Progress.TotalBubbleCountGames++;
        _isDirty = true;
    }

    /// <summary>WPF AchievementService.TrackCornerHit: the first bouncing-text corner hit unlocks corner_hit.</summary>
    public void TrackCornerHit()
    {
        if (Progress.HasHitCorner) return;
        Progress.HasHitCorner = true;
        _isDirty = true;
        TryUnlock("corner_hit");
    }

    /// <summary>WPF AchievementService.TrackAvatarClick (:610): 20 clicks in 10 s unlocks neon_obsession
    /// (with the haptic easter-egg pattern), 150 in 60 s unlocks needy_doll.</summary>
    public void TrackAvatarClick()
    {
        if (Progress.TrackAvatarClick())
        {
            _ = CoreHaptics.Service?.AvatarEasterEggPatternAsync();
            TryUnlock("neon_obsession");
        }
        if (Progress.TrackNeedyDollClick()) TryUnlock("needy_doll");
        _isDirty = true;
    }

    /// <summary>WPF TrackAttentionCheckPassed: totals and eyes_front.</summary>
    public void TrackAttentionCheckPassed(bool isVideo = false)
    {
        Progress.TotalAttentionChecksPassed++;
        if (isVideo) Progress.VideoAttentionChecksPassed++;
        _isDirty = true;
        if (Progress.TotalAttentionChecksPassed >= AchievementRules.EyesFrontAttentionChecks) TryUnlock("eyes_front");
    }

    /// <summary>WPF TrackAttentionCheckFailed: failures and mercy_beggar.</summary>
    public void TrackAttentionCheckFailed()
    {
        Progress.AttentionCheckFailures++;
        _isDirty = true;
        if (Progress.AttentionCheckFailures >= AchievementRules.MercyBeggarFailures) TryUnlock("mercy_beggar");
    }

    public void TrackVideoAttentionCheckFailed()
    {
        Progress.VideoAttentionChecksFailed++;
        _isDirty = true;
    }

    public void TrackBubbleCountGameResult(bool success)
    {
        if (success) Progress.TotalBubbleCountCorrect++;
        else Progress.TotalBubbleCountFailed++;
        _isDirty = true;
    }

    /// <summary>A graded run finished (WPF GamificationBridge.OnQuizCompleted, the QuizService.QuizCompleted
    /// subscriber): breaks the walk-out streak and feeds teachers_pet / held_back / top_of_the_class / honor_roll.</summary>
    public void TrackQuizCompleted(bool passed, bool perfect, string? category)
    {
        Progress.IntakeQuitStreak = 0;
        if (passed)
        {
            Progress.QuizFailStreak = 0;
            if (++Progress.QuizzesPassed >= AchievementRules.TeachersPetPasses) TryUnlockExclusive("teachers_pet");
        }
        else if (++Progress.QuizFailStreak >= AchievementRules.HeldBackFailStreak) TryUnlockExclusive("held_back");

        if (perfect)
        {
            TryUnlockExclusive("top_of_the_class");
            if (!string.IsNullOrEmpty(category) && Progress.PerfectedQuizCategories.Add(category)
                && Progress.PerfectedQuizCategories.Count >= AchievementRules.HonorRollCategories)
                TryUnlockExclusive("honor_roll");
        }
        _isDirty = true;
    }

    /// <summary>A graded run was walked out of (WPF GamificationBridge.OnQuizAbandoned).</summary>
    public void TrackQuizAbandoned()
    {
        if (++Progress.IntakeQuitStreak >= AchievementRules.HeldBackQuitStreak) TryUnlockExclusive("held_back");
        _isDirty = true;
    }

    /// <summary>
    /// Unlock count filtered by exclusivity. The free (false) and patron (true) counts are
    /// deliberately separate and must never be summed. An earned IsPremiumFeature badge counts
    /// unconditionally - it is a receipt, and a lapse never takes it back.
    /// </summary>
    public int GetUnlockedCount(bool exclusive)
    {
        var count = 0;
        foreach (var id in Progress.UnlockedAchievements)
            if (Achievement.All.TryGetValue(id, out var a) && a.IsExclusive == exclusive) count++;
        return count;
    }

    /// <summary>
    /// Total filtered by exclusivity. THE PREMIUM-PROGRAM RULE lives here: a locked
    /// IsPremiumFeature badge is in the total only for a user who could earn it; an unlocked one
    /// always. Parked (IsHidden) achievements are never counted.
    /// </summary>
    public int GetTotalCount(bool exclusive)
    {
        var hasPremium = CoreEntitlement.HasPremium;
        var count = 0;
        foreach (var a in Achievement.All.Values)
        {
            if (a.IsHidden || a.IsExclusive != exclusive) continue;
            if (a.IsPremiumFeature && !hasPremium && !Progress.IsUnlocked(a.Id)) continue;
            count++;
        }
        return count;
    }

    /// <summary>Blended pair for one-line surfaces (profile bubble); never for the tab's counters.</summary>
    public (int Unlocked, int Total) GetReachableCounts()
    {
        var hasPremium = CoreEntitlement.HasPremium;
        int unlocked = 0, total = 0;
        foreach (var a in Achievement.All.Values)
        {
            if (Progress.IsUnlocked(a.Id)) { unlocked++; total++; continue; }
            if (a.IsHidden) continue;
            if ((a.IsExclusive || a.IsPremiumFeature) && !hasPremium) continue;
            total++;
        }
        return (unlocked, total);
    }

    /// <summary>No-op (false) for non-entitled users; otherwise exactly <see cref="TryUnlock"/>.</summary>
    public bool TryUnlockExclusive(string achievementId)
    {
        if (Progress.IsUnlocked(achievementId)) return false;
        if (!_canUnlockExclusive())
        {
            Log.Debug("Exclusive achievement {Id} withheld — user not entitled", achievementId);
            return false;
        }
        return TryUnlock(achievementId);
    }
}
