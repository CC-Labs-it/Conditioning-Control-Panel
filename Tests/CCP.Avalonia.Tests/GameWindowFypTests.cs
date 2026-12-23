using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Skia;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.EmiDesk;
using ConditioningControlPanel.Services.Fyp.Online;
using ConditioningControlPanel.Services.Webcam;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The For You feed on the shared game host (WPF Services/Fyp/FypHostService.cs): ShowTab("fyp") opens it
/// behind OpenFypFeed's premium gate, panic closes it, and the page's frames run the Core FypRules. No network:
/// the remote batch and the sub probe are seams.</summary>
public sealed class GameWindowFypTests
{
    // WPF MainWindow.Lab.cs:250-255: a feed that throws on open names the failure instead of vanishing.
    [Fact]
    public Task AFeedThatFailsToOpenSaysWhy() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var owner = new Window();
        owner.Show();
        try
        {
            GameWindow.OpenFypFeed(() => throw new InvalidOperationException("webview gone"), owner);
            ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog? dialog = null;
            for (var i = 0; i < 200 && dialog is null; i++)
            {
                Dispatcher.UIThread.RunJobs();
                dialog = owner.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Dialogs.MessageDialog>().SingleOrDefault();
                if (dialog is null) await Task.Delay(10);
            }
            Assert.NotNull(dialog);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("fyp_open_failed_body", "webview gone"),
                dialog!.FindControl<TextBlock>("TxtMessage")!.Text);
            dialog.Close();
        }
        finally { owner.Close(); }
    });

    private static void Run(Action<MainShellWindow, string> body)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
            {
                // Same portable font setup as QuestsDepthTests; keep real Skia text measurement.
                var fonts = AppFonts.Options();
                var mappings = new Dictionary<string, FontFamily>(fonts.FontFamilyMappings!);
                mappings["Segoe UI"] = mappings["Segoe UI Black"] = new FontFamily(AppFonts.Inter);
                fonts.FontFamilyMappings = mappings;
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().With(fonts).UseSkia()
                    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            }
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            var s = CoreSettings.Current;
            s.Welcomed = true;
            s.HasAcceptedAgeVerification = true;
            s.WhatMovedCardShown = 1;   // P52/P76
            var root = Directory.CreateTempSubdirectory("fyp-host-").FullName;
            var lib = Directory.CreateDirectory(Path.Combine(root, "lib")).FullName;
            var server = new WebAssetServer(root);
            var (oldServer, oldPremium, oldDenied, oldAssets, oldXp) = (GameWindow.Server, CoreEntitlement.HasPremiumProvider,
                CoreEntitlement.ShowDeniedHandler, CorePaths.EffectiveAssetsProvider, CoreProgression.AddXPProvider);
            GameWindow.Server = () => server;
            CorePaths.EffectiveAssetsProvider = () => lib;
            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                body(shell, lib);
            }
            finally
            {
                GameWindow.CloseAllForPanic();
                shell.Close();
                (GameWindow.Server, CoreEntitlement.HasPremiumProvider, CoreEntitlement.ShowDeniedHandler) = (oldServer, oldPremium, oldDenied);
                (CorePaths.EffectiveAssetsProvider, CoreProgression.AddXPProvider) = (oldAssets, oldXp);
                CoreSettings.ServiceProvider = null;
                server.Dispose();
                Directory.Delete(root, true);
            }
        });
    }

    [Fact]
    public void ManifestUsesWarmVideoDurationCache() => Run((_, lib) =>
    {
        var overlay = typeof(ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay);
        var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var cacheField = overlay.GetField("_lengths", flags)!;
        var ownerField = overlay.GetField("_lengthsOwner", flags)!;
        var (previous, previousOwner) = (cacheField.GetValue(null), ownerField.GetValue(null));
        var cache = new VideoMetadataCache(null!);
        try
        {
            var videos = Directory.CreateDirectory(Path.Combine(lib, "videos"));
            var hit = Path.Combine(videos.FullName, "hit.mp4");
            var miss = Path.Combine(videos.FullName, "miss.mp4");
            File.WriteAllText(hit, "clip");
            File.WriteAllText(miss, "clip");
            cache.StoreDuration(hit, 12.5);
            cacheField.SetValue(null, cache);
            ownerField.SetValue(null, LibVlcAudio.Shared);   // keep the injected cache for the current engine
            var entries = ConditioningControlPanel.Services.Fyp.FypAssetManifest.Build(new());
            Assert.Equal(12500, entries.Single(e => e.Id == "videos/hit.mp4").DurationMs);
            Assert.Null(entries.Single(e => e.Id == "videos/miss.mp4").DurationMs);
        }
        finally
        {
            (typeof(VideoMetadataCache).GetField("_saveTimer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(cache) as Timer)?.Dispose();
            cacheField.SetValue(null, previous);
            ownerField.SetValue(null, previousOwner);
        }
    });

    [Fact]
    public void EmiMoments_FreshVisitRefocusAndClose() => Run((_, _) =>
    {
        var oldMoment = ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiTargets.Moment;
        var oldClock = GameWindow.FypUtcNow;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var moments = new List<(string, object?)>();
        ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiTargets.Moment = (name, context) => moments.Add((name, context));
        GameWindow.FypUtcNow = () => now;
        try
        {
            CoreEntitlement.HasPremiumProvider = () => true;
            var window = GameWindow.Launch("fyp")!;
            Assert.NotNull(window);
            Assert.Same(window, GameWindow.Launch("fyp"));
            Assert.Equal(new[] { "fypOpened" }, moments.Select(m => m.Item1));
            now = now.AddSeconds(185);
            window.Close();
            GameWindow.CloseAllForPanic();
            Assert.Equal(new[] { "fypOpened", "fypClosed" }, moments.Select(m => m.Item1));
            Assert.Equal(3, (int)JObject.FromObject(moments[1].Item2!)["minutes"]!);
            var server = GameWindow.Server;
            try
            {
                GameWindow.Server = () => throw new InvalidOperationException("setup failed");
                Assert.Throws<InvalidOperationException>(() => GameWindow.Launch("fyp"));
                GameWindow.CloseAllForPanic();
                Assert.Equal(new[] { "fypOpened", "fypClosed", "fypOpened", "fypClosed" }, moments.Select(m => m.Item1));
                Assert.Equal(0, (int)JObject.FromObject(moments[3].Item2!)["minutes"]!);
            }
            finally { GameWindow.Server = server; }
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiTargets.Moment = oldMoment;
            GameWindow.FypUtcNow = oldClock;
        }
    });

    [Fact]
    public void BrowserFailure_ClosesVisitOnce() => Run((_, _) =>
    {
        var oldMoment = ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiTargets.Moment;
        var moments = new List<string>();
        ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiTargets.Moment = (name, _) => moments.Add(name);
        try
        {
            CoreEntitlement.HasPremiumProvider = () => true;
            var window = GameWindow.Launch("fyp")!;
            window.Web.OnBrowserProcessFailed();
            Assert.False(GameWindow.IsAnyOpen());
            Assert.Equal(new[] { "fypOpened", "fypClosed" }, moments);
            window.Web.OnBrowserProcessFailed();
            GameWindow.CloseAllForPanic();
            Assert.False(GameWindow.IsAnyOpen());
            Assert.Equal(new[] { "fypOpened", "fypClosed" }, moments);
        }
        finally { ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiTargets.Moment = oldMoment; }
    });

    // WPF VideoService.cs:1982: the video host uses the same visible-feed predicate as Bubble Count.
    [Fact]
    public void MandatoryVideoHost_TracksVisibleFeed_AndPanicClearsIt() => Run((shell, _) =>
    {
        var host = global::ConditioningControlPanel.Avalonia.Views.Overlays.MandatoryVideoOverlay.Instance;
        Assert.False(host.FeedOwnsTheScreen);
        CoreEntitlement.HasPremiumProvider = () => true;
        shell.ShowTab("fyp");
        Dispatcher.UIThread.RunJobs();
        Assert.True(host.FeedOwnsTheScreen);
        GameWindow.CloseAllForPanic();
        Dispatcher.UIThread.RunJobs();
        Assert.False(host.FeedOwnsTheScreen);
    });

    /// <summary>WPF ShowTab("fyp") -> OpenFypFeed (MainWindow.Lab.cs:234), refused out loud; panic closes it (GameSurfaces.cs:56).</summary>
    [Fact]
    public void ShowTabFyp_IsGatedOpensTheFeed_AndPanicClosesIt() => Run((shell, _) =>
    {
        var denied = 0;
        CoreEntitlement.ShowDeniedHandler = _ => denied++;
        CoreEntitlement.HasPremiumProvider = () => false;
        shell.ShowTab("fyp");
        Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsAnyOpen());
        Assert.Equal(1, denied);
        CoreEntitlement.HasPremiumProvider = () => true;
        var score = EmiSuggester.ScoreOf("fyp");
        var tab = shell.CurrentTab;
        shell.ShowTab("fyp");
        Dispatcher.UIThread.RunJobs();
        Assert.True(GameWindow.IsAnyOpen());
        var w = GameWindow.Launch(GameWindow.FypId);   // focuses the live one
        Assert.NotNull(w);
        Assert.Equal(GameWindow.FypId, w!.Spec.Id);
        Assert.EndsWith("/fyp/index.html", w.PageUrl!.AbsolutePath);
        Assert.Equal(tab, shell.CurrentTab);                 // a window, not a tab
        PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsAnyOpen());
        Assert.True(EmiSuggester.ScoreOf("fyp") > score);   // WPF Launch NoteOpen("fyp")
        // The EMI door opens the feed itself (WPF EmiTargets.cs:215), not the panel.
        shell.Hide();
        ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk.EmiTargets.Find("fyp")!.Open();
        Dispatcher.UIThread.RunJobs();
        Assert.True(GameWindow.IsAnyOpen());
        Assert.False(shell.IsVisible);
    });

    /// <summary>WPF OnPageMessage: init on this window's asset gate, WPF's own ghost/eye refusals, clip XP.</summary>
    [Fact]
    public void Frames_InitRefusalsAndXp() => Run((_, lib) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        Directory.CreateDirectory(Path.Combine(lib, "videos"));
        File.WriteAllBytes(Path.Combine(lib, "videos", "clip.mp4"), new byte[] { 1 });
        CoreSettings.Current.FypEyeControl = true;
        var xp = new List<double>();
        CoreProgression.AddXPProvider = (amount, _) => xp.Add(amount);
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        w.FypConsent = () => Task.FromResult(false);   // the saved eye setting re-arms on ready; refuse it here
        Ready(w);
        Wait(w.FypEyeTask!);
        var init = sent[0];
        Assert.Equal("init", (string?)init["type"]);
        Assert.True((bool)init["settings"]!["eyeControl"]!);
        Assert.EndsWith("/ccp.assets/videos/clip.mp4", (string?)init["assets"]!.Single()["url"]);
        Assert.Equal(new Uri((string)init["assets"]![0]!["url"]!).Authority, w.PageUrl!.Authority);
        sent.Clear();
        var oldSupport = GameWindow.FypGhostSupport;   // pinned: the real verdict depends on the desktop
        GameWindow.FypGhostSupport = () => "unsupported";
        try { w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}"); }
        finally { GameWindow.FypGhostSupport = oldSupport; }
        Assert.Equal(new[] { "clickThrough", "ghost-unavailable" }, sent.Select(o => (string?)o["type"]));
        Assert.False((bool)sent[0]["on"]!);
        Assert.Equal("unsupported", (string?)sent[1]["reason"]);
        Assert.False(w.IsFypGhosted);
        sent.Clear();
        w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
        Wait(w.FypEyeTask!);
        Assert.False(CoreSettings.Current.FypEyeControl);
        Assert.Equal("eyeStatus", (string?)sent.Single()["type"]);
        Assert.False((bool)sent[0]["enabled"]!);
        Assert.Equal("consent", (string?)sent[0]["reason"]);
        w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"muted\",\"value\":true}");
        Assert.True(CoreSettings.Current.FypMuted);
        w.HandleMessage("{\"type\":\"clip-viewed\",\"segId\":\"videos/clip.mp4\"}");
        w.HandleMessage("{\"type\":\"attention-hit\"}");
        Assert.Equal(new[] { 5.0, 15.0 }, xp);
    });

    /// <summary>ccp-bugs#1703: only a file the server actually served earns a decode strike (FypMetaStore #562); a
    /// refused or missing one must not, or two failed sessions drop every library clip for good.</summary>
    [Fact]
    public void MediaError_StrikesOnlyServedFiles() => Run((_, lib) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        Directory.CreateDirectory(Path.Combine(lib, "videos"));
        File.WriteAllBytes(Path.Combine(lib, "videos", "bad.mp4"), new byte[] { 1 });
        var meta = Path.Combine(CorePaths.UserData, "fyp_meta.json");
        var oldMeta = File.Exists(meta) ? File.ReadAllText(meta) : null;
        var oldServer = GameWindow.Server;
        using var server = new WebAssetServer(Path.GetDirectoryName(lib)!) { AssetsRoot = () => lib, DisabledAssets = () => null };
        GameWindow.Server = () => server;
        try
        {
            File.Delete(meta);
            var w = GameWindow.Launch(GameWindow.FypId)!;
            Ready(w);
            w.HandleMessage("{\"type\":\"media-error\",\"id\":\"videos/bad.mp4\",\"code\":4}");
            w.HandleMessage("{\"type\":\"media-error\",\"id\":\"videos/refused.mp4\",\"code\":4}");
            var store = new ConditioningControlPanel.Services.Fyp.FypMetaStore();
            Assert.Equal(1, store.Get("videos/bad.mp4")?.FailStrikes);
            Assert.Null(store.Get("videos/refused.mp4"));
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            GameWindow.Server = oldServer;
            if (oldMeta == null) File.Delete(meta); else File.WriteAllText(meta, oldMeta);
        }
    });

    /// <summary>ccp-bugs#1703: beta 2 struck every linked library clip on a 404; the first feed open clears those
    /// strikes once so the clips come back, and a later strike still counts.</summary>
    [Fact]
    public void StaleBeta2Strikes_AreClearedOnce() => Run((_, lib) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        Directory.CreateDirectory(Path.Combine(lib, "videos"));
        File.WriteAllBytes(Path.Combine(lib, "videos", "struck.mp4"), new byte[] { 1 });
        var meta = Path.Combine(CorePaths.UserData, "fyp_meta.json");
        var marker = Path.Combine(CorePaths.UserData, GameWindow.FypStrikesClearedMarker);
        var oldMeta = File.Exists(meta) ? File.ReadAllText(meta) : null;
        var hadMarker = File.Exists(marker);
        try
        {
            Directory.CreateDirectory(CorePaths.UserData);
            File.Delete(marker);
            File.WriteAllText(meta, "{\"videos/struck.mp4\":{\"FailStrikes\":2}}");
            List<string?> Ids()
            {
                var w = GameWindow.Launch(GameWindow.FypId)!;
                var sent = new List<JObject>();
                w.Posted += json => sent.Add(JObject.Parse(json));
                Ready(w);
                GameWindow.CloseAllForPanic();
                return sent.First(o => (string?)o["type"] == "init")["assets"]!.Select(a => (string?)a["id"]).ToList();
            }
            Assert.Equal(new[] { "videos/struck.mp4" }, Ids());
            Assert.True(File.Exists(marker));
            File.WriteAllText(meta, "{\"videos/struck.mp4\":{\"FailStrikes\":2}}");   // a real strike-out after the reset
            Assert.Empty(Ids());
        }
        finally
        {
            GameWindow.CloseAllForPanic();
            if (oldMeta == null) File.Delete(meta); else File.WriteAllText(meta, oldMeta);
            if (!hadMarker) File.Delete(marker);
        }
    });

    /// <summary>WPF ServeRemoteBatch / ProbeCustomSub: no media without consent; a found sub is committed.</summary>
    [Fact]
    public void RemoteBatchNeedsConsent_ProbeCommits() => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        int fetches = 0;
        w.FypFetchOverride = _ =>
        {
            fetches++;
            var entry = new ConditioningControlPanel.Services.Fyp.FypAssetManifest.Entry { Id = "scrolller/a/1", Url = "https://cdn.invalid/1.mp4" };
            return Task.FromResult(new FypOnlineCoordinator.FeedBatch(new() { entry }, null, false, 7));
        };
        w.FypProbeOverride = (_, _) => Task.FromResult(new SubProbe { Ok = true, VideoCount = 9 });
        Wait(w.ServeFypRemoteBatch());
        Assert.Equal(0, fetches);                            // no consent: never asked
        var s = CoreSettings.Current;
        s.FypOnlineConsented = true;
        s.FypSource = "online";
        Wait(w.ServeFypRemoteBatch());
        Assert.Equal(1, fetches);
        Assert.Equal(new[] { "assets-append", "online-status" }, sent.Select(o => (string?)o["type"]));
        Assert.Equal(7, (int)sent[1]["poolTotal"]!);
        sent.Clear();
        w.HandleMessage("{\"type\":\"probe-sub\",\"sub\":\"hypnofeed\"}");
        Wait(w.FypLastProbe!);
        Assert.Equal(new[] { "sub-probe", "library" }, sent.Select(o => (string?)o["type"]));
        Assert.Contains("hypnofeed", s.FypOnlineCustomSubs);
    });

    [Fact]
    public void FileMenu_LocalClipOpensOrReveals_UnsafeAndMissingIdsAreRefused() => Run((_, lib) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var video = Directory.CreateDirectory(Path.Combine(lib, "videos")).FullName;
        var path = Path.Combine(video, "clip.mp4");
        File.WriteAllBytes(path, new byte[] { 1 });
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var targets = new List<string>();
        var oldShell = ExternalOpener.Shell;
        var oldSelect = ExternalOpener.SelectInFileManager;
        ExternalOpener.Shell = target => { targets.Add(target); return true; };
        ExternalOpener.SelectInFileManager = _ => false; // exercise the existing folder fallback
        try
        {
            w.HandleMessage("{\"type\":\"file-menu\",\"id\":\"videos/clip.mp4\"}");
            Dispatcher.UIThread.RunJobs();
            var menu = Assert.IsType<ContextMenu>(w.FypFileMenu);
            var items = menu.Items.Cast<MenuItem>().ToArray();
            Assert.Equal(new[] { ConditioningControlPanel.Localization.Loc.Get("fyp_menu_open_file"),
                ConditioningControlPanel.Localization.Loc.Get("fyp_menu_show_in_folder") }, items.Select(x => x.Header));
            // Optional visual evidence of the real popup, which render-all's default window sample cannot show.
            if (Environment.GetEnvironmentVariable("CCP_FYP_MENU_RENDER") is { Length: > 0 } proof)
            {
                using var bitmap = new RenderTargetBitmap(new PixelSize(
                    (int)Math.Ceiling(menu.Bounds.Width), (int)Math.Ceiling(menu.Bounds.Height)));
                bitmap.Render(menu);
                bitmap.Save(proof);
            }
            items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(w.FypLastReveal!);
            Assert.Equal(new[] { path, video }, targets);
            File.Delete(path);
            items[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal(2, targets.Count); // deleted between menu creation and click
            foreach (var id in new[] { "videos/missing.mp4", "videos/run.exe", "../outside.mp4", "scrolller/a/1" })
            {
                w.HandleMessage(new JObject { ["type"] = "file-menu", ["id"] = id }.ToString());
                Dispatcher.UIThread.RunJobs();
                Assert.Null(w.FypFileMenu);
            }
            w.HandleMessage("{\"type\":\"file-menu\",\"id\":\"videos/clip.mp4\"}");
            Assert.Null(w.FypFileMenu);
            File.WriteAllBytes(path, new byte[] { 1 });
            w.HandleMessage("{\"type\":\"file-menu\",\"id\":\"videos/clip.mp4\"}");
            var lastMenu = Assert.IsType<ContextMenu>(w.FypFileMenu);
            Assert.True(lastMenu.IsOpen);
            GameWindow.CloseAllForPanic();
            Assert.False(lastMenu.IsOpen);
            Assert.Null(w.FypFileMenu);
        }
        finally { ExternalOpener.Shell = oldShell; ExternalOpener.SelectInFileManager = oldSelect; }
    });

    [Fact]
    public void FileMenu_RevealSelectsTheFile_AndHandlesMissingFileOrFileManager() => Run((_, lib) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var dir = Directory.CreateDirectory(Path.Combine(lib, "videos")).FullName;
        var path = Path.Combine(dir, "a clip.mp4");
        File.WriteAllBytes(path, new byte[] { 1 });
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var selected = new List<string>();
        var opened = new List<string>();
        var (oldShell, oldSelect) = (ExternalOpener.Shell, ExternalOpener.SelectInFileManager);
        var selects = true;
        ExternalOpener.Shell = target => { opened.Add(target); return true; };
        ExternalOpener.SelectInFileManager = target => { selected.Add(target); return selects; };
        try
        {
            w.HandleMessage("{\"type\":\"file-menu\",\"id\":\"videos/a clip.mp4\"}");
            var menu = Assert.IsType<ContextMenu>(w.FypFileMenu);
            var reveal = menu.Items.Cast<MenuItem>().Last();
            reveal.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(w.FypLastReveal!);
            Assert.Equal(new[] { path }, selected);
            Assert.Empty(opened);

            selects = false; // FileManager1 is unavailable
            reveal.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(w.FypLastReveal!);
            Assert.Equal(new[] { path, path }, selected);
            Assert.Equal(new[] { dir }, opened);

            File.Delete(path); // it disappeared after the menu opened, as in WPF's fallback
            reveal.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(w.FypLastReveal!);
            Assert.Equal(new[] { path, path }, selected);
            Assert.Equal(new[] { dir, dir }, opened);
        }
        finally { (ExternalOpener.Shell, ExternalOpener.SelectInFileManager) = (oldShell, oldSelect); }
    });

    [Fact]
    public void FileMenu_PanicClosesFeedWhileRevealIsPending() => Run((shell, lib) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var dir = Directory.CreateDirectory(Path.Combine(lib, "videos")).FullName;
        var path = Path.Combine(dir, "clip.mp4");
        File.WriteAllBytes(path, new byte[] { 1 });
        var w = GameWindow.Launch(GameWindow.FypId)!;
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var oldSelect = ExternalOpener.SelectInFileManager;
        ExternalOpener.SelectInFileManager = _ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(15)); // A broken synchronous click must still fail rather than hang.
            return true;
        };
        try
        {
            w.HandleMessage("{\"type\":\"file-menu\",\"id\":\"videos/clip.mp4\"}");
            var menu = Assert.IsType<ContextMenu>(w.FypFileMenu);
            menu.Items.Cast<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var reveal = Assert.IsAssignableFrom<Task>(w.FypLastReveal);
            Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
            Assert.False(reveal.IsCompleted); // the file manager is still waiting
            PanicSurfaces.All.Single(x => x.Id == "games").Stop(shell);
            Assert.False(GameWindow.IsAnyOpen());
            Assert.False(menu.IsOpen);
            Assert.False(reveal.IsCompleted); // panic did not wait for selection
        }
        finally
        {
            release.Set();
            try { if (w.FypLastReveal is { } reveal) Wait(reveal); }
            finally { ExternalOpener.SelectInFileManager = oldSelect; }
        }
    });

    /// <summary>WPF FypHostService.cs:73,349-354: fresh counts only ids new to the page, so a spent/away batch of
    /// cached files the page already holds does not reset its dry ladder; the files are still appended.</summary>
    [Theory]
    [InlineData("spent")]
    [InlineData("away")]
    public void RemoteBatchCountsOnlyIdsNewToThePage(string reason) => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var s = CoreSettings.Current;
        s.FypOnlineConsented = true;
        s.FypSource = "online";
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        var ids = new[] { "scrolller/a/1" };
        w.FypFetchOverride = _ => Task.FromResult(new FypOnlineCoordinator.FeedBatch(
            ids.Select(id => new ConditioningControlPanel.Services.Fyp.FypAssetManifest.Entry { Id = id, Url = "https://cdn.invalid/" + id }).ToList(),
            reason, true, 3));
        int Fresh() => (int)sent.Last(o => (string?)o["type"] == "online-status")["fresh"]!;

        Wait(w.ServeFypRemoteBatch());
        Assert.Equal(1, Fresh());
        sent.Clear();
        Wait(w.ServeFypRemoteBatch());                       // the same cached post again
        Assert.Equal(new[] { "assets-append", "online-status" }, sent.Select(o => (string?)o["type"]));
        Assert.Equal(0, Fresh());
        Assert.Equal(0, (int)sent[1]["added"]!);
        ids = new[] { "scrolller/a/1", "scrolller/a/2" };
        Wait(w.ServeFypRemoteBatch());
        Assert.Equal(1, Fresh());                            // only the new one
        Assert.Equal(reason, (string?)sent.Last()["error"]);
        Assert.True((bool)sent.Last()["dry"]!);
        sent.Clear();
        ids = Array.Empty<string>();
        Wait(w.ServeFypRemoteBatch());
        Assert.Equal("online-status", (string?)sent.Single()["type"]);
        Assert.Equal(0, Fresh());
        w.Close();
        var next = GameWindow.Launch(GameWindow.FypId)!;
        next.Posted += json => sent.Add(JObject.Parse(json));
        ids = new[] { "scrolller/a/1" };
        next.FypFetchOverride = w.FypFetchOverride;
        sent.Clear();
        Wait(next.ServeFypRemoteBatch());
        Assert.Equal(1, Fresh());                            // a new feed starts empty
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Eyes_ConsentGesturesCalibrationAndPanic_OnlyStopOwnedCamera(bool alreadyRunning) => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        bool running = alreadyRunning;
        int starts = 0, stops = 0, calibrations = 0;
        w.FypConsent = () => Task.FromResult(true);
        w.FypCameraRunning = () => running;
        w.FypStartCamera = () => { starts++; running = true; return Task.FromResult(true); };
        w.FypStopCamera = () => { stops++; running = false; return Task.CompletedTask; };
        w.FypCalibration = () => { calibrations++; return Task.CompletedTask; };
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
        Wait(w.FypEyeTask!);
        Assert.Equal(alreadyRunning ? 0 : 1, starts);
        Assert.True((bool)sent.Last()["running"]!);
        WebcamTracker.Instance.RaiseBlinkForTest();
        Assert.Equal("blink", (string?)sent.Last()["type"]);
        w.FypEyesClosed();
        Assert.Equal("eyesClosed", (string?)sent.Last()["type"]);
        w.HandleMessage("{\"type\":\"calibrate\"}");
        Wait(w.FypEyeTask!);
        Assert.Equal(1, calibrations);
        PanicSurfaces.All.Single(x => x.Id == "games").Stop(null);
        Assert.Equal(alreadyRunning ? 0 : 1, stops);
        var count = sent.Count;
        WebcamTracker.Instance.RaiseBlinkForTest();
        w.FypEyesClosed();
        Assert.Equal(count, sent.Count);
        CoreSettings.Current.FypEyeControl = false;
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Eyes_ReenableWaitsForDelayedStop_EvenAfterReopen(bool reopen) => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var stop = new TaskCompletionSource<bool>();
        bool running = false;
        int starts = 0, stops = 0;
        async Task StopCamera()
        {
            stops++;
            await stop.Task;
            running = false;
        }
        void Configure(GameWindow window)
        {
            window.FypConsent = () => Task.FromResult(true);
            window.FypCameraRunning = () => running;
            window.FypStartCamera = () => { starts++; running = true; return Task.FromResult(true); };
            window.FypStopCamera = StopCamera;
        }
        Configure(w);
        w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
        Wait(w.FypEyeTask!);
        try
        {
            if (reopen)
            {
                w.Close();
                w = GameWindow.Launch(GameWindow.FypId)!;
                Configure(w);
            }
            else w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":false}");
            Assert.Equal(1, stops);
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
            Dispatcher.UIThread.RunJobs();
            Assert.False(w.FypEyeTask!.IsCompleted); // the old camera still reports running
            WebcamTracker.Instance.RaiseBlinkForTest();
            Assert.DoesNotContain(sent, frame => (string?)frame["type"] == "blink");
            Assert.Equal(1, starts);
            stop.SetResult(true);
            Wait(w.FypEyeTask!);
            Assert.Equal(2, starts);
            Assert.True(running);
            WebcamTracker.Instance.RaiseBlinkForTest();
            Assert.Equal("blink", (string?)sent.Last()["type"]);
        }
        finally
        {
            stop.TrySetResult(true);
            Wait(w.FypEyeTask!);
            w.Close();
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Eyes_ReopenDuringStartup_WaitsForStartupAndCleanup(bool firstStarts) => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var first = new TaskCompletionSource<bool>();
        var stop = new TaskCompletionSource<bool>();
        bool busy = false, running = false;
        int starts = 0, stops = 0;
        async Task<bool> StartCamera()
        {
            starts++;
            if (busy) return false; // WebcamTracker.Start refuses a second start while busy.
            if (starts == 1)
            {
                busy = true;
                try { running = await first.Task; }
                finally { busy = false; }
            }
            else running = true;
            return running;
        }
        async Task StopCamera()
        {
            stops++;
            await stop.Task;
            running = false;
        }
        void Configure(GameWindow window)
        {
            window.FypConsent = () => Task.FromResult(true);
            window.FypCameraRunning = () => running;
            window.FypStartCamera = StartCamera;
            window.FypStopCamera = StopCamera;
        }
        var old = GameWindow.Launch(GameWindow.FypId)!;
        Configure(old);
        old.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
        Dispatcher.UIThread.RunJobs();
        Assert.True(busy);
        old.Close();
        var current = GameWindow.Launch(GameWindow.FypId)!;
        Configure(current);
        var sent = new List<JObject>();
        current.Posted += json => sent.Add(JObject.Parse(json));
        Ready(current); // saved eye setting re-arms the new visit
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, starts);
            Assert.True(CoreSettings.Current.FypEyeControl);
            Assert.False(current.FypEyeTask!.IsCompleted);
            first.SetResult(firstStarts);
            Dispatcher.UIThread.RunJobs();
            if (firstStarts)
            {
                Assert.Equal(1, stops);
                Assert.Equal(1, starts);
                Assert.False(current.FypEyeTask.IsCompleted);
            }
            stop.SetResult(true);
            Wait(old.FypEyeTask!);
            Wait(current.FypEyeTask);
            Assert.Equal(2, starts);
            Assert.Equal(firstStarts ? 1 : 0, stops);
            Assert.True(running);
            Assert.True(CoreSettings.Current.FypEyeControl);
            sent.Clear();
            WebcamTracker.Instance.RaiseBlinkForTest();
            Assert.Equal("blink", (string?)Assert.Single(sent)["type"]);
        }
        finally
        {
            first.TrySetResult(firstStarts);
            stop.TrySetResult(true);
            Wait(old.FypEyeTask!);
            Wait(current.FypEyeTask!);
            current.Close();
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Eyes_ClosingOrDisablingDuringCameraStart_ReleasesLateCamera(bool close) => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var start = new TaskCompletionSource<bool>();
        int stops = 0;
        w.FypConsent = () => Task.FromResult(true);
        w.FypCameraRunning = () => false;
        w.FypStartCamera = () => start.Task;
        w.FypStopCamera = () => { stops++; return Task.CompletedTask; };
        w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
        Dispatcher.UIThread.RunJobs();
        if (close) w.Close();
        else w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":false}");
        start.SetResult(true);
        Wait(w.FypEyeTask!);
        Assert.Equal(1, stops);
        CoreSettings.Current.FypEyeControl = false;
    });

    [Fact]
    public void Eyes_ReenableDuringLateCameraCleanup_IsNotLost() => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        var start = new TaskCompletionSource<bool>();
        var stop = new TaskCompletionSource<bool>();
        bool running = false;
        int starts = 0;
        w.FypConsent = () => Task.FromResult(true);
        w.FypCameraRunning = () => running;
        w.FypStartCamera = async () => { starts++; running = starts > 1 || await start.Task; return running; };
        w.FypStopCamera = async () => { await stop.Task; running = false; };
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
        var first = w.FypEyeTask!;
        try
        {
            Dispatcher.UIThread.RunJobs();
            w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":false}");
            start.SetResult(true);                 // late start: the cleanup stop is now pending
            Dispatcher.UIThread.RunJobs();
            Assert.False(first.IsCompleted);
            w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
            stop.SetResult(true);
            Wait(first);
            Wait(w.FypEyeTask!);
            Assert.Equal(2, starts);
            Assert.True(running);
            Assert.True(CoreSettings.Current.FypEyeControl);
            sent.Clear();
            WebcamTracker.Instance.RaiseBlinkForTest();
            Assert.Equal("blink", (string?)Assert.Single(sent)["type"]);
        }
        finally
        {
            start.TrySetResult(true);
            stop.TrySetResult(true);
            Wait(first);
            Wait(w.FypEyeTask!);
            w.Close();
            CoreSettings.Current.FypEyeControl = false;
        }
    });

    [Fact]
    public void Eyes_CalibrationExitsGhostAndDoesNotRunAfterClose() => Run((_, _) =>
    {
        var old = (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity,
            GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror);
        GameWindow.FypGhostSupport = () => null;
        GameWindow.FypGhostClickThrough = (_, _) => true;
        GameWindow.FypGhostOpacity = (_, _) => true;
        GameWindow.FypGhostButtonConfigure = (_, _, passive) => passive;
        GameWindow.FypGhostMirror = null;
        try
        {
            CoreEntitlement.HasPremiumProvider = () => true;
            var w = GameWindow.Launch(GameWindow.FypId)!;
            w.FypCameraRunning = () => true;
            int calls = 0;
            bool ghostAtCalibration = true;
            w.FypCalibration = () => { calls++; ghostAtCalibration = w.IsFypGhosted; return Task.CompletedTask; };
            w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"clickThrough\",\"value\":true}");
            Assert.True(w.IsFypGhosted);
            w.HandleMessage("{\"type\":\"calibrate\"}");
            Wait(w.FypEyeTask!);
            Assert.Equal(1, calls);
            Assert.False(ghostAtCalibration);
            w.HandleMessage("{\"type\":\"calibrate\"}");
            var pending = w.FypEyeTask!;
            w.Close();
            Wait(pending);
            Assert.Equal(1, calls);
        }
        finally
        {
            (GameWindow.FypGhostSupport, GameWindow.FypGhostClickThrough, GameWindow.FypGhostOpacity,
                GameWindow.FypGhostButtonConfigure, GameWindow.FypGhostMirror) = old;
        }
    });

    [Fact]
    public void Eyes_StartFailureResetsSetting_AndCalibrationNeedsCamera() => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        w.FypConsent = () => Task.FromResult(true);
        w.FypCameraRunning = () => false;
        w.FypStartCamera = () => Task.FromResult(false);
        int calibrations = 0;
        w.FypCalibration = () => { calibrations++; return Task.CompletedTask; };
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
        Wait(w.FypEyeTask!);
        Assert.False(CoreSettings.Current.FypEyeControl);
        Assert.Equal("starting", (string?)sent.First()["reason"]);
        Assert.Equal("no-camera", (string?)sent.Last()["reason"]);
        w.HandleMessage("{\"type\":\"calibrate\"}");
        Wait(w.FypEyeTask!);
        Assert.Equal(0, calibrations);
    });

    [Fact]
    public void Eyes_GazeNeedsModeAndCalibration_AndCoalescesToTenHz() => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        w.FypConsent = () => Task.FromResult(true);
        w.FypCameraRunning = () => true;
        var now = DateTime.UtcNow;
        w.FypEyeClock = () => now;
        var camera = WebcamTracker.Instance;
        var before = camera.Calibration;
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        try
        {
            camera.Calibration = null;
            w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":true}");
            Wait(w.FypEyeTask!);
            sent.Clear();
            CoreSettings.Current.FypEyeGaze = true;
            w.FypGaze(new Point(10, 10));
            Assert.Empty(sent);
            camera.Calibration = new WebcamCalibrationData { MonitorBounds = new MonitorBoundsRecord() };
            w.FypGaze(new Point(10, 10));
            w.FypGaze(new Point(20, 20));
            Assert.Single(sent);
            now = now.AddMilliseconds(100);
            w.FypGaze(new Point(-10000, -10000));
            Assert.Equal(2, sent.Count);
            Assert.False((bool)sent.Last()["inside"]!);
            Assert.Equal(0, (double)sent.Last()["x"]!);
            CoreSettings.Current.FypEyeGaze = false;
            now = now.AddMilliseconds(100);
            w.FypGaze(new Point(20, 20));
            Assert.Equal(2, sent.Count);
            w.HandleMessage("{\"type\":\"settings-changed\",\"key\":\"eyeControl\",\"value\":false}");
            sent.Clear();
            WebcamTracker.Instance.RaiseBlinkForTest();
            Assert.Empty(sent);
        }
        finally { camera.Calibration = before; CoreSettings.Current.FypEyeControl = false; }
    });

    [Fact]
    public void Eyes_SavedSettingRearmsOnReady_WithoutDuplicateGestures() => Run((_, _) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        var w = GameWindow.Launch(GameWindow.FypId)!;
        w.FypConsent = () => Task.FromResult(true);
        w.FypCameraRunning = () => true;
        CoreSettings.Current.FypEyeControl = true;
        var sent = new List<JObject>();
        w.Posted += json => sent.Add(JObject.Parse(json));
        Ready(w);
        Wait(w.FypEyeTask!);
        Assert.True((bool)sent.First()["settings"]!["eyeControl"]!);
        Ready(w);
        Wait(w.FypEyeTask!);
        sent.Clear();
        WebcamTracker.Instance.RaiseBlinkForTest();
        Assert.Single(sent);
        Assert.Equal("blink", (string?)sent.Single()["type"]);
        CoreSettings.Current.FypEyeControl = false;
    });

    /// <summary>A big or slow library is read in the background: the app stays usable, a page that reloads meanwhile gets
    /// one init before anything else, and a feed closed meanwhile gets none.</summary>
    [Fact]
    public void SlowLibrary_NeverHoldsTheApp() => Run((_, lib) =>
    {
        CoreEntitlement.HasPremiumProvider = () => true;
        Directory.CreateDirectory(Path.Combine(lib, "videos"));
        File.WriteAllBytes(Path.Combine(lib, "videos", "slow.mp4"), new byte[] { 1 });
        using var gate = new ManualResetEventSlim();
        var old = ConditioningControlPanel.Services.Fyp.FypAssetManifest.DurationProvider;
        ConditioningControlPanel.Services.Fyp.FypAssetManifest.DurationProvider = _ => { gate.Wait(TimeSpan.FromSeconds(5)); return null; };
        try
        {
            var w = GameWindow.Launch(GameWindow.FypId)!;
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            var clock = System.Diagnostics.Stopwatch.StartNew();
            w.HandleMessage("{\"type\":\"ready\"}");
            var first = w.FypInitTask!;
            w.HandleMessage("{\"type\":\"ready\"}");
            var second = w.FypInitTask!;
            Dispatcher.UIThread.RunJobs();
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(4), $"the app was held for {clock.Elapsed}");
            Assert.Empty(sent);
            gate.Set();
            Wait(first);
            Wait(second);
            Assert.Equal("videos/slow.mp4", (string?)Assert.Single(sent, o => (string?)o["type"] == "init")["assets"]!.Single()["id"]);

            // The page reloads with a batch and a probe on their way: it has no feed to put them in before its library.
            gate.Reset();
            sent.Clear();
            CoreSettings.Current.FypOnlineConsented = true;
            CoreSettings.Current.FypSource = "online";
            w.FypFetchOverride = _ => Task.FromResult(new FypOnlineCoordinator.FeedBatch(
                new List<ConditioningControlPanel.Services.Fyp.FypAssetManifest.Entry> { new() { Id = "scrolller/a/1", Url = "https://cdn.invalid/1" } }, "", false, 1));
            w.HandleMessage("{\"type\":\"ready\"}");
            var batch = w.ServeFypRemoteBatch();
            for (var i = 0; i < 20; i++) { Thread.Sleep(10); Dispatcher.UIThread.RunJobs(); }
            Assert.Empty(sent);
            gate.Set();
            Wait(batch);
            Assert.Equal(new[] { "init", "assets-append", "online-status" }, sent.Select(o => (string?)o["type"]));

            // Closed during the scan: no init, and the saved eye setting must not start the camera afterwards.
            gate.Reset();
            sent.Clear();
            CoreSettings.Current.FypEyeControl = true;
            w.FypConsent = () => Task.FromResult(false);
            Assert.Null(w.FypEyeTask);
            w.HandleMessage("{\"type\":\"ready\"}");
            var closed = w.FypInitTask!;
            w.Close();
            gate.Set();
            Wait(closed);
            Assert.Empty(sent);
            Assert.Null(w.FypEyeTask);
        }
        finally
        {
            gate.Set();
            ConditioningControlPanel.Services.Fyp.FypAssetManifest.DurationProvider = old;
        }
    });

    /// <summary>The page says ready and gets its library.</summary>
    private static void Ready(GameWindow w)
    {
        w.HandleMessage("{\"type\":\"ready\"}");
        Wait(w.FypInitTask!);
    }

    private static void Wait(Task t)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!t.IsCompleted && DateTime.UtcNow < until) Dispatcher.UIThread.RunJobs();
        Assert.True(t.IsCompletedSuccessfully);
        Dispatcher.UIThread.RunJobs();
    }
}
