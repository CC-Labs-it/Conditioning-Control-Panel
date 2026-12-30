using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Haptics.Core;
using ConditioningControlPanel.Avalonia.Platform;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace CCP.Avalonia.Migration.Tests;

/// <summary>CorePaths.UserData is immutable for the process and Avalonia sets up once per
/// process, so this suite owns its testhost and runs exactly one desktop startup.</summary>
internal static class MigrationTestProfile
{
    internal static string Root { get; } = Path.Combine(
        Path.GetTempPath(), "ccp-migration-" + Guid.NewGuid().ToString("N"));

    internal static string UserData => Path.Combine(Root, "userdata");

    [ModuleInitializer]
    internal static void Initialize()
    {
        Directory.CreateDirectory(UserData);
        // Nothing may reach the real ~/.config, ~/.local or the session bus (P74).
        foreach (var xdg in new[] { "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME" })
            Environment.SetEnvironmentVariable(xdg, Directory.CreateDirectory(Path.Combine(Root, xdg)).FullName);
        Environment.SetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS", "disabled:");
        Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", UserData);
        _ = CorePaths.UserData;   // installs the SandboxNet guard before any test runs
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        };
    }
}

/// <summary>
/// No data loss when a WPF user-data folder is opened by the Avalonia head: copy the profile,
/// run the real desktop startup and shutdown headless, then compare. Decision 2026-10-14 (user):
/// the real profile is LOCAL ONLY (CCP_MIGRATION_PROFILE); CI runs the synthetic fixture through
/// the same assertions.
/// </summary>
public sealed class RealProfileMigrationTests
{
    private const string ProfileVariable = "CCP_MIGRATION_PROFILE";
    /// <summary>Optional: WPF keeps achievements.json in AppData\Roaming\ConditioningControlPanel,
    /// not beside settings.json. Only that file is copied from it.</summary>
    private const string RoamingVariable = "CCP_MIGRATION_ROAMING";

    private sealed class ProfileApp : App
    {
        protected override string AchievementsPath => Path.Combine(MigrationTestProfile.UserData, "achievements.json");
    }

    [Fact]
    public async Task RealWpfProfileSurvivesAvaloniaStartupAndShutdown()
    {
        var source = Environment.GetEnvironmentVariable(ProfileVariable);
        if (string.IsNullOrWhiteSpace(source))
            Assert.Skip(ProfileVariable + " is not set (local-only input, decision 2026-10-14).");
        await RunMigrationAsync(source!, Environment.GetEnvironmentVariable(RoamingVariable));
    }

    [Fact]
    public async Task InPlaceWpf72ProfileSurvivesAvaloniaStartupAndShutdown()
    {
        if (Environment.GetEnvironmentVariable("CCP_MIGRATION_COPIED") == "1")
            Assert.Skip("Copied-profile test owns this process.");
        await SyntheticProfileAsync(inPlace: true);
    }

    [Fact]
    public async Task SyntheticWpfProfileSurvivesAvaloniaStartupAndShutdown()
    {
        if (Environment.GetEnvironmentVariable("CCP_MIGRATION_COPIED") != "1")
            Assert.Skip("Run with CCP_MIGRATION_COPIED=1 in a separate testhost (one Avalonia startup).");
        await SyntheticProfileAsync(inPlace: false);
    }

