using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Core.Tests;

[Collection(CoreSecretsStatics.Name)]
public class SyncReplyWhitelistAndSpendTests
{
    [Fact]
    public async Task SyncReplyReconcilesTopLevelLifetimePointsSpentMonotonicallyAndRespectsSession()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-sync-spend-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var oldSettings = CoreSettings.ServiceProvider;
        var oldLogin = CoreAccount.IsLoggedInProvider;
        var oldPost = CoreDispatch.PostProvider;
        var settings = new SettingsService();
        var s = settings.Current;
        s.UnifiedId = "sync-spend-test";
        s.AuthToken = "fake";
        s.OfflineMode = false;
        s.CurrentSeason = "2025-01";
        s.PlayerLevel = 20;
        s.PlayerXP = 0;
        var now = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var queue = new List<Action>();
        var replyJson = """{"success":true,"lifetime_points_spent":120}""";
        var sync = new SyncPush(() => Array.Empty<string>(), () => false, new Reply(() => replyJson))
        {
            UtcNow = () => now,
        };
        try
        {
            var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")));
            engine.SuppressPopups = true;
            engine.TrackSkillPointsSpent(10);
            Assert.Equal(10, engine.Progress.LifetimeSkillPointsSpent);
            Assert.False(engine.Progress.IsUnlocked("window_shopping"));

            CoreSettings.ServiceProvider = () => settings;
            CoreAccount.IsLoggedInProvider = () => true;
            CoreDispatch.PostProvider = action => queue.Add(action);
            sync.StatsEngine = () => engine;
            sync.MarkLoaded(null);

            Assert.True(await sync.PushAsync("spend-up"));
            foreach (var action in queue.ToArray()) action();
            queue.Clear();

            Assert.Equal(120, engine.Progress.LifetimeSkillPointsSpent);
            Assert.True(engine.Progress.IsUnlocked("window_shopping"));

            // Lower server value must not reduce local lifetime spend (monotonic).
            now = now.AddSeconds(31);
            replyJson = """{"success":true,"lifetime_points_spent":40}""";
            Assert.True(await sync.PushAsync("spend-lower"));
            foreach (var action in queue.ToArray()) action();
            queue.Clear();
            Assert.Equal(120, engine.Progress.LifetimeSkillPointsSpent);

            // Resetting the session before UI dispatch must drop the queued reconcile.
            now = now.AddSeconds(31);
            replyJson = """{"success":true,"lifetime_points_spent":200}""";
            Assert.True(await sync.PushAsync("spend-stale"));
            sync.Reset();
            foreach (var action in queue.ToArray()) action();
            queue.Clear();
            Assert.Equal(120, engine.Progress.LifetimeSkillPointsSpent);
        }
        finally
        {
            sync.Reset();
            CoreDispatch.PostProvider = oldPost;
            CoreSettings.ServiceProvider = oldSettings;
            CoreAccount.IsLoggedInProvider = oldLogin;
            SettingsService.DisarmAllPendingSaves();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task SyncReplyWhitelistExtendsPremiumWindow25HoursAndNotifiesSessionOnly()
    {
        var oldSettings = CoreSettings.ServiceProvider;
        var oldLogin = CoreAccount.IsLoggedInProvider;
        var oldPost = CoreDispatch.PostProvider;
        var settings = new SettingsService();
        var s = settings.Current;
        s.UnifiedId = "sync-wl-test";
        s.AuthToken = "fake";
        s.OfflineMode = false;
        s.CurrentSeason = "2025-01";
        s.PlayerLevel = 20;
        s.PlayerXP = 0;
        s.PatreonPremiumValidUntil = null;
        var now = new DateTime(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        var queue = new List<Action>();
        var whitelistCalls = 0;
        var replyJson = """{"success":true,"patreon_is_whitelisted":false}""";
        var sync = new SyncPush(() => Array.Empty<string>(), () => false, new Reply(() => replyJson))
        {
            UtcNow = () => now,
            WhitelistGranted = () => whitelistCalls++,
        };
        try
        {
            CoreSettings.ServiceProvider = () => settings;
            CoreAccount.IsLoggedInProvider = () => true;
            CoreDispatch.PostProvider = action => queue.Add(action);
            sync.MarkLoaded(null);

            // Sticky-true: false leaves cached window untouched and does not notify.
            Assert.True(await sync.PushAsync("wl-false"));
            foreach (var action in queue.ToArray()) action();
            queue.Clear();
            Assert.Null(s.PatreonPremiumValidUntil);
            Assert.Equal(0, whitelistCalls);

            // True extends cached premium window to UtcNow + 25h and notifies, both on the guarded UI dispatch.
            now = now.AddSeconds(31);
            replyJson = """{"success":true,"patreon_is_whitelisted":true}""";
            Assert.True(await sync.PushAsync("wl-true"));
            Assert.Null(s.PatreonPremiumValidUntil);
            Assert.Equal(0, whitelistCalls);
            foreach (var action in queue.ToArray()) action();
            queue.Clear();
            Assert.Equal(now.AddHours(25), s.PatreonPremiumValidUntil);
            Assert.Equal(1, whitelistCalls);

            // Never shortens an existing longer premium window (e.g. 14-day grace).
            var longer = now.AddDays(14);
            s.PatreonPremiumValidUntil = longer;
            now = now.AddSeconds(31);
            Assert.True(await sync.PushAsync("wl-longer"));
            foreach (var action in queue.ToArray()) action();
            queue.Clear();
            Assert.Equal(longer, s.PatreonPremiumValidUntil);
            Assert.Equal(2, whitelistCalls);

            // A reply landing after the session reset (sign-out, account switch) neither extends nor notifies.
            s.PatreonPremiumValidUntil = null;
            now = now.AddSeconds(31);
            Assert.True(await sync.PushAsync("wl-stale"));
            sync.Reset();
            foreach (var action in queue.ToArray()) action();
            queue.Clear();
            Assert.Null(s.PatreonPremiumValidUntil);
            Assert.Equal(2, whitelistCalls);
        }
        finally
        {
            sync.Reset();
            CoreDispatch.PostProvider = oldPost;
            CoreSettings.ServiceProvider = oldSettings;
            CoreAccount.IsLoggedInProvider = oldLogin;
            SettingsService.DisarmAllPendingSaves();
        }
    }

    private sealed class Reply(Func<string> json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json()) });
    }
}
