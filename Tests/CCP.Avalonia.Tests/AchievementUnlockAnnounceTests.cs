using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using SystemSound = ConditioningControlPanel.Avalonia.Platform.SystemSound;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>WPF App.OnAchievementUnlocked's tail (App.xaml.cs:4180-4205) on this head: a real unlock through the
/// startup wiring plays the achievement sound and, only when DiscordShareAchievements is on, posts the community
/// webhook from Core DiscordAccount; plus the toasts' passive corner placement (WPF PositionWindow).</summary>
public sealed class AchievementUnlockAnnounceTests
{
    private sealed class Proxy : HttpMessageHandler
    {
        public readonly List<(string Path, string Body, string? Token)> Posts = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Posts.Add((r.RequestUri!.AbsolutePath, await r.Content!.ReadAsStringAsync(ct),
                r.Headers.TryGetValues("X-Auth-Token", out var t) ? string.Join(",", t) : null));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALevelUnlockChimesAndPostsOnlyWhenSharingIsOn(bool share)
    {
        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var s = CoreSettings.Current;
            var (oldShare, oldSecret, oldId, oldPlay) = (s.DiscordShareAchievements, CoreSecrets.RetrieveProvider, CoreAccount.UnifiedUserId, CoreAudio.PlayOneShotProvider);
            var (oldIsWin, oldBeep) = (SystemSound.IsWindows, SystemSound.Beep);
            var dir = Directory.CreateTempSubdirectory("ccp-ach-announce-").FullName;
            var proxy = new Proxy();
            var played = new List<string>();
            try
            {
                SystemSound.IsWindows = () => false;   // the Linux branch: the bundled chime stands in
                SystemSound.Beep = _ => played.Add("beep");
                s.DiscordShareAchievements = share;
                CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null; // AppSettings.AuthToken reads secrets
                CoreAccount.UnifiedUserId = "u-1";
                CoreAudio.PlayOneShotProvider = (p, _, tag, _, done) => { played.Add(Path.GetFileName(p) + " " + tag); done?.Invoke(); };
                using var discord = new DiscordAccount(null, () => new AppSettings(), proxy) { CustomDisplayName = "Dolly" };

                var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")));
                AvApp.WireAchievementUnlocks(engine, discord);
                engine.CheckLevelAchievements(10); // plastic_initiation, the first level milestone
                Dispatcher.UIThread.RunJobs();
                await Task.Yield();

                Assert.Equal(new[] { "chime2.mp3 achievement" }, played);
                if (!share) { Assert.Empty(proxy.Posts); return; }
                var post = Assert.Single(proxy.Posts);
                Assert.Equal("/discord/community-webhook", post.Path);
                Assert.Equal("tok", post.Token);
                Assert.Contains("\"display_name\":\"Dolly\"", post.Body);
                Assert.Contains("\"unified_id\":\"u-1\"", post.Body);
                Assert.Contains("\"achievement_id\":\"plastic_initiation\"", post.Body);
                Assert.Contains("\"mod_id\":\"" + DiscordAccount.ModThemeId(CoreMods.ActiveModId) + "\"", post.Body);
            }
            finally
            {
                (s.DiscordShareAchievements, CoreSecrets.RetrieveProvider, CoreAccount.UnifiedUserId, CoreAudio.PlayOneShotProvider) = (oldShare, oldSecret, oldId, oldPlay);
                (SystemSound.IsWindows, SystemSound.Beep) = (oldIsWin, oldBeep);
                Directory.Delete(dir, true);
            }
        });
    }

    /// <summary>WPF App.xaml.cs:6091 SystemSounds.Asterisk (and :527 / Roadmap :461 Exclamation): on Windows the
    /// unlock asks for the Windows scheme's Asterisk alert and plays no bundled file; unarmed (any test or probe)
    /// it stays silent.</summary>
    [Fact]
    public void OnWindowsAnUnlockAsksForTheSystemAsteriskAndNoBundledFile() => AvaloniaTestDispatcher.Run(() =>
    {
        var (oldIsWin, oldBeep, oldPlay) = (SystemSound.IsWindows, SystemSound.Beep, CoreAudio.PlayOneShotProvider);
        var share = CoreSettings.Current.DiscordShareAchievements;
        var asked = new List<string>();
        try
        {
            CoreSettings.Current.DiscordShareAchievements = false;
            SystemSound.IsWindows = () => true;
            CoreAudio.PlayOneShotProvider = (p, _, tag, _, done) => { asked.Add("file " + Path.GetFileName(p)); done?.Invoke(); };

            SystemSound.Beep = null;   // unarmed: silent
            AvApp.AnnounceAchievement(new Achievement { Id = "a", Name = "A" }, null);
            Assert.Empty(asked);

            SystemSound.Beep = k => asked.Add(k.ToString() + " " + (uint)k);
            AvApp.AnnounceAchievement(new Achievement { Id = "a", Name = "A" }, null);
            AvApp.PlayExclamationChime("quest-complete");
            Assert.Equal(new[] { "Asterisk 64", "Exclamation 48" }, asked);
        }
        finally
        {
            (SystemSound.IsWindows, SystemSound.Beep, CoreAudio.PlayOneShotProvider) = (oldIsWin, oldBeep, oldPlay);
            CoreSettings.Current.DiscordShareAchievements = share;
        }
    });

    // WPF ProgressionService.cs:296-302 + DiscordService.SendLevelUpWebhookAsync:120-181: share on, online, a milestone.
    [Fact]
    public async Task AMilestoneLevelPostsTheWpfPayloadOnlyWhenSharingIsOnAndOnline()
    {
        var s = CoreSettings.Current;
        var (oldShare, oldSecret, oldId, oldOffline, oldUser) =
            (s.DiscordShareLevelUps, CoreSecrets.RetrieveProvider, CoreAccount.UnifiedUserId, s.OfflineMode, s.OfflineUsername);
        var proxy = new Proxy();
        try
        {
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            CoreAccount.UnifiedUserId = "u-1";
            (s.OfflineMode, s.OfflineUsername) = (false, "");
            using var discord = new DiscordAccount(null, () => new AppSettings(), proxy) { CustomDisplayName = "Dolly" };

            s.DiscordShareLevelUps = false;
            Assert.Null(AvApp.AnnounceLevelUp(25, discord));
            s.DiscordShareLevelUps = true;
            Assert.Null(AvApp.AnnounceLevelUp(24, discord));            // not a milestone
            (s.OfflineMode, s.OfflineUsername) = (true, "local");
            Assert.Null(AvApp.AnnounceLevelUp(25, discord));            // WPF inOfflineMode skips cloud steps
            (s.OfflineMode, s.OfflineUsername) = (false, "");
            Assert.Empty(proxy.Posts);

            Assert.True(await AvApp.AnnounceLevelUp(25, discord)!);
            var post = Assert.Single(proxy.Posts);
            Assert.Equal("/discord/community-webhook", post.Path);
            Assert.Equal("tok", post.Token);
            var body = Newtonsoft.Json.Linq.JObject.Parse(post.Body);
            Assert.Equal("level_up", (string?)body["type"]);
            Assert.Equal("Dolly", (string?)body["display_name"]);
            Assert.Equal("u-1", (string?)body["unified_id"]);
            Assert.Equal(25, (int)body["level"]!);
            Assert.Equal("Dumb_Bimbo.png", (string?)body["image_name"]);
            Assert.Equal(DiscordAccount.ModThemeId(CoreMods.ActiveModId), (string?)body["mod_id"]);
        }
        finally
        {
            (s.DiscordShareLevelUps, CoreSecrets.RetrieveProvider, CoreAccount.UnifiedUserId, s.OfflineMode, s.OfflineUsername) =
                (oldShare, oldSecret, oldId, oldOffline, oldUser);
        }
    }

    // WPF AchievementService.cs:69-78: ONE AchievementPatternAsync per unlock, none for a suppressed restore.
    [Fact]
    public void EachUnlockPlaysTheAchievementPatternOnce()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<AvApp>().UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
            var s = CoreSettings.Current;
            var (oldShare, oldHaptic, oldPlay) = (s.DiscordShareAchievements, AvApp.AchievementHaptic, CoreAudio.PlayOneShotProvider);
            var dir = Directory.CreateTempSubdirectory("ccp-ach-haptic-").FullName;
            var plays = 0;
            try
            {
                s.DiscordShareAchievements = false;
                CoreAudio.PlayOneShotProvider = (_, _, _, _, done) => done?.Invoke();
                AvApp.AchievementHaptic = () => plays++;
                var engine = new AchievementEngine(new AchievementStore(Path.Combine(dir, "achievements.json")));
                AvApp.WireAchievementUnlocks(engine);
                engine.CheckLevelAchievements(25);   // plastic_initiation (10) and dumb_bimbo (20) at once
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, plays);
                engine.SuppressPopups = true;        // a silent cloud restore: recorded, never announced
                engine.CheckLevelAchievements(50);
                Dispatcher.UIThread.RunJobs();
                Assert.True(engine.Progress.IsUnlocked("fully_synthetic"));
                Assert.Equal(2, plays);
            }
            finally
            {
                (s.DiscordShareAchievements, AvApp.AchievementHaptic, CoreAudio.PlayOneShotProvider) = (oldShare, oldHaptic, oldPlay);
                Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void ToastsSitInTheCornerInDevicePixelsWithItemToastsStackedAbove()
    {
        // 1.79 is this desktop's scaling: WorkingArea is pixels, Width/Height DIPs (WPF Left = Right - Width - 20).
        var wa = new PixelRect(0, 0, 3440, 1400);
        var ach = AchievementPopup.CornerRect(wa, 1.79, 400, 200, 20);
        Near(wa.Right - (int)(20 * 1.79), ach.Right);
        Near(wa.Bottom - (int)(20 * 1.79), ach.Bottom);
        // Item toast #0 and #1 (WPF ItemUnlockedPopup.PositionWindow): above the 200-DIP achievement popup, 12 + 8 gaps.
        Assert.Equal(200 + 12, ItemUnlockedPopup.BottomDip(0));
        Assert.Equal(200 + 12 + 2 * (104 + 8), ItemUnlockedPopup.BottomDip(2));
        var item0 = AchievementPopup.CornerRect(wa, 1.79, 340, ItemUnlockedPopup.ToastHeight, ItemUnlockedPopup.BottomDip(0));
        var item1 = AchievementPopup.CornerRect(wa, 1.79, 340, ItemUnlockedPopup.ToastHeight, ItemUnlockedPopup.BottomDip(1));
        Assert.True(item0.Bottom <= wa.Bottom - (int)(200 * 1.79));
        Near(item0.Y - (int)Math.Round(8 * 1.79), item1.Bottom);
        Near(ach.Right, item0.Right);
    }

    private static void Near(int expected, int actual) => Assert.InRange(actual, expected - 1, expected + 1);
}
