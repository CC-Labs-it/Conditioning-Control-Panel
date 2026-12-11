using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.GoonGame;
using ConditioningControlPanel.Services.Safety;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class GameWindowTests
{
    private sealed class PicturePool : GameWindow.IGlassroadPictures
    {
        public readonly Action<GoonOnlineMedia.Snapshot> Snapshot;
        public IReadOnlyList<string> Channels = Array.Empty<string>();
        public bool Disposed;
        public PicturePool(Action<GoonOnlineMedia.Snapshot> snapshot) => Snapshot = snapshot;
        public void Start(IReadOnlyList<string> channels) => Channels = channels;
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void GlassroadPictures_ConsentNichesFeedOfflineAndPanic() => RunGlassroad("1", (shell, _, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode);
        var (factory, oldHost) = (GameWindow.GlassroadPoolFactory, GlassroadHostRules.LinuxHostOverride);
        GlassroadHostRules.LinuxHostOverride = false;   // the WPF rule, whichever OS runs the suite (an ungated Linux view offers no Scrolller)
        var pools = new List<PicturePool>();
        try
        {
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = (null, "local", false, false, false);
            GameWindow.GlassroadPoolFactory = cb => { var p = new PicturePool(cb); pools.Add(p); return p; };
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.PostGlassroadInit();
            Assert.False((bool)sent.Last()["caps"]!["scrolller"]!["consent"]!);
            Assert.Equal("device", (string?)sent.Last()["caps"]!["scrolller"]!["origin"]);
            w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"hypno\",\"unknown\"]}");
            Assert.Empty(pools);
            w.SetGlassroadPicturesAsync(JObject.Parse("{\"key\":\"media.remoteConsent\",\"value\":true}")).GetAwaiter().GetResult();
            Assert.Empty(pools);
            w.GlassroadAskConsent = () => Task.FromResult(false);
            w.SetGlassroadPicturesAsync(JObject.Parse("{\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}")).GetAwaiter().GetResult();
            Assert.Empty(pools);
            Assert.False((bool)sent.Last()["value"]!);
            w.GlassroadAskConsent = () => Task.FromResult(true);
            int beforeAccept = sent.Count;
            w.SetGlassroadPicturesAsync(JObject.Parse("{\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}")).GetAwaiter().GetResult();
            var echo = Assert.Single(sent.Skip(beforeAccept).Where(o => (string?)o["type"] == "setting"));
            Assert.Equal("media.remoteConsent", (string?)echo["key"]);
            Assert.True((bool)echo["value"]!);
            var pool = Assert.Single(pools);
            Assert.Contains("EroticHypnosis", pool.Channels);
            Assert.DoesNotContain("unknown", pool.Channels);
            var path = Path.Combine(CorePaths.EffectiveAssets, ".temp", "ccp_temp_remote_test.jpg");
            pool.Snapshot(new GoonOnlineMedia.Snapshot("ready", pool.Channels,
                new[] { new GoonOnlineMedia.Item("one", "https://ccp.assets/.temp/ccp_temp_remote_test.jpg", path) },
                Array.Empty<GoonOnlineMedia.Item>(), 1, 1));
            Dispatcher.UIThread.RunJobs();
            var row = sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]![0]!;
            var url = new Uri((string)row["url"]!);
            Assert.Equal(w.PageUrl!.Authority, url.Authority);
            Assert.Equal("/ccp.assets/.temp/ccp_temp_remote_test.jpg", url.AbsolutePath);
            Assert.Equal("image", (string?)row["kind"]);
            w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"sissy\"]}");
            Assert.True(pool.Disposed);
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
            var current = pools.Last();
            Assert.Contains("Sissies", current.Channels);
            int beforeOffline = sent.Count;
            s.OfflineMode = true;
            var offlineEcho = Assert.Single(sent.Skip(beforeOffline).Where(o => (string?)o["type"] == "setting"));
            Assert.False((bool)offlineEcho["value"]!);
            Assert.True(current.Disposed);
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
            pool.Snapshot(new GoonOnlineMedia.Snapshot("ready", pool.Channels,
                new[] { new GoonOnlineMedia.Item("one", "x", path) }, Array.Empty<GoonOnlineMedia.Item>(), 1, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
            int beforeOnline = sent.Count;
            s.OfflineMode = false;
            var onlineEcho = Assert.Single(sent.Skip(beforeOnline).Where(o => (string?)o["type"] == "setting"));
            Assert.True((bool)onlineEcho["value"]!);
            Assert.Equal(3, pools.Count);
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
            Dispatcher.UIThread.RunJobs();
            Assert.True(pools.Last().Disposed);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.GlassroadPoolFactory = factory;
            GlassroadHostRules.LinuxHostOverride = oldHost;
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = old;
        }
    });
    [Fact]
    public void GlassroadPictures_PanicInvalidatesPendingConsent() => RunGlassroad("1", (shell, _, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode);
        var (factory, oldHost) = (GameWindow.GlassroadPoolFactory, GlassroadHostRules.LinuxHostOverride);
        GlassroadHostRules.LinuxHostOverride = false;   // the WPF rule, whichever OS runs the suite (an ungated Linux view offers no Scrolller)
        var pools = new List<PicturePool>();
        try
        {
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = (null, "local", false, false, false);
            GameWindow.GlassroadPoolFactory = cb => { var p = new PicturePool(cb); pools.Add(p); return p; };
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var answer = new TaskCompletionSource<bool>();
            w.GlassroadAskConsent = () => answer.Task;
            var pending = w.SetGlassroadPicturesAsync(JObject.Parse("{\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}"));
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
            answer.SetResult(true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(pending.IsCompleted);
            Assert.False(s.HasRemoteMediaConsent);
            Assert.Null(s.GlassroadPictures);
            Assert.Empty(pools);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.GlassroadPoolFactory = factory;
            GlassroadHostRules.LinuxHostOverride = oldHost;
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = old;
        }
    });

    /// <summary>B2 (owner 2026-10-29): on a Linux host whose race view has no Scrolller gate the strongest Windows yes
    /// (own press, app consent, online source) still offers no Scrolller: the init caps say false, the page's niche pick
    /// and its own press start no pool and ask no consent, a settings flip starts nothing, no feed row ever leaves. The
    /// same settings on the shipped Linux host (both race views gated, owner 2026-11-11) start the pool as WPF does.</summary>
    [Fact]
    public void GlassroadPictures_UngatedLinuxViewNeverOffersOrStartsScrolller() => RunGlassroad("1", (_, _, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode);
        var (factory, oldHost, oldGate) = (GameWindow.GlassroadPoolFactory, GlassroadHostRules.LinuxHostOverride, GlassroadHostRules.LinuxRaceViewGated);
        var pools = new List<PicturePool>();
        try
        {
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = (true, "online", true, false, false);
            GlassroadHostRules.LinuxHostOverride = true;
            GlassroadHostRules.LinuxRaceViewGated = false;
            GameWindow.GlassroadPoolFactory = cb => { var p = new PicturePool(cb); pools.Add(p); return p; };
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.PostGlassroadInit();
            var caps = sent.Last(o => (string?)o["type"] == "init")["caps"]!;
            Assert.Equal(JTokenType.Boolean, caps["scrolller"]!.Type);
            Assert.False((bool)caps["scrolller"]!);
            w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"hypno\"]}");
            Assert.Empty(pools);
            // A fresh install's press would ask for the app consent: the Linux host asks nothing and writes nothing.
            s.RemoteMediaConsented = false;
            bool asked = false;
            w.GlassroadAskConsent = () => { asked = true; return Task.FromResult(true); };
            int before = sent.Count;
            w.SetGlassroadPicturesAsync(JObject.Parse("{\"key\":\"media.remoteConsent\",\"value\":true,\"ask\":true}")).GetAwaiter().GetResult();
            Assert.False(asked);
            Assert.False(s.HasRemoteMediaConsent);
            Assert.True(s.GlassroadPictures);
            var echo = Assert.Single(sent.Skip(before).Where(o => (string?)o["type"] == "setting"));
            Assert.False((bool)echo["value"]!);
            Assert.Empty(pools);
            // The settings path (an app-wide flip) starts nothing either.
            s.RemoteMediaConsented = true;
            s.OfflineMode = true;
            s.OfflineMode = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(pools);
            Assert.All(sent.Where(o => (string?)o["type"] == "setting"), o => Assert.False((bool)o["value"]!));
            Assert.All(sent.Where(o => (string?)o["type"] == "scrolller-feed"), o => Assert.Empty((JArray)o["rows"]!));
            // The same settings on the shipped Linux host (its view gated): the WPF rule holds and the pool starts.
            GlassroadHostRules.LinuxRaceViewGated = true;
            w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"hypno\"]}");
            Assert.Contains("EroticHypnosis", Assert.Single(pools).Channels);
            w.PostGlassroadInit();
            Assert.Equal("device", (string?)sent.Last(o => (string?)o["type"] == "init")["caps"]!["scrolller"]!["origin"]);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.GlassroadPoolFactory = factory;
            GlassroadHostRules.LinuxHostOverride = oldHost;
            GlassroadHostRules.LinuxRaceViewGated = oldGate;
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = old;
        }
    });

    [Fact]
    public void GlassroadPictures_NonLinuxHostOffersClipsAndFeedsVideoRows() => RunGlassroad("1", (_, _, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode);
        var (factory, oldHost) = (GameWindow.GlassroadPoolFactory, GlassroadHostRules.LinuxHostOverride);
        var (oldMat, oldRel) = (GoonOnlineMedia.Materialize, GoonOnlineMedia.ReleaseTempFile);
        GlassroadHostRules.LinuxHostOverride = false;
        var pools = new List<PicturePool>();
        try
        {
            // Default pool factory must allocate a stills + clips pool (ForGame), not stills-only (ForGameStills).
            GoonOnlineMedia.Snapshot? initial = null;
            GameWindow.IGlassroadPictures? realPool = null;
            realPool = factory(snap => { if (initial == null) { initial = snap; realPool?.Dispose(); } });
            try { realPool.Start(new[] { "EroticHypnosis" }); }
            finally { realPool.Dispose(); }
            Assert.NotNull(initial);
            Assert.Equal(GoonOnlineMediaRules.StillTarget + GoonOnlineMediaRules.ClipTarget, initial!.Want);

            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = (true, "online", true, false, false);
            GameWindow.GlassroadPoolFactory = cb => { var p = new PicturePool(cb); pools.Add(p); return p; };
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.PostGlassroadInit();
            var scrolller = (JObject)sent.Last(o => (string?)o["type"] == "init")["caps"]!["scrolller"]!;
            Assert.True((bool)scrolller["clips"]!);
            Assert.Null(scrolller["mediaOrigin"]);

            w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"hypno\"]}");
            var pool = Assert.Single(pools);
            var stillPath = Path.Combine(CorePaths.EffectiveAssets, ".temp", "ccp_temp_remote_still.jpg");
            var clipPath = Path.Combine(CorePaths.EffectiveAssets, ".temp", "ccp_temp_remote_clip.mp4");
            pool.Snapshot(new GoonOnlineMedia.Snapshot("ready", pool.Channels,
                new[] { new GoonOnlineMedia.Item("s1", "https://ccp.assets/.temp/ccp_temp_remote_still.jpg", stillPath) },
                new[] { new GoonOnlineMedia.Item("c1", "https://ccp.assets/.temp/ccp_temp_remote_clip.mp4", clipPath) }, 2, 2));
            Dispatcher.UIThread.RunJobs();

            var rows = (JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!;
            Assert.Equal(2, rows.Count);
            var clipUrl = new Uri((string)rows[0]["url"]!);
            Assert.Equal(w.PageUrl!.Authority, clipUrl.Authority);
            Assert.Equal("/ccp.assets/.temp/ccp_temp_remote_clip.mp4", clipUrl.AbsolutePath);
            Assert.Equal("video", (string?)rows[0]["kind"]);
            var stillUrl = new Uri((string)rows[1]["url"]!);
            Assert.Equal(w.PageUrl!.Authority, stillUrl.Authority);
            Assert.Equal("/ccp.assets/.temp/ccp_temp_remote_still.jpg", stillUrl.AbsolutePath);
            Assert.Equal("image", (string?)rows[1]["kind"]);

            // Switching niches must drop previous clips as well as stills immediately.
            w.HandleMessage("{\"type\":\"scrolller-niches\",\"niches\":[\"sissy\"]}");
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);

            // Going offline clears clips and rejects stale clip snapshots.
            var current = pools.Last();
            current.Snapshot(new GoonOnlineMedia.Snapshot("ready", current.Channels,
                Array.Empty<GoonOnlineMedia.Item>(),
                new[] { new GoonOnlineMedia.Item("c2", "https://ccp.assets/.temp/ccp_temp_remote_clip.mp4", clipPath) }, 1, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Single((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
            s.OfflineMode = true;
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
            current.Snapshot(new GoonOnlineMedia.Snapshot("ready", current.Channels,
                Array.Empty<GoonOnlineMedia.Item>(),
                new[] { new GoonOnlineMedia.Item("c3", "https://ccp.assets/.temp/ccp_temp_remote_clip.mp4", clipPath) }, 1, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.GlassroadPoolFactory = factory;
            GlassroadHostRules.LinuxHostOverride = oldHost;
            (GoonOnlineMedia.Materialize, GoonOnlineMedia.ReleaseTempFile) = (oldMat, oldRel);
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) = old;
        }
    });

    [Fact]
    public void GlassroadPictures_OwnMediaFolderPickerPersistsServesSafelyAndClears() => RunGlassroad((_, _, _) =>
    {
        var s = CoreSettings.Current;
        var prevFolder = s.GlassroadMediaFolder;
        var prevAssets = CorePaths.EffectiveAssetsProvider;
        var root = Directory.CreateTempSubdirectory("gr-folder-pick-");
        var assets = Directory.CreateTempSubdirectory("gr-assets-fallback-");
        var outside = Directory.CreateTempSubdirectory("gr-outside-");
        try
        {
            var pickedDir = Path.Combine(root.FullName, "ccp media");
            Directory.CreateDirectory(Path.Combine(pickedDir, "sub"));
            Directory.CreateDirectory(Path.Combine(pickedDir, ".scrolller-cache"));
            Directory.CreateDirectory(Path.Combine(assets.FullName, "images"));
            File.WriteAllBytes(Path.Combine(pickedDir, "a.gif"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(pickedDir, "sub", "clip.mp4"), new byte[] { 2 });
            File.WriteAllBytes(Path.Combine(pickedDir, ".scrolller-cache", "hidden.jpg"), new byte[] { 3 });
            File.WriteAllBytes(Path.Combine(pickedDir, "song.mp3"), new byte[] { 4 });
            File.WriteAllBytes(Path.Combine(pickedDir, "vector.svg"), new byte[] { 5 });
            File.WriteAllText(Path.Combine(pickedDir, "index.json"), "{}");
            File.WriteAllBytes(Path.Combine(assets.FullName, "images", "fallback.png"), new byte[] { 6 });
            File.WriteAllBytes(Path.Combine(outside.FullName, "secret.jpg"), new byte[] { 7 });
            if (OperatingSystem.IsLinux())
            {
                try { File.CreateSymbolicLink(Path.Combine(pickedDir, "escape.jpg"), Path.Combine(outside.FullName, "secret.jpg")); }
                catch { }
            }

            CorePaths.EffectiveAssetsProvider = () => assets.FullName;
            s.GlassroadMediaFolder = null;

            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));

            static void WaitPending(GameWindow gw)
            {
                Assert.True(System.Threading.SpinWait.SpinUntil(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return gw.GlassroadOwnPending.IsCompleted;
                }, 10000));
                gw.GlassroadOwnPending.GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
            }

            // 1. Cancel picker leaves settings untouched and sends reason=cancelled
            w.GlassroadPickFolder = () => Task.FromResult<string?>(null);
            w.Web.OnNavigationCompleted(w.PageUrl);
            w.HandleMessage("{\"type\":\"own-media-pick\"}");
            WaitPending(w);
            var cancelled = sent.Last(o => (string?)o["type"] == "own-media");
            Assert.True((bool)cancelled["asked"]!);
            Assert.Equal("cancelled", (string?)cancelled["reason"]);
            Assert.Null(s.GlassroadMediaFolder);

            // 2. Pick real folder persists setting, excludes dot-folders/audio/svg/json, and serves via ccp.race-folder/
            w.GlassroadPickFolder = () => Task.FromResult<string?>(pickedDir);
            w.HandleMessage("{\"type\":\"own-media-pick\"}");
            WaitPending(w);
            Assert.Equal(Path.GetFullPath(pickedDir), s.GlassroadMediaFolder);

            var pickedFrame = sent.Last(o => (string?)o["type"] == "own-media");
            Assert.True((bool)pickedFrame["asked"]!);
            Assert.Equal("ccp media", (string?)pickedFrame["folderName"]);
            var rows = (JArray)pickedFrame["rows"]!;
            Assert.Equal(2, rows.Count);
            Assert.Contains(rows, r => ((string?)r["url"] ?? "").Contains("/ccp.race-folder/") && ((string?)r["url"] ?? "").EndsWith("/a.gif") && (string?)r["kind"] == "image");
            Assert.Contains(rows, r => ((string?)r["url"] ?? "").Contains("/ccp.race-folder/") && ((string?)r["url"] ?? "").EndsWith("/sub/clip.mp4") && (string?)r["kind"] == "video");

            // 3. Server resolves valid files inside picked folder and rejects dot-segments, audio, svg, json, wrong gen, and symlink escapes
            var server = GameWindow.Server();
            var validUri = new Uri((string)rows[0]["url"]!);
            Assert.NotNull(server.ResolveFile(validUri.AbsolutePath));
            var genSeg = validUri.AbsolutePath.TrimStart('/').Split('/')[1];
            Assert.Null(server.ResolveFile($"/ccp.race-folder/{genSeg}/.scrolller-cache/hidden.jpg"));
            Assert.Null(server.ResolveFile($"/ccp.race-folder/{genSeg}/song.mp3"));
            Assert.Null(server.ResolveFile($"/ccp.race-folder/{genSeg}/vector.svg"));
            Assert.Null(server.ResolveFile($"/ccp.race-folder/{genSeg}/index.json"));
            Assert.Null(server.ResolveFile($"/ccp.race-folder/999999/a.gif"));
            if (File.Exists(Path.Combine(pickedDir, "escape.jpg")))
                Assert.Null(server.ResolveFile($"/ccp.race-folder/{genSeg}/escape.jpg"));

            // 4. Subsequent init advertises folderName and own-media-list enumerates persisted folder
            w.PostGlassroadInit();
            var initCap = sent.Last(o => (string?)o["type"] == "init")["caps"]!["ownMedia"]!;
            Assert.True((bool)initCap["folderPicker"]!);
            Assert.Equal("ccp media", (string?)initCap["folderName"]);
            w.HandleMessage("{\"type\":\"own-media-list\"}");
            WaitPending(w);
            Assert.Equal("ccp media", (string?)sent.Last(o => (string?)o["type"] == "own-media")["folderName"]);

            // 5. Clear folder resets persisted setting and falls back to global library
            w.HandleMessage("{\"type\":\"own-media-clear-folder\"}");
            WaitPending(w);
            Assert.Null(s.GlassroadMediaFolder);
            var clearedFrame = sent.Last(o => (string?)o["type"] == "own-media");
            Assert.Equal("", (string?)clearedFrame["folderName"]);
            Assert.Contains((JArray)clearedFrame["rows"]!, r => ((string?)r["url"] ?? "").Contains("/ccp.assets/images/fallback.png"));
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            s.GlassroadMediaFolder = prevFolder;
            CorePaths.EffectiveAssetsProvider = prevAssets;
            try { root.Delete(true); } catch { }
            try { assets.Delete(true); } catch { }
            try { outside.Delete(true); } catch { }
        }
    });

    [Fact]
    public void GlassroadPictures_FolderPickerExcludesDirectorySymlinkEscapes() => RunGlassroad((_, _, _) =>
    {
        if (!OperatingSystem.IsLinux()) return;
        var s = CoreSettings.Current;
        var prevFolder = s.GlassroadMediaFolder;
        var root = Directory.CreateTempSubdirectory("gr-dir-link-");
        var outside = Directory.CreateTempSubdirectory("gr-dir-outside-");
        try
        {
            var pickedDir = Path.Combine(root.FullName, "picked");
            Directory.CreateDirectory(pickedDir);
            File.WriteAllBytes(Path.Combine(pickedDir, "a.gif"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(outside.FullName, "secret.jpg"), new byte[] { 2 });
            var dirLink = Path.Combine(pickedDir, "escape-dir");
            try { File.CreateSymbolicLink(dirLink, outside.FullName); }
            catch { return; }
            if (!Directory.Exists(dirLink)) return;

            s.GlassroadMediaFolder = null;
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.GlassroadPickFolder = () => Task.FromResult<string?>(pickedDir);
            w.Web.OnNavigationCompleted(w.PageUrl);
            w.HandleMessage("{\"type\":\"own-media-pick\"}");
            Assert.True(System.Threading.SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return w.GlassroadOwnPending.IsCompleted;
            }, 10000));
            w.GlassroadOwnPending.GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();

            var pickedFrame = sent.Last(o => (string?)o["type"] == "own-media");
            var rows = (JArray)pickedFrame["rows"]!;
            Assert.DoesNotContain(rows, r => ((string?)r["url"] ?? "").Contains("escape-dir"));
            Assert.Single(rows);
            var server = GameWindow.Server();
            var genSeg = new Uri((string)rows[0]["url"]!).AbsolutePath.TrimStart('/').Split('/')[1];
            Assert.Null(server.ResolveFile($"/ccp.race-folder/{genSeg}/escape-dir/secret.jpg"));
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            s.GlassroadMediaFolder = prevFolder;
            try { root.Delete(true); } catch { }
            try { outside.Delete(true); } catch { }
        }
    });

    [Fact]
    public void GlassroadPictures_PersistentScrolllerCacheServesImmediatelyFallbackAndRefreshes() => RunGlassroad("1", (_, _, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.GlassroadMediaFolder);
        var (factory, oldHost, oldCacheDir) = (GameWindow.GlassroadPoolFactory, GlassroadHostRules.LinuxHostOverride, GameWindow.GlassroadScrolllerCacheDirOverride);
        var prevAssets = CorePaths.EffectiveAssetsProvider;
        var cacheDir = Directory.CreateTempSubdirectory("gr-scrolller-persist-");
        var emptyAssets = Directory.CreateTempSubdirectory("gr-empty-assets-");
        var tempSourceDir = Directory.CreateTempSubdirectory("gr-scrolller-src-");
        var pools = new List<PicturePool>();
        try
        {
            GlassroadHostRules.LinuxHostOverride = false;
            CorePaths.EffectiveAssetsProvider = () => emptyAssets.FullName;
            GameWindow.GlassroadScrolllerCacheDirOverride = () => cacheDir.FullName;
            GameWindow.GlassroadPoolFactory = cb => { var p = new PicturePool(cb); pools.Add(p); return p; };
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.GlassroadMediaFolder) =
                (true, "online", true, false, false, null);

            // Seed >= 16 persisted files on disk to simulate returning launch
            for (int i = 0; i < GameWindow.GlassroadScrolllerMinPool; i++)
                File.WriteAllBytes(Path.Combine(cacheDir.FullName, $"seed_{i:D2}.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });

            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));

            // Empty local library falls back to persistent Scrolller cache via /ccp.race-scrolller/
            w.HandleMessage("{\"type\":\"own-media-list\"}");
            Assert.True(System.Threading.SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return w.GlassroadOwnPending.IsCompleted;
            }, 10000));
            w.GlassroadOwnPending.GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();

            var fallbackOwn = sent.Last(o => (string?)o["type"] == "own-media");
            var fallbackRows = (JArray)fallbackOwn["rows"]!;
            Assert.Equal(GameWindow.GlassroadScrolllerMinPool, fallbackRows.Count);
            Assert.All(fallbackRows, r => Assert.Contains("/ccp.race-scrolller/", (string)r["url"]!));
            Assert.Empty(pools); // Healthy cache satisfied startup without redundant downloads

            // Refresh media cache clears old files and starts a fresh download wave
            w.HandleMessage("{\"type\":\"media-refresh-cache\"}");
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(Directory.EnumerateFiles(cacheDir.FullName));
            var pool = Assert.Single(pools);

            // Snapshot with real file on disk persists into cacheDir and emits /ccp.race-scrolller/ URL
            var realDownload = Path.Combine(tempSourceDir.FullName, "fresh.jpg");
            File.WriteAllBytes(realDownload, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            pool.Snapshot(new GoonOnlineMedia.Snapshot("ready", pool.Channels,
                new[] { new GoonOnlineMedia.Item("fresh", "https://cdn.example/fresh.jpg", realDownload) },
                Array.Empty<GoonOnlineMedia.Item>(), 1, 1));
            Dispatcher.UIThread.RunJobs();

            var feed = sent.Last(o => (string?)o["type"] == "scrolller-feed");
            var feedRows = (JArray)feed["rows"]!;
            Assert.Single(feedRows);
            Assert.Contains("/ccp.race-scrolller/", (string)feedRows[0]["url"]!);
            Assert.Single(Directory.EnumerateFiles(cacheDir.FullName)
                .Where(f => !Path.GetFileName(f).StartsWith('.')));
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.GlassroadPoolFactory = factory;
            GlassroadHostRules.LinuxHostOverride = oldHost;
            GameWindow.GlassroadScrolllerCacheDirOverride = oldCacheDir;
            CorePaths.EffectiveAssetsProvider = prevAssets;
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.GlassroadMediaFolder) = old;
            try { cacheDir.Delete(true); } catch { }
            try { emptyAssets.Delete(true); } catch { }
            try { tempSourceDir.Delete(true); } catch { }
        }
    });

    [Fact]
    public void GlassroadPictures_ScrolllerCacheEnforcesStrict24HourTtlOnBootTimerRepullAndProtectsUserMedia() => RunGlassroad("1", (_, _, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.GlassroadMediaFolder);
        var (factory, oldHost, oldCacheDir, oldNow) = (
            GameWindow.GlassroadPoolFactory,
            GlassroadHostRules.LinuxHostOverride,
            GameWindow.GlassroadScrolllerCacheDirOverride,
            GameWindow.GlassroadScrolllerUtcNow);
        var prevAssets = CorePaths.EffectiveAssetsProvider;
        var cacheDir = Directory.CreateTempSubdirectory("gr-scrolller-ttl-");
        var userMediaDir = Directory.CreateTempSubdirectory("gr-user-media-keep-");
        var emptyAssets = Directory.CreateTempSubdirectory("gr-empty-assets-ttl-");
        var tempDownloadDir = Directory.CreateTempSubdirectory("gr-dl-ttl-");
        var pools = new List<PicturePool>();
        try
        {
            var fakeNow = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            GameWindow.GlassroadScrolllerUtcNow = () => fakeNow;
            GameWindow.GlassroadScrolllerCacheDirOverride = () => cacheDir.FullName;
            CorePaths.EffectiveAssetsProvider = () => emptyAssets.FullName;
            GlassroadHostRules.LinuxHostOverride = false;
            GameWindow.GlassroadPoolFactory = cb => { var p = new PicturePool(cb); pools.Add(p); return p; };

            var userOwnedFile = Path.Combine(userMediaDir.FullName, "personal.jpg");
            File.WriteAllBytes(userOwnedFile, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            File.SetLastWriteTimeUtc(userOwnedFile, fakeNow.AddDays(-30));
            s.GlassroadMediaFolder = userMediaDir.FullName;

            var dlOld = Path.Combine(tempDownloadDir.FullName, "old.jpg");
            var dlYoung = Path.Combine(tempDownloadDir.FullName, "young.jpg");
            File.WriteAllBytes(dlOld, new byte[] { 1, 2, 3 });
            File.WriteAllBytes(dlYoung, new byte[] { 4, 5, 6 });

            var relOld = GameWindow.PersistScrolllerCacheFile(dlOld, "https://cdn.example/old.jpg", cacheDir.FullName)!;
            Assert.NotNull(relOld);

            // Re-persisting an existing entry at +20h must NOT extend its 24h lifetime!
            fakeNow = fakeNow.AddHours(20);
            Assert.Equal(relOld, GameWindow.PersistScrolllerCacheFile(dlOld, "https://cdn.example/old.jpg", cacheDir.FullName));
            var relYoung = GameWindow.PersistScrolllerCacheFile(dlYoung, "https://cdn.example/young.jpg", cacheDir.FullName)!;

            // At +25h: old.jpg is 25h old (expired), young.jpg is 5h old (fresh) -> boot sweep deletes only old.jpg!
            fakeNow = fakeNow.AddHours(5);
            ConditioningControlPanel.Avalonia.Platform.ScrolllerHead.SweepAll();
            Assert.False(File.Exists(Path.Combine(cacheDir.FullName, relOld)));
            Assert.True(File.Exists(Path.Combine(cacheDir.FullName, relYoung)));
            Assert.True(File.Exists(userOwnedFile));

            // Launch GameWindow with Scrolller on and empty GlassroadMediaFolder fallback
            s.GlassroadMediaFolder = null;
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode) =
                (true, "online", true, false, false);
            var w = GameWindow.Launch(GameWindow.GlassroadId)!;
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));

            w.HandleMessage("{\"type\":\"own-media-list\"}");
            Assert.True(System.Threading.SpinWait.SpinUntil(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return w.GlassroadOwnPending.IsCompleted;
            }, 10000));
            w.GlassroadOwnPending.GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();

            var initialPoolCount = pools.Count;
            Assert.Single((JArray)sent.Last(o => (string?)o["type"] == "own-media")["rows"]!);

            // Advance clock another +24h while session is open and trigger the running timer tick:
            // young.jpg expires, cache clears, feed/own-media clear expired URLs, and fresh pool repull starts!
            fakeNow = fakeNow.AddHours(24);
            w.OnGlassroadPicturesTimerTick();
            Dispatcher.UIThread.RunJobs();

            Assert.False(File.Exists(Path.Combine(cacheDir.FullName, relYoung)));
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
            Assert.Empty((JArray)sent.Last(o => (string?)o["type"] == "own-media")["rows"]!);
            Assert.True(pools.Count > initialPoolCount, "Expected fresh Scrolller pool repull after 24h expiry");

            // Fresh download snapshot repopulates both scrolller-feed and own-media so shaders/atlas rebuild!
            var freshDl = Path.Combine(tempDownloadDir.FullName, "reloaded.jpg");
            File.WriteAllBytes(freshDl, new byte[] { 7, 8, 9 });
            pools.Last().Snapshot(new GoonOnlineMedia.Snapshot("ready", pools.Last().Channels,
                new[] { new GoonOnlineMedia.Item("reloaded", "https://cdn.example/reloaded.jpg", freshDl) },
                Array.Empty<GoonOnlineMedia.Item>(), 1, 1));
            Dispatcher.UIThread.RunJobs();
            Assert.Single((JArray)sent.Last(o => (string?)o["type"] == "scrolller-feed")["rows"]!);
            Assert.Single((JArray)sent.Last(o => (string?)o["type"] == "own-media")["rows"]!);

            // User-owned media remains untouched even after ScrolllerHead.PurgeAll!
            s.GlassroadMediaFolder = userMediaDir.FullName;
            ConditioningControlPanel.Avalonia.Platform.ScrolllerHead.PurgeAll("test");
            Assert.True(File.Exists(userOwnedFile));
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.GlassroadPoolFactory = factory;
            GlassroadHostRules.LinuxHostOverride = oldHost;
            GameWindow.GlassroadScrolllerCacheDirOverride = oldCacheDir;
            GameWindow.GlassroadScrolllerUtcNow = oldNow;
            CorePaths.EffectiveAssetsProvider = prevAssets;
            (s.GlassroadPictures, s.MediaSource, s.RemoteMediaConsented, s.FypOnlineConsented, s.OfflineMode, s.GlassroadMediaFolder) = old;
            try { cacheDir.Delete(true); } catch { }
            try { userMediaDir.Delete(true); } catch { }
            try { emptyAssets.Delete(true); } catch { }
            try { tempDownloadDir.Delete(true); } catch { }
        }
    });

    [Fact]
    public void GlassroadPictures_ScrolllerManifestExpiredTimestampOverridesFresherFileMtime() => RunGlassroad("1", (_, _, _) =>
    {
        var (oldCacheDir, oldNow) = (GameWindow.GlassroadScrolllerCacheDirOverride, GameWindow.GlassroadScrolllerUtcNow);
        var cacheDir = Directory.CreateTempSubdirectory("gr-scrolller-manifest-");
        try
        {
            var fakeNow = new DateTime(2026, 12, 11, 16, 0, 0, DateTimeKind.Utc);
            GameWindow.GlassroadScrolllerCacheDirOverride = () => cacheDir.FullName;
            GameWindow.GlassroadScrolllerUtcNow = () => fakeNow;

            var cachedFile = Path.Combine(cacheDir.FullName, "copied_recently.jpg");
            File.WriteAllBytes(cachedFile, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            // Simulate a newer filesystem mtime (1h old), while manifest records download >24h ago.
            File.SetLastWriteTimeUtc(cachedFile, fakeNow.AddHours(-1));

            var manifest = new JObject
            {
                ["copied_recently.jpg"] = fakeNow.AddHours(-25).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            };
            File.WriteAllText(
                Path.Combine(cacheDir.FullName, GameWindow.GlassroadScrolllerIndexFile),
                manifest.ToString(Newtonsoft.Json.Formatting.None));

            int deleted = GameWindow.SweepExpiredGlassroadScrolllerCache();
            Assert.Equal(1, deleted);
            Assert.False(File.Exists(cachedFile));
        }
        finally
        {
            GameWindow.GlassroadScrolllerCacheDirOverride = oldCacheDir;
            GameWindow.GlassroadScrolllerUtcNow = oldNow;
            try { cacheDir.Delete(true); } catch { }
        }
    });
}