    private static async Task SyntheticProfileAsync(bool inPlace)
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ProfileVariable)))
            Assert.Skip("One desktop startup per process: the real profile run owns this testhost.");

        var fixture = inPlace ? MigrationTestProfile.UserData : Path.Combine(MigrationTestProfile.Root, "synthetic");
        Directory.CreateDirectory(Path.Combine(fixture, "mods", "premove"));
        Directory.CreateDirectory(Path.Combine(fixture, "session_logs"));
        // Serialized by main's WPF model; see wpf72_settings.provenance.txt.
        // Fixed migration stamps keep the generated profile reproducible.
        var settings = JObject.Parse(File.ReadAllText(Fixture("wpf72_settings.json")));
        settings["PersonaVoiceFenceUtc"] = "2026-10-01T12:00:00Z";
        settings["PersonaIdentityFenceUtc"] = "2026-10-01T12:00:00Z";
        // Open drawers on a tab the run never shows (the exit write used to reset them).
        settings["CompanionSectionOpen"] = new JObject { ["EngineRoom"] = true, ["Workshop"] = true };
        if (inPlace) settings["PatreonTier"] = 2;
        // From #3615: a non-default volume must not reset, and user-owned files outside the manifest
        // must survive startup and exit unchanged.
        settings["VideoVolume"] = 63;
        File.WriteAllBytes(Path.Combine(fixture, "mods", "premove", "custom.bin"), new byte[] { 0, 255, 13, 10, 42 });
        File.WriteAllText(Path.Combine(fixture, "settings.json"), settings.ToString());
        File.Copy(Fixture("mod_manifest_premove.json"), Path.Combine(fixture, "mods", "premove", "manifest.json"));
        File.Copy(Fixture("session_log_premove.json"), Path.Combine(fixture, "session_logs", "premove.json"));
        // Generated in 2025, so the daily and weekly roll (an expected transform) runs in CI too.
        File.Copy(Fixture("quests_golden.json"), Path.Combine(fixture, "quests.json"));
        File.WriteAllText(Path.Combine(fixture, "auth_token.dat"), "never copied");
        var roaming = Directory.CreateDirectory(Path.Combine(MigrationTestProfile.Root, "synthetic-roaming")).FullName;
        File.Copy(Fixture("achievements_golden.json"), Path.Combine(roaming, "achievements.json"));
        if (!inPlace)
        {
            await RunMigrationAsync(fixture, roaming);
            Assert.False(File.Exists(Path.Combine(MigrationTestProfile.UserData, "auth_token.dat")));
            return;
        }

        const string token = "{\"access_token\":\"migration-test-only\",\"refresh_token\":\"test-refresh\",\"expires_at\":\"2099-01-01T00:00:00Z\"}";
        var tokenPath = Path.Combine(fixture, "patreon_auth.dat");
        var secrets = new Dictionary<string, string> { ["patreon_auth"] = token,
            ["authtoken"] = "synthetic-auth", ["apikey"] = "synthetic-key" };
        if (OperatingSystem.IsWindows())
        {
            // WPF's writer format, independent of Avalonia's Dpapi.Write.
            File.WriteAllBytes(tokenPath, ProtectedData.Protect(Encoding.UTF8.GetBytes(token),
                Encoding.UTF8.GetBytes("ConditioningControlPanel_Patreon_v1"), DataProtectionScope.CurrentUser));
            foreach (var (name, value) in secrets.Where(kv => kv.Key != "patreon_auth"))
            {
                var file = name == "authtoken" ? "auth_token.dat" : "api_key.dat";
                var label = name == "authtoken" ? "AuthToken" : "ApiKey";
                File.WriteAllBytes(Path.Combine(fixture, file), ProtectedData.Protect(Encoding.UTF8.GetBytes(value),
                    Encoding.UTF8.GetBytes($"ConditioningControlPanel_{label}_v1"), DataProtectionScope.CurrentUser));
            }
            SecretStore.Sandboxed = false; // DPAPI touches only our temporary userdata folder
        }
        else
        {
            File.WriteAllBytes(tokenPath, new byte[] { 9, 8, 7, 6 }); // opaque WPF file, never interpreted on Linux
            SecretStore.OsReadOverride = name => (true, secrets.GetValueOrDefault(name));
            SecretStore.OsWriteOverride = (_, _) => true;
        }
        var secretHashes = Directory.GetFiles(fixture, "*.dat").ToDictionary(p => p, Sha256);
        try
        {
            await RunMigrationAsync(fixture, roaming, inPlace: true);
            foreach (var (name, value) in secrets) Assert.Equal(value, CoreSecrets.Retrieve(name));
            Assert.Equal(2, (int)ReadJson(Path.Combine(fixture, "settings.json"))["PatreonTier"]!);
            foreach (var (path, hash) in secretHashes) Assert.Equal(hash, Sha256(path));
        }
        finally
        {
            SecretStore.OsReadOverride = null;
            SecretStore.OsWriteOverride = null;
            SecretStore.Sandboxed = true;
        }
    }

    // WPF Services/Progression/AchievementService.cs:17 uses AchievementStore.DefaultPath too.
    [Fact]
    public void RoamingRootRemainsWithTheProcessProfileWhenEnvironmentChanges()
    {
        var before = CorePaths.RoamingData;
        var original = Environment.GetEnvironmentVariable("CCP_USERDATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", Path.Combine(MigrationTestProfile.Root, "other"));
            Assert.Equal(before, CorePaths.RoamingData);
        }
        finally { Environment.SetEnvironmentVariable("CCP_USERDATA_DIR", original); }
    }

    [Fact]
    public void EstablishedWpfKeysArePresentAndTheirLossFailsComparison()
    {
        var sample = ReadJson(Fixture("wpf72_settings.json"));
        foreach (var key in new[] { "HasSeenProgramsTab", "HasSeenProgramsIntro", "HasSeenDeeperTab",
            "HasSeededDeeperDemos", "HasSeenDeeperWelcome", "HasSeenDeeperEditorIntro",
            "HasSeenDeeperHTInteractiveTutorial", "InstallDate" })
        {
            Assert.True(sample.ContainsKey(key), "fixture missing: " + key);
            var saved = (JObject)sample.DeepClone();
            saved.Remove(key);
            Assert.Contains("key dropped with a non-default value: " + key,
                CompareSettings(sample, saved, _ => { }));
        }
    }

    [Fact]
    public void ComparisonRejectsLostKeysAndTokenBackedTierReset()
    {
        var before = new JObject { ["UnknownWpfKey"] = 42, ["PatreonTier"] = 2 };
        var failures = CompareSettings(before, new JObject { ["PatreonTier"] = 0 }, _ => { }, false).ToArray();
        Assert.Contains("unknown key (dropped on load): UnknownWpfKey", failures);
        Assert.Contains("value changed: PatreonTier", failures);
    }

    [Fact]
    public void ComparisonRejectsUnrelatedGreetingAndBarkMutations()
    {
        var recent = DateTime.UtcNow.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        var before = new JObject
        {
            ["LastSeenUtc"] = JValue.CreateNull(),
            ["BarkVariantRotation"] = new JObject { ["existing_rule"] = new JArray("existing_line") },
            ["BarkLifetimeFired"] = new JArray("existing_once"),
            ["LastAnnouncedStreakMilestone"] = 0,
            ["CurrentStreak"] = 7,
            ["TotalSessions"] = 0,
        };

        var validGreeting = (JObject)before.DeepClone();
        validGreeting["LastSeenUtc"] = recent;
        validGreeting["BarkVariantRotation"]!["greeting_first"] = new JArray("greeting_first:0");
        validGreeting["BarkLifetimeFired"] = new JArray("existing_once", "ms_streak_7");
        validGreeting["LastAnnouncedStreakMilestone"] = 7;
        Assert.Empty(CompareSettings(before, validGreeting, _ => { }));

        var validIdle = (JObject)before.DeepClone();
        validIdle["BarkVariantRotation"]!["tut_start_idle"] = new JArray("tut_start_idle:0");
        validIdle["BarkLifetimeFired"] = new JArray("existing_once", "tut_start_idle");
        Assert.Empty(CompareSettings(before, validIdle, _ => { }));

        // A bark from any rule that only moves its bookkeeping forward is accepted, with or without a greeting stamp:
        // a launch can also bark on its quest roll or tier reading, and which rule lands inside the run is timing
        // (BarkStateAdvancedAtLaunch, CI run 49098592338). The narrower greeting-only reading this test first pinned
        // cannot hold beside that rule, so these three cases now pin the wider one.
        var noLastSeen = (JObject)before.DeepClone();
        noLastSeen["BarkVariantRotation"]!["greeting_first"] = new JArray("greeting_first:0");
        Assert.Empty(CompareSettings(before, noLastSeen, _ => { }));

        var noLastSeenLifetime = (JObject)before.DeepClone();
        noLastSeenLifetime["BarkLifetimeFired"] = new JArray("existing_once", "ms_streak_7");
        Assert.Empty(CompareSettings(before, noLastSeenLifetime, _ => { }));

        var unrelatedRule = (JObject)before.DeepClone();
        unrelatedRule["LastSeenUtc"] = recent;
        unrelatedRule["BarkVariantRotation"]!["unrelated_rule"] = new JArray("line:0");
        unrelatedRule["BarkLifetimeFired"] = new JArray("existing_once", "unrelated_once");
        Assert.Empty(CompareSettings(before, unrelatedRule, _ => { }));

        // Dropping an existing rotation or lifetime entry must fail.
        var droppedEntries = (JObject)before.DeepClone();
        droppedEntries["LastSeenUtc"] = recent;
        droppedEntries["BarkVariantRotation"] = new JObject { ["greeting_first"] = new JArray("greeting_first:0") };
        droppedEntries["BarkLifetimeFired"] = new JArray("ms_streak_7");
        var droppedFailures = CompareSettings(before, droppedEntries, _ => { }).ToArray();
        Assert.Contains("value changed: BarkVariantRotation", droppedFailures);
        Assert.Contains("value changed: BarkLifetimeFired", droppedFailures);

        // Stale or future LastSeenUtc must fail.
        var staleSeen = (JObject)before.DeepClone();
        staleSeen["LastSeenUtc"] = "2020-01-01T00:00:00Z";
        Assert.Contains("value changed: LastSeenUtc", CompareSettings(before, staleSeen, _ => { }));

        var futureSeen = (JObject)before.DeepClone();
        futureSeen["LastSeenUtc"] = DateTime.UtcNow.AddHours(1).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("value changed: LastSeenUtc", CompareSettings(before, futureSeen, _ => { }));
    }

    [Fact]
    public void EvidenceRejectsVideoVolumeResetAndChangedOpaqueFiles()
    {
        var before = new JObject { ["VideoVolume"] = 63 };
        var reset = new JObject { ["VideoVolume"] = 50 };
        Assert.Contains("value changed: VideoVolume", CompareSettings(before, reset, _ => { }));
        Assert.Empty(CompareSettings(before, before, _ => { }));
        var fixture = Path.Combine(MigrationTestProfile.Root, "comparison");
        var relative = Path.Combine("mods", "premove", "custom.bin");
        var file = Path.Combine(fixture, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, new byte[] { 0, 255, 13, 10, 42 });
        Assert.Contains(relative, Files(fixture));
        var hashes = new Dictionary<string, string> { [relative] = Sha256(file) };
        var inputs = new Dictionary<string, string> { [relative] = file };
        var none = new Dictionary<string, string>();
        Assert.Empty(CompareFiles(fixture, hashes, inputs, none, false, _ => { }));
        File.WriteAllBytes(file, new byte[] { 0, 255, 13, 10, 43 });
        Assert.Equal(new[] { "file changed: " + relative }, CompareFiles(fixture, hashes, inputs, none, false, _ => { }));
        File.Delete(file);
        Assert.Equal(new[] { "file removed: " + relative }, CompareFiles(fixture, hashes, inputs, none, false, _ => { }));
    }

    private static string Fixture(string name, [CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "CCP.Core.Tests", "Fixtures", name);

    /// <summary>Secrets, browser profiles, caches and logs stay behind (decision 2026-10-14);
    /// logs are also appended by any run, so they are not user data to compare.</summary>
    internal static bool Copied(string relative)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar);
        var top = parts[0];
        if (parts.Length > 1 && (top.StartsWith("browser_data", StringComparison.OrdinalIgnoreCase)
            || top.Equals("cache", StringComparison.OrdinalIgnoreCase)
            || top.Equals("logs", StringComparison.OrdinalIgnoreCase)))
            return false;
        return !relative.EndsWith(".dat", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>settings.json is compared key by key; its daily backups rotate by design.</summary>
    private static bool IsSettingsFile(string relative) =>
        relative == "settings.json" || (relative.StartsWith("settings.bak-") && relative.EndsWith(".json"));

    private static IEnumerable<string> Files(string root) =>
        Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false,
        }).Select(f => Path.GetRelativePath(root, f)).Where(Copied).OrderBy(f => f, StringComparer.Ordinal);

    private static string Sha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static JObject ReadJson(string path) => (JObject)ReadToken(path);

    private static JToken ReadToken(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new JsonTextReader(new StreamReader(stream)) { DateParseHandling = DateParseHandling.None };
        return JToken.Load(reader);
    }

    private static async Task RunMigrationAsync(string source, string? roaming, bool inPlace = false)
    {
        var profile = MigrationTestProfile.UserData;
        Assert.Equal(profile, CorePaths.UserData);
        Assert.True(File.Exists(Path.Combine(source, "settings.json")), "profile has no settings.json");

        // relative path in the copy -> source file. The sources are only ever opened for reading.
        var inputs = Files(source).ToDictionary(r => r, r => Path.Combine(source, r), StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(roaming))
        {
            Assert.False(inputs.ContainsKey("achievements.json"), "achievements.json in both inputs");
            inputs["achievements.json"] = Path.Combine(roaming, "achievements.json");   // ProfileApp.AchievementsPath
        }
        var original = ReadJson(Path.Combine(source, "settings.json"));
        var comparisons = new Dictionary<string, string>();
        if (inPlace)
            foreach (var (relative, from) in inputs.Where(kv => ExitFlushedJson.Contains(kv.Key)))
            {
                var snapshot = Path.Combine(MigrationTestProfile.Root, "before-" + relative);
                File.Copy(from, snapshot);
                comparisons[relative] = snapshot;
            }
        var sourceHashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (relative, from) in inputs)
        {
            var to = inPlace && relative == "achievements.json" ? AchievementStore.DefaultPath : Path.Combine(profile, relative);
            if (inPlace && relative == "achievements.json")
                Assert.Equal(Path.Combine(CorePaths.RoamingData, "achievements.json"), to);
            if (from == to) { sourceHashes[relative] = Sha256(from); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write))
                input.CopyTo(output);
            sourceHashes[relative] = Sha256(from);
        }
        var settingsWrittenBefore = File.GetLastWriteTimeUtc(Path.Combine(profile, "settings.json"));

        await AvaloniaTestDispatcher.RunAsync(async () =>
        {
            var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                (inPlace ? AppBuilder.Configure<App>() : AppBuilder.Configure<ProfileApp>())
                    .UseSkia()
                    .WithInterFont()
                    .With(AppFonts.Options(systemEmoji: false))
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithLifetime(lifetime);
                if (inPlace)
                {
                    Assert.IsType<App>(Application.Current);
                    Assert.Contains("first_bloom", App.Achievements!.Progress.UnlockedAchievements);
                    Assert.Equal(777, App.Achievements.Progress.TotalFlashImages);
                }
                else Assert.IsType<ProfileApp>(Application.Current);
                Dispatcher.UIThread.RunJobs();
                await AccountSeed.InitializeAsync();
                lifetime.MainWindow?.Show();
                Dispatcher.UIThread.RunJobs();
            }
            finally
            {
                try { lifetime.Shutdown(); }
                finally { Dispatcher.UIThread.RunJobs(); }
            }
        });

        var failures = new List<string>();
        var expected = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void Expect(string transform) => expected[transform] = expected.GetValueOrDefault(transform) + 1;
        var savedPath = Path.Combine(profile, "settings.json");
        if (File.GetLastWriteTimeUtc(savedPath) == settingsWrittenBefore)
            failures.Add("settings.json was not saved on shutdown (the round trip did not run)");
        failures.AddRange(CompareSettings(original, ReadJson(savedPath), Expect, allowMissingTokens: !inPlace));

        failures.AddRange(CompareFiles(profile, sourceHashes, inputs, comparisons, inPlace, Expect));

        TestContext.Current.TestOutputHelper?.WriteLine($"migration: {original.Count} settings keys, {sourceHashes.Count} files checked, "
            + $"expected transforms [{string.Join(", ", expected.Select(kv => kv.Key + " " + kv.Value))}], {failures.Count} failure(s)");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    internal static IEnumerable<string> CompareFiles(string profile, IReadOnlyDictionary<string, string> sourceHashes,
        IReadOnlyDictionary<string, string> inputs, IReadOnlyDictionary<string, string> comparisons, bool inPlace, Action<string> expect)
    {
        foreach (var (relative, hash) in sourceHashes.Where(kv => !IsSettingsFile(kv.Key)))
        {
            var copy = inPlace && relative == "achievements.json" ? AchievementStore.DefaultPath : Path.Combine(profile, relative);
            if (!File.Exists(copy)) yield return "file removed: " + relative;
            else if (Sha256(copy) == hash) continue;
            else if (ExpectedChange(relative, comparisons.GetValueOrDefault(relative, inputs[relative]), copy) is { } transform) expect(transform);
            else yield return "file changed: " + relative;
        }
    }

    private static readonly string[] DailyRollKeys =
    {
        "DailyQuest", "DailyQuests", "DailyRerollsUsed", "DailyRerollResetDate", "DailyQuestGeneratedAt",
        "DailyQuestsCompletedToday", "DailyCompletionResetDate", "DailyRolledUnresolved",
    };

    private static readonly string[] WeeklyRollKeys =
    {
        "WeeklyQuest", "WeeklyRerollsUsed", "WeeklyRerollResetDate", "WeeklyQuestGeneratedAt", "WeeklyRolledUnresolved",
    };

    /// <summary>JSON files the app rewrites on exit (Dispose flush) with this OS's newlines.</summary>
    private static readonly HashSet<string> ExitFlushedJson = new(StringComparer.Ordinal)
    {
        "media_history.json", "feature_day_log.json", "quests.json", "achievements.json",
    };

    /// <summary>The named, expected changes to a non-settings file, or null (a failure). Each one is
    /// precise: nothing else in the file may differ.</summary>
    private static string? ExpectedChange(string relative, string sourcePath, string copyPath)
    {
        var parts = relative.Split(Path.DirectorySeparatorChar);
        // A profile moved to another root always re-extracts its built-in mods (ModService
        // ShouldExtract: the archive path changed); the stamp records the new path and time.
        if (parts.Length == 3 && parts[0] == "builtin_mods" && parts[2] == "pack.json")
        {
            var (was, now) = (ReadJson(sourcePath), ReadJson(copyPath));
            foreach (var key in new[] { "sourcePath", "extractedUtc" }) { was.Remove(key); now.Remove(key); }
            return JToken.DeepEquals(was, now) ? "pack-stamp-new-root" : null;
        }
        // The same re-extract re-applies CirceNeutralPackPatch: a builtin-locked file may become
        // byte for byte the override THIS release ships (a profile from an older release gets the
        // newer art, exactly as that WPF release would).
        if (parts.Length > 2 && parts[0] == "builtin_mods" && parts[1] == "builtin-locked")
        {
            var shipped = Path.Combine(AppContext.BaseDirectory, "LockedMod", "overrides", Path.Combine(parts[2..]));
            return File.Exists(shipped) && Sha256(shipped) == Sha256(copyPath) ? "circe-override-of-this-release" : null;
        }
        if (!ExitFlushedJson.Contains(relative)) return null;
        // Same instant, this machine's offset: Newtonsoft reads an offset date as local time and
        // writes it back with the local offset, so a file written in another time zone (the CI
        // runner is UTC, the fixture +01:00) re-serializes as different text for the same instant.
        var (beforeToken, afterToken) = (AsUtc(ReadToken(sourcePath)), AsUtc(ReadToken(copyPath)));
        if (JToken.DeepEquals(beforeToken, afterToken)) return "exit-flush-same-content";
        // The login streak banked at launch (see LoginStreakBankedToday): only the streak fields move.
        if (relative == "achievements.json" && beforeToken is JObject wasAch && afterToken is JObject nowAch
            && ReadToken(copyPath)["LastLaunchDate"] is { } launch && launch.ToObject<DateTime>().Date == DateTime.Today)
        {
            foreach (var key in new[] { "LastLaunchDate", "ConsecutiveDays", "PendingStreakBreak", "PendingStreakBonus" })
            { wasAch.Remove(key); nowAch.Remove(key); }
            if (JToken.DeepEquals(wasAch, nowAch)) return "login-streak-banked-at-launch";
            // WPF GamificationBridge.cs:336-347: the same launch can also set the chat backfill latch.
            return IsUnchangedChatBackfill(wasAch, nowAch) ? "login-streak-banked-at-launch+companion-chat-backfill" : null;
        }
        if (relative == "achievements.json" && IsUnchangedChatBackfill(beforeToken, afterToken))
            return "companion-chat-backfill";
        if (relative != "quests.json" || beforeToken is not JObject before || afterToken is not JObject after) return null;
        // A day (week) passed since WPF last ran: the quests roll exactly as WPF rolls them.
        var progress = new QuestProgress
        {
            DailyQuestGeneratedAt = before["DailyQuestGeneratedAt"]?.ToObject<DateTime?>(),
            WeeklyQuestGeneratedAt = before["WeeklyQuestGeneratedAt"]?.ToObject<DateTime?>(),
        };
        var rolled = (progress.IsDailyExpired() ? DailyRollKeys : Array.Empty<string>())
            .Concat(progress.IsWeeklyExpired() ? WeeklyRollKeys : Array.Empty<string>()).ToArray();
        if (rolled.Length == 0) return null;
        foreach (var key in rolled) { before.Remove(key); after.Remove(key); }
        return JToken.DeepEquals(before, after) ? "quest-roll" : null;
    }

    // WPF GamificationBridge.cs:336-347 sets the one-time latch even when it finds no
    // new chat credit. Accept that transition only if every other achievement value is equal.
    private static bool IsUnchangedChatBackfill(JToken source, JToken saved)
    {
        if (source is not JObject before || saved is not JObject after) return false;
        var oldLatch = before["CompanionChatBackfilled"];
        if (oldLatch is not null && (oldLatch.Type != JTokenType.Boolean || (bool)oldLatch)) return false;
        if (after["CompanionChatBackfilled"]?.Type != JTokenType.Boolean || (bool)after["CompanionChatBackfilled"]! != true) return false;
        var normalized = (JObject)after.DeepClone();
        if (oldLatch is null) normalized.Remove("CompanionChatBackfilled");
        else normalized["CompanionChatBackfilled"] = false;
        return JToken.DeepEquals(before, normalized);
    }

    [Theory]
    [InlineData("{\"CompanionMessages\":0,\"CompanionChatBackfilled\":true,\"TotalXPEarned\":42}", true)]
    [InlineData("{\"CompanionMessages\":0,\"CompanionChatBackfilled\":true,\"TotalXPEarned\":0}", false)]
    [InlineData("{\"CompanionMessages\":1,\"CompanionChatBackfilled\":true,\"TotalXPEarned\":42}", false)]
    [InlineData("{\"CompanionMessages\":0,\"CompanionChatBackfilled\":false,\"TotalXPEarned\":42}", false)]
    [InlineData("{\"CompanionMessages\":0,\"CompanionChatBackfilled\":true}", false)]
    public void Only_an_unchanged_chat_backfill_is_an_expected_transform(string saved, bool expected)
    {
        var source = JObject.Parse("{\"CompanionMessages\":0,\"CompanionChatBackfilled\":false,\"TotalXPEarned\":42}");
        Assert.Equal(expected, IsUnchangedChatBackfill(source, JObject.Parse(saved)));
        Assert.False(IsUnchangedChatBackfill(JObject.Parse(saved), JObject.Parse(saved)));
    }

    [Fact]
    public void A_missing_backfill_latch_may_only_be_added_as_true()
    {
        var source = JObject.Parse("{\"CompanionMessages\":0,\"TotalXPEarned\":42}");
        Assert.True(IsUnchangedChatBackfill(source,
            JObject.Parse("{\"CompanionMessages\":0,\"TotalXPEarned\":42,\"CompanionChatBackfilled\":true}")));
        Assert.False(IsUnchangedChatBackfill(source,
            JObject.Parse("{\"CompanionMessages\":0,\"TotalXPEarned\":43,\"CompanionChatBackfilled\":true}")));
    }

    private static readonly System.Text.RegularExpressions.Regex OffsetDate =
        new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?([+-]\d{2}:\d{2}|Z)$");

    private static JToken AsUtc(JToken token)
    {
        var clone = token.DeepClone();
        var values = clone is JContainer container ? container.Descendants().OfType<JValue>().ToList() : new List<JValue>();
        foreach (var value in values)
            if (value.Type == JTokenType.String && OffsetDate.IsMatch((string)value!))
                value.Value = DateTimeOffset.Parse((string)value!, System.Globalization.CultureInfo.InvariantCulture)
                    .UtcDateTime.ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        return clone;
    }

    /// <summary>Every original key keeps its value, or is absent and held the default (properties
    /// marked DefaultValueHandling.Ignore). A key AppSettings does not know fails by name: there is
    /// no JsonExtensionData, so the load drops it. Messages carry key names, never values.</summary>
    internal static IEnumerable<string> CompareSettings(JObject original, JObject saved, Action<string> expect, bool allowMissingTokens = true)
    {
        var contract = (JsonObjectContract)JsonSerializer.CreateDefault().ContractResolver.ResolveContract(typeof(AppSettings));
        var defaults = new AppSettings();
        foreach (var (key, value) in original)
        {
            var property = contract.Properties.GetClosestMatchProperty(key);
            if (property is null || property.Ignored || !property.Readable)
            {
                yield return "unknown key (dropped on load): " + key;
                continue;
            }
            if (saved.TryGetValue(property.PropertyName!, out var now))
            {
                if (JToken.DeepEquals(value, now)) continue;
                // Expected: Patreon tokens are secrets and never copied (Windows DPAPI files are not
                // portable either), and WPF's own rule clears the cached tier without tokens. The
                // user signs in again on Linux. Precisely: the tier, and only to 0.
                if (allowMissingTokens && key == "PatreonTier" && now.Type == JTokenType.Integer && (int)now == 0)
                    expect("patreon-tier-cleared-without-tokens");
                // Expected: the haptics schema seeds a row for every layer and event it knows on load, so
                // a profile from an older release gains the newer rows on its first save. WPF 7.2.2 does the
                // same (HapticSettingsV2.EnsureRows; the Race row dates from 2026-10-31, after this fixture).
                else if (key == "Haptics" && OnlyNewHapticRows(value, now))
                    expect("haptics-new-schema-rows");
                // Expected: local AI added four properties to CompanionPromptSettings (LocalAiEnabled, LocalAiBuild,
                // LocalAiContext, LocalAiReserveMib). An older profile gains only those keys with their exact defaults
                // on first save; any changed existing key or non-default value still fails.
                else if (key == "CompanionPrompt" && OnlyNewCompanionPromptDefaults(value, now))
                    expect("companion-prompt-local-ai-defaults");
                // Expected: the first effective-tier reading is recorded at launch, exactly as WPF 7.2.2
                // does (MainWindow.Patreon.cs TierOnNoticePass records the first reading and saves).
                else if (key == "last_known_effective_tier" && value.Type == JTokenType.Null && now.Type == JTokenType.Integer)
                    expect("first-tier-reading-recorded");
                // Expected: a day passed since WPF last ran, so launch banks the login streak exactly as WPF
                // 7.2 does (AchievementProgressStreak.UpdateStreak at startup): today's date, the new count
                // mirrored into settings, and the highest streak lifted to it.
                else if (LoginStreakBankedToday(key, value, now, saved))
                    expect("login-streak-banked-at-launch");
                // Expected (restack b57, #4696): launch records today's UTC date in the season bucket and
                // lifts the season peak to the banked streak, as WPF SeasonRecapService.cs:146/:159 does.
                else if (SeasonActivityRecordedToday(key, value, now, saved))
                    expect("season-activity-recorded-at-launch");
                // Expected (restack b231, #4762): an upgrader's launch seeds the recommended deny groups and
                // runs the one-time intensity migration, as WPF App.xaml.cs:3125 does at every launch.
                else if (AwarenessPrivacySeededAtLaunch(key, value, now, original))
                    expect("awareness-privacy-seeded-at-launch");
                // Expected: an unlaunched profile gets the one-shot Flash decoupling and the legacy companion
                // start (OG Bambi Sprite), as WPF App.xaml.cs:2612-2624 and 2787 do at launch, and (owner 2026-12-10) the
                // one-time 3D default moves a generation never picked on the pill to "v2" (Avalonia only).
                else if (LaunchMigrationsRan(key, value, now, original))
                    expect("launch-migrations-ran");
                // Expected: the one-time rescue of an old install folder's media marks the profile done at
                // launch, whether or not it found anything to copy, as WPF App.xaml.cs:2725 starts and
                // :6286-6342 (MigrateAssetsToUserFolder) sets it, unless a custom assets folder exists.
                else if (AssetRescueMarkedAtLaunch(key, value, now, original))
                    expect("asset-rescue-marked-at-launch");
                // Expected: the companion may speak during the launch (the 2 s welcome, or a bark on the
                // launch's quest roll or tier reading), as WPF BarkService does; a bark books its line in the
                // rotation and a one-shot bark adds its latch. Whether one lands inside the run is timing, so
                // only the bark bookkeeping may move: latches are appended, never dropped, and no rule leaves
                // the rotation (CI run 49098592338, also seen once on #6785).
                else if (BarkStateAdvancedAtLaunch(key, value, now))
                    expect("companion-bark-at-launch");
                // Expected: AvatarTubeWindow.Greeting.cs fires ShowGreeting() on a 2s timer after Opened
                // (stamping LastSeenUtc and raising AppOpened / StreakMilestone), and ActivityIdleSource
                // ticks every 10s (raising IdleStateChanged on an idle CI runner).
                else if (LaunchGreetingFired(key, value, now, original, saved))
                    expect("launch-greeting-fired");
                else yield return "value changed: " + key;
                continue;
            }
            var fallback = property.ValueProvider!.GetValue(defaults);
            var defaultToken = fallback is null ? JValue.CreateNull() : JToken.FromObject(fallback);
            if (!JToken.DeepEquals(value, defaultToken)) yield return "key dropped with a non-default value: " + key;
        }
    }

    internal static bool BarkStateAdvancedAtLaunch(string key, JToken original, JToken now)
    {
        if (key == "BarkLifetimeFired")
            return original is JArray was && now is JArray isNow && isNow.Count > was.Count
                && isNow.All(t => t.Type == JTokenType.String)
                && was.Select((t, i) => JToken.DeepEquals(t, isNow[i])).All(same => same);
        if (key == "BarkVariantRotation")
            return original is JObject was && now is JObject isNow
                && was.Properties().All(p => isNow.ContainsKey(p.Name))
                && isNow.Properties().All(p => p.Value is JArray lines && lines.All(t => t.Type == JTokenType.String));
        return false;
    }

    [Theory]
    [InlineData("BarkLifetimeFired", "[]", "[\"r_first\"]", true)]
    [InlineData("BarkLifetimeFired", "[\"a\"]", "[\"a\",\"b\"]", true)]
    [InlineData("BarkLifetimeFired", "[\"a\",\"b\"]", "[\"b\"]", false)]
    [InlineData("BarkLifetimeFired", "[\"a\"]", "[\"b\",\"a\"]", false)]
    [InlineData("BarkLifetimeFired", "[\"a\"]", "[\"a\",3]", false)]
    [InlineData("BarkVariantRotation", "{}", "{\"t_AppOpened\":[\"l1\"]}", true)]
    [InlineData("BarkVariantRotation", "{\"r\":[\"l1\",\"l2\"]}", "{\"r\":[\"l3\"]}", true)]
    [InlineData("BarkVariantRotation", "{\"r\":[\"l1\"]}", "{\"q\":[\"l1\"]}", false)]
    [InlineData("BarkVariantRotation", "{}", "{\"r\":\"l1\"}", false)]
    [InlineData("VideoVolume", "63", "64", false)]
    public void Only_bark_bookkeeping_that_moves_forward_is_a_launch_transform(string key, string was, string now, bool expected) =>
        Assert.Equal(expected, BarkStateAdvancedAtLaunch(key, JToken.Parse(was), JToken.Parse(now)));

    private static bool LaunchMigrationsRan(string key, JToken original, JToken now, JObject before)
    {
        bool unmigrated = before["MigratedFlashClickableDecoupling"] is not { Type: JTokenType.Boolean } m || !(bool)m;
        bool wasClickable = before["FlashClickable"] is not { Type: JTokenType.Boolean } c || (bool)c;
        bool noProgress = before["CompanionProgressData"] is not JObject { Count: > 0 };
        string og = ((int)CompanionId.OGBambiSprite).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return key switch
        {
            "MigratedFlashClickableDecoupling" => unmigrated && now.Type == JTokenType.Boolean && (bool)now,
            "FlashGazePopEnabled" or "FlashGazeLingerEnabled" => unmigrated && !wasClickable && now.Type == JTokenType.Boolean && !(bool)now,
            "FlashGazeDisabledByDecoupling" => unmigrated && !wasClickable && now.Type == JTokenType.Boolean && (bool)now,
            "CompanionProgressData" => noProgress && now is JObject map && map.Count == 1 && map[og] != null,
            "ActiveCompanionId" => noProgress && now.Type == JTokenType.Integer && (int)now == (int)CompanionId.OGBambiSprite,
            // Owner 2026-12-10, "3D by default": a generation never picked on the pill moves to 3D once
            // (AvatarGenerationRule.ApplyThreeDDefault); a picked one, or a profile that already had the step, stays.
            "AvatarGeneration" => !IsTrue(before["AvatarGenerationChosen"]) && !IsTrue(before["AvatarGeneration3dDefaultApplied"])
                && now.Type == JTokenType.String && (string?)now == "v2",
            _ => false,
        };
    }

    private static bool IsTrue(JToken? t) => t is { Type: JTokenType.Boolean } && (bool)t;

    private static bool AssetRescueMarkedAtLaunch(string key, JToken original, JToken now, JObject before)
    {
        if (key != "HasMigratedAssetsToUserFolder") return false;
        bool wasUnset = original.Type == JTokenType.Null || (original.Type == JTokenType.Boolean && !(bool)original);
        var custom = (string?)before["CustomAssetsPath"];
        bool customFolder = !string.IsNullOrWhiteSpace(custom) && Directory.Exists(custom);
        return wasUnset && !customFolder && now.Type == JTokenType.Boolean && (bool)now;
    }

    private static readonly HashSet<string> GreetingBarkIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "greeting_first", "greeting_soon", "greeting_back", "greeting_while", "greeting_long",
        "mobile_greeting", "mobile_voicenote_intro",
    };

    private static readonly HashSet<string> StreakMilestoneBarkIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "ms_streak_7", "ms_streak_14", "ms_streak_30", "ms_streak_60", "ms_streak_100", "ms_streak_365",
    };

    private static bool LaunchGreetingFired(string key, JToken original, JToken now, JObject before, JObject saved)
    {
        bool greetingStamped = LastSeenUtcStampedThisRun(before, saved);
        int sessions = saved["TotalSessions"]?.Type == JTokenType.Integer ? (int)saved["TotalSessions"]! : 0;
        bool IdleRuleAllowed(string id) =>
            string.Equals(id, "idle", StringComparison.OrdinalIgnoreCase)
            || (string.Equals(id, "tut_start_idle", StringComparison.OrdinalIgnoreCase) && sessions <= 3);
        bool RuleAllowed(string id) =>
            (greetingStamped && (GreetingBarkIds.Contains(id) || StreakMilestoneBarkIds.Contains(id)))
            || IdleRuleAllowed(id);

        switch (key)
        {
            case "LastSeenUtc":
                if (!IsRecentRunUtc(now, out var stamped)) return false;
                return original.Type == JTokenType.Null
                    || (TryParseUtcTimestamp(original, out var prev) && stamped > prev);

            case "LastAnnouncedStreakMilestone":
                if (!greetingStamped || original.Type != JTokenType.Integer || now.Type != JTokenType.Integer) return false;
                int streak = saved["CurrentStreak"]?.Type == JTokenType.Integer ? (int)saved["CurrentStreak"]! : 0;
                return ConditioningControlPanel.Services.Companion.AbsenceGreeting.StreakMilestone(streak, (int)original).Latch is { } expected
                    && (int)now == expected;

            case "BarkVariantRotation":
                if (original is not JObject wasMap || now is not JObject nowMap || nowMap.Count < wasMap.Count) return false;
                foreach (var prop in wasMap.Properties())
                {
                    if (nowMap[prop.Name] is not JArray nowArr || prop.Value is not JArray wasArr) return false;
                    if (JToken.DeepEquals(wasArr, nowArr)) continue;
                    if (!RuleAllowed(prop.Name) || !IsNonEmptyStringExtension(wasArr, nowArr)) return false;
                }
                foreach (var prop in nowMap.Properties())
                {
                    if (wasMap.ContainsKey(prop.Name)) continue;
                    if (!RuleAllowed(prop.Name) || prop.Value is not JArray addedArr || addedArr.Count == 0
                        || !addedArr.All(e => e.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string?)e)))
                        return false;
                }
                return true;

            case "BarkLifetimeFired":
                if (original is not JArray wasFired || now is not JArray nowFired || nowFired.Count <= wasFired.Count) return false;
                if (!wasFired.All(o => nowFired.Any(n => JToken.DeepEquals(o, n)))) return false;
                foreach (var item in nowFired)
                {
                    if (wasFired.Any(o => JToken.DeepEquals(o, item))) continue;
                    if (item.Type != JTokenType.String || (string?)item is not { Length: > 0 } id) return false;
                    bool allowed = (greetingStamped && StreakMilestoneBarkIds.Contains(id))
                        || (string.Equals(id, "tut_start_idle", StringComparison.OrdinalIgnoreCase) && sessions <= 3);
                    if (!allowed) return false;
                }
                return true;

            default:
                return false;
        }
    }

    private static bool IsNonEmptyStringExtension(JArray wasArr, JArray nowArr)
    {
        if (nowArr.Count < wasArr.Count) return false;
        if (!wasArr.All(o => nowArr.Any(n => JToken.DeepEquals(o, n)))) return false;
        return nowArr.Where(n => !wasArr.Any(o => JToken.DeepEquals(o, n)))
            .All(n => n.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string?)n));
    }

    private static bool LastSeenUtcStampedThisRun(JObject before, JObject saved)
    {
        if (!IsRecentRunUtc(saved["LastSeenUtc"], out var nowUtc)) return false;
        var prev = before["LastSeenUtc"];
        if (prev == null || prev.Type == JTokenType.Null) return true;
        return TryParseUtcTimestamp(prev, out var prevUtc) && nowUtc > prevUtc;
    }

    private static bool IsRecentRunUtc(JToken? token, out DateTime utc)
    {
        if (!TryParseUtcTimestamp(token, out utc)) return false;
        var now = DateTime.UtcNow;
        return utc >= now.AddMinutes(-5) && utc <= now.AddMinutes(1);
    }

    private static bool TryParseUtcTimestamp(JToken? token, out DateTime utc)
    {
        utc = default;
        if (token is { Type: JTokenType.Date })
        {
            var dt = token.ToObject<DateTime>();
            if (dt.Kind == DateTimeKind.Unspecified) return false;
            utc = dt.ToUniversalTime();
            return true;
        }
        if (token is { Type: JTokenType.String } && (string?)token is { Length: > 0 } text && OffsetDate.IsMatch(text))
        {
            if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var dto))
            {
                utc = dto.UtcDateTime;
                return true;
            }
        }
        return false;
    }

    private static bool AwarenessPrivacySeededAtLaunch(string key, JToken original, JToken now, JObject before)
    {
        static bool WasFalse(JToken? t) => t == null || t.Type == JTokenType.Null || (t.Type == JTokenType.Boolean && !(bool)t);
        return key switch
        {
            "AwarenessDenySeeded" or "AwarenessIntensityMigrated" => WasFalse(original) && now.Type == JTokenType.Boolean && (bool)now,
            "AwarenessDenyList" => WasFalse(before["AwarenessDenySeeded"]) && now is JArray list
                && (original is not JArray was || was.All(o => list.Any(n => string.Equals((string?)n, (string?)o, StringComparison.OrdinalIgnoreCase))))
                && ConditioningControlPanel.Services.Awareness.AwarenessPrivacyRules.SeededDenyList.All(s =>
                    list.Any(n => string.Equals((string?)n, s, StringComparison.OrdinalIgnoreCase))),
            "AwarenessIntensity" => WasFalse(before["AwarenessIntensityMigrated"]),
            _ => false,
        };
    }

    private static bool SeasonActivityRecordedToday(string key, JToken original, JToken now, JObject saved)
    {
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var current = saved["CurrentStreak"]?.Type == JTokenType.Integer ? (int)saved["CurrentStreak"]! : -1;
        return key switch
        {
            "SeasonActiveDays" => original is JArray was && now is JArray days
                && days.Count == was.Count + 1 && was.All(d => days.Any(n => JToken.DeepEquals(d, n)))
                && days.Any(n => (string?)n == today),
            "SeasonStatsSeason" => string.IsNullOrEmpty((string?)original) && now.Type == JTokenType.String
                && System.Text.RegularExpressions.Regex.IsMatch((string)now!, @"^\d{4}-\d{2}$"),
            "SeasonPeakStreak" => original.Type == JTokenType.Integer && now.Type == JTokenType.Integer
                && (int)now == Math.Max((int)original, current),
            _ => false,
        };
    }

    private static bool LoginStreakBankedToday(string key, JToken original, JToken now, JObject saved)
    {
        static bool IsToday(JToken? t) => t is { Type: JTokenType.Date or JTokenType.String }
            && t.ToObject<DateTime>().Date == DateTime.Today;
        var current = saved["CurrentStreak"]?.Type == JTokenType.Integer ? (int)saved["CurrentStreak"]! : -1;
        return key switch
        {
            "LastStreakDate" => IsToday(now),
            "CurrentStreak" => IsToday(saved["LastStreakDate"]) && current >= 1,
            "HighestStreak" => IsToday(saved["LastStreakDate"]) && now.Type == JTokenType.Integer && original.Type == JTokenType.Integer
                && (int)now == Math.Max((int)original, current),
            _ => false,
        };
    }

    private static readonly string[] LocalAiPromptKeys =
        ["LocalAiEnabled", "LocalAiBuild", "LocalAiContext", "LocalAiReserveMib"];

    /// <summary>True when the saved CompanionPrompt block differs from the original only by the four
    /// local AI properties added after WPF 7.2, each holding its exact default value.</summary>
    internal static bool OnlyNewCompanionPromptDefaults(JToken original, JToken saved)
    {
        if (original is not JObject was || saved.DeepClone() is not JObject now) return false;
        var defaults = JObject.FromObject(new CompanionPromptSettings());
        foreach (var name in LocalAiPromptKeys)
            if (was[name] is null && now[name] is { } added && JToken.DeepEquals(added, defaults[name]))
                now.Remove(name);
        return JToken.DeepEquals(was, now);
    }

    [Fact]
    public void CompanionPromptMigrationAllowsOnlyDefaultLocalAiAdditions()
    {
        var before = new JObject { ["AiProvider"] = 0, ["AiModel"] = "qwen3.5:latest" };
        var defaults = JObject.FromObject(new CompanionPromptSettings());
        var added = (JObject)before.DeepClone();
        foreach (var k in LocalAiPromptKeys) added[k] = defaults[k]!.DeepClone();
        Assert.True(OnlyNewCompanionPromptDefaults(before, added));

        var nonDefault = (JObject)added.DeepClone();
        nonDefault["LocalAiContext"] = 32768;
        Assert.False(OnlyNewCompanionPromptDefaults(before, nonDefault));

        var mutatedExisting = (JObject)added.DeepClone();
        mutatedExisting["AiProvider"] = 1;
        Assert.False(OnlyNewCompanionPromptDefaults(before, mutatedExisting));
    }

    /// <summary>True when the saved haptics block differs from the original only by v2 layer or event
    /// rows the schema seeds for a key the original did not have, each holding exactly the seeded row.
    /// Anything else (a changed value, a dropped row, a row with other numbers) is a failure.</summary>
    private static bool OnlyNewHapticRows(JToken original, JToken saved)
    {
        if (original is not JObject was || saved.DeepClone() is not JObject now) return false;
        if (was["v2"] is not JObject wasV2 || now["v2"] is not JObject nowV2) return false;
        var fresh = new HapticSettingsV2();
        StripSeededRows(wasV2["layers"], nowV2["layers"],
            key => Enum.TryParse<HapticLayer>(key, out var layer) ? JToken.FromObject(fresh.Rule(layer)) : null);
        StripSeededRows(wasV2["events"], nowV2["events"],
            key => Enum.TryParse<HapticEventKind>(key, out var kind) ? JToken.FromObject(fresh.Rule(kind)) : null);
        return JToken.DeepEquals(was, now);

        static void StripSeededRows(JToken? wasRows, JToken? nowRows, Func<string, JToken?> seeded)
        {
            if (wasRows is not JObject before || nowRows is not JObject after) return;
            foreach (var row in after.Properties().ToList())
                if (before[row.Name] is null && seeded(row.Name) is { } seed && JToken.DeepEquals(seed, row.Value)) row.Remove();
        }
    }
}
