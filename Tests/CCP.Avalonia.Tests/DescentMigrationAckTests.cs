using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Descent;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Main sync #5 rows fc9640ff7 / abac4fa02 on this head: the bonus is for migrated accounts only (not a bare
/// curve_epoch 1 stamp), the server's ack settles and heals an account migrated on any device, and the own
/// Trainer Card wears the receipt + "(+N%)" readout. This head takes offers silently through Core.
/// </summary>
public sealed partial class AccountSeedTests
{
    /// <summary>WPF 7.4.5 retired the ceremony; what a player still sees after the silent restore is one companion
    /// line per local day (DescentMigrationService.cs:420-440), English verbatim in every language.</summary>
    [Fact]
    public void StageDripSpeaksWpfsLineInEveryLanguage()
    {
        var before = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            foreach (var lang in new[] { "en", "de", "ja" })
            {
                LocalizationManager.Instance.SetLanguage(lang);
                Assert.Equal($"Stage {DescentStageCopy.RomanNumeral(3)}. You walked this once already. Walk it again with me.",
                    AccountSeed.StageDripLine(3));
            }
            Assert.Equal("III", DescentStageCopy.RomanNumeral(3));
            Assert.NotNull(AccountSeed.NewSync(() => null, () => false).StageCeremonyDue);
        }
        finally { LocalizationManager.Instance.SetLanguage(before); }
    }

    [Fact]
    public void DayLogStaysWithTheOriginalAccountEvenAcrossRestarts()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("day-log-");
        try
        {
            var legacy = System.IO.Path.Combine(dir.FullName, "feature_day_log.json");
            System.IO.File.WriteAllText(legacy, "{}");
            string PathFor(string? id, bool startup) =>
                global::ConditioningControlPanel.Avalonia.App.DayLogPath(dir.FullName, id, startup);
            Assert.Equal(legacy, PathFor("a", true));
            Assert.NotEqual(legacy, PathFor(null, false));
            var other = PathFor("b", false);
            Assert.NotEqual(legacy, other);
            Assert.Equal(other, PathFor("b", true));
            Assert.Equal(legacy, PathFor("a", false));
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PendingMigrationDoesNotFollowLogoutOrAccountSwitch(bool directSwitch) => WithFreshInstall(async () =>
    {
        var s = CoreSettings.Current;
        var (wireA, syncA, _) = SignIn("a", L40Profile("a"));
        wireA.SyncReply = """{"success":true,"descent_migration":{"required":true,"total_xp_earned":16343,"restore_basis_xp":70343}}""";
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Equal("restore", s.PendingDescentMigrationChoice);
        Assert.False(await syncA.PushAsync("still in cooldown"));
        s.TotalConditioningMinutes = 87654;
        s.CompanionProgressData[555] = new() { Level = 42 };
        s.ProfileCosmetics.BannerId = "account-a-banner";
        s.ProfileEquipPushOwed = true;
        s.ProfileEquipAccount = "a";
        s.PlayerLevel = 40;
        if (directSwitch) global::ConditioningControlPanel.Avalonia.Views.Dialogs.LoginDialog.ClearIfOtherAccount("b");
        else await AccountSeed.Logout();
        Assert.Equal(directSwitch ? 1 : 2, wireA.Syncs.Count()); // row B243: the push before a sign-out goes even while cooling down
        Assert.Equal(0, s.TotalConditioningMinutes);
        Assert.False(s.CompanionProgressData.ContainsKey(555));
        Assert.True(s.ProfileCosmetics.IsEmpty);
        Assert.False(s.ProfileEquipPushOwed);
        Assert.Contains(s.ProgressHistory, x => x.Account == "a" && x.Level == 40
            && x.Reason == (directSwitch ? "another account" : "sign-out"));
        Assert.Null(s.PendingDescentMigrationChoice);
        Assert.Equal(0, s.DescentEpoch);
        Assert.Equal(1.0, DescentCycleXp.XpBonusFor(s));

        var (wireB, _, _) = SignIn("b", L40Profile("b"));
        AccountSeed.ApplyLoginUserData(s, new V2AuthService.V2User
        {
            UnifiedId = "b", Level = 40, Xp = L40Xp,
        }, "fixture-token", T0);
        Assert.Equal(40, s.PlayerLevel); // login adopt is available to B
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Equal(40, s.PlayerLevel); // read-before-write adopt is available too
        var body = Assert.Single(wireB.Syncs);
        Assert.Equal("b", (string?)body["unified_id"]);
        Assert.Equal(L40Xp, (int)body["xp"]!);
        Assert.False(body.ContainsKey("descent_migration"));
        Assert.DoesNotContain("account-a-banner", body.ToString());
        Assert.NotEqual(87654d, (double?)body["total_conditioning_minutes"]);
        Assert.Null(body["companion_progress"]?["555"]);
        Assert.DoesNotContain("ProgressHistory", body.ToString());
        Assert.Equal(1.0, DescentCycleXp.XpBonusFor(s));

        await AccountSeed.Logout();
        var (returnWire, returnSync, _) = SignIn("a", L40Profile("a"));
        returnWire.SyncReply = wireA.SyncReply; // A is re-offered, never submits a zeroed ledger
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Equal("restore", s.PendingDescentMigrationChoice);
        returnSync.UtcNow = () => T0.AddMinutes(1);
        Assert.True(await returnSync.PushAsync("retry migration"));
        var retry = returnWire.Syncs.Last();
        Assert.Equal(70343, (int)retry["xp"]!);
        Assert.Equal("restore", (string?)retry["descent_migration"]?["choice"]);
    });

    [Fact]
    public void DescentPending_LoginUpdatesIdentityWithoutResurrectingTheOldLedger()
    {
        var s = new ConditioningControlPanel.Models.AppSettings
        {
            UnifiedId = "u1", PlayerLevel = 51, PlayerXP = 110, DescentEpoch = 1, HighestLevelEver = 150,
            PendingDescentMigrationChoice = "restore",
        };
        AccountSeed.ApplyLoginUserData(s, new V2AuthService.V2User
        {
            UnifiedId = "u1", DisplayName = "Fixture", Level = 150, Xp = 999999,
        }, "fixture-token", T0);
        Assert.Equal((51, 110d, 1), (s.PlayerLevel, s.PlayerXP, s.DescentEpoch));
        Assert.Equal(150, s.HighestLevelEver);
        Assert.Equal("Fixture", s.UserDisplayName);
        Assert.Equal("fixture-token", s.AuthToken);
    }

    [Fact]
    public void DescentOffer_SubmitsRelevel_AndReloadBeforeAckKeepsEarnedXp() => WithFreshInstall(async () =>
    {
        var s = CoreSettings.Current;
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        wire.SyncReply = """{"success":true,"descent_migration":{"required":true,"total_xp_earned":16343,"restore_basis_xp":70343,"devotion_days":180}}""";
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.Equal("restore", s.PendingDescentMigrationChoice);
        Assert.Equal(70343, ProfileAdopt.TotalXp(s), 5);
        s.PlayerXP += 110;
        wire.SyncReply = """{"success":true,"user":{"level":150,"xp":999999,"curve_epoch":0}}""";
        wire.Profile = """{"user":{"unified_id":"u1","level":150,"xp":999999,"curve_epoch":0}}""";
        sync.UtcNow = () => T0.AddMinutes(1);
        Assert.True(await AccountSeed.LoadProfileAsync()); // simulates reload with a persisted pending choice
        var submit = wire.Syncs.Last();
        Assert.Equal("restore", (string?)submit["descent_migration"]?["choice"]);
        Assert.True((bool)submit["descent_auto"]!);
        Assert.Equal(70453, (int)submit["xp"]!);
        Assert.Equal(70453, ProfileAdopt.TotalXp(s), 5);
        sync.UtcNow = () => T0.AddMinutes(2);
        wire.SyncReply = """{"success":true,"descent_migration":{"completed":true,"choice":"restore"}}""";
        Assert.True(await sync.PushAsync("ack"));
        Assert.True(s.DescentMigrationCompleted);
        Assert.Null(s.PendingDescentMigrationChoice);
    });

    [Fact]
    public void DescentAck_FromTheSync_SettlesTheAccount_AndOnlyThenPaysTheBonus() => WithFreshInstall(async () =>
    {
        var s = CoreSettings.Current;
        s.DescentEpoch = DescentEpochs.AccountDescent;   // a post-Descent record: epoch 1, never migrated
        var (wire, sync, _) = SignIn("u1", L40Profile("u1"));
        (s.DescentCycleXpBonus, s.DescentCycle, s.DescentMigrationChoice) = (1.0, 0, null);

        // No ack yet: a fresh epoch-1 record earns the plain amount (fc9640ff7).
        Assert.True(await AccountSeed.LoadProfileAsync());
        Assert.False(s.DescentMigrationCompleted);
        var level = s.PlayerLevel;
        var before = s.PlayerXP;
        ProgressionBank.Add(100, "Session");
        Assert.Equal(before + 100, s.PlayerXP, 3);

        // The ack rides a sync: settled, bonus healed, and the ledger is not touched by it.
        wire.SyncReply = """{"success":true,"descent_migration":{"completed":true,"choice":"cycle"}}""";
        var ledgerBefore = (s.PlayerLevel, s.PlayerXP, s.HighestLevelEver);
        sync.UtcNow = () => T0.AddMinutes(1);                  // past the cooldown
        Assert.True(await sync.PushAsync("test"));
        Assert.True(s.DescentMigrationCompleted);
        Assert.Equal(DescentMigrationChoices.Cycle, s.DescentMigrationChoice);
        Assert.Equal(DescentCycleXp.CycleXpBonus, s.DescentCycleXpBonus);
        Assert.Equal(1, s.DescentCycle);
        Assert.Equal(level, s.PlayerLevel);
        Assert.Equal(ledgerBefore, (s.PlayerLevel, s.PlayerXP, s.HighestLevelEver));   // the ack never moves the ledger

        before = s.PlayerXP;
        ProgressionBank.Add(100, "Session");
        Assert.Equal(before + 110, s.PlayerXP, 3);
        Assert.All(wire.Syncs, b => Assert.True((bool)b["descent_auto"]!));
    });

    [Fact]
    public Task DescentReceipt_OwnCardOnly_WithTheBoostedReadout() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (global::Avalonia.Application.Current is null)
            global::Avalonia.AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new global::Avalonia.Headless.AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var s = CoreSettings.Current;
        var old = (s.OfflineMode, s.OfflineUsername, s.UserDisplayName, s.PlayerLevel, s.PlayerXP,
                   s.DescentMigrationCompleted, s.DescentMigrationChoice, s.PendingDescentMigrationChoice);
        MainShellWindow? shell = null;
        try
        {
            (s.OfflineMode, s.OfflineUsername, s.UserDisplayName, s.PlayerLevel, s.PlayerXP) = (true, "me", "me", 5, 120);
            (s.DescentMigrationCompleted, s.DescentMigrationChoice, s.PendingDescentMigrationChoice) = (true, "restore", null);
            shell = new MainShellWindow();
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.Named<Button>("DoorYou")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            shell.PageStrip!.PillFor("discord")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));   // You > Profile
            for (var i = 0; i < 20; i++) { await Task.Yield(); Dispatcher.UIThread.RunJobs(); }

            var page = shell.ProfilePage!;
            var pill = page.FindControl<Border>("ProfileDescentReceipt")!;
            var xp = page.FindControl<TextBlock>("TxtProfileXpProgress")!;
            var needed = $"{XpCurve.GetXPForLevel(5, s.DescentEpoch):N0}";
            Assert.True(pill.IsVisible);
            Assert.Equal(Loc.Get("profile_cycle_receipt_restore"), page.FindControl<TextBlock>("ProfileDescentReceiptText")!.Text);
            Assert.Equal(Loc.GetF("profile_xp_progress_boosted", "120", needed, "10"), xp.Text);

            shell.SetProfileViewingSelf(false);                    // a searched card never wears your descent
            Assert.False(pill.IsVisible);

            s.DescentMigrationCompleted = false;                   // not acked: no receipt, no suffix
            await page.ViewMyProfileAsync();
            Assert.False(pill.IsVisible);
            Assert.Equal(Loc.GetF("profile_xp_progress", "120", needed), xp.Text);
        }
        finally
        {
            shell?.Close();
            (s.OfflineMode, s.OfflineUsername, s.UserDisplayName, s.PlayerLevel, s.PlayerXP,
             s.DescentMigrationCompleted, s.DescentMigrationChoice, s.PendingDescentMigrationChoice) = old;
        }
    });
}
