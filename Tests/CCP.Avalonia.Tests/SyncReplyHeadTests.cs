using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using AvApp = ConditioningControlPanel.Avalonia.App;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class AccountSeedTests
{
    // WPF ProfileSyncService.cs:1919-1922,1983-1994: sync reply grants whitelist/Lab access and reconciles lifetime spend.
    [Fact]
    public void HeadSyncReplyWhitelistGrantsPatreonLabAccessAndReconcilesLifetimeSpend() => WithFreshInstall(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "ccp-sync-wl-head-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var prop = typeof(AvApp).GetProperty("Achievements", BindingFlags.Static | BindingFlags.NonPublic)!;
        var (oldEngine, oldPost) = (prop.GetValue(null), CoreDispatch.PostProvider);
        var tiers = new List<PatreonTier>();
        void OnTier(object? _, PatreonTier t) => tiers.Add(t);
        try
        {
            var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")));
            engine.SuppressPopups = true;
            prop.SetValue(null, engine);
            CoreDispatch.PostProvider = action => action();
            AccountSeed.Patreon!.TierChanged += OnTier;

            Assert.False(CoreAccount.IsWhitelisted);
            Assert.False(CoreAccount.HasPremiumAccess);
            Assert.False(CoreAccount.HasLabAccess);
            Assert.False(CoreEntitlement.HasPremium);
            Assert.False(CoreEntitlement.HasLab);

            var (wire, _, _) = SignIn("u-wl", L40Profile("u-wl"));
            wire.SyncReply = """{"success":true,"patreon_is_whitelisted":true,"lifetime_points_spent":140}""";
            Assert.True(await AccountSeed.LoadProfileAsync());

            Assert.Equal(T0.AddHours(25), CoreSettings.Current.PatreonPremiumValidUntil);
            Assert.True(CoreAccount.IsWhitelisted);
            Assert.True(CoreAccount.HasPremiumAccess);
            Assert.True(CoreAccount.HasLabAccess);
            Assert.True(CoreEntitlement.HasPremium);
            Assert.True(CoreEntitlement.HasLab);
            Assert.Equal(new[] { PatreonTier.Level2 }, tiers);
            Assert.Equal(140, engine.Progress.LifetimeSkillPointsSpent);
            Assert.True(engine.Progress.IsUnlocked("window_shopping"));
        }
        finally
        {
            if (AccountSeed.Patreon is { } patreon) patreon.TierChanged -= OnTier;
            CoreDispatch.PostProvider = oldPost;
            prop.SetValue(null, oldEngine);
            DeleteTempDir(dir);
        }
    });

    // A background achievements write (the head's autosave or a fire-and-forget save) can still hold
    // achievements.json.tmp when the test ends (CI run 47889112702, both platforms): retry briefly, never fail on cleanup.
    private static void DeleteTempDir(string dir)
    {
        for (var attempt = 0; attempt < 20 && Directory.Exists(dir); attempt++)
        {
            try { Directory.Delete(dir, true); return; }
            catch (IOException) { System.Threading.Thread.Sleep(50); }
            catch (UnauthorizedAccessException) { System.Threading.Thread.Sleep(50); }
        }
    }
}
