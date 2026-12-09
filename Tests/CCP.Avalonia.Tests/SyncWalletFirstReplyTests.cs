using System;
using System.IO;
using System.Linq;
using System.Reflection;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using AvApp = ConditioningControlPanel.Avalonia.App;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class AccountSeedTests
{
    /// <summary>Audit c14 item 24, the owner's wallet rule (AGENTS.md "Wallet rule", WPF ProfileSyncService.cs:1671-1673,
    /// 1838-1840): the first sync of a session already sets the wallet to the booked balance when nothing was credited
    /// while it flew. The profile read's stats are reconciled first, so that push carries the bubble count it needs.
    /// A read without stats keeps the stats guard: no bubble evidence went up, so that reply only raises.</summary>
    [Theory]
    [InlineData(true, 60)]
    [InlineData(false, 100)]
    public void TheFirstReplyOfASessionSettlesTheWallet(bool profileHasStats, int expected) => WithStores(async engine =>
    {
        var profile = JObject.Parse(L40Profile("u1"));
        if (profileHasStats) profile["user"]!["stats"] = new JObject { ["total_bubbles_popped"] = 40 };
        var (wire, _, _) = SignIn("u1", profile.ToString());
        engine.Progress.TotalBubblesPopped = 90;   // popped here, never sent
        CoreSettings.Current.SkillPoints = 100;
        wire.SyncReply = """{"success":true,"skill_points":60,"unlocked_skills":[]}""";
        Assert.True(await AccountSeed.LoadProfileAsync());
        var first = wire.Syncs.Single();
        if (profileHasStats) Assert.Equal(90, (int)first["stats"]!["total_bubbles_popped"]!);   // local was higher: kept and sent
        else Assert.Null(first["stats"]);
        Assert.Equal(expected, CoreSettings.Current.SkillPoints);
    });

    /// <summary>Audit c14 items 12-21: the push guards hold nothing back for good. Stats, a skill bought, minutes and
    /// companion XP earned before the first reply all reach the server on the next push, each at least the local value.</summary>
    [Fact]
    public void LocalEarningsBeforeTheFirstReplyReachTheNextPush() => WithStores(async engine =>
    {
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        var s = CoreSettings.Current;
        engine.Progress.TotalBubblesPopped = 500;
        s.UnlockedSkills = new() { "bought_here" };
        s.TotalConditioningMinutes = 30;
        s.CompanionProgressData[0] = new CompanionProgress { Level = 5, TotalXPEarned = 900 };
        AvApp.Quests!.Progress.TotalDailyQuestsCompleted = 3;   // a quest finished before the load (audit item 33)
        wire.SyncReply = """
            {"success":true,"skill_points":3,"unlocked_skills":["from_cloud"],"total_conditioning_minutes":10,
             "companion_progress":{"0":{"Level":2,"TotalXPEarned":100}},"user":{"stats":{"total_bubbles_popped":10}}}
            """;
        Assert.True(await AccountSeed.LoadProfileAsync());
        wire.SyncReply = """{"success":true}""";
        sync.UtcNow = () => T0.AddSeconds(31);
        Assert.True(await sync.PushAsync("next"));
        var body = wire.Syncs.Last();
        Assert.Equal(500, (int)body["stats"]!["total_bubbles_popped"]!);
        Assert.Equal(3, (int)body["stats"]!["total_daily_quests_completed"]!);
        Assert.Contains("bought_here", body["unlocked_skills"]!.Values<string>());
        Assert.Contains("from_cloud", body["unlocked_skills"]!.Values<string>());
        Assert.Equal(30, (double)body["total_conditioning_minutes"]!);
        Assert.Equal(5, (int)body["companion_progress"]!["0"]!["Level"]!);
    });

    private void WithStores(Func<AchievementEngine, System.Threading.Tasks.Task> body) => WithFreshInstall(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-sync-wallet-head-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var prop = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var (oldEngine, oldQuests, previous) = (prop.GetValue(null), AvApp.Quests, CoreDispatch.PostProvider);
        QuestService? quests = null;
        try
        {
            var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")));
            prop.SetValue(null, engine);
            AvApp.Quests = quests = new QuestService(null, dir);
            CoreDispatch.PostProvider = action => action();
            await body(engine);
        }
        finally
        {
            CoreDispatch.PostProvider = previous;
            prop.SetValue(null, oldEngine);
            AvApp.Quests = oldQuests;
            quests?.Dispose();
            // An achievements save can still hold its .tmp for a moment; the temp folder may stay behind.
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    });
}
