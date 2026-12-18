using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Chaos;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane z29 (GAPS Z9-R): WPF App.OnStartup seams and launch chores this head had not wired. Each test names the
/// WPF lines it holds this head to.
/// </summary>
public sealed class StartupSeamParityTests
{
    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    private static string AppSource() => File.ReadAllText(Path.Combine(RepoRoot(), "CCP.Avalonia", "App.axaml.cs"));

    [Fact] // WPF App.xaml.cs:505,507
    public void ChaosRunsReadTheSkillTreeMultiplierAndTheVariantCatalogue()
    {
        var (mult, variants) = (ChaosRunState.SkillMultProvider, ChaosRunConfig.AllVariantIds);
        var s = CoreSettings.Current;
        var hadBoost = s.UnlockedSkills.Contains("sparkle_boost_1");
        try
        {
            ChaosRunState.SkillMultProvider = null;
            ChaosRunConfig.AllVariantIds = null;
            if (!hadBoost) s.UnlockedSkills.Add("sparkle_boost_1");
            AvApp.SeedChaosRunModel();

            var state = new ChaosRunState(new ChaosRunConfig());
            Assert.Equal(SkillTreeRules.GetTotalXpMultiplier(s, DateTime.Now.Hour, 0.0), state.SkillMult, 6);
            Assert.True(state.SkillMult >= 1.10);
            Assert.Equal(ChaosBubbleVariants.AllIds(), ChaosRunConfig.AllVariantIds!());
            Assert.Matches(@"ChaosBoonBarArt\.Resolve;\s*SeedChaosRunModel\(\);", AppSource());
        }
        finally
        {
            if (!hadBoost) s.UnlockedSkills.Remove("sparkle_boost_1");
            (ChaosRunState.SkillMultProvider, ChaosRunConfig.AllVariantIds) = (mult, variants);
        }
    }

