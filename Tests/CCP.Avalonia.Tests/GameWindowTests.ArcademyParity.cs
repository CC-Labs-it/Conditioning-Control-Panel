using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane q1: the Arcademy host against WPF 7.4.5 ArcademyHostService (init fields, open and close).</summary>
public sealed partial class GameWindowTests
{
    /// <summary>A ready Arcademy window's frames; the window is closed afterwards.</summary>
    private static List<JObject> ArcademyReadyFrames(Action? before = null, Action<GameWindow, List<JObject>>? after = null)
    {
        List<JObject> frames = new();
        Run((_, launcher) =>
        {
            before?.Invoke();
            var w = new GameWindow(GameWindow.Games["arcademy"]);
            w.Posted += json => frames.Add(JObject.Parse(json));
            try
            {
                launcher.Hide(); w.Show(); Dispatcher.UIThread.RunJobs();
                w.HandleMessage("{\"type\":\"ready\"}");
                after?.Invoke(w, frames);
            }
            finally { w.Close(); Dispatcher.UIThread.RunJobs(); }
        });
        return frames;
    }

    private static JObject ArcademyInitOf(List<JObject> frames) => frames.Single(f => (string?)f["type"] == "init");

    [Fact]
    public void Arcademy_Triggers_ModClipWinsAndAMuteMakesTextRows()
    {
        var mod = Directory.CreateTempSubdirectory("arc-mod-").FullName;
        var shared = Directory.CreateTempSubdirectory("arc-sub-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(shared, "GOOD GIRL.mp3"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(mod, "good girl.mp3"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(shared, "Drop For Me.ogg"), new byte[] { 1 });
            var rows = GameWindow.ArcademyTriggers(new[] { "good girl", "drop for me", "nothing here" }, true, mod, shared)
                .Select(JObject.FromObject).ToArray();
            Assert.Equal("/ccp.modaudio/good%20girl.mp3", (string?)rows[0]["audio"]);   // WPF :1425 the mod folder first
            Assert.Equal("/ccp.subaudio/Drop%20For%20Me.ogg", (string?)rows[1]["audio"], ignoreCase: true); // the case-insensitive scan (:1436)
            Assert.Equal(JTokenType.Null, rows[2]["audio"]!.Type);                          // no clip: a silent text row
            Assert.Equal(new[] { "good girl", "drop for me", "nothing here" }, rows.Select(r => (string?)r["text"]));
            // SubAudioAudible off: every row text-only (WPF :1380, :1389).
            Assert.All(GameWindow.ArcademyTriggers(new[] { "good girl" }, false, mod, shared).Select(JObject.FromObject),
                r => Assert.Equal(JTokenType.Null, r["audio"]!.Type));
            Assert.Empty(GameWindow.ArcademyTriggers(Array.Empty<string>(), true, mod, shared));
            // CCP Default and Locked: a player's own clip plays, a bundled one never does.
            var own = GameWindow.ArcademyTriggers(new[] { "good girl", "drop for me" }, true, null, shared, borrowsBundled: false)
                .Select(JObject.FromObject).ToArray();
            Assert.Equal(JTokenType.Null, own[0]["audio"]!.Type);
            Assert.NotEqual(JTokenType.Null, own[1]["audio"]!.Type);
        }
        finally { Directory.Delete(mod, true); Directory.Delete(shared, true); }
    }

