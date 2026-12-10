using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Helpers;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Webcam;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class BackRoomWindowTests
{
    private static void Run(Action body) => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current == null)
            AppBuilder.Configure<ConditioningControlPanel.Avalonia.App>().WithInterFont()
                .With(AppFonts.Options()).ConfigureFonts(AppFonts.Register).UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var oldSecrets = (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider);
        var secrets = new Dictionary<string, string?>();
        CoreSecrets.RetrieveProvider = key => secrets.GetValueOrDefault(key);
        CoreSecrets.StoreProvider = (key, value) => secrets[key] = value;
        var service = new SettingsService();
        service.RestoreFrom(new AppSettings());
        var oldSettings = CoreSettings.ServiceProvider;
        var oldServer = GameWindow.Server;
        var oldRelay = GameWindow.BackRoomRelay;
        var oldSignIn = GameWindow.RequestBackRoomSignIn;
        var root = Directory.CreateTempSubdirectory("room-test-").FullName;
        using var server = new ConditioningControlPanel.Avalonia.Platform.WebAssetServer(root);
        CoreSettings.ServiceProvider = () => service;
        GameWindow.Server = () => server;
        var s = CoreSettings.Current;
        s.Welcomed = true;
        s.HasAcceptedAgeVerification = true;
        s.WhatMovedCardShown = 1;
        s.OfflineMode = false;
        s.UnifiedId = "room-test-account";
        s.AuthToken = "test-fixture";
        try { body(); }
        finally
        {
            GameWindow.CloseAllForPanic();
            WebcamTracker.Instance.Stop();
            CoreSettings.ServiceProvider = oldSettings;
            (CoreSecrets.RetrieveProvider, CoreSecrets.StoreProvider) = oldSecrets;
            GameWindow.Server = oldServer;
            GameWindow.BackRoomRelay = oldRelay;
            GameWindow.RequestBackRoomSignIn = oldSignIn;
            Directory.Delete(root, true);
        }
    });
    // WPF MainWindow.SparkleWallet.cs:85, BackRoomHostService.cs:312-318.
    [Fact]
    public void WalletVisitOpensTheRoomAndSignedOutDoorRequestsLogin() => Run(() =>
    {
        int signIns = 0;
        GameWindow.RequestBackRoomSignIn = () => signIns++;
        CoreSettings.Current.OfflineMode = true;
        Assert.Null(GameWindow.Launch(GameWindow.BackRoomId));
        Assert.Equal(1, signIns);
        CoreSettings.Current.OfflineMode = false;
        var getHandle = NativeWindowOwner.HandleForTests;
        var set = NativeWindowOwner.SetForTests;
        NativeWindowOwner.HandleForTests = _ => new global::Avalonia.Platform.PlatformHandle(new IntPtr(42), "HWND");
        NativeWindowOwner.SetForTests = (_, _) => true;
        try
        {
        using var shell = new ShellLifetime();
        var wallet = shell.Window.Named<SparkleWallet>("HeaderSparkleWallet")!;
        wallet.FindControl<Button>("WalletButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wallet.FindControl<SparkleWalletInviteCard>("InviteCard")!.FindControl<Button>("VisitButton")!
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var room = GameWindow.OpenForTests(GameWindow.BackRoomId);
        Assert.NotNull(room);
        // WPF BackRoomHostService.cs:367-370 via AttachMainWindowGlue: attached, not an Avalonia owned window.
        Assert.Null(room.Owner);
        Assert.True(room.JustDropOwnerLinked);
        shell.Window.WindowState = WindowState.Minimized;
        Assert.False(room.JustDropOwnerLinked);
        Assert.True(room.IsVisible);
        shell.Window.WindowState = WindowState.Normal;
        Assert.True(room.JustDropOwnerLinked);
        Assert.Contains("backroom/index.html", room.PageUrl!.AbsolutePath);
        Assert.Same(room, GameWindow.Launch(GameWindow.BackRoomId));
        Assert.False(wallet.InviteOpen);
        }
        finally
        {
            NativeWindowOwner.HandleForTests = getHandle;
            NativeWindowOwner.SetForTests = set;
        }
    });
    // WPF BackRoomHostService.cs:399-447,590-648,560-574 and BackRoomBridge.Handle.
    // WPF BackRoomHostService.cs:308-328: the room and Breakout are one host, so opening either over the other focuses the
    // open one, asks "switch?" (No keeps it), and only a Yes closes it and opens the other. Both directions, same words.
    [Theory]
    [InlineData(GameWindow.BackRoomId, GameWindow.BreakoutDemoId)]
    [InlineData(GameWindow.BackRoomId, "breakout")]
    [InlineData(GameWindow.BreakoutDemoId, GameWindow.BackRoomId)]
    [InlineData("breakout", GameWindow.BackRoomId)]
    public void RoomAndBreakoutShareOneHostAndAskBeforeSwitching(string from, string to) => Run(() =>
    {
        var lab = CoreEntitlement.HasLabProvider;
        var previous = GameWindow.ConfirmBreakoutSwitch;
        CoreEntitlement.HasLabProvider = () => true;
        bool leave = false;
        int prompts = 0;
        var current = GameWindow.Launch(from)!;
        GameWindow.ConfirmBreakoutSwitch = owner =>
        {
            Assert.Same(current, owner);
            prompts++;
            return Task.FromResult(leave);
        };
        string[] RoomHost() => GameWindow.OpenWindowsForTests().Select(w => w.Spec.Id).Where(GameWindow.IsRoomHostGame).ToArray();
        try
        {
            Assert.Null(GameWindow.Launch(to));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, prompts);
            Assert.True(current.IsVisible);
            Assert.Equal(new[] { from }, RoomHost());
            leave = true;
            GameWindow.Launch(to);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, prompts);
            Assert.False(current.IsVisible);
            Assert.Equal(new[] { to }, RoomHost());
        }
        finally
        {
            GameWindow.ConfirmBreakoutSwitch = previous;
            CoreEntitlement.HasLabProvider = lab;
        }
    });

    [Fact]
    public void RoomCarrierInitializesRelaysAdoptsAndClosesWithoutCrossAccountWrites() => Run(() =>
    {
        Action<int>? adopt = null;
        var relay = new Relay();
        GameWindow.BackRoomRelay = a => { adopt = a; return relay; };
        CoreSettings.Current.SkillPoints = 12;
        CoreSettings.Current.MotionLevel = MotionLevel.Reduced;
        var room = GameWindow.Launch(GameWindow.BackRoomId)!;
        var sent = new List<JObject>();
        room.Posted += json => sent.Add(JObject.Parse(json));
        void Send(string json) { room.Web.OnWebMessage(json); Dispatcher.UIThread.RunJobs(); }
        Send("{\"type\":\"ready\"}");
        Assert.Empty(sent); // untrusted origin cannot reach the bridge
        room.Web.OnNavigationCompleted(room.PageUrl!);
        Send("{\"type\":\"ready\"}");
        Send("{\"type\":\"ready\"}");
        var init = Assert.Single(sent);
        Assert.Equal("init", (string?)init["type"]);
        Assert.Equal(12, (int)init["sp"]!);
        Assert.Equal("calm", (string?)init["intensity"]);
        Assert.NotEmpty((JObject)init["lex"]!);
        Assert.Contains("slot", init["stations"]!.Values<string>());
        const string request = "{\"type\":\"station-request\",\"reqId\":\"room-request-0001\",\"station\":\"wheel\",\"op\":\"state\"}";
        Send(request); Send(request);
        Assert.Equal(1, relay.Calls);
        Assert.Single(sent.Where(x => (string?)x["type"] == "station-result"));
        adopt!(25); Dispatcher.UIThread.RunJobs();
        Assert.Equal(25, CoreSettings.Current.SkillPoints);
        Assert.DoesNotContain(sent, x => (string?)x["type"] == "balance");
        CoreSettings.Current.SkillPoints = 30; Dispatcher.UIThread.RunJobs();
        Assert.Equal(30, (int)sent.Last()["sp"]!);
        Send("{\"type\":\"room-option\",\"key\":\"invertLook\",\"value\":true}");
        Assert.True(CoreSettings.Current.BackRoomInvertLook);
        Assert.True((bool)sent.Last()["invertLook"]!);
        Send("{\"type\":\"media-request\",\"reqId\":\"room-media-00001\",\"station\":\"slot\"}");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!sent.Any(x => (string?)x["type"] == "media") && DateTime.UtcNow < until) Dispatcher.UIThread.RunJobs();
        var media = sent.Single(x => (string?)x["type"] == "media");
        Assert.Equal(4, media["gifs"]!.Count());
        Assert.StartsWith(room.PageUrl!.GetLeftPart(UriPartial.Authority), (string?)media["gifs"]![0]!["url"]);
        Assert.Equal(PanicPolicy.KeptEscapePage.Room, room.KeptEscapePage);
        room.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
        Assert.Equal("suspend", (string?)sent.Last()["type"]);
        Assert.True((bool)sent.Last()["on"]!);
        room.WindowState = WindowState.Normal; Dispatcher.UIThread.RunJobs();
        Assert.Equal("suspend", (string?)sent.Last()["type"]); Assert.False((bool)sent.Last()["on"]!);
        CoreSettings.Current.UnifiedId = "other-account";
        adopt(99); Dispatcher.UIThread.RunJobs();
        Assert.Equal(30, CoreSettings.Current.SkillPoints);
        // WPF BackRoomHostService.cs:367-380 keeps the room open on an account change.
        Assert.DoesNotContain(sent, x => (string?)x["type"] == "close");
        Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
        Send("{\"type\":\"exit-done\"}");
        Assert.Null(GameWindow.OpenForTests(GameWindow.BackRoomId));
    });
    // WPF BackRoomHostService.cs:429 Fx = Fx: a hub station's effect fires on the desktop, and leaving the room stops it.
    [Fact]
    public void HubStationEffectsFireThroughTheRoomBridgeAndSuspendStopsThem() => Run(() =>
    {
        var room = GameWindow.Launch(GameWindow.BackRoomId)!;
        var clock = new HubFxClock();
        room.RoomFxSchedulerFactory = () => clock;
        var shown = new List<string>();
        int stops = 0;
        room.RoomSubliminal = (text, _, _, _, _, _) => shown.Add(text);
        room.StopRoomSubliminal = () => stops++;
        var sent = new List<JObject>();
        room.Posted += json => sent.Add(JObject.Parse(json));
        void Send(string json) { room.Web.OnWebMessage(json); Dispatcher.UIThread.RunJobs(); }
        room.Web.OnNavigationCompleted(room.PageUrl!);
        Send("{\"type\":\"ready\"}");
        Send("{\"type\":\"media-request\",\"reqId\":\"room-media-00002\",\"station\":\"slot\"}");
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!sent.Any(x => (string?)x["type"] == "media") && DateTime.UtcNow < until) Dispatcher.UIThread.RunJobs();
        var word = (string?)sent.Single(x => (string?)x["type"] == "media")["words"]![0]!["text"];
        Send("{\"type\":\"fx\",\"token\":\"h1\",\"fxId\":\"fx.sub_cascade\",\"station\":\"slot\",\"symbols\":[]}");
        var ack = sent.Last(x => (string?)x["type"] == "fx-ack");
        Assert.Equal("h1", (string?)ack["token"]);
        Assert.Contains(ack["fired"]!, x => (string?)x == "sub-burst9");
        clock.RunAll();
        Assert.Contains(word, shown);
        room.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, stops);
        Send("{\"type\":\"exit-done\"}");
    });
    /// <summary>WPF BackRoomHostService.cs:231,431 Voice = Voice and BackRoomBridge.cs:218-224,528-547: the hub's spoken
    /// word reaches the recorded-clip voice at the room's own level and gets one word-ack; word.stop and a suspend
    /// (minimise) cut the line.</summary>
    [Fact]
    public void HubWordsReachTheRecordedVoiceAndASuspendCutsTheLine() => Run(() =>
    {
        var oldFactory = GameWindow.RoomVoiceFactory;
        var made = new List<bool>();
        var voice = new HubVoice();
        try
        {
            GameWindow.RoomVoiceFactory = breakout => { made.Add(breakout); return voice; };
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            Assert.Equal(new[] { false }, made);   // the room's own subliminal level
            var sent = new List<JObject>();
            room.Posted += json => sent.Add(JObject.Parse(json));
            void Send(string json) { room.Web.OnWebMessage(json); Dispatcher.UIThread.RunJobs(); }
            room.Web.OnNavigationCompleted(room.PageUrl!);
            Send("{\"type\":\"ready\"}");
            Send("{\"type\":\"word.speak\",\"token\":\"hw1\",\"text\":\"Drop\",\"seed\":3}");
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!sent.Any(x => (string?)x["type"] == "word-ack") && DateTime.UtcNow < until) Dispatcher.UIThread.RunJobs();
            var ack = sent.Single(x => (string?)x["type"] == "word-ack");
            Assert.Equal(("hw1", "preset", 410), ((string?)ack["token"], (string?)ack["source"], (int)ack["durationMs"]!));
            Assert.Equal(new[] { "Drop" }, voice.Said);
            Send("{\"type\":\"word.stop\"}");
            Assert.Equal(1, voice.Stops);
            room.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
            Assert.True(voice.Stops >= 2);
            Send("{\"type\":\"exit-done\"}");
        }
        finally { GameWindow.RoomVoiceFactory = oldFactory; }
    });
    private sealed class HubVoice : IBackRoomVoice
    {
        public readonly List<string> Said = new();
        public int Stops;
        public BackRoomVoiceAck Speak(string text, bool reversed, int seed) { lock (Said) Said.Add(text); return new("preset", 410); }
        public void Stop() => Stops++;
    }
    /// <summary>The live factory gives each page this head's recorded-clip voice.</summary>
    [Fact]
    public void TheRoomVoiceIsTheRecordedClipVoice() =>
        Assert.IsType<BackRoomVoice>(GameWindow.RoomVoiceFactory(false));
    private sealed class HubFxClock : IFxScheduler
    {
        private readonly List<Action> _pending = new();
        public long NowMs => 100;
        public IDisposable After(int delayMs, Action action) { _pending.Add(action); return new Noop(); }
        public void RunAll() { foreach (var action in _pending.ToArray()) action(); _pending.Clear(); }
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }
    [Theory]
    [InlineData("tunnel", "true", "BackRoomTunnel", "gates.tunnel")]
    [InlineData("melt", "true", "BackRoomMelt", "gates.melt")]
    [InlineData("intensity", "'full'", "BackRoomFxIntensity", "intensityChoice")]
    [InlineData("subVolume", "42", "BackRoomSubVolume", "audio.sub")]
    [InlineData("sfxVolume", "43", "BackRoomSfxVolume", "audio.sfx")]
    [InlineData("musicVolume", "44", "BackRoomMusicVolume", "audio.music")]
    [InlineData("welcomeSeen", "true", "BackRoomWelcomeSeen", "")]
    public void RoomOptionsPersistAndRepaint(string key, string value, string property, string path) => Run(() =>
    {
        var room = GameWindow.Launch(GameWindow.BackRoomId)!;
        var sent = new List<JObject>();
        room.Posted += json => sent.Add(JObject.Parse(json));
        room.Web.OnNavigationCompleted(room.PageUrl!);
        room.Web.OnWebMessage("{type:'ready'}");
        room.Web.OnWebMessage("{type:'room-option',key:'" + key + "',value:" + value + "}");
        Dispatcher.UIThread.RunJobs();
        var actual = typeof(AppSettings).GetProperty(property)!.GetValue(CoreSettings.Current);
        Assert.Equal(value.Trim('\'').ToLowerInvariant(), actual!.ToString()!.ToLowerInvariant());
        if (path.Length > 0)
        {
            var frame = sent.Last();
            var expected = key.EndsWith("Volume") ? JToken.FromObject(double.Parse(value) / 100) : JToken.Parse(value);
            Assert.Equal(expected, frame.SelectToken(path));
        }
        room.Web.OnWebMessage("{type:'boot-error'}");
        Dispatcher.UIThread.RunJobs();
        Assert.Null(GameWindow.OpenForTests(GameWindow.BackRoomId));
    });
    // WPF MainWindow.xaml.cs:1694-1707,1742-1747; BackRoomHostService.cs:553-585.
    // WPF BackRoomHostService.cs:523-538: the race door always gets an answer that releases the scene.
    [Theory]
    [InlineData(false, "prime")]
    [InlineData(true, "elsewhere")]
    public void RaceDoorAnswersAndLaunchesGlassroadOnlyAtPrime(bool prime, string reason) => Run(() =>
    {
        var (oldLab, oldDenied, oldCard) = (CoreEntitlement.HasLabProvider, CoreEntitlement.ShowDeniedHandler, GameWindow.UseLinuxRaceCard);
        int refusals = 0;
        CoreEntitlement.HasLabProvider = () => prime;
        CoreEntitlement.ShowDeniedHandler = _ => refusals++;
        GameWindow.UseLinuxRaceCard = () => false;
        try
        {
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            var sent = new List<JObject>();
            room.Posted += json => sent.Add(JObject.Parse(json));
            room.Web.OnNavigationCompleted(room.PageUrl!);
            room.Web.OnWebMessage("{type:'ready'}");
            room.Web.OnWebMessage("{type:'game-open',game:'race'}");
            Dispatcher.UIThread.RunJobs();
            var result = sent.Single(x => (string?)x["type"] == "game-open-result");
            Assert.Equal("race", (string?)result["game"]);
            Assert.False((bool)result["ok"]!);
            Assert.Equal(reason, (string?)result["reason"]);
            Assert.Equal(prime ? 0 : 1, refusals);
            Assert.Equal(prime, GameWindow.OpenForTests(GameWindow.GlassroadId) != null);
            Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
        }
        finally
        {
            (CoreEntitlement.HasLabProvider, CoreEntitlement.ShowDeniedHandler, GameWindow.UseLinuxRaceCard) = (oldLab, oldDenied, oldCard);
        }
    });
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PanicKeyUsesTheRoomLadderOnlyWithoutOverride(bool overrideAll) => Run(() =>
    {
        var now = new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc);
        var oldClock = GameWindow.BackRoomUtcNow;
        var oldSurfaces = PanicSurfaces.All;
        int stops = 0;
        GameWindow.BackRoomUtcNow = () => now;
        PanicSurfaces.All = [oldSurfaces.Single(x => x.Id == "games"), oldSurfaces.Single(x => x.Id == "camera"), new("probe", _ => stops++)];
        try
        {
            using var shell = new ShellLifetime();
            var s = CoreSettings.Current;
            s.PanicKeyEnabled = true; s.PanicKey = "F8"; s.PanicOverridesAll = overrideAll;
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            var sent = new List<JObject>();
            room.Posted += json => sent.Add(JObject.Parse(json));
            room.HandleMessage("{type:'ready'}"); Dispatcher.UIThread.RunJobs(); sent.Clear();
            WebcamTracker.Instance.SetTrackingState(WebcamTrackingState.Starting);
            Assert.Equal(WebcamTrackingState.Starting, WebcamTracker.Instance.State);
            int blinkGeneration = BlinkTrainerSession.Generation;
            shell.Window.HandlePanicKeyPress(now); Dispatcher.UIThread.RunJobs();
            Assert.True(SpinWait.SpinUntil(() => WebcamTracker.Instance.State == WebcamTrackingState.Stopped, 5000));
            Assert.True(BlinkTrainerSession.Generation > blinkGeneration);
            Assert.Equal(overrideAll ? 1 : 0, stops);
            if (overrideAll) { Assert.Null(GameWindow.OpenForTests(GameWindow.BackRoomId)); return; }
            Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
            Assert.Equal("suspend", (string?)Assert.Single(sent)["type"]);
            Assert.True((bool)sent[0]["on"]!);
            now = now.AddSeconds(2); // inclusive boundary on WPF's room ladder
            WebcamTracker.Instance.SetTrackingState(WebcamTrackingState.Starting);
            shell.Window.HandlePanicKeyPress(now); Dispatcher.UIThread.RunJobs();
            Assert.True(SpinWait.SpinUntil(() => WebcamTracker.Instance.State == WebcamTrackingState.Stopped, 5000));
            Assert.Equal("close", (string?)sent.Last()["type"]);
            Assert.Equal("panic", (string?)sent.Last()["reason"]);
            Assert.False(room.KeptEscapeReady);
            Assert.Equal(0, stops); // neither press reaches the global stop or app exit ladder
            room.HandleMessage("{type:'exit-done'}");
            Assert.Null(GameWindow.OpenForTests(GameWindow.BackRoomId));
        }
        finally { GameWindow.BackRoomUtcNow = oldClock; PanicSurfaces.All = oldSurfaces; }
    });
    [Fact]
    public void SuspendedRoomResumesOnlyOnActivationAfterTheDoublePressWindow() => Run(() =>
    {
        var now = new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc);
        var oldClock = GameWindow.BackRoomUtcNow;
        GameWindow.BackRoomUtcNow = () => now;
        try
        {
            using var shell = new ShellLifetime();
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            var sent = new List<JObject>();
            room.Posted += json => sent.Add(JObject.Parse(json));
            Assert.True(GameWindow.TryBackRoomPanic()); Dispatcher.UIThread.RunJobs();
            Assert.True((bool)Assert.Single(sent)["on"]!);
            foreach (var state in new[] { WindowState.Maximized, WindowState.Normal, WindowState.FullScreen, WindowState.Normal })
            { room.WindowState = state; Dispatcher.UIThread.RunJobs(); Assert.Single(sent); }
            void ActivateRoom() { shell.Window.Activate(); room.Activate(); Dispatcher.UIThread.RunJobs(); }
            now = now.AddSeconds(2); ActivateRoom(); Assert.Single(sent);
            now = now.AddTicks(1); ActivateRoom();
            Assert.False((bool)sent.Last()["on"]!);
            Assert.Equal("panic", (string?)sent.Last()["reason"]);
            sent.Clear();
            GameWindow.TryBackRoomPanic();
            now = now.AddSeconds(3); GameWindow.TryBackRoomPanic(); Dispatcher.UIThread.RunJobs();
            Assert.Equal(2, sent.Count);
            Assert.All(sent, frame => Assert.True((bool)frame["on"]!)); // spaced presses suspend again
            Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
        }
        finally { GameWindow.BackRoomUtcNow = oldClock; }
    });
    // WPF BackRoomHostService.cs:453-511 (the Prize Counter door, contract 1): walking to the counter + E suspends the
    // room and opens the counter for "backroom" on its tab; a plain back resumes the room and re-sends what the account
    // owns, a restore under the open counter keeps the room held, and panic leaves it held.
    [Fact]
    public void CounterDoorSuspendsTheRoomAndItsCloseResumesItButPanicKeepsItHeld() => Run(() =>
    {
        var oldGrants = GameWindow.RoomGrants;
        GameWindow.RoomGrants = () => new[] { "kart.paint.rose" };
        try
        {
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            var sent = new List<JObject>();
            room.Posted += json => sent.Add(JObject.Parse(json));
            room.HandleMessage("{type:'ready'}"); Dispatcher.UIThread.RunJobs();
            Assert.True((bool)sent.Single(o => (string?)o["type"] == "init")["prizeCounter"]!);
            sent.Clear();
            room.HandleMessage("{type:'open-prize-counter',from:'nowhere'}"); Dispatcher.UIThread.RunJobs();
            Assert.Null(CounterUnderTest.Now());   // not a game door: ignored
            room.HandleMessage("{type:'open-prize-counter',from:'backroom',tab:'backroom'}"); Dispatcher.UIThread.RunJobs();
            var held = sent.Single(o => (string?)o["type"] == "suspend");
            Assert.True((bool)held["on"]!);
            Assert.Equal("counter", (string?)held["reason"]);
            var counter = CounterUnderTest.Now()!;
            Assert.True(counter.IsSheetOver(room));   // WPF GameCounterSheet: the sheet inside the room's own window
            counter.Ready();
            var init = counter.Sent.Single(o => (string?)o["type"] == "init");
            Assert.Equal(("backroom", "backroom"), ((string?)init["from"], (string?)init["tab"]));
            // A minimise and restore under the open counter keeps the room held.
            room.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
            room.WindowState = WindowState.Normal; Dispatcher.UIThread.RunJobs();
            Assert.True((bool)sent.Last(o => (string?)o["type"] == "suspend")["on"]!);
            sent.Clear();
            counter.HandleMessage("{\"type\":\"close\"}"); Dispatcher.UIThread.RunJobs();
            Assert.Null(CounterUnderTest.Now());
            var resumed = sent.Single(o => (string?)o["type"] == "suspend");
            Assert.False((bool)resumed["on"]!);
            Assert.Equal("counter", (string?)resumed["reason"]);
            Assert.Equal(new[] { "kart.paint.rose" }, sent.Single(o => (string?)o["type"] == "owned")["grants"]!.Values<string>());

            room.HandleMessage("{type:'open-prize-counter',from:'backroom'}"); Dispatcher.UIThread.RunJobs();
            Assert.NotNull(CounterUnderTest.Now());
            sent.Clear();
            GameWindow.CloseCounterForPanic(); Dispatcher.UIThread.RunJobs();
            Assert.Null(CounterUnderTest.Now());
            Assert.DoesNotContain(sent, o => (string?)o["type"] == "suspend" && !(bool)o["on"]!);   // panic: the room stays held
            Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
            Assert.Equal((false, false), GameWindow.RoomCounterReturn("wear", panicSuspended: true));
            Assert.Equal((true, false), GameWindow.RoomCounterReturn("wear", panicSuspended: false));
            Assert.Equal((false, false), GameWindow.RoomCounterReturn("app-exit", panicSuspended: false));
        }
        finally { GameWindow.RoomGrants = oldGrants; }
    });
    // Audit e6-1, WPF BackRoomHostService.cs:499-501: back from the counter the room takes the keyboard (FocusWeb),
    // now and once more after the close settles; the WebHost UserControl itself is not focusable.
    [Fact]
    public void CounterCloseHandsTheKeyboardBackToTheRoomPage() => Run(() =>
    {
        var oldGrants = GameWindow.RoomGrants;
        var oldProbe = WebHost.PageFocusedForTests;
        var focused = new List<WebHost>();
        GameWindow.RoomGrants = () => Array.Empty<string>();
        WebHost.PageFocusedForTests = focused.Add;
        try
        {
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            room.HandleMessage("{type:'ready'}"); Dispatcher.UIThread.RunJobs();
            room.HandleMessage("{type:'open-prize-counter',from:'backroom',tab:'backroom'}"); Dispatcher.UIThread.RunJobs();
            var counter = CounterUnderTest.Now()!;
            counter.Ready();
            focused.Clear();
            counter.HandleMessage("{\"type\":\"close\"}"); Dispatcher.UIThread.RunJobs();
            Assert.True(focused.FindAll(h => ReferenceEquals(h, room.Web)).Count >= 2);
        }
        finally { GameWindow.RoomGrants = oldGrants; WebHost.PageFocusedForTests = oldProbe; }
    });
    // WPF MainWindow.xaml.cs:1557,1577-1578: a ready foreground room keeps Escape as page pause.
    [Fact]
    public void ReadyForegroundRoomKeepsEscapeBeforeThePanicLadder() => Run(() =>
    {
        using var shell = new ShellLifetime();
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = true; s.PanicKey = "Escape"; s.PanicOverridesAll = false;
        var room = GameWindow.Launch(GameWindow.BackRoomId)!;
        room.HandleMessage("{type:'ready'}"); Dispatcher.UIThread.RunJobs();
        room.Activate(); Dispatcher.UIThread.RunJobs();
        Assert.True(room.IsActive);
        Assert.True(room.KeptEscapeReady);
        Assert.False(CoreEngine.IsRunning);
        Assert.False(LockCardWindow.IsAnyOpen());
        Assert.Same(room, GameWindow.EscapePauseInFront());
        Assert.Equal("Escape", CoreSettings.Current.PanicKey);
        var sent = new List<JObject>();
        room.Posted += json => sent.Add(JObject.Parse(json));
        shell.Window.HandlePanicKeyPress(DateTime.Now); Dispatcher.UIThread.RunJobs();
        Assert.Equal("kept-escape", (string?)Assert.Single(sent)["type"]);
        Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
    });
    // WPF MainWindow.xaml.cs:1719-1747: DtRH consumes panic before the room, even during boot.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DtrhConsumesLegacyPanicBeforeBackRoom(bool ready) => Run(() =>
    {
        using var shell = new ShellLifetime();
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = true; s.PanicKey = "F8"; s.PanicOverridesAll = false;
        var room = GameWindow.Launch(GameWindow.BackRoomId)!;
        var dtrh = new GameWindow(GameWindow.Games[GameWindow.DtrhId]);
        dtrh.Show();
        if (ready) dtrh.HandleMessage("{type:'ready'}");
        Dispatcher.UIThread.RunJobs();
        var roomFrames = new List<JObject>(); var dtrhFrames = new List<JObject>();
        room.Posted += json => roomFrames.Add(JObject.Parse(json));
        dtrh.Posted += json => dtrhFrames.Add(JObject.Parse(json));
        WebcamTracker.Instance.SetTrackingState(WebcamTrackingState.Starting);
        shell.Window.HandlePanicKeyPress(DateTime.Now); Dispatcher.UIThread.RunJobs();
        Assert.True(SpinWait.SpinUntil(() => WebcamTracker.Instance.State == WebcamTrackingState.Stopped, 5000));
        Assert.Empty(roomFrames);
        if (ready)
        {
            Assert.Equal("end-run", (string?)Assert.Single(dtrhFrames)["type"]);
            Assert.Equal("host", (string?)dtrhFrames[0]["reason"]);
            Assert.False(dtrh.KeptEscapeReady);
            var until = DateTime.UtcNow.AddSeconds(3); // RunJobs needs a queued job to promote due timers.
            while (GameWindow.OpenForTests(GameWindow.DtrhId) != null && DateTime.UtcNow < until) { Dispatcher.UIThread.Post(() => { }); Dispatcher.UIThread.RunJobs(); }
        }
        Assert.Null(GameWindow.OpenForTests(GameWindow.DtrhId));
        Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
    });
    // WPF BackRoomHostService.cs:308-328,610-627: Breakout is the room's own host, so it opens in the room's place (the
    // switch question, then the room closes) and press 1 of the room's ladder reaches it there.
    [Fact]
    public void LegacyPanicReachesBreakoutOpenInTheRoomsPlace() => Run(() =>
    {
        using var shell = new ShellLifetime();
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = true; s.PanicKey = "F8"; s.PanicOverridesAll = false;
        Assert.NotNull(GameWindow.Launch(GameWindow.BackRoomId));
        var previous = GameWindow.ConfirmBreakoutSwitch;
        GameWindow.ConfirmBreakoutSwitch = _ => Task.FromResult(true);
        try
        {
            Assert.Null(GameWindow.Launch(GameWindow.BreakoutDemoId));   // asked, then the room makes way
            Dispatcher.UIThread.RunJobs();
            Assert.Null(GameWindow.OpenForTests(GameWindow.BackRoomId));
            var breakout = GameWindow.OpenForTests(GameWindow.BreakoutDemoId)!;
            var pulses = new List<BackRoomHaptic>();
            breakout.BreakoutHaptic = pulses.Add;
            var frames = new List<JObject>();
            breakout.Posted += json => frames.Add(JObject.Parse(json));
            shell.Window.HandlePanicKeyPress(DateTime.Now); Dispatcher.UIThread.RunJobs();
            Assert.True(Assert.Single(pulses).IsStop);
            Assert.Equal("suspend", (string?)Assert.Single(frames)["type"]);
            Assert.Same(breakout, GameWindow.OpenForTests(GameWindow.BreakoutDemoId));
        }
        finally { GameWindow.ConfirmBreakoutSwitch = previous; }
    });
    // WPF MainWindow.xaml.cs:1763-1772: the counter closes before the room's rung takes the press.
    [Fact]
    public void LegacyPanicClosesTheCounterOpenNextToTheRoom() => Run(() =>
    {
        using var shell = new ShellLifetime();
        var s = CoreSettings.Current;
        s.PanicKeyEnabled = true; s.PanicKey = "F8"; s.PanicOverridesAll = false;
        var room = GameWindow.Launch(GameWindow.BackRoomId)!;
        var heard = new List<string>();
        Assert.NotNull(GameWindow.LaunchPrizeCounter(onClosed: heard.Add));
        var roomFrames = new List<JObject>();
        room.Posted += json => roomFrames.Add(JObject.Parse(json));
        shell.Window.HandlePanicKeyPress(DateTime.Now); Dispatcher.UIThread.RunJobs();
        Assert.Null(GameWindow.OpenForTests(GameWindow.PrizeCounterId));
        Assert.Equal("panic", Assert.Single(heard));
        Assert.Equal("suspend", (string?)Assert.Single(roomFrames)["type"]);
        Assert.Same(room, GameWindow.OpenForTests(GameWindow.BackRoomId));
    });
    [Fact]
    public void BackRoom_WebProcessFailureClosesTheWindow() => Run(() =>
    {
        WebProcessMemoryGuard.Stop();
        var room = GameWindow.Launch(GameWindow.BackRoomId)!;
        Dispatcher.UIThread.RunJobs();
        Assert.True(room.IsVisible);
        Assert.Equal(1, WebProcessMemoryGuard.ActiveCount);
        Assert.Equal(OperatingSystem.IsLinux(), WebProcessMemoryGuard.IsRunning);

        var postedAfterClose = new List<string>();
        room.Web.OnBrowserProcessFailed();
        Dispatcher.UIThread.RunJobs();
        Assert.False(room.IsVisible);
        Assert.Null(GameWindow.OpenForTests(GameWindow.BackRoomId));
        Assert.Equal(0, WebProcessMemoryGuard.ActiveCount);
        Assert.False(WebProcessMemoryGuard.IsRunning);

        room.Posted += postedAfterClose.Add;
        CoreSettings.Current.SkillPoints = 99;
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(postedAfterClose);
    });
    // WPF SetOption -> ApplyRoomOption (:64-91) and OnSettingChanged (:796-816): the room's media panel writes the source and
    // the niche list, each write repaints the panel, and a niche or source change drains the warm pool and warms it again.
    [Fact]
    public void MediaPanelOptionsWriteTheSettingsRepaintAndRepool() => Run(() =>
    {
        var oldFactory = GameWindow.RoomMediaFactory;
        var media = new CountingMedia();
        GameWindow.RoomMediaFactory = _ => media;
        try
        {
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            Assert.Equal(1, media.Warms);   // WPF Launch :343 warms on open
            var sent = new List<JObject>();
            room.Posted += json => sent.Add(JObject.Parse(json));
            void Send(string json) { room.Web.OnWebMessage(json); Dispatcher.UIThread.RunJobs(); }
            room.Web.OnNavigationCompleted(room.PageUrl!);
            Send("{\"type\":\"ready\"}");
            var init = sent.Single(x => (string?)x["type"] == "init");
            Assert.NotNull(init["media"]);
            Assert.NotNull(init["breakout"]);
            Send("{type:'room-option',key:'mediaSubAdd',value:'hypnohentai'}");
            Assert.Contains("hypnohentai", CoreSettings.Current.BackRoomMediaSubs);
            Assert.Contains("hypnohentai", sent.Last()["media"]!["subs"]!.Values<string>());
            Assert.Equal(1, media.Releases);
            Send("{type:'room-option',key:'mediaSource',value:'bundled'}");
            Assert.Equal("bundled", CoreSettings.Current.BackRoomMediaSource);
            Assert.Equal("bundled", (string?)sent.Last()["media"]!["effective"]);
            Assert.Equal(2, media.Releases);
            Assert.Equal(3, media.Warms);
            Send("{\"type\":\"exit-done\"}");
        }
        finally { GameWindow.RoomMediaFactory = oldFactory; }
    });
    private sealed class CountingMedia : IBackRoomMedia
    {
        public int Warms, Releases;
        public BackRoomMediaDeal Deal(string station, int seed, int count = 4) => new NullBackRoomMedia(null).Deal(station, seed, count);
        public void WarmForRoomOpen() => Warms++;
        public void ReleaseWarmPool() => Releases++;
    }
    // WPF BackRoomHostService.OnRoomMessage (:512-519) and App.xaml.cs:3148: the in-room Breakout station's cleared wall
    // claims its Sparkles medal and the slip lands in the room; the end cards' funnel reaches the one funnel path;
    // opening the room is an EMI open (WPF :331 NoteOpen("backroom")).
    [Fact]
    public void RoomBreakoutWallClaimsItsMedal_FunnelIsRouted_AndTheOpenIsNoted() => Run(() =>
    {
        var (oldService, oldFunnel, oldNote) = (SparklesHead.Service, BackRoomBridge.FunnelMessage, GameWindow.RaceNoteUsage);
        Assert.NotNull(BackRoomBridge.FunnelMessage);   // seeded with the room's registration
        var funnels = new List<(string? Event, bool MayOpen)>();
        var noted = new List<string>();
        BackRoomBridge.FunnelMessage = (m, mayOpen) => funnels.Add(((string?)m["event"], mayOpen));
        GameWindow.RaceNoteUsage = noted.Add;
        var wire = new ClaimWire();
        using var http = new System.Net.Http.HttpClient(wire);
        SparklesHead.Service = new ConditioningControlPanel.Services.Sparkles.Claims.SparklesClaimService(http, () => ("account", "test-token"), "http://localhost");
        try
        {
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            Assert.Equal(GameWindow.BackRoomId, Assert.Single(noted));
            var sent = new List<JObject>();
            room.Posted += json => sent.Add(JObject.Parse(json));
            void Send(string json) { room.Web.OnWebMessage(json); Dispatcher.UIThread.RunJobs(); }
            room.Web.OnNavigationCompleted(room.PageUrl!);
            Send("{\"type\":\"ready\"}");
            Send("{type:'funnel',event:'cta_clicked',a:'breakout',b:'demo_end',plan:'prime'}");
            Assert.Equal(("cta_clicked", true), Assert.Single(funnels));
            Send("{type:'breakout-wall',walls:1,ballsLost:0,wallMs:600000}");
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while ((!room.SparklesPending.IsCompleted || wire.Calls == 0) && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
            Assert.Equal(1, wire.Calls);
            Assert.Single(sent.Where(o => (string?)o["type"] == "sparkles-receipt"));
            Send("{\"type\":\"exit-done\"}");
        }
        finally { (SparklesHead.Service, BackRoomBridge.FunnelMessage, GameWindow.RaceNoteUsage) = (oldService, oldFunnel, oldNote); }
    });
    private sealed class ClaimWire : System.Net.Http.HttpMessageHandler
    {
        internal int Calls;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage req, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new System.Net.Http.StringContent("{ok:true,receipt:{paid:8,credited:8,sp:80,result:{kind:'wall',outcome:'win'},shadow:false}}"),
            });
        }
    }
    // WPF BackRoomHostService.cs:435-437: NoteEvent = FeatureDayLog.Note and Haptic = BackRoomHapticDirector.OnHaptic.
    // A station opening writes e_backroom_<station>; a station's pulse reaches the toy, and suspend / station-close stop it.
    [Fact]
    public void StationsWriteDayLogNotesAndDriveTheToy() => Run(() =>
    {
        var (oldNote, oldHaptic) = (GameWindow.RoomNoteEvent, GameWindow.RoomHaptic);
        var notes = new List<string>();
        var pulses = new List<BackRoomHaptic>();
        GameWindow.RoomNoteEvent = notes.Add;
        GameWindow.RoomHaptic = pulses.Add;
        try
        {
            var room = GameWindow.Launch(GameWindow.BackRoomId)!;
            void Send(string json) { room.Web.OnWebMessage(json); Dispatcher.UIThread.RunJobs(); }
            room.Web.OnNavigationCompleted(room.PageUrl!);
            Send("{\"type\":\"ready\"}");
            Send("{\"type\":\"station-open\",\"station\":\"slot\"}");
            Assert.Equal("e_backroom_slot", Assert.Single(notes));
            Send("{\"type\":\"haptic\",\"station\":\"slot\",\"level\":0.6,\"ms\":200,\"tag\":\"win\"}");
            var pulse = Assert.Single(pulses);
            Assert.Equal("slot", pulse.Station);
            Assert.Equal(0.6, pulse.Level, 3);
            Assert.Equal(200, pulse.Ms);
            Send("{\"type\":\"station-close\",\"station\":\"slot\"}");
            Assert.True(pulses.Last().IsStop);
            Assert.Equal("slot", pulses.Last().Station);
            room.WindowState = WindowState.Minimized; Dispatcher.UIThread.RunJobs();
            Send("{\"type\":\"haptic\",\"station\":\"slot\",\"level\":0.9,\"ms\":200,\"tag\":\"win\"}");
            Assert.DoesNotContain(pulses, p => p.Level == 0.9);   // a suspended room drops a pulse in flight
            Send("{\"type\":\"exit-done\"}");
        }
        finally { (GameWindow.RoomNoteEvent, GameWindow.RoomHaptic) = (oldNote, oldHaptic); }
    });
    private sealed class Relay : IBackRoomRelay
    {
        public int Calls;
        public Task<BackRoomStationResult> RelayAsync(string station, string op, string? idem, JObject? body, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new BackRoomStationResult(true, 200, null, new JObject { ["sp"] = 25 }));
        }
    }
    private sealed class ShellLifetime : IDisposable
    {
        internal readonly MainShellWindow Window = new();
        public ShellLifetime() { Window.Show(); Dispatcher.UIThread.RunJobs(); }
        public void Dispose() => Window.Close();
    }
}