    [Fact] // WPF App.xaml.cs:3652 + MainWindow.xaml.cs:2391-2409
    public void TheNoPanicBoxFollowsLockdownFlippingThePanicKey() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>()
                .WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = true;
        s.LockdownDisablePanicKey = true;
        s.LockdownForceStrictLock = false;
        var oldSync = LockdownService.PanicKeyUiSync;
        var ld = LockdownService.Current = new LockdownService();
        var host = new Window { Width = 900, Height = 700 };
        try
        {
            LockdownService.PanicKeyUiSync = DevicesSettingsSection.SyncNoPanicState;   // what App.StartDesktop seeds
            host.Show();
            host.Content = new DevicesSettingsSection();
            Dispatcher.UIThread.RunJobs();
            CheckBox Box() => host.GetVisualDescendants().OfType<CheckBox>().First(c => c.Name == "ChkNoPanic");
            Assert.False(Box().IsChecked);

            ld.Activate(TimeSpan.FromMinutes(5));
            Dispatcher.UIThread.RunJobs();
            Assert.False(s.PanicKeyEnabled);
            Assert.True(Box().IsChecked);

            ld.Deactivate();
            Dispatcher.UIThread.RunJobs();
            Assert.True(s.PanicKeyEnabled);
            Assert.False(Box().IsChecked);

            // Seeded before the crash recovery, which flips the key back on at launch.
            var app = AppSource();
            var seed = app.IndexOf("LockdownService.PanicKeyUiSync = Views.Controls.AppSettings.DevicesSettingsSection.SyncNoPanicState;", StringComparison.Ordinal);
            Assert.InRange(seed, 0, app.IndexOf("LaunchSafetyRecovery.Run();", StringComparison.Ordinal));   // row B146
        }
        finally
        {
            ld.Dispose();
            LockdownService.Current = null;
            LockdownService.PanicKeyUiSync = oldSync;
            host.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
        }
    });

    [Fact] // WPF App.xaml.cs:6277-6429 MigrateAssetsToUserFolder + MigrateAssetsFromPath
    public void LegacyAssetsAreCopiedOnceNeverOverAFileAndNeverWithACustomFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "ccp-z29-migrate-" + Guid.NewGuid().ToString("N"));
        try
        {
            var install = Path.Combine(root, "install") + Path.DirectorySeparatorChar;
            var assets = Path.Combine(root, "data", "assets");
            var data = Path.Combine(root, "data");
            void Put(string rel, string text) { var p = Path.Combine(install, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
            Put(Path.Combine("assets", "images", "a.png"), "old-a");
            Put(Path.Combine("assets", "startle_videos", "s.mp4"), "old-s");
            Put(Path.Combine("assets", "videos", "v.mp4"), "old-v");
            Put(Path.Combine("Spirals", "sp.gif"), "old-sp");
            Put(Path.Combine("app-1.0.0", "assets", "images", "b.png"), "old-b");   // WPF scans app-* inside the base dir
            Directory.CreateDirectory(Path.Combine(assets, "images"));
            File.WriteAllText(Path.Combine(assets, "images", "a.png"), "mine");

            var service = new SettingsService();
            var custom = Path.Combine(root, "custom");
            Directory.CreateDirectory(custom);
            service.Current.CustomAssetsPath = custom;
            LegacyAssetMigration.Run(service, install, assets, data);
            Assert.False(File.Exists(Path.Combine(assets, "videos", "v.mp4")));   // a custom folder: nothing copied, no flag
            Assert.False(service.Current.HasMigratedAssetsToUserFolder);

            Assert.Equal(4, LegacyAssetMigrationCount(install, assets, data));
            Assert.Equal("mine", File.ReadAllText(Path.Combine(assets, "images", "a.png")));
            Assert.Equal("old-s", File.ReadAllText(Path.Combine(assets, "videos", "s.mp4")));
            Assert.Equal("old-v", File.ReadAllText(Path.Combine(assets, "videos", "v.mp4")));
            Assert.Equal("old-sp", File.ReadAllText(Path.Combine(data, "Spirals", "sp.gif")));
            Assert.Equal("old-b", File.ReadAllText(Path.Combine(assets, "images", "b.png")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    private static int LegacyAssetMigrationCount(string install, string assets, string data)
    {
        var before = Directory.Exists(assets) ? Directory.GetFiles(assets, "*", SearchOption.AllDirectories).Length : 0;
        var beforeSpirals = Directory.Exists(Path.Combine(data, "Spirals")) ? Directory.GetFiles(Path.Combine(data, "Spirals")).Length : 0;
        var service = new SettingsService();
        LegacyAssetMigration.Run(service, install, assets, data);
        Assert.True(service.Current.HasMigratedAssetsToUserFolder);
        var copied = Directory.GetFiles(assets, "*", SearchOption.AllDirectories).Length - before
            + Directory.GetFiles(Path.Combine(data, "Spirals")).Length - beforeSpirals;
        // Once only: a second launch with the flag set copies nothing, even after the user deletes the copies.
        File.Delete(Path.Combine(assets, "videos", "v.mp4"));
        LegacyAssetMigration.Run(service, install, assets, data);
        Assert.False(File.Exists(Path.Combine(assets, "videos", "v.mp4")));
        File.WriteAllText(Path.Combine(assets, "videos", "v.mp4"), "old-v");
        return copied;
    }

    [Fact] // WPF App.xaml.cs:1083-1093 and UpdateService.CleanupOldPackages (Services/Update/UpdateService.cs:813-1100)
    public void LaunchCleanupTakesOldDownloadsAndStaleCachesButNeverTheLiveFolder()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ccp-z29-stale-" + Guid.NewGuid().ToString("N"));
        var (modules, others) = (StaleCaches.ModuleFiles, StaleCaches.OtherInstancesRunning);
        try
        {
            string Dir(params string[] parts) { var p = Path.Combine(new[] { temp }.Concat(parts).ToArray()); Directory.CreateDirectory(p); File.WriteAllText(Path.Combine(p, "f.bin"), "x"); return p; }
            var update = Dir("ConditioningControlPanel_Update");
            Assert.True(StaleCaches.SweepUpdateDownloads(update));
            Assert.False(Directory.Exists(update));
            Assert.False(StaleCaches.SweepUpdateDownloads(update));

            var velopack = Dir("Velopack");
            var live = Dir(".net", "ConditioningControlPanel", "livehash");
            var old = Dir(".net", "ConditioningControlPanel", "oldhash");
            var parked = Dir(".net", "ConditioningControlPanel", "gone.stale-42");
            var helper = Dir(".net", "CCPUpdateHelper", "h1");

            // Nothing of ours mapped from there: the prune deletes no hash folder (WPF rule 1).
            StaleCaches.ModuleFiles = () => new[] { @"C:\Windows\System32\kernel32.dll" };
            StaleCaches.OtherInstancesRunning = () => false;
            StaleCaches.CleanupOldPackages(temp, "ConditioningControlPanel");
            Assert.True(Directory.Exists(velopack));   // shared by other applications
            Assert.False(Directory.Exists(parked));
            Assert.False(Directory.Exists(helper));
            Assert.True(Directory.Exists(live));
            Assert.True(Directory.Exists(old));

            // Another instance runs: still nothing (WPF rule 2).
            StaleCaches.ModuleFiles = () => new[] { Path.Combine(live, "libSkiaSharp.dll") };
            StaleCaches.OtherInstancesRunning = () => true;
            StaleCaches.CleanupOldPackages(temp, "ConditioningControlPanel");
            Assert.True(Directory.Exists(old));

            // Alone, with the live folder named by a mapped module: only the old build's folder goes.
            StaleCaches.OtherInstancesRunning = () => false;
            StaleCaches.CleanupOldPackages(temp, "ConditioningControlPanel");
            Assert.True(Directory.Exists(live));
            Assert.False(Directory.Exists(old));
            Assert.Empty(Directory.GetDirectories(Path.Combine(temp, ".net", "ConditioningControlPanel"), "*.stale-*"));

            // Wired at launch outside a sandbox, after the pack temp sweep.
            Assert.Matches(@"if \(!sandboxed\)\s*\{\s*Platform\.StaleCaches\.SweepUpdateDownloads\(Platform\.AppUpdater\.DownloadDir\);", AppSource());
        }
        finally
        {
            (StaleCaches.ModuleFiles, StaleCaches.OtherInstancesRunning) = (modules, others);
            try { Directory.Delete(temp, true); } catch { }
        }
    }
}
