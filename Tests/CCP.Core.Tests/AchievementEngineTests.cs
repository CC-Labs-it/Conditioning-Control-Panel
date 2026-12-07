using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// <see cref="AchievementEngine"/> against a sandbox achievements.json, never the real one.
/// The rules mirror WPF AchievementService.TryUnlock / TryUnlockExclusive as they stood before
/// the move (unlock -> save -> event once; suppressed still persists; exclusive needs premium).
/// </summary>
public sealed class AchievementEngineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ccp-ach-engine-").FullName;
    private string MainPath => Path.Combine(_dir, "achievements.json");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string FreeId => Achievement.All.Values.First(a => !a.IsExclusive).Id;
    private static string ExclusiveId => Achievement.All.Values.First(a => a.IsExclusive).Id;

    private static bool OnDisk(string path, string id) =>
        new AchievementStore(path).Load().IsUnlocked(id);

    [Fact]
    // WPF AchievementService.cs:873-884,1108-1121.
    public void SessionTrackingCountsStartsAndAbandons()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.Progress.AltTabPressedThisSession = true;
        engine.TrackSessionStart();
        Assert.Equal(1, engine.Progress.TotalSessionsStarted);
        Assert.False(engine.Progress.AltTabPressedThisSession);
        Assert.True(engine.IsDirty);
        engine.IsDirty = false;
        engine.TrackSessionAbandoned();
        Assert.Equal(1, engine.Progress.TotalSessionsAbandoned);
        Assert.True(engine.IsDirty);
    }

    [Theory]
    [InlineData(180, false, "deep_sleep")]
    [InlineData(1, true, "what_panic_button")]
    public void SessionCompletionAwardsAchievements(double minutes, bool noPanic, string id)
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.TrackSessionComplete("Test session", minutes, noPanic, false);
        Assert.True(engine.Progress.IsUnlocked(id));
    }

    [Fact]
    public void SessionCompletionRecordsProgressAndChecksSessionConditions()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.TrackSessionComplete("The Distant Doll", 45, false, false);
        engine.TrackSessionComplete("Good Girls Don't Cum", 30, false, true);
        engine.Progress.AltTabPressedThisSession = true;
        engine.TrackSessionComplete("Gamer Girl", 10, false, false);
        Assert.Contains("The Distant Doll", engine.Progress.CompletedSessions);
        Assert.Equal(45, engine.Progress.LongestSessionMinutes);
        Assert.True(engine.Progress.IsUnlocked("sofa_decor"));
        Assert.True(engine.Progress.IsUnlocked("look_but_dont_touch"));
        Assert.False(engine.Progress.IsUnlocked("player_2_disconnected"));
        engine.Progress.AltTabPressedThisSession = false;
        engine.TrackSessionComplete("Gamer Girl", 10, false, false);
        Assert.True(engine.Progress.IsUnlocked("player_2_disconnected"));
        Assert.True(engine.IsDirty);
    }

    [Fact]
    public void AltTabTrackingSetsDirtyAndDoesNotSurviveRestart()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.TrackAltTab();
        Assert.True(engine.Progress.AltTabPressedThisSession);
        Assert.True(engine.IsDirty);
        engine.Save();
        var restarted = new AchievementEngine(new AchievementStore(MainPath));
        Assert.False(restarted.Progress.AltTabPressedThisSession);
    }

    // WPF GamificationBridge.cs:531-562.
    [Fact]
    public void RemoteAchievementsCountPerSessionAndRespectEntitlement()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath), () => true);
        var start = typeof(AchievementEngine).GetMethod("RemoteSessionStarted");
        var command = typeof(AchievementEngine).GetMethod("TrackRemoteCommand");
        var end = typeof(AchievementEngine).GetMethod("RemoteSessionEnded");
        Assert.NotNull(start);
        Assert.NotNull(command);
        Assert.NotNull(end);
        start!.Invoke(engine, null);
        Assert.True(engine.Progress.IsUnlocked("hand_over_control"));
        for (var i = 0; i < 99; i++) command!.Invoke(engine, null);
        Assert.False(engine.Progress.IsUnlocked("puppet_strings"));
        end!.Invoke(engine, null);
        Assert.Equal(0, engine.Progress.RemoteCommandsThisSession);
        start.Invoke(engine, null);
        for (var i = 0; i < 100; i++) command!.Invoke(engine, null);
        Assert.True(engine.Progress.IsUnlocked("puppet_strings"));
        var denied = new AchievementEngine(new AchievementStore(Path.Combine(_dir, "denied.json")), () => false);
        start.Invoke(denied, null);
        for (var i = 0; i < 100; i++) command!.Invoke(denied, null);
        Assert.False(denied.Progress.IsUnlocked("hand_over_control"));
        Assert.False(denied.Progress.IsUnlocked("puppet_strings"));
    }

    // WPF GamificationBridge.cs:79,441-469.
    [Fact]
    public void DeeperSaveCountsBuildsAndUnlocksNotAVideoEditorAndMadScientist()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath), () => false);
        engine.TrackEnhancementSaved(4);
        Assert.Equal(1, engine.Progress.EnhancementsBuilt);
        Assert.True(OnDisk(MainPath, "not_a_video_editor"));
        Assert.False(engine.Progress.IsUnlocked("mad_scientist"));

        engine.IsDirty = false;
        engine.TrackEnhancementSaved(4);
        Assert.Equal(2, engine.Progress.EnhancementsBuilt);
        Assert.True(engine.IsDirty);
        Assert.False(engine.Progress.IsUnlocked("mad_scientist"));

        engine.TrackEnhancementSaved(5);
        Assert.Equal(3, engine.Progress.EnhancementsBuilt);
        Assert.True(OnDisk(MainPath, "mad_scientist"));

        var fivePath = Path.Combine(_dir, "five.json");
        var fresh = new AchievementEngine(new AchievementStore(fivePath), () => false);
        fresh.TrackEnhancementSaved(6);
        Assert.Equal(1, fresh.Progress.EnhancementsBuilt);
        Assert.True(OnDisk(fivePath, "not_a_video_editor"));
        Assert.True(OnDisk(fivePath, "mad_scientist"));
    }

    // Restack b164 (#3712): WPF ProfileSyncService.cs:2099-2118.
    [Fact]
    public void CloudRestoreUnionsPersistsUnknownAndExclusiveIdsWithoutAnnouncing()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.TryUnlock(FreeId);
        engine.Progress.TotalBubblesPopped = 7;
        var notices = 0;
        engine.Unlocked += (_, _) => notices++;
        engine.RestoreCloudAchievements(new[] { ExclusiveId, "future-cloud-id", FreeId, ExclusiveId });
        engine.RestoreCloudAchievements(Array.Empty<string>());
        var saved = new AchievementStore(MainPath).Load();
        Assert.True(saved.IsUnlocked(FreeId));
        Assert.True(saved.IsUnlocked(ExclusiveId));
        Assert.True(saved.IsUnlocked("future-cloud-id"));
        Assert.Equal(7, saved.TotalBubblesPopped);
        Assert.Equal(0, notices);
        Assert.False(engine.SuppressPopups);
        Assert.False(engine.IsDirty);
    }

    [Theory]
    [InlineData(true, true, true, true, false, true, true, true)]
    [InlineData(true, true, true, false, false, true, true, false)]
    [InlineData(false, true, true, true, false, true, false, true)]
    [InlineData(false, true, true, false, false, true, false, false)]
    [InlineData(true, false, true, true, true, true, false, false)]
    [InlineData(true, true, false, true, false, false, false, false)]
    public void EffectCombinationsUnlockOnlyWhenComplete(bool bubbles, bool bouncing, bool spiral,
        bool strict, bool panic, bool pink, bool overload, bool lockdown)
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        var settings = new AppSettings { BubblesEnabled = bubbles, BouncingTextEnabled = bouncing,
            SpiralEnabled = spiral, StrictLockEnabled = strict, PanicKeyEnabled = panic, PinkFilterEnabled = pink };
        var notices = 0;
        engine.Unlocked += (_, _) => notices++;
        engine.CheckEffectCombinations(settings);
        engine.CheckEffectCombinations(settings);
        Assert.Equal(overload, engine.Progress.HasSystemOverload);
        Assert.Equal(lockdown, engine.Progress.HasTotalLockdown);
        Assert.Equal(overload, engine.Progress.IsUnlocked("system_overload"));
        Assert.Equal(lockdown, engine.Progress.IsUnlocked("total_lockdown"));
        Assert.Equal((overload ? 1 : 0) + (lockdown ? 1 : 0), notices);
    }

    [Theory]
    [InlineData(6, false, false)]
    [InlineData(7, true, false)]
    [InlineData(30, true, true)]
    public void DailyMaintenanceUsesLaunchStreakThresholds(int days, bool daily, bool thirty)
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.Progress.ConsecutiveDays = days;
        engine.CheckDailyMaintenance();
        Assert.Equal(daily, engine.Progress.IsUnlocked("daily_maintenance"));
        Assert.Equal(thirty, engine.Progress.IsUnlocked("thirty_day_doll"));
        Assert.Equal(daily, OnDisk(MainPath, "daily_maintenance"));
        Assert.Equal(thirty, OnDisk(MainPath, "thirty_day_doll"));
    }

    [Fact]
    public void CompanionMessagesUnlockAtWpfThresholdAndKeepCounting()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.TrackCompanionMessage();
        Assert.Equal(1, engine.Progress.CompanionMessages);
        Assert.True(engine.Progress.IsUnlocked("pleased_to_meet_you"));
        Assert.False(engine.Progress.IsUnlocked("pillow_talk"));
        engine.Progress.CompanionMessages = AchievementRules.PillowTalkMessages - 1;
        engine.TrackCompanionMessage();
        Assert.True(engine.Progress.IsUnlocked("pillow_talk"));
        engine.IsDirty = false;
        engine.TrackCompanionMessage();
        Assert.Equal(AchievementRules.PillowTalkMessages + 1, engine.Progress.CompanionMessages);
        Assert.True(engine.IsDirty);
    }

    [Fact]
    public void Pop_credit_unlocks_at_1000_awards_points_and_flushes_every_50()
    {
        var dir = Directory.CreateTempSubdirectory("ccp-bubble-credit-");
        var s = CoreSettings.Current; var points = s.SkillPoints;
        try
        {
            var path = Path.Combine(dir.FullName, "achievements.json");
            var engine = new AchievementEngine(new AchievementStore(path));
            engine.Progress.TotalBubblesPopped = 949;
            engine.TrackBubblePopped();
            Assert.Equal(950, new AchievementStore(path).Load().TotalBubblesPopped);
            Assert.Equal(points, s.SkillPoints);
            var milestones = new System.Collections.Generic.List<int>();
            engine.BubbleMilestone += milestones.Add;
            for (var i = 0; i < 50; i++) engine.TrackBubblePopped();
            Assert.True(engine.Progress.IsUnlocked("pop_the_thought"));
            Assert.Equal(points + 1, s.SkillPoints);
            Assert.Equal(new[] { 1000 }, milestones);   // WPF ShowBubbleMilestoneNotification, once per hundred
        }
        finally { s.SkillPoints = points; dir.Delete(true); }
    }

    [Fact]
    public void BubbleBatchCrossesEveryMilestoneAndPersists()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.Progress.TotalBubblesPopped = 95;
        Assert.Equal(3, engine.TrackBubblesPopped(255));
        Assert.Equal(350, new AchievementStore(MainPath).Load().TotalBubblesPopped);
        Assert.Equal(0, engine.TrackBubblesPopped(0));
        Assert.Equal(0, engine.TrackBubblesPopped(-5));
        Assert.Equal(350, engine.Progress.TotalBubblesPopped);
        Assert.Equal(1, engine.TrackBubblesPopped(50));
        Assert.Equal(6, engine.TrackBubblesPopped(600));
        Assert.True(engine.Progress.IsUnlocked("pop_the_thought"));
        Assert.True(new AchievementStore(MainPath).Load().IsUnlocked("pop_the_thought"));
    }

    [Fact]
    public void AttentionTrackersCountAndUnlockAtWpfThresholds()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        var p = engine.Progress;
        engine.TrackAttentionCheckPassed();
        engine.TrackAttentionCheckPassed();
        engine.TrackAttentionCheckPassed(isVideo: true);
        Assert.Equal((3, 1), (p.TotalAttentionChecksPassed, p.VideoAttentionChecksPassed));
        engine.TrackVideoAttentionCheckFailed();
        Assert.Equal(1, p.VideoAttentionChecksFailed);

        engine.TrackAttentionCheckFailed(); engine.TrackAttentionCheckFailed();
        Assert.False(p.IsUnlocked("mercy_beggar"));
        engine.TrackAttentionCheckFailed();                  // 3rd failure
        Assert.Equal(3, p.AttentionCheckFailures);
        Assert.True(OnDisk(MainPath, "mercy_beggar"));

        while (p.TotalAttentionChecksPassed < 99) engine.TrackAttentionCheckPassed();
        Assert.False(p.IsUnlocked("eyes_front"));
        engine.TrackAttentionCheckPassed();                  // 100th pass
        Assert.True(OnDisk(MainPath, "eyes_front"));
    }

    [Fact]
    public void DeeperMinutesUnlockPermanentResidentAtThreshold()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.TrackDeeperMinutes(599);
        Assert.Equal(599, engine.Progress.DeeperMinutes);
        Assert.False(engine.Progress.IsUnlocked("permanent_resident"));
        engine.TrackDeeperMinutes(1);
        Assert.Equal(600, engine.Progress.DeeperMinutes);
        Assert.True(OnDisk(MainPath, "permanent_resident"));
    }

    /// <summary>WPF AchievementService.TrackTimeBasedProgress :226-275.</summary>
    [Fact]
    public void PinkMinutesUnlockAtWpfThreshold()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        var p = engine.Progress;
        p.TotalPinkFilterMinutes = 599.5;
        engine.TrackPinkFilterMinutes(0.4);
        Assert.False(p.IsUnlocked("rose_tinted_reality"));
        engine.TrackPinkFilterMinutes(0.1);
        Assert.True(OnDisk(MainPath, "rose_tinted_reality"));
    }

    [Fact]
    public void SpiralMinutesUnlockAtWpfThresholdsAndContinuousRunResets()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        var p = engine.Progress;
        engine.TrackSpiralMinutes(19.9);
        engine.ResetContinuousSpiral();                     // spiral went off screen
        engine.TrackSpiralMinutes(0.2);
        Assert.False(p.IsUnlocked("spiral_eyes"));
        Assert.Equal(20.1, p.TotalSpiralMinutes, 6);
        engine.TrackSpiralMinutes(19.8);
        Assert.True(OnDisk(MainPath, "spiral_eyes"));

        p.TotalSpiralMinutes = 599.9;
        Assert.False(p.IsUnlocked("threadbare"));
        engine.TrackSpiralMinutes(0.1);
        Assert.True(OnDisk(MainPath, "threadbare"));
    }

    [Fact]
    public async Task LoadingSavedSpiralStartsANewContinuousRun()
    {
        var prior = new AchievementEngine(new AchievementStore(MainPath));
        prior.TrackSpiralMinutes(15);
        prior.Save();
        Assert.Equal(15, new AchievementStore(MainPath).Load().ContinuousSpiralMinutes);

        var engine = new AchievementEngine(new AchievementStore(MainPath));
        Assert.Equal(0, engine.Progress.ContinuousSpiralMinutes);
        Assert.True(engine.IsDirty);
        await engine.SaveIfDirtyAsync();
        Assert.Equal(0, new AchievementStore(MainPath).Load().ContinuousSpiralMinutes);
        engine.TrackSpiralMinutes(5);
        Assert.False(engine.Progress.IsUnlocked("spiral_eyes"));
        Assert.Equal(20, engine.Progress.TotalSpiralMinutes); // lifetime total survives startup
        engine.TrackSpiralMinutes(15);
        Assert.True(OnDisk(MainPath, "spiral_eyes"));
    }

    [Fact]
    public async Task ResettingASavedSpiralPersistsWithoutAnotherAchievementEvent()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.TrackSpiralMinutes(15);
        engine.Save();
        Assert.False(engine.IsDirty);
        engine.ResetContinuousSpiral();
        Assert.True(engine.IsDirty);
        await engine.SaveIfDirtyAsync();
        Assert.Equal(0, new AchievementStore(MainPath).Load().ContinuousSpiralMinutes);
        Assert.False(engine.IsDirty);
        engine.ResetContinuousSpiral(); // an idle reset need not rewrite the file
        Assert.False(engine.IsDirty);
    }

    /// <summary>WPF AchievementService.TrackLockCardCompletion :508-544.</summary>
    [Fact]
    public void LockCardCompletionCountsSavesAndUnlocksLikeWpf()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        var p = engine.Progress;
        engine.TrackLockCardCompletion(seconds: 20, errors: 2, phrases: 3);
        Assert.Equal(1, new AchievementStore(MainPath).Load().TotalLockCardsCompleted);   // saved at once
        Assert.False(p.IsUnlocked("typing_tutor"));
        Assert.False(p.IsUnlocked("obedience_reflex"));

        engine.TrackLockCardCompletion(seconds: 14, errors: 0, phrases: 2);   // perfect, but 2 phrases
        Assert.True(p.HasPerfectLockCard);
        Assert.True(OnDisk(MainPath, "typing_tutor"));
        Assert.False(p.IsUnlocked("obedience_reflex"));

        engine.TrackLockCardCompletion(seconds: 15, errors: 1, phrases: 3);
        Assert.False(p.IsUnlocked("obedience_reflex"));
        engine.TrackLockCardCompletion(seconds: 12, errors: 1, phrases: 3);
        Assert.Equal(12, p.FastestLockCardSeconds);
        Assert.True(OnDisk(MainPath, "obedience_reflex"));

        p.TotalLockCardsCompleted = 49;
        Assert.False(p.IsUnlocked("word_perfect"));
        engine.TrackLockCardCompletion(seconds: 60, errors: 1, phrases: 3);   // the 50th card
        Assert.True(OnDisk(MainPath, "word_perfect"));
    }

    [Fact]
    public void KeywordFiresCountAndUnlockOnlyWithPremiumAtWpfThresholds()
    {
        var previous = CoreEntitlement.HasPremiumProvider;
        try
        {
            var engine = new AchievementEngine(new AchievementStore(MainPath)) { SuppressPopups = true };
            CoreEntitlement.HasPremiumProvider = () => false;
            engine.TrackKeywordTrigger();
            Assert.Equal(1, engine.Progress.KeywordTriggersFired);
            Assert.True(engine.IsDirty);
            Assert.False(engine.Progress.IsUnlocked("magic_word"));
            CoreEntitlement.HasPremiumProvider = () => true;
            engine.Progress.KeywordTriggersFired = 498;
            engine.TrackKeywordTrigger();
            Assert.Equal(499, engine.Progress.KeywordTriggersFired);
            Assert.True(OnDisk(MainPath, "magic_word"));
            Assert.False(engine.Progress.IsUnlocked("pavlov"));
            engine.TrackKeywordTrigger();
            Assert.Equal(500, engine.Progress.KeywordTriggersFired);
            Assert.True(OnDisk(MainPath, "magic_word"));
            Assert.True(OnDisk(MainPath, "pavlov"));
        }
        finally { CoreEntitlement.HasPremiumProvider = previous; }
    }

    [Fact]
    public void FlashImagesCountAndUnlockRetinalBurnAt5000()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        engine.Progress.TotalFlashImages = 4998;
        engine.TrackFlashImage();
        Assert.False(engine.Progress.IsUnlocked("retinal_burn"));
        engine.TrackFlashImage();
        Assert.Equal(5000, engine.Progress.TotalFlashImages);
        Assert.True(engine.Progress.IsUnlocked("retinal_burn"));
    }

    [Fact]
    public void UnlockPersistsThenRaisesExactlyOnce()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        var raised = new List<Achievement>();
        engine.Unlocked += (_, a) => { Assert.True(OnDisk(MainPath, a.Id)); raised.Add(a); }; // persisted BEFORE the event

        Assert.True(engine.TryUnlock(FreeId));

        Assert.Equal(FreeId, Assert.Single(raised).Id);
        Assert.True(OnDisk(MainPath, FreeId));
        Assert.False(engine.IsDirty);
    }

    [Fact]
    public void AlreadyUnlockedRaisesNothingAndWritesNothing()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        Assert.True(engine.TryUnlock(FreeId));
        File.Delete(MainPath); // any further write would recreate it
        var raised = 0;
        engine.Unlocked += (_, _) => raised++;

        Assert.False(engine.TryUnlock(FreeId));

        Assert.Equal(0, raised);
        Assert.False(File.Exists(MainPath));
        Assert.False(engine.IsDirty);
    }

    [Fact]
    public void SuppressedPersistsButRaisesNothing()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath)) { SuppressPopups = true };
        var raised = 0;
        engine.Unlocked += (_, _) => raised++;

        Assert.True(engine.TryUnlock(FreeId));

        Assert.Equal(0, raised);
        Assert.True(OnDisk(MainPath, FreeId));
    }

    [Fact]
    public void ExclusiveRefusedWithoutPremiumAndGrantedWithIt()
    {
        var previous = CoreEntitlement.HasPremiumProvider;
        try
        {
            var engine = new AchievementEngine(new AchievementStore(MainPath));
            var raised = 0;
            engine.Unlocked += (_, _) => raised++;

            CoreEntitlement.HasPremiumProvider = () => false;
            Assert.False(engine.TryUnlockExclusive(ExclusiveId));
            Assert.False(engine.Progress.IsUnlocked(ExclusiveId));
            Assert.False(File.Exists(MainPath));
            Assert.Equal(0, raised);

            CoreEntitlement.HasPremiumProvider = () => true;
            Assert.True(engine.TryUnlockExclusive(ExclusiveId));
            Assert.True(OnDisk(MainPath, ExclusiveId));
            Assert.Equal(1, raised);
        }
        finally
        {
            CoreEntitlement.HasPremiumProvider = previous;
        }
    }

    [Fact]
    public void StoreResolvesTheProgressInsideItsLock()
    {
        var store = new AchievementStore(MainPath);
        var held = false;

        Assert.True(store.Write(() => { held = Monitor.IsEntered(store._saveLock); return new AchievementProgress(); }));

        Assert.True(held);
    }

    [Fact]
    public async Task AutosaveQueuedBeforeResetDoesNotResurrectTheOldProgress()
    {
        var store = new AchievementStore(MainPath);
        var engine = new AchievementEngine(store);
        Assert.True(engine.TryUnlock(FreeId));
        engine.IsDirty = true;

        Task autosave;
        lock (store._saveLock)
        {
            autosave = engine.SaveIfDirtyAsync(); // blocks on the lock we hold
            // ponytail: a sleep, not a hook - a slow scheduler can only make this pass vacuously, never fail spuriously.
            Thread.Sleep(200);
            engine.Reset(); // re-entrant on this thread: writes the empty progress now
        }
        await autosave;

        Assert.False(OnDisk(MainPath, FreeId));
    }

    [Fact]
    public void ResetSavesAnEmptyFileAndIsClean()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        Assert.True(engine.TryUnlock(FreeId));
        engine.IsDirty = true;

        engine.Reset();

        Assert.False(engine.IsDirty);
        Assert.Empty(engine.Progress.UnlockedAchievements);
        Assert.Empty(new AchievementStore(MainPath).Load().UnlockedAchievements);
    }

    [Fact]
    public void UnknownIdIsRefusedWithoutWriteOrEvent()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        var raised = 0;
        engine.Unlocked += (_, _) => raised++;

        Assert.False(engine.TryUnlock("no_such_achievement_" + Guid.NewGuid().ToString("N")));

        Assert.Equal(0, raised);
        Assert.False(File.Exists(MainPath));
        Assert.False(engine.IsDirty);
    }

    [Fact]
    public async Task FailedWriteStaysDirtyAndTheNextAutosaveRetries()
    {
        // A FILE where the directory should be: CreateDirectory throws, Write returns false.
        var blocker = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocker, "");
        var path = Path.Combine(blocker, "achievements.json");
        var engine = new AchievementEngine(new AchievementStore(path));

        Assert.True(engine.TryUnlock(FreeId));
        Assert.True(engine.IsDirty); // the failed save re-armed it

        File.Delete(blocker);
        await engine.SaveIfDirtyAsync();

        Assert.False(engine.IsDirty);
        Assert.True(OnDisk(path, FreeId));
    }

    [Fact]
    public void BubbleCountStreakUnlocksAtTheRuleAndAWrongAnswerResetsIt()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        for (var i = 1; i < AchievementRules.MathematiciansNightmareStreak; i++) engine.TrackBubbleCountResult(true);
        engine.TrackBubbleCountResult(false);
        Assert.Equal(0, engine.Progress.BubbleCountCorrectStreak);
        for (var i = 1; i < AchievementRules.MathematiciansNightmareStreak; i++) engine.TrackBubbleCountResult(true);
        Assert.False(engine.Progress.IsUnlocked("mathematicians_nightmare"));

        engine.TrackBubbleCountResult(true);

        Assert.True(OnDisk(MainPath, "mathematicians_nightmare"));
        Assert.Equal(2 * AchievementRules.MathematiciansNightmareStreak - 1, engine.Progress.TotalBubbleCountCorrect);
        Assert.Equal(1, engine.Progress.TotalBubbleCountFailed);
    }

    // Literal catalogue numbers (Achievement.All): 73 ids = 60 free (2 parked, 4 premium-program, 4 invite-reward) + 13 exclusive.
    // A catalogue change must update these on purpose.
    [Theory]
    [InlineData(false, 50, 13, 50)]
    [InlineData(true, 58, 13, 71)]
    public void FreeAndPatronCountsAreSeparateAndFollowPremium(bool premium, int freeTotal, int patronTotal, int reachableTotal)
    {
        var previous = CoreEntitlement.HasPremiumProvider;
        try
        {
            CoreEntitlement.HasPremiumProvider = () => premium;
            var engine = new AchievementEngine(new AchievementStore(MainPath));
            engine.TryUnlock(FreeId);

            Assert.Equal(1, engine.GetUnlockedCount(exclusive: false));
            Assert.Equal(0, engine.GetUnlockedCount(exclusive: true));
            Assert.Equal(freeTotal, engine.GetTotalCount(exclusive: false));
            Assert.Equal(patronTotal, engine.GetTotalCount(exclusive: true));
            Assert.Equal((1, reachableTotal), engine.GetReachableCounts());
        }
        finally { CoreEntitlement.HasPremiumProvider = previous; }
    }

    /// <summary>WPF GamificationBridge.OnQuizCompleted / OnQuizAbandoned, now Core so the Avalonia intake fires them.</summary>
    [Fact]
    public void GradedRunsFeedTheQuizAchievementsLikeTheWpfBridge()
    {
        var previous = CoreEntitlement.HasPremiumProvider;
        try
        {
            CoreEntitlement.HasPremiumProvider = () => true;
            var engine = new AchievementEngine(new AchievementStore(MainPath)) { SuppressPopups = true };
            engine.TrackQuizAbandoned();
            engine.TrackQuizAbandoned();
            engine.TrackQuizCompleted(passed: true, perfect: false, "bambi");   // a finish breaks the walk-out streak
            Assert.Equal(0, engine.Progress.IntakeQuitStreak);
            for (int i = 0; i < 3; i++) engine.TrackQuizAbandoned();
            Assert.True(engine.Progress.IsUnlocked("held_back"));

            engine.TrackQuizCompleted(true, perfect: true, "bambi");
            Assert.True(engine.Progress.IsUnlocked("top_of_the_class"));
            engine.TrackQuizCompleted(true, true, "drone");
            Assert.False(engine.Progress.IsUnlocked("honor_roll"));
            engine.TrackQuizCompleted(true, true, "sissy");
            Assert.True(engine.Progress.IsUnlocked("honor_roll"));
            for (int i = 0; i < 5; i++) engine.TrackQuizCompleted(true, false, null);   // nine passes so far
            Assert.False(engine.Progress.IsUnlocked("teachers_pet"));
            engine.TrackQuizCompleted(true, false, null);   // the tenth pass
            Assert.True(engine.Progress.IsUnlocked("teachers_pet"));
            Assert.True(engine.IsDirty);
        }
        finally { CoreEntitlement.HasPremiumProvider = previous; }
    }

    /// <summary>WPF AchievementService.TrackAvatarClick (:610): 20 rapid clicks unlock neon_obsession,
    /// 150 within 60 s unlock needy_doll; both persist.</summary>
    [Fact]
    public void AvatarClicksUnlockAtWpfThresholds()
    {
        var engine = new AchievementEngine(new AchievementStore(MainPath));
        for (int i = 0; i < 19; i++) engine.TrackAvatarClick();
        Assert.False(engine.Progress.IsUnlocked("neon_obsession"));
        engine.TrackAvatarClick();
        Assert.True(OnDisk(MainPath, "neon_obsession"));
        for (int i = 20; i < 149; i++) engine.TrackAvatarClick();
        Assert.False(engine.Progress.IsUnlocked("needy_doll"));
        engine.TrackAvatarClick();
        Assert.True(OnDisk(MainPath, "needy_doll"));
        Assert.True(engine.IsDirty);
    }
}
