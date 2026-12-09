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
        File.WriteAllBytes(Path.Combine(shared, "Relax.mp3"), new byte[] { 1 });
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
                s.SubliminalPool = new Dictionary<string, bool> { ["Relax"] = true, ["Off"] = false };
            });
            var init = ArcademyInitOf(frames);
            Assert.Equal(new[] { "Relax" }, init["words"]!.Select(t => (string?)t));
            var row = Assert.Single((JArray)init["triggers"]!);
            Assert.Equal("Relax", (string?)row["text"]);
            if (borrows) Assert.Equal("/ccp.subaudio/Relax.mp3", (string?)row["audio"]);
            else Assert.Equal(JTokenType.Null, row["audio"]!.Type);   // AGENTS.md rule 5: CCP Default and Locked never borrow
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
