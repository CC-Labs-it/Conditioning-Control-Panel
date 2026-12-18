using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.BackRoom;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.Safety;
using ConditioningControlPanel.Services.Tc;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The Terms &amp; Conditioning host (WPF TcHostService + TcDoorsTests + TcReloadInitTests, main 21899cde85,
/// 876b22252d, f1b7924f4d, 15d5a5e50a): one never-locked tile, the edition in a fresh init on every ready, the frame
/// gate, the 800 ms close handshake, the watchdog, Escape as its pause, Lockdown on the tier door, and panic.</summary>
public sealed partial class GameWindowTests
{
    /// <param name="expoMap">Stands in for the Windows engine's ccp.expo mapping (headless has no engine: the loopback base).</param>
    private static void RunTc(string edition, Action<MainShellWindow, GameWindow, List<JObject>> body,
        Func<global::Avalonia.Platform.IPlatformHandle?, string, bool>? expoMap = null) => Run((shell, launcher) =>
    {
        var (oldTree, oldEdition, oldOpen) = (GameWindow.TcTreePresent, GameWindow.TcReadEdition, GameWindow.TcOpenUrl);
        var (oldHandler, oldRoot, oldMap) = (GameWindow.TcExpoHandler, GameWindow.TcExpoContentRoot, GameWindow.TcExpoMapHost);
        try
        {
            GameWindow.TcExpoMapHost = expoMap ?? ((_, _) => false);
            // The Expo never reaches the network or the real profile: a fake handler, a pack root in the test sandbox
            // with a cached manifest (so the init never waits on a size read).
            TcFake = new TcExpoFake();
            GameWindow.TcExpoHandler = () => TcFake;
            TcRoot = Path.Combine(TestUserDataProfile.Root, "tc-expo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TcExpoPackRules.Root(TcRoot));
            File.WriteAllText(TcExpoPackRules.CachePath(TcRoot), TcManifest(131_367_569, new string('a', 64)));
            GameWindow.TcExpoContentRoot = () => TcRoot;
            GameWindow.TcTreePresent = () => true;
            GameWindow.TcReadEdition = () => edition;
            launcher.Hide();
            var w = GameWindow.Launch(GameWindow.TcId)!;
            Assert.NotNull(w);
            Dispatcher.UIThread.RunJobs();
            var sent = new List<JObject>();
            w.Posted += json => sent.Add(JObject.Parse(json));
            body(shell, w, sent);
        }
        finally
        {
            (GameWindow.TcTreePresent, GameWindow.TcReadEdition, GameWindow.TcOpenUrl) = (oldTree, oldEdition, oldOpen);
            (GameWindow.TcExpoHandler, GameWindow.TcExpoContentRoot, GameWindow.TcExpoMapHost) = (oldHandler, oldRoot, oldMap);
        }
    });

    [Fact]
    public void Tc_TileIsNeverLocked_AndOpensOnlyWithTheTree() => Run((_, launcher) =>
    {
        var old = GameWindow.TcTreePresent;
        try
        {
            Assert.False(LauncherWindow.Destinations[GameWindow.TcId].Locked());
            Assert.Contains(LauncherWindow.VisibleCards, c => c.Id == GameWindow.TcId);
            launcher.Hide();
            GameWindow.TcTreePresent = () => false;
            var card = LauncherCards.FindAny(GameWindow.TcId)!;
            Assert.False(LauncherWindow.Available(card));   // no tree, no tile (WPF LauncherCatalogue.cs:250)
            Assert.Null(GameWindow.Launch(GameWindow.TcId));
            Assert.False(GameWindow.IsAnyOpen());
            GameWindow.TcTreePresent = () => true;
            Assert.True(LauncherWindow.Available(card));
            var w = GameWindow.Launch(GameWindow.TcId)!;
            Assert.EndsWith("/fuzz/index.html", w.PageUrl!.AbsolutePath);
            Assert.Same(w, GameWindow.Launch(GameWindow.TcId));   // one live window, focused rather than relaunched
            Assert.Equal(PanicPolicy.KeptEscapePage.Tc, w.KeptEscapePage);
        }
        finally { GameWindow.TcTreePresent = old; }
    });

    [Theory]
    [InlineData("full")]
    [InlineData("small")]
    public void Tc_EveryReadyGetsAFreshInit(string edition) => RunTc(edition, (_, w, sent) =>
    {
        w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
        w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");   // the pause card's Main menu reloads the page
        Assert.Equal(2, sent.Count(f => (string?)f["type"] == "init"));
        var init = sent.Last();
        Assert.Equal(TcRules.Protocol, (int)init["protocol"]!);
        var caps = (JObject)init["caps"]!;
        Assert.Equal(edition, (string?)caps["edition"]);
        Assert.Equal("desktop", (string?)caps["platform"]);
        Assert.False((bool)caps["saveSlot"]!);
        Assert.Equal(edition == "full", caps["expo"] != null);   // the 3D download is offered to the full edition only (GameWindowTests.TcExpo.cs)
        Assert.True((bool)caps["ownMedia"]!["library"]!);   // Use local files = the ticked library (7c9a76bca3, s20-tc-media)
        Assert.True((bool)caps["toys"]!);   // toy pulses (s20-tc-feel)
        Assert.False((bool)caps["toysConnected"]!);   // no toy in tests
        Assert.False((bool)caps["sparkles"]!);
        Assert.True(w.IsReady);
        Assert.True(w.KeptEscapeReady);
        Assert.Equal(edition, w.TcEdition);
    });

    [Theory]
    [InlineData("small", global::Avalonia.Controls.WindowState.Normal)]
    [InlineData("full", global::Avalonia.Controls.WindowState.Maximized)]
    public void Tc_FullscreenEchoAndReloadKeepTheActualWindowState(string edition, global::Avalonia.Controls.WindowState before)
        => RunTc(edition, (_, w, sent) =>
    {
        w.WindowState = before;
        w.HandleMessage("""{"type":"ready"}""");
        Assert.False((bool)sent.Last()["caps"]!["window"]!["fullscreen"]!);
        Assert.True((bool)sent.Last()["caps"]!["window"]!["f11"]!);
        const string enter = """{"type":"set-setting","key":"window.fullscreen","value":true,"ask":true}""";
        Assert.False(TcFrameGate.Check(JObject.Parse(enter)).Accepted); // legacy picture-only hosts
        var pictures = CoreSettings.Current.TcPictures;
        sent.Clear();
        w.HandleMessage("""{"type":"set-setting","key":"window.fullscreen","value":"true"}""");
        w.HandleMessage("""{"type":"set-setting","key":"window.other","value":true}""");
        Assert.Empty(sent);
        Assert.Equal(before, w.WindowState);
        void Echo(bool on)
        {
            var frame = sent.Last();
            Assert.Equal("setting", (string?)frame["type"]);
            Assert.Equal("window.fullscreen", (string?)frame["key"]);
            Assert.Equal(on, (bool)frame["value"]!);
        }
        w.HandleMessage(enter);
        Echo(true);
        Assert.Equal(global::Avalonia.Controls.WindowState.FullScreen, w.WindowState);
        sent.Clear();
        w.HandleMessage(enter); // idempotent press
        Echo(true);
        w.HandleMessage("""{"type":"ready"}""");
        Assert.True((bool)sent.Last()["caps"]!["window"]!["fullscreen"]!);
        w.HandleMessage("""{"type":"set-setting","key":"window.fullscreen","value":false}""");
        Echo(false);
        Assert.Equal(before, w.WindowState);
        Assert.Equal(pictures, CoreSettings.Current.TcPictures);
        Assert.DoesNotContain(sent, f => (string?)f["key"] == TcMediaRules.SettingKey);
        w.WindowState = global::Avalonia.Controls.WindowState.FullScreen;
        Echo(true);
        w.WindowState = before;
        Echo(false);
        Assert.True(w.KeptEscapeReady);
    });

    [Fact]
    public void Tc_OfflineModeSendsNoRemoteMediaBase() => RunTc("full", (_, w, sent) =>
    {
        var s = CoreSettings.Current;
        var old = s.OfflineMode;
        try
        {
            s.OfflineMode = true;   // WPF TcHostService.cs:229: media {} so the page fetches nothing remote
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            var media = (JObject?)sent.Last(f => (string?)f["type"] == "init")["caps"]!["media"];
            Assert.Null(media?["lofi"]);
            Assert.Null(media?["podcast"]);
        }
        finally { s.OfflineMode = old; }
    });

    [Fact]
    public void Tc_GateRefusesBeforeTheHostActs() => RunTc("small", (_, w, sent) =>
    {
        var opened = new List<string>();
        GameWindow.TcOpenUrl = u => { opened.Add(u); return true; };
        w.HandleMessage("{\"type\":\"open-url\",\"url\":\"https://evil.example/\"}");
        w.HandleMessage("{\"type\":\"open-url\",\"url\":\"https://cclabs.app:8443/x\"}");
        w.HandleMessage("{\"type\":\"close\"}");   // not a page frame here: the shell's close never applies
        w.HandleMessage("{\"type\":\"exit-done\"}");   // nobody asked: stays open
        Assert.Empty(opened);
        Assert.Contains(w, GameWindow.OpenWindowsForTests());
        w.HandleMessage("{\"type\":\"open-url\",\"url\":\"https://cclabs.app/pricing\"}");
        Assert.Equal(new[] { "https://cclabs.app/pricing" }, opened);
        Assert.Empty(sent);
    });

    [Fact]
    public void Tc_ExitEndsOnExitDone() => RunTc("small", (_, w, _) =>
    {
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage("{\"type\":\"exit\",\"reason\":\"back\"}");
        Assert.True(w.TcCloseClockRunning);
        Assert.False(w.KeptEscapeReady);   // on its way out: it no longer keeps an Escape
        w.HandleMessage("{\"type\":\"exit-done\"}");
        Assert.False(GameWindow.IsAnyOpen());
        Assert.False(w.TcCloseClockRunning);
        Assert.False(w.TcWatchRunning);
    });

    [Fact]
    public void Tc_ExitIsForcedAt800ms() => RunTc("small", (_, w, _) =>
    {
        w.HandleMessage("{\"type\":\"exit\"}");
        var now = DateTime.UtcNow;
        Assert.False(w.CheckTcCloseClock(now + TimeSpan.FromMilliseconds(500)));
        Assert.True(GameWindow.IsAnyOpen());
        Assert.True(w.CheckTcCloseClock(now + TcHostRules.CloseForce + TimeSpan.FromMilliseconds(50)));
        Assert.False(GameWindow.IsAnyOpen());
    });

    [Fact]
    public void Tc_WatchdogClosesASilentPage() => RunTc("small", (_, w, _) =>
    {
        var now = DateTime.UtcNow;
        Assert.Equal("ok", w.CheckTcWatch(now + TimeSpan.FromSeconds(30)));
        w.HandleMessage("{\"type\":\"ready\"}");
        now = DateTime.UtcNow;
        Assert.Equal("ok", w.CheckTcWatch(now + TimeSpan.FromSeconds(60)));
        Assert.Equal("closed", w.CheckTcWatch(now + TcHostRules.SilenceLimit + TimeSpan.FromSeconds(1)));
        Assert.False(GameWindow.IsAnyOpen());
        Assert.Equal("idle", w.CheckTcWatch(now + TimeSpan.FromHours(1)));
    });

    [Fact]
    public void Tc_BootWatchdogClosesAPageThatNeverSpoke() => RunTc("small", (_, w, _) =>
    {
        Assert.Equal("closed", w.CheckTcWatch(DateTime.UtcNow + TcHostRules.BootLimit + TimeSpan.FromSeconds(1)));
        Assert.False(GameWindow.IsAnyOpen());
    });

    // Every stop route (panic key, tray, safe word, leash gate) runs PanicSurfaces.StopAll; WPF GameSurfaces.cs:76.
    [Fact]
    public void Tc_PanicClosesItAndItsClocksInOneTick() => RunTc("full", (shell, w, sent) =>
    {
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage("{\"type\":\"exit\"}");
        Assert.True(w.TcWatchRunning && w.TcCloseClockRunning);
        PanicSurfaces.StopAll("tc safe word test", shell);
        Assert.False(GameWindow.IsAnyOpen());
        Assert.False(w.TcWatchRunning);
        Assert.False(w.TcCloseClockRunning);
        var last = sent.Last();
        Assert.Equal("suspend", (string?)last["type"]);
        Assert.Equal(TcHostRules.ReasonPanic, (string?)last["reason"]);
        Assert.True((bool)last["on"]!);
        w.HandleMessage("{\"type\":\"ready\"}");   // a late frame after panic reopens nothing
        Assert.False(w.TcWatchRunning);
        Assert.Single(sent, f => (string?)f["type"] == "init");
    });

    [Fact]
    public void Tc_EscapePausesOnceUp_ASecondEscapeClosesIt() => RunTc("small", (shell, w, sent) =>
    {
        var s = CoreSettings.Current;
        var (oldKey, oldEnabled) = (s.PanicKey, s.PanicKeyEnabled);
        try
        {
            (s.PanicKey, s.PanicKeyEnabled) = ("Escape", true);
            w.Activate();
            Dispatcher.UIThread.RunJobs();
            w.HandleMessage("{\"type\":\"ready\"}");
            sent.Clear();
            Assert.Same(w, GameWindow.EscapePauseInFront());
            var t = new DateTime(2026, 1, 1, 12, 0, 0);
            shell.HandlePanicKeyPress(t);
            Dispatcher.UIThread.RunJobs();
            Assert.True(GameWindow.IsAnyOpen());
            Assert.Equal("kept-escape", (string?)Assert.Single(sent)["type"]);
            var pulses = new List<BackRoomHaptic>();
            w.TcHaptic = pulses.Add;
            w.HandleMessage(TcPulse);
            shell.HandlePanicKeyPress(t.AddSeconds(1));
            Dispatcher.UIThread.RunJobs();
            Assert.False(GameWindow.IsAnyOpen());   // the second Escape closes it, and the pulse stops on that call
            Assert.True(pulses[^1].IsStop);
        }
        finally { (s.PanicKey, s.PanicKeyEnabled) = (oldKey, oldEnabled); }
    });

    // WPF TcHostService.OpenTierCard (:319-331): the nudge holds the run (suspend focus) and opens the tier card, with no
    // Lockdown check there or in ShowVaultGate; docs/avalonia-decisions.html records no owner decision against it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tc_NudgeHoldsTheRunAndOpensTheTierCardAsWpfDoesInLockdownToo(bool lockdown) => RunTc("small", (shell, w, sent) =>
    {
        var old = LockdownService.Current;
        var oldShell = GameWindow.TcShell;
        GameWindow.TcShell = () => shell;
        var oldReconnect = TierGate.ReconnectIsTheAnswerProvider;
        TierGate.ReconnectIsTheAnswerProvider = () => false;
        var ld = LockdownService.Current = new LockdownService();
        try
        {
            if (lockdown) ld.Activate(TimeSpan.FromMinutes(30));
            w.HandleMessage("{\"type\":\"nudge\",\"where\":\"ending\",\"want\":\"upgrade\"}");
            Dispatcher.UIThread.RunJobs();
            var hold = Assert.Single(sent, f => (string?)f["type"] == "suspend");
            Assert.Equal(TcHostRules.Suspend(true, TcHostRules.ReasonFocus).ToString(Newtonsoft.Json.Formatting.None),
                hold.ToString(Newtonsoft.Json.Formatting.None));
            Assert.NotNull(ConditioningControlPanel.Avalonia.Views.Dialogs.VaultGateDialog.Open);
            Assert.True(GameWindow.IsAnyOpen());
        }
        finally
        {
            ConditioningControlPanel.Avalonia.Views.Dialogs.VaultGateDialog.Open?.Close();
            ld.Deactivate();
            LockdownService.Current = old;
            GameWindow.TcShell = oldShell;
            TierGate.ReconnectIsTheAnswerProvider = oldReconnect;
        }
    });

    private const string TcPulse = "{\"type\":\"haptic\",\"level\":0.6,\"ms\":2000}";

    // WPF TcHostService.cs:168: panic (key, tray, safe word, leash gate all run StopAll) stops our pulse on the same call.
    [Fact]
    public void Tc_PanicSurfacesStopAllStopsThePulseInTheSameTick() => RunTc("small", (shell, w, _) =>
    {
        var pulses = new List<BackRoomHaptic>();
        w.TcHaptic = pulses.Add;
        w.HandleMessage("{\"type\":\"ready\"}");
        w.HandleMessage(TcPulse);
        w.HandleMessage("{\"type\":\"haptic\",\"level\":0,\"ms\":200}");   // no level: not a pulse, not a stop (WPF Plays)
        var p = Assert.Single(pulses);
        Assert.Equal((TcFeelRules.Station, 0.6, 2000), (p.Station, p.Level, p.Ms));
        PanicSurfaces.StopAll("tc safe word test", shell);
        Assert.False(GameWindow.IsAnyOpen());
        Assert.Equal(2, pulses.Count);
        Assert.True(pulses[^1].IsStop);
        Assert.Equal(TcFeelRules.Station, pulses[^1].Station);
        w.HandleMessage(TcPulse);   // a late frame plays nothing
        Assert.Equal(2, pulses.Count);
    });

    // WPF TcHostService.Feel.cs:75-111: gentle and motion follow the app while the window is up; close lets go.
    [Fact]
    public void Tc_LiveSettingsReachThePageUntilClose() => RunTc("small", (_, w, sent) =>
    {
        var s = CoreSettings.Current;
        var old = s.MotionLevel;
        try
        {
            w.HandleMessage("{\"type\":\"ready\"}");
            sent.Clear();
            Assert.Same(s, w.TcWatchedSettings);
            s.MotionLevel = old == ConditioningControlPanel.Models.MotionLevel.Off ? ConditioningControlPanel.Models.MotionLevel.Reduced : ConditioningControlPanel.Models.MotionLevel.Off;
            var f = Assert.Single(sent);
            Assert.Equal("setting", (string?)f["type"]);
            Assert.Equal(TcFeelRules.KeyMotion, (string?)f["key"]);
            Assert.Equal(TcHostRules.MotionWire(s.MotionLevel), (string?)f["value"]);
            w.Close();
            Assert.Null(w.TcWatchedSettings);
            sent.Clear();
            s.MotionLevel = old;
            Assert.DoesNotContain(sent, x => (string?)x["type"] == "setting");
        }
        finally { s.MotionLevel = old; }
    });

    [Fact]
    public void Tc_InitEmitsCapsLighterOggAudioAndShmCompositorFromLinuxProbes() => RunTc("full", (_, w, sent) =>
    {
        var s = CoreSettings.Current;
        var savedLighter = s.LighterEffects;
        var savedLinuxTier = SoftwareRender.LinuxTier;
        var oldOgg = GameWindow.TcOggAudioPresent;
        var oldShm = GameWindow.TcShmCompositorActive;
        SoftwareRender.ResetForTests();
        try
        {
            SoftwareRender.LinuxTier = true;
            SoftwareRender.HardwareProbeForTests = () => new RenderBudget.LinuxHardwareCapabilities(
                SkiaSoftware: false,
                SoftwareWebKitOrGlEnv: false,
                Gpus: new[]
                {
                    new RenderBudget.LinuxGpuDevice("card0", 0x1002u, 0x13c0u, false),
                    new RenderBudget.LinuxGpuDevice("card1", 0x10deu, 0x2704u, true),
                },
                MemTotalKb: 64L * 1024 * 1024,
                MemAvailableKb: 32L * 1024 * 1024,
                ProcessorCount: 16);

            // Capable dual-GPU desktop under Auto -> lighter: false, missing libgstogg.so -> oggAudio: false, SHM compositor -> true
            s.LighterEffects = LighterEffectsMode.Auto;
            GameWindow.TcOggAudioPresent = () => false;
            GameWindow.TcShmCompositorActive = () => true;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            var caps = (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!;
            Assert.False((bool)caps["lighter"]!);
            Assert.False((bool)caps["oggAudio"]!);
            Assert.True((bool)caps["shmCompositor"]!);

            // Off on SHM compositor host -> lighter: false AND shmCompositor: false (restores full Off fidelity)
            s.LighterEffects = LighterEffectsMode.Off;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            caps = (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!;
            Assert.False((bool)caps["lighter"]!);
            Assert.False((bool)caps["shmCompositor"]!);

            // On with SHM active -> lighter: true and shmCompositor: true
            s.LighterEffects = LighterEffectsMode.On;
            GameWindow.TcOggAudioPresent = () => true;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            caps = (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!;
            Assert.True((bool)caps["lighter"]!);
            Assert.True((bool)caps["oggAudio"]!);
            Assert.True((bool)caps["shmCompositor"]!);

            // On with zero-copy Mesa -> shmCompositor omitted
            GameWindow.TcShmCompositorActive = () => null;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            caps = (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!;
            Assert.True((bool)caps["lighter"]!);
            Assert.Null(caps["shmCompositor"]);

            // Constrained hardware under Auto -> lighter: true; Off -> lighter: false
            SoftwareRender.HardwareProbeForTests = () => new RenderBudget.LinuxHardwareCapabilities(
                false, false, new[] { new RenderBudget.LinuxGpuDevice("card0", 0x1af4u, 0x1050u, true) },
                4L * 1024 * 1024, 2L * 1024 * 1024, 4);
            s.LighterEffects = LighterEffectsMode.Auto;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.True((bool)sent.Last(f => (string?)f["type"] == "init")["caps"]!["lighter"]!);

            s.LighterEffects = LighterEffectsMode.Off;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            Assert.False((bool)sent.Last(f => (string?)f["type"] == "init")["caps"]!["lighter"]!);

            // Off Linux (Windows): lighter, oggAudio, and shmCompositor omitted
            SoftwareRender.LinuxTier = false;
            GameWindow.TcOggAudioPresent = () => null;
            GameWindow.TcShmCompositorActive = () => null;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            caps = (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!;
            Assert.Null(caps["lighter"]);
            Assert.Null(caps["oggAudio"]);
            Assert.Null(caps["shmCompositor"]);
        }
        finally
        {
            GameWindow.TcShmCompositorActive = oldShm;
            GameWindow.TcOggAudioPresent = oldOgg;
            SoftwareRender.ResetForTests();
            SoftwareRender.LinuxTier = savedLinuxTier;
            s.LighterEffects = savedLighter;
        }
    });

    [Fact]
    public void Tc_ResolveShmCompositorMatchesForceShmRules()
    {
        Assert.Null(GameWindow.ResolveTcShmCompositor(false, _ => "1", _ => true));
        Assert.True(GameWindow.ResolveTcShmCompositor(true, k => k == LinuxWebKitEnv.ForceShm ? "1" : null, _ => false));
        Assert.True(GameWindow.ResolveTcShmCompositor(true, _ => null, p => p == "/sys/module/nvidia"));
        Assert.Null(GameWindow.ResolveTcShmCompositor(true, k => k == LinuxWebKitEnv.ForceShm ? "0" : null, p => p == "/sys/module/nvidia"));
        Assert.Null(GameWindow.ResolveTcShmCompositor(true, k => k == LinuxWebKitEnv.DisableDmabuf ? "1" : null, p => p == "/sys/module/nvidia"));
        Assert.Null(GameWindow.ResolveTcShmCompositor(true, _ => null, _ => false));
    }

    [Fact]
    public void Tc_LighterEffectsChangeAndLateDetectionPushLiveSettingUntilClose() => RunTc("small", (_, w, sent) =>
    {
        var s = CoreSettings.Current;
        var savedLighter = s.LighterEffects;
        var savedLinuxTier = SoftwareRender.LinuxTier;
        var oldShm = GameWindow.TcShmCompositorActive;
        SoftwareRender.ResetForTests();
        try
        {
            SoftwareRender.LinuxTier = true;
            GameWindow.TcShmCompositorActive = () => true;
            s.LighterEffects = LighterEffectsMode.Auto;
            w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
            sent.Clear();

            // Switching LighterEffects pushes setting frames for both lighter and shmCompositor
            s.LighterEffects = LighterEffectsMode.On;
            Assert.Equal(2, sent.Count);
            Assert.True((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyLighter)["value"]!);
            Assert.True((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyShmCompositor)["value"]!);

            // Off disables both lighter and shmCompositor live even on an SHM host
            sent.Clear();
            s.LighterEffects = LighterEffectsMode.Off;
            Assert.Equal(2, sent.Count);
            Assert.False((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyLighter)["value"]!);
            Assert.False((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyShmCompositor)["value"]!);

            // Auto re-enables shmCompositor while keeping lighter false on capable GPU
            sent.Clear();
            s.LighterEffects = LighterEffectsMode.Auto;
            Assert.Equal(2, sent.Count);
            Assert.False((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyLighter)["value"]!);
            Assert.True((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyShmCompositor)["value"]!);

            // Late Skia CPU detection under Auto pushes updated setting frames live
            sent.Clear();
            SoftwareRender.Report(true);
            Assert.True((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyLighter)["value"]!);
            Assert.True((bool)Assert.Single(sent, f => (string?)f["type"] == "setting" && (string?)f["key"] == GameWindow.TcKeyShmCompositor)["value"]!);

            // Closing unhooks both settings and SoftwareRender.Detected
            w.Close();
            sent.Clear();
            s.LighterEffects = LighterEffectsMode.Off;
            Assert.DoesNotContain(sent, x => (string?)x["type"] == "setting");
        }
        finally
        {
            GameWindow.TcShmCompositorActive = oldShm;
            SoftwareRender.ResetForTests();
            SoftwareRender.LinuxTier = savedLinuxTier;
            s.LighterEffects = savedLighter;
        }
    });

    /// <summary>7.4.10: the server's Christmas switch (radio.json "tc" block, held by TcSeasonGate) reaches the page as
    /// <c>caps.season</c> on every ready, absent while the server said nothing.</summary>
    [Fact]
    public void Tc_EveryReadyCarriesTheServersSeasonWord() => RunTc("small", (_, w, sent) =>
    {
        var saved = TcSeasonGate.Server;
        try
        {
            JObject Caps()
            {
                w.HandleMessage("{\"type\":\"ready\",\"protocol\":1}");
                return (JObject)sent.Last(f => (string?)f["type"] == "init")["caps"]!;
            }

            TcSeasonGate.SetServer(TcChristmas.Unset);
            Assert.Null(Caps()["season"]);
            TcSeasonGate.SetServer(TcChristmas.Off);
            Assert.Equal("off", (string?)Caps()["season"]);
            TcSeasonGate.SetServer(TcChristmas.On);   // a flip between two readies (the Main menu reload) is picked up
            Assert.Equal("christmas", (string?)Caps()["season"]);
            TcSeasonGate.SetServer(TcChristmas.Unset);
            Assert.Null(Caps()["season"]);
        }
        finally { TcSeasonGate.SetServer(saved); }
    });
}
