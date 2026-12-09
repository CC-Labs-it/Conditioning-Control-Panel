using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>ProgressionBank.Add against WPF ProgressionService.AddXP / SpendXPOnLevels (7.4.5), line by line.</summary>
[Collection(SessionStatics.Name)]
public sealed class ProgressionBankParityTests
{
    // WPF AddXP:89: App.SkillTree.GetTotalXpMultiplier() multiplies EVERY source, not only Chaos.
    [Theory]
    [InlineData("Bubble")]
    [InlineData("Session")]
    [InlineData("LockCard")]
    [InlineData("Flash")]
    [InlineData("Quest")]
    [InlineData("Chaos")]
    public void EverySourceTakesTheSkillTreeMultiplier(string source) => WithBank(s =>
    {
        s.UnlockedSkills.Add("sparkle_boost_1");   // +10 %
        s.UnlockedSkills.Add("sparkle_boost_2");   // +15 %
        var cycle = ConditioningControlPanel.Services.Descent.DescentCycleXp.XpBonusFor(s);
        ProgressionBank.Add(100, source);
        Assert.Equal(125 * cycle, s.PlayerXP, 8);
    });

    [Fact]
    public void PinkRushStacksOnTheAdditiveSkillsForANonChaosSource() => WithBank(s =>
    {
        s.UnlockedSkills.Add("sparkle_boost_1");
        s.UnlockedSkills.Add(ConditioningControlPanel.Models.PinkRushRules.SkillId);
        s.PinkRushActive = true;
        var cycle = ConditioningControlPanel.Services.Descent.DescentCycleXp.XpBonusFor(s);
        ProgressionBank.Add(10, "Bubble");
        Assert.Equal(10 * 1.10 * 3.0 * cycle, s.PlayerXP, 8);
    });

    // WPF AddXP:117-125: companion and quests get the BASE amount, quests before the level spend.
    [Fact]
    public void QuestsCountTheBaseAmountBeforeTheLevelSpend() => WithBank(s =>
    {
        s.UnlockedSkills.Add("sparkle_boost_3");   // +20 %
        var events = new List<string>();
        Action<double, string> quest = (a, _) => events.Add("quest " + a + " at level " + s.PlayerLevel);
        Action<int> level = l => events.Add("level " + l);
        ProgressionBank.QuestAwarded += quest;
        ProgressionBank.LevelUp += level;
        try
        {
            var need = XpCurve.GetXPForLevel(10, XpCurve.EpochOf(s));
            ProgressionBank.Add(need, "Session");
            Assert.Equal(new[] { "quest " + need + " at level 10", "level 11" }, events);
        }
        finally
        {
            ProgressionBank.QuestAwarded -= quest;
            ProgressionBank.LevelUp -= level;
        }
    });

    // WPF SpendXPOnLevels:281: one LevelUpPatternAsync per level gained, for an award and for a web claim.
    [Fact]
    public void TheLevelUpPatternPlaysOncePerLevelGained() => WithBank(s =>
    {
        var old = ProgressionBank.LevelUpHaptic;
        var plays = new List<int>();
        ProgressionBank.LevelUpHaptic = () => plays.Add(s.PlayerLevel);
        try
        {
            var epoch = XpCurve.EpochOf(s);
            var cycle = ConditioningControlPanel.Services.Descent.DescentCycleXp.XpBonusFor(s);
            ProgressionBank.Add(1 / cycle, "Session");
            Assert.Empty(plays);
            ProgressionBank.Add((XpCurve.GetXPForLevel(10, epoch) + XpCurve.GetXPForLevel(11, epoch)) / cycle, "Session");
            Assert.Equal(2, plays.Count);
            ProgressionBank.AddClaimed(XpCurve.GetXPForLevel(12, epoch));
            Assert.Equal(3, plays.Count);
        }
        finally { ProgressionBank.LevelUpHaptic = old; }
    });

    internal static void WithBank(Action<ConditioningControlPanel.Models.AppSettings> body)
    {
        var previous = CoreSettings.ServiceProvider;
        var previousTracker = ActivityIdleTracker.Current;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        var skills = new List<string>(s.UnlockedSkills);
        var rush = s.PinkRushActive;
        s.OfflineMode = true;
        s.OfflineUsername = "bank-parity-test";
        s.PlayerXP = 0;
        s.PlayerLevel = 10;
        s.UnlockedSkills.Clear();
        s.PinkRushActive = false;
        ActivityIdleTracker.Current = null;
        try { body(s); }
        finally
        {
            s.UnlockedSkills.Clear();
            s.UnlockedSkills.AddRange(skills);
            s.PinkRushActive = rush;
            ActivityIdleTracker.Current = previousTracker;
            service.SaveImmediate();
            CoreSettings.ServiceProvider = previous;
        }
    }
}
