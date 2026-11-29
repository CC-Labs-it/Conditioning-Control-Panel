using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.PrizeCounter;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

/// <summary>Row pc-1124-40: Core ICounterSurface transport seam and GameWindow.PrizeCounter over any surface.</summary>
public sealed class CounterSurfaceTests
{
    private const string SheetUrl = "https://ccp.game/prizecounter/sheet.html";

    private static void Platform()
    {
        if (Application.Current is null)
            AppBuilder.Configure<AvApp>().WithInterFont().With(AppFonts.Options()).ConfigureFonts(AppFonts.Register)
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
    }

    private sealed class FakeSurface : ICounterSurface
    {
        public object? Window { get; set; }
        public bool IsReady { get; set; }
        public bool IsForeground { get; set; }
        public readonly List<string> Urls = new();
        public readonly List<JObject> Posted = new();
        public readonly List<bool> Closes = new();
        public int Focuses;
        public Action? LastReady, OnNavigate;
        public Action<JObject>? LastMessage;

        public void NavigatePage(string url, Action ready, Action<JObject> message)
        { Urls.Add(url); IsReady = false; LastReady = ready; LastMessage = message; OnNavigate?.Invoke(); }
        public void Post(object msg) => Posted.Add(JObject.FromObject(msg));
        public void FocusWeb() => Focuses++;
        public void Close(bool animate) { Closes.Add(animate); IsReady = false; IsForeground = false; }
        public void FireReady() { IsReady = true; LastReady?.Invoke(); }
        public void FireMessage(string json) => LastMessage?.Invoke(JObject.Parse(json));
    }