    [Theory]
    [InlineData(BuiltInMods.CCPDefaultId, false)]
    [InlineData(BuiltInMods.LockedId, false)]
    [InlineData(BuiltInMods.BambiSleepId, true)]
    public void Arcademy_InitTriggers_FollowTheModAudioPolicy(string modId, bool borrows)
    {
        var shared = Directory.CreateTempSubdirectory("arc-sub-").FullName;
        File.WriteAllBytes(Path.Combine(shared, "Relax.mp3"), new byte[] { 1 });      // the player's own clip
        File.WriteAllBytes(Path.Combine(shared, "GOOD GIRL.mp3"), new byte[] { 1 });  // a bundled one
        var oldServer = GameWindow.Server;
        var oldMod = CoreMods.ActiveModIdProvider;
        var oldPackage = CoreMods.ActiveModPackageProvider;
        WebAssetServer? server = null;
        try
        {
            var frames = ArcademyReadyFrames(() =>
            {
                server = new WebAssetServer(Directory.CreateTempSubdirectory("arc-web-").FullName) { SubAudioRoot = () => shared };
                GameWindow.Server = () => server;
                CoreMods.ActiveModIdProvider = () => modId;
                CoreMods.ActiveModPackageProvider = () => null;
                var s = CoreSettings.Current;
                s.SubAudioEnabled = true; s.SubAudioMuted = false;
                s.SubliminalPool = new Dictionary<string, bool> { ["Relax"] = true, ["GOOD GIRL"] = true, ["Off"] = false };
            });
            var init = ArcademyInitOf(frames);
            Assert.Equal(new[] { "GOOD GIRL", "Relax" }, init["words"]!.Select(t => (string?)t).OrderBy(t => t, StringComparer.Ordinal));
            var rows = ((JArray)init["triggers"]!).ToDictionary(r => (string)r["text"]!, r => r["audio"]!);
            Assert.Equal(2, rows.Count);
            Assert.Equal("/ccp.subaudio/Relax.mp3", (string?)rows["Relax"]);   // their own clip plays under every mod (ccp-bugs #1902)
            if (borrows) Assert.Equal("/ccp.subaudio/GOOD%20GIRL.mp3", (string?)rows["GOOD GIRL"]);
            else Assert.Equal(JTokenType.Null, rows["GOOD GIRL"].Type);   // AGENTS.md rule 5: CCP Default and Locked never borrow
        }
        finally
        {
            GameWindow.Server = oldServer; CoreMods.ActiveModIdProvider = oldMod; CoreMods.ActiveModPackageProvider = oldPackage;
            server?.Dispose(); Directory.Delete(shared, true);
        }
    }

    [Fact]
    public void Arcademy_HouseTriggers_ListTheShippedClipsInWordOrder()
    {
        var web = Directory.CreateTempSubdirectory("arc-page-").FullName;
        var old = GameWindow.ArcademyWebRoot;
        try
        {
            Directory.CreateDirectory(Path.Combine(web, "assets", "sublim"));
            foreach (var stem in new[] { "let_go", "focus", "stray" })
                File.WriteAllBytes(Path.Combine(web, "assets", "sublim", stem + ".mp3"), new byte[] { 1 });
            GameWindow.ArcademyWebRoot = () => web;
            var rows = GameWindow.ArcademyHouseTriggers(true).Select(JObject.FromObject).ToArray();
            Assert.Equal(new[] { "FOCUS", "LET GO" }, rows.Select(r => (string?)r["text"]));   // HouseWords order, no stray
            Assert.Equal("./assets/sublim/let_go.mp3", (string?)rows[1]["audio"]);
            Assert.All(GameWindow.ArcademyHouseTriggers(false).Select(JObject.FromObject), r => Assert.Equal(JTokenType.Null, r["audio"]!.Type));
        }
        finally { GameWindow.ArcademyWebRoot = old; Directory.Delete(web, true); }
    }

    [Fact]
    public void Arcademy_HouseTriggers_ShipWithTheHead()
    {
        // The real page folder: every house word has its clip beside the page (Assets/web/arcademy/assets/sublim).
        var rows = GameWindow.ArcademyHouseTriggers(true).Select(JObject.FromObject).ToArray();
        Assert.Equal(GameWindow.ArcademyHouseWords, rows.Select(r => (string?)r["text"]));
    }

