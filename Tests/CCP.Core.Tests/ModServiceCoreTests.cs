using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace CCP.Core.Tests;

/// <summary>
/// ModService on Linux, in this assembly's temp profile (RoadmapTestProfile sets CCP_USERDATA_DIR).
/// The activation golden was captured from the WPF-era service before the move
/// (Fixtures/mod_activation_golden.json); Core must reproduce it byte for byte with no head seeded.
/// Set CCP_UPDATE_GOLDEN=1 to rewrite it.
/// </summary>
public sealed class ModServiceCoreTests
{
    private static readonly string[] CapturedKeys =
    {
        "ActiveModId",
        "SubliminalPool", "AttentionPool", "LockCardPhrases", "CustomTriggers", "BouncingTextPool",
        "SubliminalPoolByMod", "AttentionPoolByMod", "LockCardPhrasesByMod", "CustomTriggersByMod", "BouncingTextPoolByMod",
        "VideoLinksByMod", "TubeLayoutOverridesByMod",
        "RemovedDefaultSubliminals", "UserAddedSubliminals", "UserAddedCustomTriggers",
        "sissy_bambi_trigger_migration_done",
        "PersonaVoiceFenceUtc", "PersonaIdentityFenceUtc",
        "hypnotube_links_bambi_sleep", "hypnotube_links_sissy_hypno",
    };

