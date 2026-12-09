using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Threading;
using ConditioningControlPanel.Services.GoonGame;
using System.Linq;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using System.Threading;
using System.Threading.Tasks;
using ConditioningControlPanel.Services;
using ConditioningControlPanel;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private static void RunGoonMedia(Action<MainShellWindow, LauncherWindow> body)
    {
        var materialize = GoonOnlineMedia.Materialize;
        var release = GoonOnlineMedia.ReleaseTempFile;
        try { Run(body); }
        finally
        {
            GoonOnlineMedia.Materialize = materialize;
            GoonOnlineMedia.ReleaseTempFile = release;
        }
    }

    [Fact]
    public void GoonMedia_InitUsesExplicitDisplayName() => RunGoonMedia((shell, launcher) =>
    {
        CoreSettings.Current.UserDisplayName = "Goon player";
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        var init = JObject.FromObject(w.InitMessage());
        Assert.Equal("Goon player", (string?)init["identity"]!["displayName"]);
        Assert.Equal("", (string?)init["media"]!["flavour"]);
        w.Close();
    });

    [Fact]
    public void GoonMedia_ExitDoneClosesImmediatelyAndDropsMediaDuringExit() => RunGoonMedia((shell, launcher) =>
    {
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        var starts = 0;
        w.GoonStartForTests = (_, _) => starts++;
        CoreSettings.Current.GoonMediaOnline = true;
        w.HandleMessage("{\"type\":\"exit\"}");
        Assert.Contains(w, GameWindow.OpenWindowsForTests());
        w.HandleMessage("{\"type\":\"media-flavour\",\"flavour\":\"pink\",\"subs\":[\"good\"]}");
        Assert.Equal(0, starts);
        w.HandleMessage("{\"type\":\"exit-done\"}");
        Assert.DoesNotContain(w, GameWindow.OpenWindowsForTests());
    });

    /// <summary>WPF GoonHostService.StartOnlineMediaFromSettings: a fresh window never fetches from the saved pick,
    /// a page reload inside the window does.</summary>
    [Fact]
    public void GoonMedia_ReloadRestartsOnlyThisWindowsPick() => RunGoonMedia((shell, launcher) =>
    {
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        var starts = new List<string>();
        w.GoonStartForTests = (kind, subs) => starts.Add(kind + ":" + string.Join(",", subs));
        (CoreSettings.Current.GoonMediaOnline, CoreSettings.Current.GoonMediaFlavour, CoreSettings.Current.GoonMediaSubs) = (true, "pink", "good");
        w.HandleMessage("{\"type\":\"ready\"}");
        Assert.Empty(starts);
        w.HandleMessage("{\"type\":\"media-flavour\",\"flavour\":\"pink\",\"subs\":[\"good\"]}");
        w.HandleMessage("{\"type\":\"ready\"}");
        Assert.Equal(new[] { "online:good", "online:good" }, starts);
        w.Close();
    });

    [Fact]
    public void GoonMedia_RunnerRestoresProcessWideMediaDelegates()
    {
        var originalMaterialize = GoonOnlineMedia.Materialize;
        var originalRelease = GoonOnlineMedia.ReleaseTempFile;
        Func<string, CancellationToken, Task<string?>> sentinelMaterialize = (_, _) => Task.FromResult<string?>(null);
        Action<string> sentinelRelease = _ => { };
        try
        {
            GoonOnlineMedia.Materialize = sentinelMaterialize;
            GoonOnlineMedia.ReleaseTempFile = sentinelRelease;
            RunGoonMedia((shell, launcher) =>
            {
                var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
                w.Load(GameWindow.Server()); w.Show();
                CoreSettings.Current.GoonMediaOnline = false;
                w.HandleMessage("{\"type\":\"peer-niches\",\"subs\":[\"good\"]}");
                Assert.NotSame(sentinelMaterialize, GoonOnlineMedia.Materialize);
                Assert.NotSame(sentinelRelease, GoonOnlineMedia.ReleaseTempFile);
                w.Close();
            });
            Assert.Same(sentinelMaterialize, GoonOnlineMedia.Materialize);
            Assert.Same(sentinelRelease, GoonOnlineMedia.ReleaseTempFile);
        }
        finally
        {
            GoonOnlineMedia.Materialize = originalMaterialize;
            GoonOnlineMedia.ReleaseTempFile = originalRelease;
        }
    }

    [Fact]
    public void GoonMedia_RemembersPickWithoutSessionConsentAndCleansNiches() => RunGoonMedia((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        s.GoonMediaFlavour = "pink";
        s.GoonMediaOnline = false;
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        var init = JObject.FromObject(w.GoonMediaBlock());
        Assert.Equal("", (string?)init["flavour"]);
        Assert.Equal("pink", (string?)init["last"]);
        w.HandleMessage("{\"type\":\"media-flavour\",\"flavour\":\"pink\",\"online\":false,\"subs\":[\"Good_one\",\"../bad\",7]}");
        Assert.Equal("Good_one", s.GoonMediaSubs);
        var frames = new List<string>(); w.Posted += frames.Add;
        w.HandleMessage("{\"type\":\"media-more\"}");
        Assert.Empty(frames);
        w.Close();
    });

    [Fact]
    public void GoonMedia_RefillRequiresSessionPickAndUsesCurrentSettings() => RunGoonMedia((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        s.GoonMediaOnline = true; s.GoonMediaFlavour = "pink"; s.GoonMediaSubs = "good";
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        var starts = 0; var refills = 0;
        w.GoonStartForTests = (_, _) => starts++;
        w.GoonMoreForTests = () => refills++;
        w.HandleMessage("{\"type\":\"media-more\"}");
        Assert.Equal(0, refills);
        w.HandleMessage("{\"type\":\"media-flavour\",\"flavour\":\"pink\",\"online\":true,\"subs\":[\"good\"]}");
        w.HandleMessage("{\"type\":\"media-more\"}");
        Assert.Equal(1, starts); Assert.Equal(1, refills);
        s.GoonMediaOnline = false;
        w.HandleMessage("{\"type\":\"media-more\"}");
        Assert.Equal(1, refills);
        w.Close();
    });

    [Fact]
    public void GoonMedia_PeerAndNoiseUseOnlySanitizedNamesAndKnownBoards() => RunGoonMedia((shell, launcher) =>
    {
        var s = CoreSettings.Current; s.GoonMediaOnline = true;
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        var starts = new Dictionary<string, string[]>();
        w.GoonStartForTests = (kind, subs) => starts[kind] = subs.ToArray();
        w.HandleMessage("{\"type\":\"media-flavour\",\"flavour\":\"pink\",\"online\":true,\"subs\":[]}");
        w.HandleMessage("{\"type\":\"peer-niches\",\"subs\":[\"Good_one\",\"../bad\",\"good_ONE\",8]}");
        w.HandleMessage("{\"type\":\"noise-want\",\"set\":\"cats\"}");
        w.HandleMessage("{\"type\":\"noise-want\",\"set\":\"../bad\"}");
        Assert.Equal(new[] { "Good_one" }, starts["peer"]);
        Assert.Equal(new[] { "cats" }, starts["cats"]);
        Assert.DoesNotContain("../bad", starts.Keys);
        w.Close();
    });

    [Fact]
    public void GoonMedia_MapsAssetsAndDropsOutdatedSnapshots() => RunGoonMedia((shell, launcher) =>
    {
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        var sent = new List<JObject>(); w.Posted += json => sent.Add(JObject.Parse(json));
        var path = Path.Combine(CorePaths.EffectiveAssets, ".temp", "goon test.jpg");
        var item = new GoonOnlineMedia.Item("picture", "https://ccp.assets/.temp/goon%20test.jpg", path);
        var snap = new GoonOnlineMedia.Snapshot("ready", new[] { "good" }, new[] { item }, Array.Empty<GoonOnlineMedia.Item>(), 1, 1);
        w.PostGoonSnapshot("online-media", snap); Dispatcher.UIThread.RunJobs();
        var url = (string?)sent.Single(o => (string?)o["type"] == "online-media")["images"]![0]!["url"];
        Assert.StartsWith("http://127.0.0.1:", url);
        Assert.EndsWith("/ccp.assets/.temp/goon%20test.jpg", url);
        sent.Clear(); w.PostGoonSnapshot("online-media", snap);
        w.HandleMessage("{\"type\":\"media-flavour\",\"online\":false}");
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(sent, o => (string?)o["state"] == "ready");
        w.Close();
    });

    [Fact]
    public void GoonMedia_DeclinesPeerAndKnownNoiseWhenOnlineIsOff() => RunGoonMedia((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        s.GoonMediaOnline = false;
        var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
        w.Load(GameWindow.Server()); w.Show();
        var frames = new List<string>(); w.Posted += frames.Add;
        w.HandleMessage("{\"type\":\"peer-niches\",\"subs\":[\"good\",\"../bad\"]}");
        w.HandleMessage("{\"type\":\"noise-want\",\"set\":\"cats\"}");
        w.HandleMessage("{\"type\":\"noise-want\",\"set\":\"../bad\"}");
        Assert.Contains(frames, f => f.Contains("\"peer-media\"") && f.Contains("\"declined\""));
        Assert.Single(frames.Where(f => f.Contains("\"noise-media\"") && f.Contains("\"declined\"")));
        w.Close();
    });

    [Fact]
    public void GoonMedia_OfflineModeBlocksFeedsDeclinesPeerAndNoiseAndSkipsAvatarRefresh() => RunGoonMedia((shell, launcher) =>
    {
        var s = CoreSettings.Current;
        var oldSettings = (s.OfflineMode, s.GoonMediaOnline, s.GoonMediaFlavour, s.GoonMediaSubs, s.GoonShareAvatar, s.MediaSource, s.RemoteMediaConsented);
        var oldOwnDiscord = GoonAvatarCache.OwnDiscordProvider;
        var oldDtrhFetch = ConditioningControlPanel.Services.Chaos.DtrhRemoteMedia.Fetch;
        var dtrhFetches = 0;
        const string tinyPng = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/a3sAAAAASUVORK5CYII=";
        using var server = new CCP.Tests.Shared.FakeServer();
        server.Handle = c =>
        {
            c.Response.ContentType = "image/png";
            return CCP.Tests.Shared.FakeServer.Send(c, Convert.FromBase64String(tinyPng));
        };
        try
        {
            ConditioningControlPanel.Services.Chaos.DtrhRemoteMedia.ResetForTests();
            ConditioningControlPanel.Services.Chaos.DtrhRemoteMedia.Fetch = (_, _) =>
            {
                Interlocked.Increment(ref dtrhFetches);
                return Task.FromResult((new List<ConditioningControlPanel.Services.Fyp.FypAssetManifest.Entry>(), (string?)"test-stub"));
            };
            GoonAvatarCache.Delete(GoonAvatarCache.OwnFile);
            var tagPath = Path.Combine(GoonAvatarCache.Dir, "own.tag");
            if (File.Exists(tagPath)) File.Delete(tagPath);
            (s.OfflineMode, s.GoonMediaOnline, s.GoonMediaFlavour, s.GoonMediaSubs, s.GoonShareAvatar, s.MediaSource, s.RemoteMediaConsented)
                = (true, true, "pink", "good", true, "online", true);
            GoonAvatarCache.OwnDiscordProvider = () => (true, "off-hash", server.Prefix + "avatar.png?size=128");

            var w = new GameWindow(new GameWindow.Game("goon", "launcher_game_goon_title", "goon/index.html"));
            w.Load(GameWindow.Server()); w.Show();
            var starts = new List<string>();
            var refills = 0;
            w.GoonStartForTests = (kind, subs) => starts.Add(kind + ":" + string.Join(",", subs));
            w.GoonMoreForTests = () => refills++;
            var frames = new List<JObject>();
            w.Posted += json => frames.Add(JObject.Parse(json));

            w.HandleMessage("{\"type\":\"media-flavour\",\"flavour\":\"pink\",\"online\":true,\"subs\":[\"good\"]}");
            w.HandleMessage("{\"type\":\"ready\"}");
            w.HandleMessage("{\"type\":\"media-more\"}");
            w.HandleMessage("{\"type\":\"peer-niches\",\"subs\":[\"good\"]}");
            w.HandleMessage("{\"type\":\"noise-want\",\"set\":\"cats\"}");
            WaitFrames(frames, "manifest", 1);
            Thread.Sleep(150);
            Dispatcher.UIThread.RunJobs();

            Assert.Empty(starts);
            Assert.Equal(0, refills);
            Assert.Equal(0, Volatile.Read(ref dtrhFetches));
            Assert.Contains(frames, f => (string?)f["type"] == "peer-media" && (string?)f["state"] == "declined");
            Assert.Contains(frames, f => (string?)f["type"] == "noise-media" && (string?)f["set"] == "cats" && (string?)f["state"] == "declined");
            Assert.Empty(server.Requests);

            // Turning OfflineMode off proves the same setup does reach the avatar refresh and media feed.
            s.OfflineMode = false;
            w.HandleMessage("{\"type\":\"ready\"}");
            for (var i = 0; i < 300 && server.Requests.IsEmpty; i++) { Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
            Assert.Single(server.Requests);
            Assert.Equal(new[] { "online:good" }, starts);
            w.Close();
            GameWindow.GoonInboxIdle.Wait(TimeSpan.FromSeconds(5));
            ConditioningControlPanel.Services.Chaos.DtrhRemoteMedia.RefillTask.Wait(TimeSpan.FromSeconds(5));
        }
        finally
        {
            ConditioningControlPanel.Services.Chaos.DtrhRemoteMedia.Fetch = oldDtrhFetch;
            ConditioningControlPanel.Services.Chaos.DtrhRemoteMedia.ResetForTests();
            GoonAvatarCache.OwnDiscordProvider = oldOwnDiscord;
            (s.OfflineMode, s.GoonMediaOnline, s.GoonMediaFlavour, s.GoonMediaSubs, s.GoonShareAvatar, s.MediaSource, s.RemoteMediaConsented) = oldSettings;
            GoonAvatarCache.Delete(GoonAvatarCache.OwnFile);
            var tagPath = Path.Combine(GoonAvatarCache.Dir, "own.tag");
            if (File.Exists(tagPath)) File.Delete(tagPath);
        }
    });

    // WPF GoonShareCard.cs:70-150 (#5743): every request answers once; save writes the PNG bytes.
    [Fact]
    public void GoonShareCard_RefusesBadFramesAndSavesThePng() => Run((_, launcher) =>
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";
        var old = GameWindow.GoonSavePicker;
        var oldMaterialize = GoonOnlineMedia.Materialize;
        var oldRelease = GoonOnlineMedia.ReleaseTempFile;
        var dir = Directory.CreateTempSubdirectory("goon-share-").FullName;
        var target = Path.Combine(dir, "card.png");
        string? asked = null;
        try
        {
            launcher.Hide();
            var w = GameWindow.Launch("goon")!;
            var frames = new List<JObject>();
            w.Posted += json => frames.Add(JObject.Parse(json));
            JObject Send(string frame)
            {
                frames.Clear();
                w.HandleMessage(frame);
                var deadline = DateTime.UtcNow.AddSeconds(10); // the save resumes on the UI thread
                while (!w.GoonSharePending.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(1); }
                Dispatcher.UIThread.RunJobs();
                return Assert.Single(frames, x => (string?)x["type"] == "share-card-result");
            }
            Assert.Equal("bad-format", (string?)Send("{\"type\":\"share-card\",\"id\":\"a1\",\"action\":\"save\",\"png\":\"AAAA\"}")["error"]);
            Assert.Equal("bad-format", (string?)Send("{\"type\":\"share-card\",\"id\":{},\"action\":\"save\"}")["error"]);
            GameWindow.GoonSavePicker = (_, name) => { asked = name; return System.Threading.Tasks.Task.FromResult<string?>(null); };
            Assert.Equal("cancelled", (string?)Send("{\"type\":\"share-card\",\"id\":\"a2\",\"action\":\"save\",\"name\":\"x/y\",\"png\":\"" + png + "\"}")["error"]);
            Assert.Equal("x-y.png", asked);
            GameWindow.GoonSavePicker = (_, _) => System.Threading.Tasks.Task.FromResult<string?>(target);
            var ok = Send("{\"type\":\"share-card\",\"id\":\"a3\",\"action\":\"save\",\"png\":\"" + png + "\"}");
            Assert.Equal(("a3", true), ((string?)ok["id"], (bool)ok["ok"]!));
            Assert.Equal(Convert.FromBase64String(png), File.ReadAllBytes(target));
            w.Close();
        }
        finally
        {
            GameWindow.GoonSavePicker = old;
            GoonOnlineMedia.Materialize = oldMaterialize;
            GoonOnlineMedia.ReleaseTempFile = oldRelease;
            Directory.Delete(dir, true);
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoonShareCard_SaveTestRestoresMediaDelegates(bool checkRelease)
    {
        var oldMaterialize = GoonOnlineMedia.Materialize;
        var oldRelease = GoonOnlineMedia.ReleaseTempFile;
        try
        {
            GoonOnlineMedia.Materialize = null;
            GoonOnlineMedia.ReleaseTempFile = null;
            GoonShareCard_RefusesBadFramesAndSavesThePng();
            if (checkRelease) Assert.Null(GoonOnlineMedia.ReleaseTempFile);
            else Assert.Null(GoonOnlineMedia.Materialize);
        }
        finally
        {
            GoonOnlineMedia.Materialize = oldMaterialize;
            GoonOnlineMedia.ReleaseTempFile = oldRelease;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GoonShareCard_RetriesBusyClipboardAndRepliesOnce(bool eventuallySucceeds) => Run((_, launcher) =>
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";
        var old = GameWindow.GoonCopyBitmap;
        var oldMaterialize = GoonOnlineMedia.Materialize;
        var oldRelease = GoonOnlineMedia.ReleaseTempFile;
        GameWindow? w = null;
        var attempts = 0;
        try
        {
            GameWindow.GoonCopyBitmap = (_, _) =>
            {
                attempts++;
                return !eventuallySucceeds || attempts < 3
                    ? System.Threading.Tasks.Task.FromException(new InvalidOperationException("busy"))
                    : System.Threading.Tasks.Task.CompletedTask;
            };
            launcher.Hide();
            w = GameWindow.Launch("goon")!;
            var frames = new List<JObject>();
            w.Posted += json => frames.Add(JObject.Parse(json));
            w.HandleMessage("{\"type\":\"share-card\",\"id\":\"copy1\",\"action\":\"copy\",\"png\":\"" + png + "\"}");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!w.GoonSharePending.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); System.Threading.Thread.Sleep(1); }
            Dispatcher.UIThread.RunJobs();
            var reply = Assert.Single(frames, x => (string?)x["type"] == "share-card-result");
            Assert.Equal(eventuallySucceeds ? 3 : 4, attempts);
            Assert.Equal(eventuallySucceeds, (bool)reply["ok"]!);
            Assert.Equal(eventuallySucceeds ? "" : "clipboard-busy", (string?)reply["error"]);
            Assert.Equal("copy1", (string?)reply["id"]);
        }
        finally
        {
            w?.Close();
            GameWindow.GoonCopyBitmap = old;
            GoonOnlineMedia.Materialize = oldMaterialize;
            GoonOnlineMedia.ReleaseTempFile = oldRelease;
        }
    });
}