    [Fact]
    public void Arcademy_SubjectFile_CarriesWpfFieldsAndStableCredentials()
    {
        var oldProgress = GameWindow.ArcademySubjectProgress;
        try
        {
            var progress = new AchievementProgress
            {
                TotalXPEarned = 1234.5, TotalVideoMinutes = 12, TotalSpiralMinutes = 3, TotalSessionsStarted = 7,
                TotalFlashImages = 40, TotalBubblesPopped = 99, TotalLockCardsCompleted = 2, KeywordTriggersFired = 5,
            };
            progress.UnlockedAchievements.Add("a"); progress.UnlockedAchievements.Add("b");
            var frames = ArcademyReadyFrames(() =>
            {
                GameWindow.ArcademySubjectProgress = () => progress;
                var s = CoreSettings.Current;
                s.UnifiedId = "user-123"; s.InstallDate = "2026-01-02"; s.PlayerLevel = 9;
            });
            var subject = (JObject)ArcademyInitOf(frames)["subject"]!;
            // WPF ArcademyHostService.cs:1101-1133, field for field.
            Assert.Equal(new[] { "code", "password", "date", "level", "xp", "minutes", "videoMinutes", "spiralMinutes", "achievements",
                "appStreak", "appStreakBest", "sessionsStarted", "flashes", "bubbles", "lockCards", "keywordTriggers" },
                subject.Properties().Select(p => p.Name));
            Assert.Equal("2026-01-02", (string?)subject["date"]);
            Assert.Equal(9, (int)subject["level"]!);
            Assert.Equal(1234.5, (double)subject["xp"]!);
            Assert.Equal(2, (int)subject["achievements"]!);
            Assert.Equal(99, (int)subject["bubbles"]!);
            Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$", (string?)subject["code"]);
            Assert.Matches("^[a-z]+-[a-z]+-[0-9]{2}$", (string?)subject["password"]);
            // One install, one code: the same identity always derives the same pair (WPF :1161).
            var again = GameWindow.ArcademySubjectCredentials(new AppSettings { UnifiedId = "user-123" });
            Assert.Equal(((string?)subject["code"], (string?)subject["password"]), again);
        }
        finally { GameWindow.ArcademySubjectProgress = oldProgress; }
    }

    [Fact]
    public void Arcademy_SubjectCredentials_MatchTheWpfDerivation()
    {
        // HMACSHA256("ccp-annex-subject-2026", identity): first six bytes as hex, then two nibble-indexed words and a
        // two-digit number. Computed independently here so a drift in either head's copy shows.
        var identity = "offline:2026-03-04:Kit";
        using var mac = new System.Security.Cryptography.HMACSHA256(System.Text.Encoding.UTF8.GetBytes("ccp-annex-subject-2026"));
        var h = mac.ComputeHash(System.Text.Encoding.UTF8.GetBytes(identity));
        var hex = Convert.ToHexString(h, 0, 6);
        string[] words = { "paper", "drawer", "folder", "carbon", "staple", "filing", "copier", "binder",
            "archive", "cabinet", "printer", "lamp", "stamp", "memo", "index", "teal" };
        var (code, password) = GameWindow.ArcademySubjectCredentials(new AppSettings { InstallDate = "2026-03-04", OfflineUsername = "Kit" });
        Assert.Equal(hex[..4] + "-" + hex[4..8] + "-" + hex[8..12], code);
        Assert.Equal(words[h[6] & 0x0F] + "-" + words[h[7] & 0x0F] + "-" + (h[8] % 100).ToString("00"), password);
    }

