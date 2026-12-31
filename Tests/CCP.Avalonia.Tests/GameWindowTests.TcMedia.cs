using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services.Content;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Sparkles.Claims;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>T&amp;C pictures, the library and the medal (WPF TcHostService.Media.cs, main ed66bf9f44, 41c57f2de9,
/// 7c9a76bca3): the consent gate, the theme subs, the feed from this page's origin, Use local files, panic.</summary>
public sealed partial class GameWindowTests
{
    private static void RunTcMedia(Action<MainShellWindow, GameWindow, List<JObject>, List<PicturePool>> body) => RunTc("full", (shell, w, sent) =>
    {
        var s = CoreSettings.Current;
        var old = (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.TcPictures);
        var factory = GameWindow.TcPoolFactory;
        var pools = new List<PicturePool>();
        try
        {
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.TcPictures) = ("local", false, false, false, null);
            GameWindow.TcPoolFactory = cb => { var p = new PicturePool(cb); pools.Add(p); return p; };
            body(shell, w, sent, pools);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.TcPoolFactory = factory;
            (s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.TcPictures) = old;
        }
    });

    private static JObject LastOf(List<JObject> sent, string type) => sent.Last(o => (string?)o["type"] == type);

    [Fact]
    public void TcMedia_InitOffersDevicePicturesAndTheLibraryFromThisOrigin() => RunTcMedia((_, w, sent, _) =>
    {
        w.HandleMessage("{\"type\":\"ready\"}");
        var caps = (JObject)LastOf(sent, "init")["caps"]!;
        Assert.Equal("device", (string?)caps["scrolller"]!["origin"]);
        Assert.False((bool)caps["scrolller"]!["consent"]!);
        Assert.Null(caps["scrolller"]!["mediaOrigin"]);   // the page then takes its own (127.0.0.1) origin
        Assert.True((bool)caps["ownMedia"]!["library"]!);
        Assert.True((bool)caps["ownMedia"]!["pickFolder"]!);
        Assert.Null(caps["ownMedia"]!["mediaOrigin"]);
        Assert.Equal(MediaHost.TcLofi, (string?)caps["media"]!["lofi"]);   // 01d2e8489e: the music the installer leaves out
        Assert.Equal(MediaHost.TcPodcast, (string?)caps["media"]!["podcast"]);
    });

    [Fact]
    public void TcMedia_OfflineModeSendsAnEmptyMediaCap() => RunTcMedia((_, w, sent, _) =>
    {
        CoreSettings.Current.OfflineMode = true;   // no remote fetch: the game skips a lo-fi track it cannot play (01d2e8489e)
        w.HandleMessage("{\"type\":\"ready\"}");
        var media = (JObject)LastOf(sent, "init")["caps"]!["media"]!;
        Assert.Empty(media.Properties());
    });

    [Fact]
    public void TcMedia_ConsentIsAskedOnlyWhenItCanMatter() => RunTcMedia((_, w, sent, pools) =>
    {
        int asked = 0;
        w.TcAskConsent = () => { asked++; return Task.FromResult(false); };
        const string yes = "{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}";
        CoreSettings.Current.OfflineMode = true;
        w.HandleMessage(yes);   // Offline mode: refused at once, never asked (41c57f2de9), naming Offline Mode (7c4a080352)
        Assert.Equal(0, asked);
        Assert.Equal("offline", (string?)LastOf(sent, "setting")["reason"]);
        CoreSettings.Current.OfflineMode = false;
        w.HandleMessage(yes);   // a local source (the default) is asked too: the yes is the game's own (d7642c74ce)
        Assert.Equal(1, asked);
        Assert.Equal("declined", (string?)LastOf(sent, "setting")["reason"]);
        Assert.False(CoreSettings.Current.RemoteMediaConsented);
        Assert.Null(CoreSettings.Current.TcPictures);
        Assert.Empty(pools);
    });

    [Fact]
    public void TcMedia_AYesOnALocalSourceIsTheGamesOwnAndAnOffHandsItBack() => RunTcMedia((_, w, sent, pools) =>
    {
        w.TcAskConsent = () => Task.FromResult(true);
        int before = sent.Count;
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        var echo = Assert.Single(sent.Skip(before), o => (string?)o["type"] == "setting");   // the page takes its first echo as the answer
        Assert.True((bool)echo["value"]!);
        Assert.True(CoreSettings.Current.TcPictures);
        Assert.Equal("local", CoreSettings.Current.MediaSource);   // the Library's source is never moved
        Assert.Single(pools);
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":false}");
        Assert.Null(CoreSettings.Current.TcPictures);
        Assert.True(pools[0].Disposed);
        Assert.Equal("local", CoreSettings.Current.MediaSource);
    });

    /// <summary>The report of 25 December 2026, with the REAL pool: the Library on "local" (the default) and a yes on the
    /// game's own card. The feed started and every file was refused, so the screens waited for ever.</summary>
    [Fact]
    public void TcMedia_AYesOnALocalSourceBringsRealFilesToThePage()
    {
        var realPool = GameWindow.TcPoolFactory;
        RunTcMedia((_, w, sent, _) =>
        {
            const string url = "https://images.scrolller.com/some/tc-local-1.jpg";
            var (send, gap, inline) = (ScrolllerSource.SendGraphQlOverride, ScrolllerSource.SkipMinRequestGapForTests, ScrolllerDiskCache.WarmInline);
            try
            {
                GameWindow.TcPoolFactory = realPool;
                ScrolllerSource.SkipMinRequestGapForTests = ScrolllerDiskCache.WarmInline = true;
                ScrolllerSource.ResetOutageStateForTests();
                ScrolllerSource.SendGraphQlOverride = (payload, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(new JObject { ["data"] = new JObject { ["getSubreddit"] = new JObject { ["children"] = new JObject
                    {
                        ["items"] = (string?)JObject.Parse(payload)["variables"]?["filter"] != "PICTURE" ? new JArray() : new JArray(new JObject
                        {
                            ["id"] = 1, ["mediaSources"] = new JArray(new JObject { ["url"] = url, ["width"] = 480, ["height"] = 480 }),
                        }),
                    } } } }.ToString()),
                });
                using (var writer = ScrolllerDiskCache.BeginWrite(url, null)!)   // already on this PC: no network in a test
                {
                    writer.Stream.Write(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
                    writer.Commit();
                }
                w.TcAskConsent = () => Task.FromResult(true);
                w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
                Assert.Equal("local", CoreSettings.Current.MediaSource);
                var until = DateTime.UtcNow.AddSeconds(15);
                JArray Rows() => (JArray?)sent.LastOrDefault(o => (string?)o["type"] == "scrolller-feed")?["rows"] ?? new JArray();
                while (Rows().Count == 0 && DateTime.UtcNow < until) { Thread.Sleep(25); Dispatcher.UIThread.RunJobs(); }
                Assert.NotEmpty(Rows());
                Assert.All(Rows(), r => Assert.Equal("image", (string?)r["kind"]));

                // The real rules behind it, with the Library still on "local".
                var s = CoreSettings.Current;
                var feed = s.FypSource;
                Task<string?> Own(bool chosen) => ScrolllerDiskCache.GetOrFetchForOwnChoiceAsync(url, null, 1 << 20, () => chosen, null, CancellationToken.None);
                Assert.NotNull(Own(true).GetAwaiter().GetResult());
                Assert.Null(Own(false).GetAwaiter().GetResult());
                Assert.Null(ScrolllerDiskCache.GetOrFetchAsync(url, null, CancellationToken.None).GetAwaiter().GetResult());
                try
                {
                    using var relay = new WebAssetServer(TestUserDataProfile.Root);
                    s.FypSource = "library";
                    Assert.Null(relay.ScrolllerFetch(url, CancellationToken.None).GetAwaiter().GetResult());   // a page that follows the Library
                    s.FypSource = "online";
                    Assert.NotNull(relay.ScrolllerFetch(url, CancellationToken.None).GetAwaiter().GetResult());   // For You's own picker
                    s.RemoteMediaConsented = s.FypOnlineConsented = false;
                    Assert.Null(relay.ScrolllerFetch(url, CancellationToken.None).GetAwaiter().GetResult());
                    Assert.Null(Own(true).GetAwaiter().GetResult());
                }
                finally { s.FypSource = feed; }
            }
            finally
            {
                (ScrolllerSource.SendGraphQlOverride, ScrolllerSource.SkipMinRequestGapForTests, ScrolllerDiskCache.WarmInline) = (send, gap, inline);
                ScrolllerSource.ResetOutageStateForTests();
                ScrolllerDiskCache.PurgeAll("test");
            }
        });
    }

    [Fact]
    public void TcMedia_AnEmptyFeedSaysWhyUntilPicturesArriveOrTheSourceIsOff() => RunTcMedia((_, w, sent, pools) =>
    {
        w.TcAskConsent = () => Task.FromResult(true);
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        var pool = Assert.Single(pools);
        var empty = Array.Empty<GoonOnlineMedia.Item>();
        string? Reason() { Dispatcher.UIThread.RunJobs(); return (string?)LastOf(sent, "scrolller-feed")["reason"]; }
        pool.Snapshot(new GoonOnlineMedia.Snapshot("loading", pool.Channels, empty, empty, 0, 36));
        Assert.Null(Reason());
        pool.Snapshot(new GoonOnlineMedia.Snapshot("empty", pool.Channels, empty, empty, 0, 36) { Miss = ScrolllerMiss.NotSaved, MissDetail = "x" });
        Assert.Equal("not-saved", Reason());
        w.RefreshTcFeed();
        Assert.Equal("not-saved", Reason());
        pool.Snapshot(new GoonOnlineMedia.Snapshot("loading", pool.Channels, empty, empty, 0, 36));
        Assert.Equal("not-saved", Reason());   // a retry does not flip the screen back and forth
        var photo = new GoonOnlineMedia.Item("a", "x", Path.Combine(CorePaths.EffectiveAssets, ".temp", "ccp_temp_remote_a.jpg"));
        pool.Snapshot(new GoonOnlineMedia.Snapshot("ready", pool.Channels, new[] { photo }, empty, 1, 36));
        Assert.Null(Reason());
        pool.Snapshot(new GoonOnlineMedia.Snapshot("error", pool.Channels, empty, empty, 0, 36) { Miss = ScrolllerMiss.Unreachable });
        Assert.Equal("unreachable", Reason());
        w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"drone\"]}");   // another theme starts clean
        pool.Snapshot(new GoonOnlineMedia.Snapshot("loading", pool.Channels, empty, empty, 0, 36));
        Assert.Null(Reason());
        pool.Snapshot(new GoonOnlineMedia.Snapshot("error", new[] { "EroticHypnosis" }, empty, empty, 0, 36) { Miss = ScrolllerMiss.NotSaved });
        Assert.Null(Reason());   // the last theme's wave, still in the queue
        pool.Snapshot(new GoonOnlineMedia.Snapshot("error", pool.Channels, empty, empty, 0, 36) { Miss = ScrolllerMiss.Unreachable });
        Assert.Equal("unreachable", Reason());
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":false}");
        Assert.Null(Reason());
    });

    [Fact]
    public void TcMedia_RetryIsOnlyOfferedOnTimerWhileConsentedAndWithoutPhotos() => RunTcMedia((_, w, sent, pools) =>
    {
        w.TcAskConsent = () => Task.FromResult(true);
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        var pool = Assert.Single(pools);
        var photo = new GoonOnlineMedia.Item("a", "x", Path.Combine(CorePaths.EffectiveAssets, ".temp", "ccp_temp_remote_a.jpg"));
        var empty = Array.Empty<GoonOnlineMedia.Item>();
        pool.Snapshot(new GoonOnlineMedia.Snapshot("error", pool.Channels, empty, empty, 0, 36));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(LastOf(sent, "scrolller-feed")["retryPictures"]);
        w.RefreshTcFeed();
        Assert.True((bool?)LastOf(sent, "scrolller-feed")["retryPictures"]);
        pool.Snapshot(new GoonOnlineMedia.Snapshot("ready", pool.Channels, new[] { photo }, empty, 1, 36));
        Dispatcher.UIThread.RunJobs();
        w.RefreshTcFeed();
        Assert.Null(LastOf(sent, "scrolller-feed")["retryPictures"]);
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":false}");
        int count = sent.Count;
        w.RefreshTcFeed();
        Assert.Equal(count, sent.Count);
    });

    [Fact]
    public void TcMedia_YesStartsTheThemePool_FeedComesFromThisPage_OffAndPanicStopIt() => RunTcMedia((r, w, sent, pools) =>
    {
        CoreSettings.Current.MediaSource = "online";
        w.TcAskConsent = () => Task.FromResult(true);
        w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"sissy\",\"nope\"]}");
        Assert.Empty(pools);   // nothing is fetched before consent
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        Assert.True(CoreSettings.Current.RemoteMediaConsented);
        var echo = LastOf(sent, "setting");
        Assert.True((bool)echo["value"]!);
        Assert.Null(echo["reason"]);
        var pool = Assert.Single(pools);
        Assert.Equal(TcMediaRules.ThemeSubs["sissy"], pool.Channels);
        var temp = Path.Combine(CorePaths.EffectiveAssets, ".temp");
        pool.Snapshot(new GoonOnlineMedia.Snapshot("ready", pool.Channels,
            new[] { new GoonOnlineMedia.Item("a", "x", Path.Combine(temp, "ccp_temp_remote_a.jpg")) },
            new[] { new GoonOnlineMedia.Item("b", "y", Path.Combine(temp, "ccp_temp_remote_b.mp4")) }, 2, 2));
        Dispatcher.UIThread.RunJobs();
        var rows = (JArray)LastOf(sent, "scrolller-feed")["rows"]!;
        Assert.Equal(new[] { "video", "image" }, rows.Select(x => (string)x["kind"]!));
        var url = new Uri((string)rows[1]["url"]!);
        Assert.Equal(w.PageUrl!.Authority, url.Authority);
        Assert.Equal("/ccp.assets/.temp/ccp_temp_remote_a.jpg", url.AbsolutePath);

        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":false}");   // this window only
        Assert.True(pool.Disposed);
        Assert.False(w.TcPicturesRunning);
        Assert.Null(LastOf(sent, "setting")["reason"]);
        Assert.Empty((JArray)LastOf(sent, "scrolller-feed")["rows"]!);
        Assert.True(CoreSettings.Current.RemoteMediaConsented);

        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        var again = pools.Last();
        Assert.Equal(2, pools.Count);
        PanicSurfaces.StopAll("tc pictures panic test", r);
        Assert.True(again.Disposed);   // panic stops the fetch on the same call
        Assert.False(w.TcPicturesRunning);
        int before = sent.Count;
        again.Snapshot(new GoonOnlineMedia.Snapshot("ready", again.Channels,
            new[] { new GoonOnlineMedia.Item("a", "x", Path.Combine(temp, "ccp_temp_remote_a.jpg")) }, Array.Empty<GoonOnlineMedia.Item>(), 1, 1));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(before, sent.Count);   // a late snapshot shows nothing
    });

    [Fact]
    public void TcMedia_PanicDuringTheConsentQuestionStartsNothing() => RunTcMedia((r, w, _, pools) =>
    {
        CoreSettings.Current.MediaSource = "online";
        var answer = new TaskCompletionSource<bool>();
        w.TcAskConsent = () => answer.Task;
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        PanicSurfaces.StopAll("tc consent panic test", r);
        answer.SetResult(true);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(pools);
        Assert.False(CoreSettings.Current.RemoteMediaConsented);
    });

    [Theory]   // WPF TcHostService.Feel.cs:107-130: the app's own settings changed mid-game move the pictures
    [InlineData("offline")]
    [InlineData("consent")]
    public void TcMedia_AppSettingChangedMidGameStopsPicturesAndTellsThePage(string change) => RunTcMedia((_, w, sent, pools) =>
    {
        var s = CoreSettings.Current;
        s.MediaSource = "online";
        w.TcAskConsent = () => Task.FromResult(true);
        w.HandleMessage("{\"type\":\"set-setting\",\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}");
        var pool = Assert.Single(pools);
        Assert.True((bool)LastOf(sent, "setting")["value"]!);

        if (change == "offline") s.OfflineMode = true; else s.RemoteMediaConsented = false;
        Assert.True(pool.Disposed);   // safety: the fetch stops on the same call
        Assert.False(w.TcPicturesRunning);
        Assert.False((bool)LastOf(sent, "setting")["value"]!);
        Assert.Empty((JArray)LastOf(sent, "scrolller-feed")["rows"]!);

        if (change == "offline") s.OfflineMode = false; else s.RemoteMediaConsented = true;   // back on: pictures start again
        Assert.Equal(2, pools.Count);
        Assert.True((bool)LastOf(sent, "setting")["value"]!);

        GameWindow.CloseAllForPanic();
        int before = pools.Count, posts = sent.Count;
        s.OfflineMode = !s.OfflineMode;   // unhooked on close: nothing starts, nothing is posted
        s.OfflineMode = !s.OfflineMode;
        Assert.Equal(before, pools.Count);
        Assert.Equal(posts, sent.Count);
    });

    [Fact]
    public void TcMedia_UseLocalFilesAnswersWithTheTickedLibrary() => RunTcMedia((_, w, sent, _) =>
    {
        var oldSources = GameWindow.TcLibrarySources;
        var dir = Path.Combine(CorePaths.EffectiveAssets, "images", "tc-own-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var pic = Path.Combine(dir, "a b.jpg");
            File.WriteAllBytes(pic, new byte[] { 1, 2, 3 });
            var outside = Path.GetTempFileName() + ".jpg";
            GameWindow.TcLibrarySources = () => new[]
            {
                new TcOwnMediaRules.Source(pic, false),
                new TcOwnMediaRules.Source(outside, false),   // no url outside the assets folder
                new TcOwnMediaRules.Source("https://example.com/x.jpg", false),
            };
            w.HandleMessage("{\"type\":\"own-media-list\"}");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!w.TcOwnMediaPending.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
            var frame = LastOf(sent, "own-media");
            Assert.False((bool)frame["asked"]!);
            var row = Assert.Single((JArray)frame["rows"]!);
            var url = new Uri((string)row["url"]!);
            Assert.Equal(w.PageUrl!.Authority, url.Authority);
            Assert.EndsWith("/a%20b.jpg", url.AbsolutePath);
            Assert.Equal("picture", (string?)row["kind"]);
            Assert.Equal(3, (long)row["size"]!);
        }
        finally
        {
            GameWindow.TcLibrarySources = oldSources;
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public void TcMedia_UseLocalFilesStillAnswersWhenTheLibraryReadFails() => RunTcMedia((_, w, sent, _) =>
    {
        var oldSources = GameWindow.TcLibrarySources;
        try
        {
            GameWindow.TcLibrarySources = () => throw new UnauthorizedAccessException("unreadable subfolder");
            w.HandleMessage("{\"type\":\"own-media-list\"}");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!w.TcOwnMediaPending.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
            var frame = LastOf(sent, "own-media");
            Assert.Empty((JArray)frame["rows"]!);
        }
        finally { GameWindow.TcLibrarySources = oldSources; }
    });

    [Fact]
    public void TcMedia_PickWholeFolderServesNestedMediaAndHandlesCancel() => RunTcMedia((_, w, sent, _) =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "tc-pick-folder-" + Guid.NewGuid().ToString("N"));
        try
        {
            var sub = Path.Combine(dir, "nested");
            var hidden = Path.Combine(dir, ".hidden");
            Directory.CreateDirectory(sub);
            Directory.CreateDirectory(hidden);
            File.WriteAllBytes(Path.Combine(sub, "pic 1.jpg"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(dir, "clip.mp4"), new byte[] { 5, 6, 7 });
            File.WriteAllBytes(Path.Combine(dir, "notes.txt"), new byte[] { 8, 9 });
            File.WriteAllBytes(Path.Combine(hidden, "secret.jpg"), new byte[] { 10, 11 });

            w.TcPickFolder = () => Task.FromResult<string?>(dir);
            w.HandleMessage("{\"type\":\"own-media-pick\"}");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!w.TcOwnMediaPending.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }

            var frame = LastOf(sent, "own-media");
            Assert.True((bool)frame["asked"]!);
            Assert.Equal(Path.GetFullPath(dir), (string?)frame["path"]);
            var rows = (JArray)frame["rows"]!;
            Assert.Equal(2, rows.Count);
            Assert.Contains(rows, r => (string?)r["kind"] == "picture" && ((string)r["url"]!).Contains("/ccp.tc-folder/") && ((string)r["url"]!).EndsWith("/nested/pic%201.jpg"));
            Assert.Contains(rows, r => (string?)r["kind"] == "clip" && ((string)r["url"]!).Contains("/ccp.tc-folder/") && ((string)r["url"]!).EndsWith("/clip.mp4"));

            w.TcPickFolder = () => Task.FromResult<string?>(null);
            w.HandleMessage("{\"type\":\"own-media-pick\"}");
            deadline = DateTime.UtcNow.AddSeconds(10);
            while (!w.TcOwnMediaPending.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }

            var cancel = LastOf(sent, "own-media");
            Assert.True((bool)cancel["asked"]!);
            Assert.Equal("cancelled", (string?)cancel["reason"]);
            Assert.Empty((JArray)cancel["rows"]!);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    });

    [Fact]
    public void TcMedia_EndingClaimsTheMedalOnceAndPostsTheReceipt() => RunTcMedia((_, w, sent, _) =>
    {
        var previous = SparklesHead.Service;
        var wire = new RewardWire();
        using var http = new HttpClient(wire);
        try
        {
            SparklesHead.Service = new SparklesClaimService(http, () => ("account", "test-token"), "http://localhost");
            var before = w.SparklesPending;
            w.HandleMessage("{\"type\":\"fuzz-ended\",\"ending\":\"compliant\",\"minutes\":12}");
            Assert.NotSame(before, w.SparklesPending);   // the claim went through the one Sparkles seam
            wire.Reply.TrySetResult(new(HttpStatusCode.OK) { Content = new StringContent(
                "{ok:true,receipt:{paid:5,credited:5,sp:50,result:{kind:'medal',id:'" + TcRules.EndingMedal + "'},shadow:false}}") });
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((!w.SparklesPending.IsCompleted || wire.Calls == 0) && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
            // Main b3d657ad80 put "tc" in SparklesClaim.IsGame, so WPF OnRunEnded's solo medal claim now goes out.
            Assert.Equal(1, wire.Calls);
            Assert.Equal("tc", (string?)wire.Body!["game"]);
            Assert.Equal("solo", (string?)wire.Body["mode"]);
            Assert.Equal("compliant", (string?)wire.Body["detail"]!["ending"]);
            Assert.Equal(12, (int)wire.Body["detail"]!["minutes"]!);
            Assert.Single(sent, o => (string?)o["type"] == "sparkles-receipt");
        }
        finally { SparklesHead.Service = previous; }
    });
}