    /// <summary>Row U5: a saved pool with the old long dash keeps the player's choice under the new spelling.</summary>
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(null, true, null)]
    public void ARenamedPhraseKeepsThePlayersChoice(bool? saved, bool wasRemoved, bool? expected)
    {
        const string old = "SYSTEM OVERLOAD \u2014 SHUTDOWN", renamed = "SYSTEM OVERLOAD - SHUTDOWN";
        var pool = new System.Collections.Generic.Dictionary<string, bool> { ["MINE"] = true };
        if (saved is { } on) pool[old] = on;
        var removed = new System.Collections.Generic.HashSet<string>();
        if (wasRemoved) removed.Add(old);
        for (var pass = 0; pass < 2; pass++) ModService.CarryRenamedDefaults(pool, removed);
        Assert.False(pool.ContainsKey(old));
        Assert.Equal(expected, pool.TryGetValue(renamed, out var now) ? now : (bool?)null);
        Assert.Equal(wasRemoved, removed.Contains(renamed));
        Assert.True(pool["MINE"]);
    }

    private static string Fixture(string name, [CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "Fixtures", name);

    private static string Root => CorePaths.UserData;

    /// <summary>Capture deletes under the profile: only ever this assembly's own temp sandbox.</summary>
    /// <summary>ActivateMod queues a debounced save on a pool thread; flush (waits for an in-flight
    /// write) and seal it so no temp file is open when ResetProfile deletes the profile.</summary>
    private static void Quiesce(SettingsService? svc)
    {
        if (svc == null) return;
        svc.SaveImmediate();
        svc.SealForReset();
    }

    private static void ResetProfile()
    {
        Assert.Equal(RoadmapTestProfile.DirectoryPath, Root);
        // An earlier test's debounced save (any class in this shared sandbox) can still be armed or
        // mid-write; it would hold its .tmp open (Windows CI: IOException on File.Delete) or land after this.
        SettingsService.DisarmAllPendingSaves();
        Directory.CreateDirectory(Root);
        // A .tmp still held by its writer may be skipped; remove stale files when possible.
        foreach (var f in Directory.GetFiles(Root, "settings*"))
        {
            try { File.Delete(f); }
            catch (IOException) when (f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) { }
        }
        foreach (var dir in new[] { "mods", "mods-staging", "builtin_mods", "content" })
            if (Directory.Exists(Path.Combine(Root, dir))) Directory.Delete(Path.Combine(Root, dir), recursive: true);
    }

    [Fact]
    public void ResetProfileDisarmsEarlierDebouncedSaves()
    {
        ResetProfile();
        var earlier = new SettingsService { SaveDebounceDueTimeMilliseconds = int.MaxValue };
        try
        {
            earlier.Save();
            Assert.True(earlier.HasPendingSave);
            File.WriteAllText(Path.Combine(Root, "settings.json.stale.tmp"), "partial");
            ResetProfile();
            Assert.False(earlier.HasPendingSave);
            Assert.Empty(Directory.GetFiles(Root, "settings*"));
        }
        finally
        {
            earlier.SealForReset();
            ResetProfile();
        }
    }

    [Fact]
    public async Task ResetProfileWaitsForAnInFlightDebouncedSave()
    {
        ResetProfile();
        SettingsService.DisarmAllPendingSaves();
        var earlier = new SettingsService { SaveDebounceDueTimeMilliseconds = 1 };
        var oldLogger = Log.Logger;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var resetStarted = new ManualResetEventSlim();
        Task? reset = null;
        try
        {
            Log.Logger = new LoggerConfiguration().MinimumLevel.Debug()
                .WriteTo.Sink(new BlockSettingsSave(entered, release)).CreateLogger();
            earlier.Save();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            reset = Task.Run(() => { resetStarted.Set(); ResetProfile(); });
            Assert.True(resetStarted.Wait(TimeSpan.FromSeconds(10)));
            Assert.NotSame(reset, await Task.WhenAny(reset, Task.Delay(500)));
            release.Set();
            await reset.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Empty(Directory.GetFiles(Root, "settings*"));
        }
        finally
        {
            release.Set();
            try { if (reset != null) await reset.WaitAsync(TimeSpan.FromSeconds(10)); }
            finally
            {
                try { earlier.SealForReset(); }
                finally { Log.Logger = oldLogger; ResetProfile(); }
            }
        }
    }

    private sealed class BlockSettingsSave(ManualResetEventSlim entered, ManualResetEventSlim release) : ILogEventSink
    {
        public void Emit(LogEvent logEvent)
        {
            if (!logEvent.MessageTemplate.Text.StartsWith("Settings.Save: ActivePackIds BEFORE serialize", StringComparison.Ordinal)) return;
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public void ResetProfileDisarmsAnEarlierDebouncedSave()
    {
        ResetProfile();
        var leaked = new SettingsService();
        leaked.SaveDebounceDueTimeMilliseconds = 100;
        leaked.Save();   // what a finished test leaves armed on the shared settings.json
        ResetProfile();
        Thread.Sleep(400);
        Assert.False(File.Exists(Path.Combine(Root, "settings.json")));
    }

    [Fact]
    public void BambiToSissyToBambiMatchesTheGolden()
    {
        ResetProfile();
        File.WriteAllText(Path.Combine(Root, "settings.json"), File.ReadAllText(Fixture("settings_mods_premove.json")));
        var oldProvider = CoreSettings.ServiceProvider;
        var runStart = DateTime.UtcNow;
        string actual;
        SettingsService? svc = null;
        try
        {
            svc = new SettingsService();
            CoreSettings.ServiceProvider = () => svc;

            var mods = new ModService();
            mods.Initialize(svc.Current.ActiveModId);
            mods.ActivateMod(BuiltInMods.SissyHypnoId);
            mods.ActivateMod(BuiltInMods.BambiSleepId);

            // Same call SettingsService.SaveImmediate makes.
            var saved = JObject.Parse(JsonConvert.SerializeObject(svc.Current, Formatting.Indented));
            var result = new JObject();
            foreach (var key in CapturedKeys)
                result[key] = saved[key]?.DeepClone();
            // ActivateMod stamps DateTime.UtcNow into the fences; pin "stamped by this run", not the clock.
            foreach (var fence in new[] { "PersonaVoiceFenceUtc", "PersonaIdentityFenceUtc" })
                if (saved[fence]?.Type == JTokenType.Date && saved[fence]!.Value<DateTime>() >= runStart.AddSeconds(-1))
                    result[fence] = "stamped-during-run";
            actual = result.ToString(Formatting.Indented);
        }
        finally
        {
            Quiesce(svc);
            CoreSettings.ServiceProvider = oldProvider;
            ResetProfile();
        }

        var goldenPath = Fixture("mod_activation_golden.json");
        if (Environment.GetEnvironmentVariable("CCP_UPDATE_GOLDEN") == "1")
            File.WriteAllText(goldenPath, actual);
        // Text, not DeepEquals: pool order (dictionary key order) is part of what is pinned.
        Assert.Equal(JToken.Parse(File.ReadAllText(goldenPath)).ToString(Formatting.Indented),
                     JToken.Parse(actual).ToString(Formatting.Indented));
    }

    /// <summary>The one-shot Hypnotube migration names a known URL by its canonical title whether or
    /// not a head seeds KnownVideoLinksProvider (WPF seeds a copy of the same Core table), so no
    /// head can save the slug-derived name permanently.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyHypnotubeLinkMigratesToTheCanonicalTitle(bool wpfProvider)
    {
        const string url = "https://hypnotube.com/video/bambis-naughty-tiktok-collection-117314.html";
        ResetProfile();
        File.WriteAllText(Path.Combine(Root, "settings.json"), new JObject
        {
            ["ActiveModId"] = BuiltInMods.BambiSleepId,
            ["hypnotube_links_bambi_sleep"] = url,
        }.ToString());
        var oldProvider = CoreSettings.ServiceProvider;
        var oldLinks = CoreModsHooks.KnownVideoLinksProvider;
        SettingsService? svc = null;
        try
        {
            svc = new SettingsService();
            CoreSettings.ServiceProvider = () => svc;
            var wpfList = new System.Collections.Generic.Dictionary<string, string>(
                HypnotubeDefaultLinks.KnownVideoTitles, StringComparer.OrdinalIgnoreCase);
            CoreModsHooks.KnownVideoLinksProvider = wpfProvider ? () => wpfList : null;

            new ModService().Initialize(svc.Current.ActiveModId);

            var pool = svc.Current.VideoLinksByMod![BuiltInMods.BambiSleepId];
            Assert.Equal(url, Assert.Single(pool, kv => kv.Key == "Bambi's Naughty TikTok Collection").Value);
            Assert.Single(pool);
        }
        finally
        {
            Quiesce(svc);
            CoreModsHooks.KnownVideoLinksProvider = oldLinks;
            CoreSettings.ServiceProvider = oldProvider;
            ResetProfile();
        }
    }

    /// <summary>pack.json (builtin_mods/&lt;id&gt;/pack.json) is written through a private type, so the
    /// round trip reaches it by name.</summary>
    [Fact]
    public void PackStampSurvivesLoadAndSave()
    {
        var stampType = typeof(ModService).GetNestedType("BuiltInModPackStamp", BindingFlags.NonPublic);
        Assert.NotNull(stampType);
        var json = File.ReadAllText(Fixture("pack_stamp_premove.json"));
        var saved = JsonConvert.SerializeObject(JsonConvert.DeserializeObject(json, stampType!), Formatting.Indented);
        Assert.True(JToken.DeepEquals(JToken.Parse(json), JToken.Parse(saved)), saved);
    }

    // ---- install / uninstall from a .ccpmod built here ----

    private static string Manifest(string id, string? minAppVersion = null) =>
        JsonConvert.SerializeObject(new ModManifest
        {
            Id = id, Name = "Test " + id, Version = "1.0.0", Author = "tests", MinAppVersion = minAppVersion,
        });

    private static string BuildCcpmod(string dir, string manifest, params string[] extraEntries)
    {
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".ccpmod");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("mod.json").Open(), Encoding.UTF8)) w.Write(manifest);
        foreach (var name in extraEntries)
            using (var w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write("x");
        return path;
    }

    /// <summary>Runs <paramref name="body"/> with a fresh profile, a scratch dir and the app at 6.10.3.</summary>
    private static void WithModService(Action<ModService, string> body)
    {
        ResetProfile();
        var scratch = Directory.CreateTempSubdirectory("ccp-ccpmod-").FullName;
        var oldVersion = CoreReleaseContent.AppVersionProvider;
        var oldProvider = CoreSettings.ServiceProvider;
        SettingsService? svc = null;
        try
        {
            // Activation writes pools into settings: a throwaway service, not the shared fallback.
            svc = new SettingsService();
            CoreSettings.ServiceProvider = () => svc;
            CoreReleaseContent.AppVersionProvider = () => "6.10.3";
            body(new ModService(), scratch);
        }
        finally
        {
            Quiesce(svc);
            CoreReleaseContent.AppVersionProvider = oldVersion;
            CoreSettings.ServiceProvider = oldProvider;
            Directory.Delete(scratch, recursive: true);
            ResetProfile();
        }
    }

    [Fact]
    public void BackslashEntryNamesLandInFolders()
    {
        // Archives zipped by Windows tools can store "resources\sounds\a.mp3"; on Linux that must still be a folder.
        // Every .ccpmod caller (ModService, ContentPackService, ReleaseContentService, both ModCreatorWindows) uses this.
        var scratch = Directory.CreateTempSubdirectory("ccp-ccpmod-").FullName;
        try
        {
            var dir = Path.Combine(scratch, "out");
            CcpmodArchive.Extract(BuildCcpmod(scratch, Manifest("slash-mod"), @"resources\sounds\a.mp3"), dir);
            Assert.True(File.Exists(Path.Combine(dir, "resources", "sounds", "a.mp3")),
                string.Join(", ", Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories)));
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [Fact]
    public void TraversalEntryIsRejected() => WithModService((mods, scratch) =>
    {
        // The install extracts into a folder directly under the temp dir, so one ".." lands in it.
        var escaped = "ccp-escaped-" + Guid.NewGuid().ToString("N") + ".txt";
        var r = mods.InstallModAsync(BuildCcpmod(scratch, Manifest("evil-mod"), "../" + escaped))
            .GetAwaiter().GetResult();
        Assert.False(r.Success);
        Assert.False(mods.InstalledMods.ContainsKey("evil-mod"));
        Assert.False(Directory.Exists(Path.Combine(Root, "mods", "evil-mod")));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), escaped)));
    });

    [Fact]
    public void ReservedIdIsRejected() => WithModService((mods, scratch) =>
    {
        var r = mods.InstallModAsync(BuildCcpmod(scratch, Manifest(BuiltInMods.DronificationId)))
            .GetAwaiter().GetResult();
        Assert.False(r.Success);
        Assert.Contains("built-in mod ID", r.ErrorMessage);
        Assert.True(mods.InstalledMods[BuiltInMods.DronificationId].IsBuiltIn);
        Assert.False(Directory.Exists(Path.Combine(Root, "mods", BuiltInMods.DronificationId)));
    });

    [Theory]
    [InlineData("6.10.4", false)]
    [InlineData("7.0", false)]
    [InlineData("6.10.3", true)]
    [InlineData("6.9.9", true)]
    public void MinAppVersionGatesInstall(string minAppVersion, bool installs) => WithModService((mods, scratch) =>
    {
        var r = mods.InstallModAsync(BuildCcpmod(scratch, Manifest("versioned-mod", minAppVersion)))
            .GetAwaiter().GetResult();
        Assert.Equal(installs, r.Success);
        if (!installs) Assert.Contains(minAppVersion, r.ErrorMessage);
        Assert.Equal(installs, Directory.Exists(Path.Combine(Root, "mods", "versioned-mod")));
    });

    // Row B52 (FL3): a reinstall over an existing id is staged and swapped. A file of the old folder held open (a mod
    // sound playing) used to make the delete-first throw halfway and leave the member's mod half gone.
    [Fact]
    public void A_reinstall_that_cannot_replace_the_old_folder_leaves_it_whole() => WithModService((mods, scratch) =>
    {
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("swap-mod"), "a.txt", "b.txt"))
            .GetAwaiter().GetResult().Success);
        var dir = Path.Combine(Root, "mods", "swap-mod");
        var r = default(ModInstallResult);
        using (new FileStream(Path.Combine(dir, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
            r = mods.InstallModAsync(BuildCcpmod(scratch, Manifest("swap-mod"), "c.txt")).GetAwaiter().GetResult();
        if (OperatingSystem.IsWindows())
        {
            // Windows refuses to move a folder with a file open in it: the install fails and the old folder is whole.
            Assert.False(r!.Success);
            Assert.True(File.Exists(Path.Combine(dir, "mod.json")));
            Assert.True(File.Exists(Path.Combine(dir, "a.txt")));
            Assert.True(File.Exists(Path.Combine(dir, "b.txt")));
            Assert.False(File.Exists(Path.Combine(dir, "c.txt")));
        }
        else Assert.True(r!.Success);   // Linux renames under an open file; the swap goes through
        Assert.Equal(new[] { "swap-mod" }, Directory.GetDirectories(Path.Combine(Root, "mods")).Select(Path.GetFileName));
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_failed_stage_rename_copies_or_restores_the_original(bool copyFails) => WithModService((mods, scratch) =>
    {
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("swap-mod"), "old.txt")).GetAwaiter().GetResult().Success);
        mods.MoveStaged = (_, _) => throw new IOException("rename refused");
        if (copyFails) mods.CopyStaged = (_, dest) =>
        {
            Directory.CreateDirectory(dest);
            File.WriteAllText(Path.Combine(dest, "partial.txt"), "partial");
            throw new IOException("copy refused");
        };
        var result = mods.InstallModAsync(BuildCcpmod(scratch, Manifest("swap-mod"), "new.txt")).GetAwaiter().GetResult();
        Assert.Equal(!copyFails, result.Success);
        var dir = Path.Combine(Root, "mods", "swap-mod");
        Assert.Equal(copyFails, File.Exists(Path.Combine(dir, "old.txt")));
        Assert.Equal(!copyFails, File.Exists(Path.Combine(dir, "new.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "partial.txt")));
    });

    [Fact]
    public void A_reinstall_swaps_the_whole_folder_and_leaves_nothing_beside_it() => WithModService((mods, scratch) =>
    {
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("swap-mod"), "a.txt")).GetAwaiter().GetResult().Success);
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("swap-mod"), "c.txt")).GetAwaiter().GetResult().Success);
        var dir = Path.Combine(Root, "mods", "swap-mod");
        Assert.False(File.Exists(Path.Combine(dir, "a.txt")));
        Assert.True(File.Exists(Path.Combine(dir, "c.txt")));
        Assert.True(mods.InstalledMods.ContainsKey("swap-mod"));
        Assert.Equal(new[] { "swap-mod" }, Directory.GetDirectories(Path.Combine(Root, "mods")).Select(Path.GetFileName));
        var staging = Path.Combine(Root, "mods-staging");
        Assert.True(!Directory.Exists(staging) || Directory.GetFileSystemEntries(staging).Length == 0);
    });

    /// <summary>Row B259: a mod-changed listener that throws never keeps the next one from running, neither in the mod
    /// service's own raise at an activate (where the throw used to escape after the active mod had moved) nor in the
    /// CoreMods forward every view subscribes to.</summary>
    [Fact]
    public void AListenerThatThrowsNeverKeepsTheNextFromRunning() => WithModService((mods, scratch) =>
    {
        var seen = 0;
        mods.ModChanged += (_, _) => throw new InvalidOperationException("first listener");
        mods.ModChanged += (_, _) => seen++;
        var target = mods.InstalledMods.Keys.First(id => !string.Equals(id, mods.ActiveModId, StringComparison.OrdinalIgnoreCase));
        mods.ActivateMod(target);
        Assert.Equal(target, mods.ActiveModId);
        Assert.Equal(1, seen);

        var forwarded = 0;
        EventHandler<ModPackage> boom = (_, _) => throw new InvalidOperationException("first view");
        EventHandler<ModPackage> count = (_, _) => forwarded++;
        CoreMods.ModChanged += boom;
        CoreMods.ModChanged += count;
        try { CoreMods.RaiseModChanged(mods, mods.ActiveMod); }
        finally { CoreMods.ModChanged -= boom; CoreMods.ModChanged -= count; }
        Assert.Equal(1, forwarded);
    });

    // Row B265 b: a folder an uninstall marked (it could not be moved away) is never loaded again, and the loader
    // removes it.
    [Fact]
    public void A_marked_mod_folder_is_not_loaded_and_is_removed() => WithModService((mods, scratch) =>
    {
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("marked-mod"), "a.txt")).GetAwaiter().GetResult().Success);
        var dir = Path.Combine(Root, "mods", "marked-mod");
        File.WriteAllText(Path.Combine(dir, ".ccp-uninstalled"), "marked-mod");
        var next = new ModService();
        Assert.False(next.InstalledMods.ContainsKey("marked-mod"));
        Assert.False(Directory.Exists(dir));
    });

    // Row B265 b: uninstalling the active mod while one of its files is held (its sound playing) used to stop the delete
    // halfway and leave half a folder that loaded again. On Windows the folder now stays whole and marked, and the next
    // start removes it instead of loading it; Linux moves the folder away under an open file.
    [Fact]
    public void An_uninstall_that_meets_a_held_file_leaves_no_half_mod() => WithModService((mods, scratch) =>
    {
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("held-mod"), "a.txt", "b.txt", "c.txt"))
            .GetAwaiter().GetResult().Success);
        var dir = Path.Combine(Root, "mods", "held-mod");
        mods.ActivateMod("held-mod");
        using (new FileStream(Path.Combine(dir, "b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.True(mods.UninstallMod("held-mod"));
            Assert.Equal(BuiltInMods.CCPDefaultId, mods.ActiveModId);
            Assert.False(mods.InstalledMods.ContainsKey("held-mod"));
            if (OperatingSystem.IsWindows())
            {
                foreach (var name in new[] { "mod.json", "a.txt", "b.txt", "c.txt", ".ccp-uninstalled" })
                    Assert.True(File.Exists(Path.Combine(dir, name)), name);
            }
            else Assert.False(Directory.Exists(dir));
        }
        Assert.False(new ModService().InstalledMods.ContainsKey("held-mod"));
        Assert.False(Directory.Exists(dir));
    });

    [Fact]
    public void UninstallDeletesOnlyItsOwnFolder() => WithModService((mods, scratch) =>
    {
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("gone-mod"))).GetAwaiter().GetResult().Success);
        Assert.True(mods.InstallModAsync(BuildCcpmod(scratch, Manifest("kept-mod"))).GetAwaiter().GetResult().Success);
        var sentinel = Path.Combine(Root, "mods", "sentinel.txt");
        File.WriteAllText(sentinel, "stay");
        mods.ActivateMod("gone-mod");

        var caller = Environment.CurrentManagedThreadId;
        var activation = 0;
        mods.ModChanged += (_, _) => activation = Environment.CurrentManagedThreadId;
        Assert.True(mods.UninstallMod("gone-mod"));
        Assert.Equal(caller, activation);

        Assert.False(Directory.Exists(Path.Combine(Root, "mods", "gone-mod")));
        Assert.True(File.Exists(Path.Combine(Root, "mods", "kept-mod", "mod.json")));
        Assert.True(File.Exists(sentinel));
        Assert.Equal(BuiltInMods.CCPDefaultId, mods.ActiveModId);
        Assert.False(mods.UninstallMod(BuiltInMods.BambiSleepId)); // built-ins never uninstall
    });
}