    private sealed class BuyWire : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true,\"sp\":75}") });
    }

    private static JObject AwaitReply(List<JObject> posted, string reqId)
    {
        for (var until = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < until; Thread.Sleep(10), Dispatcher.UIThread.RunJobs())
            if (posted.FirstOrDefault(o => (string?)o["type"] == "reply" && (string?)o["reqId"] == reqId) is { } r) return (JObject)r["body"]!;
        throw new TimeoutException("no reply for " + reqId);
    }

    private static void RunSeams(Action<MainShellWindow> body) => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var s = CoreSettings.Current;
        var (f, h, b, si, w, sec) = (GameWindow.CounterSurfaceFactory, GameWindow.CounterHttp, GameWindow.CounterServerBase, GameWindow.CounterSignIn, GameWindow.CounterWearProfile, CoreSecrets.RetrieveProvider);
        var (id, sp, key, en, off) = (s.UnifiedId, s.SkillPoints, s.PanicKey, s.PanicKeyEnabled, s.OfflineMode);
        var shell = new MainShellWindow { Width = 1200, Height = 800 };
        try
        {
            GameWindow.CounterHttp = () => new HttpClient(new BuyWire());
            GameWindow.CounterServerBase = () => "http://shop.test";
            CoreSecrets.RetrieveProvider = n => n == CoreSecrets.AuthToken ? "tok" : null;
            GameWindow.CounterSignIn = _ => Task.CompletedTask;
            s.OfflineMode = false;
            body(shell);
        }
        finally
        {
            GameWindow.CloseAllForPanic(); Dispatcher.UIThread.RunJobs(); shell.Close();
            (GameWindow.CounterSurfaceFactory, GameWindow.CounterHttp, GameWindow.CounterServerBase, GameWindow.CounterSignIn, GameWindow.CounterWearProfile, CoreSecrets.RetrieveProvider) = (f, h, b, si, w, sec);
            (s.UnifiedId, s.SkillPoints, s.PanicKey, s.PanicKeyEnabled, s.OfflineMode) = (id, sp, key, en, off);
        }
    });

    [Fact]
    public void FakeSurface_Lifecycle_Relay_Wallet_Wear_And_TabReload() => RunSeams(_ =>
    {
        var s = CoreSettings.Current;
        (s.UnifiedId, s.SkillPoints) = ("acct-1", 100);
        var surface = new FakeSurface();
        GameWindow.CounterSurfaceFactory = (_, _) => (surface, SheetUrl);
        GameWindow.CounterWearProfile = id => id == "profile.frame.lace";
        var closed = new List<string>();

        Assert.Null(GameWindow.LaunchPrizeCounter("glassroad", "kart", closed.Add));
        Assert.True(GameWindow.IsCounterActive && !GameWindow.IsCounterReady);
        Assert.Equal(new[] { SheetUrl }, surface.Urls); Assert.Equal(1, surface.Focuses);

        surface.FireReady();
        Assert.True(GameWindow.IsCounterReady);
        var init = Assert.Single(surface.Posted, o => (string?)o["type"] == "init");
        Assert.Equal(("glassroad", "kart", "acct-1"), ((string?)init["from"], (string?)init["tab"], (string?)init["identity"]!["unifiedId"]));

        // request -> relay reply + receipt adoption, then wallet frame check
        surface.FireMessage("{\"type\":\"request\",\"reqId\":\"b1\",\"op\":\"shop-buy\",\"idem\":\"i1\",\"body\":{\"itemId\":\"kart.y\"}}");
        Assert.True((bool)AwaitReply(surface.Posted, "b1")["ok"]!); Dispatcher.UIThread.RunJobs();
        Assert.Equal(75, s.SkillPoints);
        s.SkillPoints = 100;
        surface.FireMessage("{\"type\":\"wallet\",\"sp\":999}"); Dispatcher.UIThread.RunJobs();
        Assert.Equal(100, s.SkillPoints);
        surface.FireMessage("{\"type\":\"wallet\",\"sp\":75}"); Dispatcher.UIThread.RunJobs();
        Assert.Equal(75, s.SkillPoints);

        // wear -> CounterWearProfile + worn frame
        surface.FireMessage("{\"type\":\"wear\",\"id\":\"profile.frame.lace\"}"); Dispatcher.UIThread.RunJobs();
        var worn = surface.Posted.Last(o => (string?)o["type"] == "worn");
        Assert.Equal(("profile.frame.lace", true), ((string?)worn["id"], (bool)worn["ok"]!));

        // no tab change focuses only; new tab reloads and ignores stale callbacks
        GameWindow.LaunchPrizeCounter("wallet", null);
        Assert.Single(surface.Urls); Assert.Equal(2, surface.Focuses);
        var stale = surface.LastMessage!;
        GameWindow.LaunchPrizeCounter("", "chess", r => closed.Add("second:" + r));
        Assert.Equal(2, surface.Urls.Count); Assert.Equal(3, surface.Focuses); Assert.False(GameWindow.IsCounterReady);
        surface.Posted.Clear();
        stale(JObject.Parse("{\"type\":\"close\",\"reason\":\"back\"}"));
        Assert.True(GameWindow.IsCounterActive);
        surface.FireReady();
        var init2 = Assert.Single(surface.Posted, o => (string?)o["type"] == "init");
        Assert.Equal(("glassroad", "chess"), ((string?)init2["from"], (string?)init2["tab"]));

        GameWindow.CloseCounterFor(PrizeCounterRules.CloseBack);
        Assert.Equal(new[] { "back", "second:back" }, closed);
    });

    [Fact]
    public void FakeSurface_SignIn_OwnerWindow_Reload_And_StaleRaceGuard() => RunSeams(_ =>
    {
        var s = CoreSettings.Current;
        s.UnifiedId = null;
        var ownerWin = new Window();
        var s1 = new FakeSurface { Window = ownerWin };
        var s2 = new FakeSurface { Window = ownerWin };
        var tcs1 = new TaskCompletionSource();
        var tcs2 = new TaskCompletionSource();
        var owners = new List<Window?>();
        int signInCalls = 0;
        GameWindow.CounterSignIn = owner => { owners.Add(owner); return ++signInCalls == 1 ? tcs1.Task : tcs2.Task; };
        try
        {
            // Counter 1 starts sign-in, then closes while dialog is pending.
            GameWindow.CounterSurfaceFactory = (_, _) => (s1, SheetUrl);
            GameWindow.LaunchPrizeCounter("wallet"); s1.FireReady();
            s1.FireMessage("{\"type\":\"signin\"}"); Dispatcher.UIThread.RunJobs();
            Assert.Same(ownerWin, Assert.Single(owners));
            GameWindow.CloseCounterFor(PrizeCounterRules.CloseBack);

            // Counter 2 opens and starts its own sign-in while counter 1's sign-in is still pending.
            GameWindow.CounterSurfaceFactory = (_, _) => (s2, SheetUrl);
            GameWindow.LaunchPrizeCounter("wallet"); s2.FireReady(); s2.Posted.Clear();
            s2.FireMessage("{\"type\":\"signin\"}"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, signInCalls);

            // Stale counter 1 sign-in completes with a new account: must neither reload counter 2 nor clear its sign-in lock.
            s.UnifiedId = "acct-signed";
            tcs1.SetResult(); Dispatcher.UIThread.RunJobs();
            Assert.Single(s2.Urls);
            s2.FireMessage("{\"type\":\"signin\"}"); Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, signInCalls);

            // Counter 2's own sign-in completes: reloads counter 2 and pins the new account.
            tcs2.SetResult(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, s2.Urls.Count); Assert.False(GameWindow.IsCounterReady); Assert.True(s2.Focuses >= 2);
            s2.FireReady();
            Assert.Equal("acct-signed", (string?)Assert.Single(s2.Posted, o => (string?)o["type"] == "init")["identity"]!["unifiedId"]);
        }
        finally { tcs1.TrySetResult(); tcs2.TrySetResult(); ownerWin.Close(); }
    });

    [Fact]
    public void FakeSurface_KeptEscape_Panic_AnimateFlags_And_PbpDetach() => RunSeams(shell =>
    {
        (CoreSettings.Current.PanicKey, CoreSettings.Current.PanicKeyEnabled) = ("Escape", true);
        FakeSurface Launch(Action<string>? onClosed = null, bool fg = false)
        {
            var f = new FakeSurface { IsForeground = fg };
            GameWindow.CounterSurfaceFactory = (_, _) => (f, SheetUrl);
            GameWindow.LaunchPrizeCounter("wallet", null, onClosed); f.FireReady();
            return f;
        }

        // First Escape kept as back; second inside 2 s panics (animate: false).
        var heard = new List<string>();
        var sEsc = Launch(heard.Add, fg: true); sEsc.Posted.Clear();
        int f0 = sEsc.Focuses;
        Assert.True(GameWindow.IsCounterInFront && GameWindow.IsCounterReady && PanicSurfaces.AnyOwnsTheScreen());
        var t0 = new DateTime(2026, 11, 29, 12, 0, 0);
        shell.HandlePanicKeyPress(t0); Dispatcher.UIThread.RunJobs();
        Assert.Equal("kept-escape", (string?)Assert.Single(sEsc.Posted)["type"]);
        Assert.Equal(f0 + 1, sEsc.Focuses); Assert.True(GameWindow.IsCounterActive); Assert.Empty(sEsc.Closes);
        shell.HandlePanicKeyPress(t0.AddSeconds(1)); Dispatcher.UIThread.RunJobs();
        Assert.False(GameWindow.IsCounterActive || PanicSurfaces.AnyOwnsTheScreen());
        Assert.Equal(new[] { false }, sEsc.Closes); Assert.Equal(new[] { PrizeCounterRules.ClosePanic }, heard);

        // Animate flags + throwing opener isolation + idempotent close: back/wear true; panic/exit/failed false.
        heard.Clear();
        var sBack = Launch(r => heard.Add("a:" + r));
        GameWindow.LaunchPrizeCounter("wallet", null, _ => throw new InvalidOperationException("boom"));
        GameWindow.LaunchPrizeCounter("wallet", null, r => heard.Add("b:" + r));
        sBack.FireMessage("{\"type\":\"close\",\"reason\":\"back\"}");
        GameWindow.CloseCounterFor(PrizeCounterRules.ClosePanic);
        Assert.Equal(new[] { true }, sBack.Closes); Assert.Equal(new[] { "a:back", "b:back" }, heard);

        heard.Clear(); var sWear = Launch(heard.Add);
        GameWindow.CloseCounterFor(PrizeCounterRules.CloseWear);
        Assert.Equal(new[] { true }, sWear.Closes); Assert.Equal(new[] { PrizeCounterRules.CloseWear }, heard);

        heard.Clear(); var sPanic = Launch(heard.Add);
        PanicSurfaces.All.Single(p => p.Id == "games").Stop(shell);
        Assert.Equal(new[] { false }, sPanic.Closes); Assert.Equal(new[] { PrizeCounterRules.ClosePanic }, heard);

        heard.Clear(); var sExit = Launch(heard.Add);
        GameWindow.CloseCounterForExit();
        Assert.Equal(new[] { false }, sExit.Closes); Assert.Equal(new[] { PrizeCounterRules.CloseAppExit }, heard);

        heard.Clear(); var sFail = Launch(heard.Add);
        sFail.OnNavigate = () => throw new InvalidOperationException("dead");
        GameWindow.LaunchPrizeCounter("wallet", "chess");
        Assert.Equal(new[] { false }, sFail.Closes); Assert.Equal(new[] { PrizeCounterRules.CloseFailed }, heard);

        // PBP close hook detaches cleanly when no counter GameWindow exists.
        var root = Directory.CreateTempSubdirectory("pbp-counter-surface-").FullName;
        var server = new WebAssetServer(root);
        var oldServer = GameWindow.Server;
        var sPbp = new FakeSurface();
        try
        {
            GameWindow.Server = () => server;
            GameWindow.CounterSurfaceFactory = (_, _) => (sPbp, SheetUrl);
            var board = GameWindow.Launch(GameWindow.PbpId)!;
            var boardSent = new List<JObject>();
            board.Posted += json => boardSent.Add(JObject.Parse(json));
            board.HandleMessage("{\"type\":\"open-prize-counter\"}");
            Assert.True(GameWindow.IsCounterActive); Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
            board.Close(); GameWindow.CloseCounterFor(PrizeCounterRules.CloseBack); Dispatcher.UIThread.RunJobs();
            Assert.Empty(boardSent);
        }
        finally { GameWindow.Server = oldServer; server.Dispose(); try { Directory.Delete(root, true); } catch { } }
    });

    [Fact]
    public void WindowCounterSurface_DelegatesToGameWindow() => AvaloniaTestDispatcher.Run(() =>
    {
        Platform();
        var w = new GameWindow(GameWindow.Games[GameWindow.PrizeCounterId]);
        var surface = new WindowCounterSurface(w);
        try
        {
            Assert.Same(w, surface.Window); Assert.Same(w, ((ICounterSurface)surface).Window); Assert.False(surface.IsReady);
            int readyCount = 0; var received = new List<JObject>(); var posted = new List<JObject>();
            const string url = "http://127.0.0.1:9999/prizecounter/index.html";
            surface.NavigatePage(url, () => readyCount++, received.Add);
            Assert.Equal(new Uri(url), w.PageUrl); Assert.False(surface.IsReady);
            w.Posted += json => posted.Add(JObject.Parse(json));
            surface.Post(new { type = "ping", n = 42 });
            Assert.Equal(("ping", 42), ((string?)Assert.Single(posted)["type"], (int)posted[0]["n"]!));
            w.HandleMessage("{\"type\":\"ready\"}");
            Assert.True(surface.IsReady); Assert.Equal(1, readyCount); Assert.Empty(received);
            w.HandleMessage("{\"type\":\"wallet\",\"sp\":50}");
            Assert.Equal(50, (int)Assert.Single(received)["sp"]!);
            w.Show(); surface.FocusWeb(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(w.IsActive, surface.IsForeground);
            surface.Close(animate: false); Dispatcher.UIThread.RunJobs();
            Assert.False(w.IsVisible || surface.IsReady || surface.IsForeground);
        }
        finally { if (w.IsVisible) w.Close(); }
    });
}
