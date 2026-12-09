using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Models;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Lane q1, item 7: the whole WPF 7.4.5 ArcademyHostService walked against this head.</summary>
public sealed partial class GameWindowTests
{
    private static string WpfArcademyHost() => File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot,
        "ConditioningControlPanel", "Services", "Arcademy", "ArcademyHostService.cs"));

    /// <summary>The member names of the first anonymous object a WPF builder returns, in source order.</summary>
    private static string[] WpfFields(string source, string signature)
    {
        int at = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(at >= 0, signature);
        var lines = source[at..].Split('\n');
        int open = Array.FindIndex(lines, l => l.TrimEnd().EndsWith("return new", StringComparison.Ordinal));
        Assert.True(open > 0, signature);
        int indent = lines[open].Length - lines[open].TrimStart().Length;
        var fieldIndent = new string(' ', indent + 4);
        var names = new List<string>();
        for (int i = open + 2; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.StartsWith(new string(' ', indent) + "};", StringComparison.Ordinal)) break;
            var m = Regex.Match(line, "^" + fieldIndent + "([A-Za-z]+)( =|,$)");   // named, or shorthand (code,)
            if (m.Success) names.Add(m.Groups[1].Value);
        }
        return names.ToArray();
    }

    [Fact]
    public void Arcademy_Init_CarriesEveryWpfFieldAndNoOther()
    {
        var wpf = WpfArcademyHost();
        var init = ArcademyInitOf(ArcademyReadyFrames());
        // WPF BuildInit (:708-807), field for field.
        var wpfInit = WpfFields(wpf, "private static object BuildInit()");
        Assert.Contains("triggers", wpfInit);
        Assert.Equal(wpfInit.OrderBy(n => n, StringComparer.Ordinal), init.Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        // Its nested blocks: the subject file (:1096), the student ID (BuildProfile), the economy (:818) and the platform.
        Assert.Equal(WpfFields(wpf, "private static object BuildSubject("), ((JObject)init["subject"]!).Properties().Select(p => p.Name));
        Assert.Equal(WpfFields(wpf, "private static object BuildProfile(").OrderBy(n => n, StringComparer.Ordinal),
            ((JObject)init["profile"]!).Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "catalog", "payday", "leverUnlocks", "settingUnlocks" }, ((JObject)init["economy"]!).Properties().Select(p => p.Name));
        Assert.Equal(new[] { "isTouch", "hasHaptics", "host" }, ((JObject)init["platform"]!).Properties().Select(p => p.Name));
        Assert.Equal(WpfFields(wpf, "private static object BuildAudioLevels("), ((JObject)init["audioLevels"]!).Properties().Select(p => p.Name));
    }

    [Fact]
    public void Arcademy_Init_ResolvesItsValuesTheWpfWay()
    {
        var old = GameWindow.ArcademyNextLaunchDev;
        try
        {
            var init = ArcademyInitOf(ArcademyReadyFrames(() =>
            {
                var s = CoreSettings.Current;
                s.ArcademyKeybindsJson = "";
                s.ArcademyPresenceShare = "username";
                var levels = AppSettings.DefaultArcademyAudioLevels();
                levels["fx"] = 9; levels.Remove("music");
                s.ArcademyAudioLevels = levels;
                GameWindow.ArcademyNextLaunchDev = true;   // the --arcademy dev door
            }));
            Assert.False((bool)init["platform"]!["hasHaptics"]!);                     // no toy connected (WPF SafeHasHaptics)
            Assert.False((bool)init["audioOnlySession"]!);                            // WPF :752: always false
            Assert.Equal(JTokenType.Null, init["keybinds"]!.Type);                    // WPF ParseJsonObject on ""
            Assert.Equal("username", (string?)init["presenceShare"]);
            Assert.True((bool)init["devDoor"]!);
            Assert.Equal(AppSettings.ArcademyAudioCeiling("fx"), (double)init["audioLevels"]!["fx"]!);   // clamped to its ceiling
            Assert.Equal(1.0, (double)init["audioLevels"]!["music"]!);                                  // missing: WPF's default
            Assert.False(GameWindow.ArcademyNextLaunchDev);                                             // spent by that window

            var plain = ArcademyInitOf(ArcademyReadyFrames());
            Assert.False((bool)plain["devDoor"]!);
        }
        finally { GameWindow.ArcademyNextLaunchDev = old; }
    }

    [Fact]
    public void Arcademy_CommandLine_OpensThroughTheFrontDoorOnlyWhenAsked()
    {
        Assert.False(GameWindow.LaunchArcademyFromArgs(new[] { "--panel" }));
        Assert.False(GameWindow.LaunchArcademyFromArgs(null));
    }

    [Fact]
    public void Arcademy_SetSetting_RefusesLikeWpf()
    {
        ArcademyReadyFrames(() => { CoreSettings.Current.ArcademySettingsJson = "{\"dt_hard_mode\":true}"; CoreSettings.Current.ArcademyKeybindsJson = "{\"jump\":\"Space\"}"; },
            (w, frames) =>
            {
                JToken? Echo(string key) => frames.Last(f => (string?)f["type"] == "setting" && (string?)f["key"] == key)["value"];
                // WPF SetGameSetting (:3578-3587): a non-scalar or an over-long string answers null, even over a stored value.
                w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"dt_hard_mode\",\"value\":{\"x\":1}}");
                Assert.Equal(JTokenType.Null, Echo("dt_hard_mode")!.Type);
                w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"dt_hard_mode\",\"value\":\"" + new string('x', 300) + "\"}");
                Assert.Equal(JTokenType.Null, Echo("dt_hard_mode")!.Type);
                Assert.Contains("\"dt_hard_mode\":true", CoreSettings.Current.ArcademySettingsJson);
                // Keybinds as a string are refused; the echo is what is stored (WPF :3492-3500).
                w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"keybinds\",\"value\":\"{}\"}");
                Assert.Equal("Space", (string?)Echo("keybinds")!["jump"]);
                // A blank or over-long key answers nothing at all (WPF :3422).
                int before = frames.Count;
                w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"   \",\"value\":1}");
                w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"" + new string('k', 65) + "\",\"value\":1}");
                Assert.Equal(before, frames.Count);
            });
    }

    [Fact]
    public void Arcademy_LiveSettings_ProjectAndPushTheLibraryLikeWpf()
    {
        ArcademyReadyFrames(null, (w, frames) =>
        {
            var s = CoreSettings.Current;
            frames.Clear();
            var levels = AppSettings.DefaultArcademyAudioLevels(); levels["fx"] = .2;
            s.ArcademyAudioLevels = levels;
            s.GentleVisuals = !s.GentleVisuals;   // WPF ProjectedSetting (:5891) watches MotionLevel only
            s.RemoteSubLibrary = new List<RemoteSubLibraryEntry> { new() { Name = "cats" } };
            Dispatcher.UIThread.RunJobs();
            var audio = frames.Single(f => (string?)f["type"] == "setting" && (string?)f["key"] == "audioLevels");
            Assert.Equal(new[] { "fx", "voice", "tutorial", "drops", "music" }, ((JObject)audio["value"]!).Properties().Select(p => p.Name));
            Assert.DoesNotContain(frames, f => (string?)f["key"] == "motionLevel");
            Assert.Contains(frames, f => (string?)f["type"] == "library");   // WPF :5841-5846
        });
    }

    [Fact]
    public void Arcademy_Panic_BootingPageSuspendsAndASecondPressWindsItDown() => Run((_, launcher) =>
    {
        var w = new GameWindow(GameWindow.ArcademySpec);
        var frames = new List<JObject>(); w.Posted += json => frames.Add(JObject.Parse(json));
        try
        {
            launcher.Hide(); w.Show(); Dispatcher.UIThread.RunJobs();
            var now = DateTime.Now;
            // Rung 1 on a booting page: the suspend waits for ready, the window stays (WPF HandlePanicPress :440-462).
            Assert.True(GameWindow.HandleArcademyPanic(now));
            Assert.Same(w, GameWindow.OpenForTests("arcademy"));
            Assert.Contains(frames, f => (string?)f["type"] == "suspend" && (bool?)f["on"] == true);
            // Rung 2 inside two seconds, still booting: CloseActive disposes at once.
            Assert.True(GameWindow.HandleArcademyPanic(now.AddSeconds(1)));
            Assert.Null(GameWindow.OpenForTests("arcademy"));
        }
        finally { w.Close(); }
    });

    [Fact]
    public void Arcademy_GracefulClose_AsksThePageToWindDownFirst()
    {
        ArcademyReadyFrames(null, (w, frames) =>
        {
            GameWindow.CloseArcademy();   // the Lab lapse and the mod switch (WPF CloseActive :365)
            Assert.Contains(frames, f => (string?)f["type"] == "end-run" && (string?)f["reason"] == "host");
            Assert.Same(w, GameWindow.OpenForTests("arcademy"));
            w.HandleMessage("{\"type\":\"exit-done\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Null(GameWindow.OpenForTests("arcademy"));
        });
    }

    [Fact]
    public void Arcademy_ClassEnded_GradesWithWpfsTable()
    {
        ArcademyReadyFrames(null, (w, frames) =>
        {
            string GradeFor(string grade, string game)
            {
                w.HandleMessage(new JObject { ["type"] = "class-ended", ["gameKey"] = game, ["grade"] = grade, ["gradeTier"] = 1 }.ToString());
                Dispatcher.UIThread.RunJobs();
                return (string)frames.Last(f => (string?)f["type"] == "payout-result")["grade"]!;
            }
            Assert.Equal("a", GradeFor("a", "g1"));        // WPF XpGradeMult is case-insensitive and keeps the page's grade
            Assert.Equal("PASS", GradeFor("PASS", "g2"));
            Assert.Equal("C", GradeFor("Z", "g3"));        // unknown reads as C
            Assert.Equal("S", GradeFor("s+", "g4"));       // S+ without the Honors lever is S
        });
    }

    [Fact]
    public void Arcademy_Emi_LockerEquipAndCloseDressTheDeskAndTheCloseMomentFires()
    {
        var oldRefresh = GameWindow.ArcademyRefreshDeskOutfit;
        var desk = EmiDeskService.Instance;
        var oldHook = desk.MomentFired;
        int refreshes = 0;
        var moments = new List<string>();
        try
        {
            GameWindow.ArcademyRefreshDeskOutfit = () => refreshes++;
            desk.MomentFired = (moment, _) => moments.Add(moment);
            ArcademyReadyFrames(null, (w, _) =>
            {
                w.HandleMessage("{\"type\":\"meta-command\",\"op\":\"set\",\"key\":\"lockerOutfit\",\"value\":\"labcoat\"}");
                Assert.Equal(1, refreshes);   // WPF :592-602
                w.HandleMessage("{\"type\":\"meta-command\",\"op\":\"set\",\"key\":\"other\",\"value\":1}");
                Assert.Equal(1, refreshes);
            });
            Assert.Equal(2, refreshes);                                      // WPF DisposeAll :6042, the backstop
            Assert.Equal(1, moments.Count(m => m == "arcademyClosed"));      // WPF DisposeAll :6036
            // Nothing bought: the Locker pick is the standard art (WPF EquippedEmiOutfit :998-1004).
            Assert.Null(GameWindow.ArcademyEquippedEmiOutfit());
        }
        finally { GameWindow.ArcademyRefreshDeskOutfit = oldRefresh; desk.MomentFired = oldHook; }
    }
}
