using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>Audit c14 items 25-31: the account fields WPF ProfileSyncService.cs:1932-2015 adopts from every
/// /v2/user/sync reply, and the level_reset latches of SkillTreeService.OnSeasonReset (:673-704).</summary>
[Collection(CoreSecretsStatics.Name)]
public sealed class SyncReplyAccountFieldsTests
{
    private static AppSettings Local() => new()
    {
        CurrentSeason = "2026-12", SeasonalStreakRecoveryUsed = false, StreakFixCharges = 0, UserDisplayName = "old",
        IsSeason0Og = false, BonusDailyRerolls = 0, BonusWeeklyRerolls = 4, HighestLevelEver = 50,
    };

    [Fact]
    public void EveryFieldTheServerSendsIsAdopted()
    {
        var s = Local();
        var reply = JObject.Parse("""
            {"oopsie_used_season":"2026-12","oopsie_credits":3,"is_season0_og":true,"bonus_daily_rerolls":2,
             "user":{"display_name":"New Name","highest_level_ever":42}}
            """);
        Assert.True(SyncPush.AdoptAccountFields(s, reply, new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc)));
        Assert.True(s.SeasonalStreakRecoveryUsed);
        Assert.Equal(3, s.StreakFixCharges);
        Assert.Equal("New Name", s.UserDisplayName);
        Assert.True(s.IsSeason0Og);
        Assert.Equal(2, s.BonusDailyRerolls);
        Assert.Equal(0, s.BonusWeeklyRerolls);   // WPF: one field present sets both, the missing one to 0
        Assert.Equal(42, s.HighestLevelEver);    // server-authoritative, down included
    }

    [Fact]
    public void AbsentOrEmptyFieldsMoveNothing()
    {
        var s = Local();
        s.SeasonalStreakRecoveryUsed = true;
        var reply = JObject.Parse("""{"oopsie_credits":null,"bonus_daily_rerolls":null,"user":{"display_name":""}}""");
        Assert.False(SyncPush.AdoptAccountFields(s, reply, DateTime.UtcNow));
        Assert.True(s.SeasonalStreakRecoveryUsed);
        Assert.Equal(0, s.StreakFixCharges);
        Assert.Equal("old", s.UserDisplayName);
        Assert.Equal(4, s.BonusWeeklyRerolls);
        Assert.Equal(50, s.HighestLevelEver);
        // An oopsie used in another season reads as not used this one.
        Assert.True(SyncPush.AdoptAccountFields(s, JObject.Parse("""{"oopsie_used_season":"2026-11"}"""), DateTime.UtcNow));
        Assert.False(s.SeasonalStreakRecoveryUsed);
    }

    [Fact]
    public async Task ASyncReplyCarriesTheFieldsAndJudgesTheOopsieBeforeItsSeasonAdopt()
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldLogin = CoreAccount.IsLoggedInProvider;
        var oldPost = CoreDispatch.PostProvider;
        var directory = Path.Combine(Path.GetTempPath(), "ccp-sync-fields-" + Guid.NewGuid().ToString("N"));
        var settings = new SettingsService(Path.Combine(directory, "settings.json")) { SaveDebounceDueTimeMilliseconds = 60000 };
        CoreSettings.ServiceProvider = () => settings;
        CoreAccount.IsLoggedInProvider = () => true;
        CoreDispatch.PostProvider = action => action();
        var sync = new SyncPush(() => Array.Empty<string>(), () => false, new Reply("""
            {"success":true,"oopsie_used_season":"2026-11","oopsie_credits":2,"bonus_weekly_rerolls":1,
             "user":{"display_name":"Renamed","current_season":"2026-12","highest_level_ever":7}}
            """));
        try
        {
            var s = settings.Current;
            (s.UnifiedId, s.AuthToken, s.OfflineMode, s.LastConfirmedServerXp) = ("fields-test", "fake", false, 0);
            (s.CurrentSeason, s.PendingDescentMigrationChoice, s.StreakFixCharges, s.UserDisplayName) = ("2026-11", null, 0, "Before");
            sync.MarkLoaded(null);
            Assert.True(await sync.PushAsync("fields"));
            Assert.Equal("2026-12", s.CurrentSeason);       // the reply's own season adopt ran after
            Assert.True(s.SeasonalStreakRecoveryUsed);      // ...the oopsie was judged against 2026-11
            Assert.Equal(2, s.StreakFixCharges);
            Assert.Equal("Renamed", s.UserDisplayName);
            Assert.Equal((0, 1), (s.BonusDailyRerolls, s.BonusWeeklyRerolls));
            Assert.Equal(7, s.HighestLevelEver);
        }
        finally
        {
            sync.Reset();
            settings.SealForReset();
            CoreSettings.ServiceProvider = oldSettings;
            CoreAccount.IsLoggedInProvider = oldLogin;
            CoreDispatch.PostProvider = oldPost;
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AnAcceptedLevelResetClearsTheSeasonalLatchesAndKeepsTheFixCharges()
    {
        var s = new AppSettings
        {
            UnifiedId = "reset-test", CurrentSeason = "2025-01", PlayerLevel = 10, DescentMigrationCompleted = false,
            SeasonalStreakRecoveryUsed = true, CurrentStreak = 6, LastStreakDate = new DateTime(2025, 1, 1),
            DailyQuestStreak = 4, LastDailyQuestDate = new DateTime(2025, 1, 1), LastPerfectWeekStreakAwarded = 7,
            StreakFixCharges = 2,
        };
        var reply = JObject.Parse("""{"level_reset":true,"user":{"level":1,"xp":0,"current_season":"2025-01"}}""");
        ProfileAdopt.ApplySyncResponse(s, reply, new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(1, s.PlayerLevel);
        Assert.False(s.SeasonalStreakRecoveryUsed);
        Assert.Equal(0, s.CurrentStreak);
        Assert.Null(s.LastStreakDate);
        Assert.Equal(0, s.DailyQuestStreak);
        Assert.Null(s.LastDailyQuestDate);
        Assert.Equal(0, s.LastPerfectWeekStreakAwarded);
        Assert.Equal(2, s.StreakFixCharges);
        Assert.True(s.SeasonResetPending);
    }

    [Fact]
    public void ARefusedLevelResetKeepsTheLatches()
    {
        var s = new AppSettings { UnifiedId = "refused", CurrentSeason = "2026-12", PlayerLevel = 10, CurrentStreak = 6, DailyQuestStreak = 4 };
        ProfileAdopt.ApplySyncResponse(s, JObject.Parse("""{"level_reset":true,"user":{"level":1,"xp":0,"current_season":"2026-12"}}"""),
            new DateTime(2026, 12, 9, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal((10, 6, 4), (s.PlayerLevel, s.CurrentStreak, s.DailyQuestStreak));
    }

    private sealed class Reply(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    }
}