    [Fact]
    public void Arcademy_Init_CarriesPerformanceModeAndTheOverrideCalendar()
    {
        var path = Path.Combine(CorePaths.UserData, "arcademy_calendar.json");
        try
        {
            // No cached calendar: null, the seeded timetable (WPF :1718).
            var plain = ArcademyInitOf(ArcademyReadyFrames(() =>
            {
                if (File.Exists(path)) File.Delete(path);
                CoreSettings.Current.PerformanceMode = false; CoreSettings.Current.AutoPerformanceMode = false;
            }));
            Assert.Equal(JTokenType.Null, plain["overrideCalendar"]!.Type);
            Assert.Equal(ConditioningControlPanel.Avalonia.Controls.AmbientFxCanvas.Env.CurrentTier != PerformanceTier.Quality,
                (bool)plain["performanceMode"]!);

            // A cached calendar rides through; Performance mode lights the room down (WPF :758).
            var dressed = ArcademyInitOf(ArcademyReadyFrames(() =>
            {
                File.WriteAllText(path, "{\"weeks\":[{\"id\":\"exam\"}]}");
                CoreSettings.Current.PerformanceMode = true;
            }));
            Assert.Equal("exam", (string?)dressed["overrideCalendar"]!["weeks"]![0]!["id"]);
            Assert.True((bool)dressed["performanceMode"]!);

            // An unreadable file is the seeded timetable, never a failed init.
            File.WriteAllText(path, "{not json");
            Assert.Null(GameWindow.ArcademyOverrideCalendar());
        }
        finally { if (File.Exists(path)) File.Delete(path); CoreSettings.Current.PerformanceMode = false; }
    }

    [Fact]
    public void Arcademy_OpenAndClose_EnterAndLeaveThePresenceActivity()
    {
        var oldHead = FriendsHead.Service;
        var (svc, _) = FriendsDrawerTests.Service();
        try
        {
            ConditioningControlPanel.Services.Friends.PresenceActivity during = default;
            ArcademyReadyFrames(() => FriendsHead.Service = svc, (_, _) => during = svc.Activity);
            // WPF ArcademyHostService.cs:354 enters on launch, DisposeAll :6081 leaves on every close path.
            Assert.Equal(ConditioningControlPanel.Services.Friends.PresenceActivity.Arcademy, during);
            Assert.NotEqual(ConditioningControlPanel.Services.Friends.PresenceActivity.Arcademy, svc.Activity);
        }
        finally { FriendsHead.Service = oldHead; }
    }

    [Fact]
    public void Arcademy_OpenTucksThePanelIntoTheTrayAndCloseBringsItBack() => Run((shell, launcher) =>
    {
        var old = GameWindow.ArcademyPanel;
        GameWindow.ArcademyPanel = () => shell;
        var w = new GameWindow(GameWindow.Games["arcademy"]);
        try
        {
            launcher.Hide();
            shell.ClearTrayHide();
            shell.Show(); Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsVisible);
            w.Show(); Dispatcher.UIThread.RunJobs();
            Assert.False(shell.IsVisible);   // WPF ArcademyHostService.cs:341-351 MinimizeToTrayForChaos
            w.Close(); Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsVisible);    // WPF DisposeAll :6070-6075 ShowFromTray
        }
        finally { w.Close(); GameWindow.ArcademyPanel = old; }
    });

    [Fact]
    public void Arcademy_PageServer_AnswersModAudioClipsOnly()
    {
        var mod = Directory.CreateTempSubdirectory("arc-mod-").FullName;
        File.WriteAllBytes(Path.Combine(mod, "good girl.mp3"), new byte[] { 1 });
        File.WriteAllText(Path.Combine(mod, "notes.txt"), "x");
        using var server = new WebAssetServer(Directory.CreateTempSubdirectory("arc-web-").FullName) { ModAudioRoot = () => mod };
        try
        {
            Assert.Equal(Path.Combine(mod, "good girl.mp3"), server.ResolveFile("/ccp.modaudio/good%20girl.mp3"));
            Assert.Null(server.ResolveFile("/ccp.modaudio/notes.txt"));
            Assert.Null(server.ResolveFile("/ccp.modaudio/..%2Fx.mp3"));
        }
        finally { Directory.Delete(mod, true); }
    }
}
