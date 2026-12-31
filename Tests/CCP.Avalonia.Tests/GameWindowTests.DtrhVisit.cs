using System;
using System.Collections.Generic;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows.EmiDesk;
using ConditioningControlPanel.Services.Haptics;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

// game-dtrh: visit hooks, audio pack, haptics feed and the locked mandatory video (WPF DtrhHostService.cs:146-153,386-396,1036-1046).
public sealed partial class GameWindowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dtrh_CloseOrPanicRestoresPanel(bool panic) => RunDtrh(lab: true, (shell, _, _, _) =>
    {
        var lifetimeField = typeof(global::Avalonia.Application).GetField("_applicationLifetime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var app = global::Avalonia.Application.Current!;
        var previousLifetime = lifetimeField.GetValue(app);
        lifetimeField.SetValue(app, new global::Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime
            { MainWindow = shell, ShutdownMode = global::Avalonia.Controls.ShutdownMode.OnExplicitShutdown });
        var (oldAvatar, oldDetached) = (CoreSettings.Current.AvatarEnabled, CoreSettings.Current.AvatarTubeDetached);
        CoreSettings.Current.AvatarEnabled = true;
        CoreSettings.Current.AvatarTubeDetached = false;
        try
        {
            shell.ShowFromTray();
            Assert.True(shell.IsVisible);
            var tube = shell.Tube!;
            Assert.True(tube.IsVisible);
            var w = GameWindow.Launch("dtrh")!;
            Assert.False(shell.IsVisible);
            Assert.False(tube.IsVisible);
            if (panic) GameWindow.CloseAllForPanic();
            else w.Close();
            Assert.True(shell.IsVisible);
            Assert.True(tube.IsVisible);
        }
        finally
        {
            shell.Tube?.Close();
            (CoreSettings.Current.AvatarEnabled, CoreSettings.Current.AvatarTubeDetached) = (oldAvatar, oldDetached);
            lifetimeField.SetValue(app, previousLifetime);
        }
    });

    [Fact]
    public void Dtrh_OpenNotesUsageAsksAudioAndEmiHearsOpenAndClose() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var (oldPack, oldUsage, oldMoment) = (GameWindow.RaceRequestPack, GameWindow.RaceNoteUsage, EmiTargets.Moment);
        var packs = new List<string>();
        var usage = new List<string>();
        var moments = new List<string>();
        try
        {
            GameWindow.RaceRequestPack = packs.Add;
            GameWindow.RaceNoteUsage = usage.Add;
            EmiTargets.Moment = (m, ctx) => moments.Add(ctx == null ? m : m + ":" + JObject.FromObject(ctx)["minutes"]);
            var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            GameWindow.DtrhUtcNow = () => t0;
            var w = GameWindow.Launch("dtrh")!;
            Assert.Equal(new[] { "audio-web" }, packs);
            Assert.Equal(new[] { "dtrh" }, usage);
            Assert.Equal(new[] { "dtrhOpened" }, moments);
            GameWindow.DtrhUtcNow = () => t0.AddMinutes(7);
            w.Close();
            Assert.Equal(new[] { "dtrhOpened", "dtrhClosed:7" }, moments);
        }
        finally { GameWindow.RaceRequestPack = oldPack; GameWindow.RaceNoteUsage = oldUsage; EmiTargets.Moment = oldMoment; }
    });

    [Fact]
    public void Dtrh_HapticStateAndEveryBarkReachTheDirector() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var (oldState, oldEvent) = (GameWindow.DtrhHapticState, GameWindow.DtrhHapticEvent);
        var states = new List<double>();
        var events = new List<string?>();
        try
        {
            GameWindow.DtrhHapticState = o => states.Add((double)o["depth"]!);
            GameWindow.DtrhHapticEvent = o => events.Add((string?)o["event"]);
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            w.HandleMessage("{type:'haptic-state',running:true,depth:0.4,melt:0.1}");
            w.HandleMessage("{type:'bark',event:'combo-big'}");
            w.HandleMessage("{type:'bark',event:'effect-fired',kind:'flash'}");
            Assert.Equal(new[] { 0.4 }, states);
            Assert.Equal(new[] { "combo-big", "effect-fired" }, events);
            w.Close();
        }
        finally { GameWindow.DtrhHapticState = oldState; GameWindow.DtrhHapticEvent = oldEvent; }
    });

    // WPF DtrhHostService.cs:226,379,606,870,909,1071: the real director follows the window, the run and a covering video.
    [Fact]
    public void Dtrh_HapticDirectorFollowsOpenRunVideoAndClose() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var oldVideo = ConditioningControlPanel.CoreEngine.Video;
        var video = new ConditioningControlPanel.Services.MandatoryVideoScheduler(null!);
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var started = typeof(ConditioningControlPanel.Services.MandatoryVideoScheduler).GetField("VideoStarted", flags)!;
        var ended = typeof(ConditioningControlPanel.Services.MandatoryVideoScheduler).GetField("VideoEnded", flags)!;
        try
        {
            ConditioningControlPanel.CoreEngine.Video = video;
            var w = GameWindow.Launch("dtrh")!;
            Assert.True(DtrhHapticDirector.Snapshot.Active);
            Assert.False(DtrhHapticDirector.Snapshot.RunActive);
            w.HandleMessage("{type:'ready'}");
            w.HandleMessage("{type:'run-started'}");
            Assert.True(DtrhHapticDirector.Snapshot.RunActive);
            Assert.IsType<Action>(started.GetValue(video)).Invoke();
            Assert.True(DtrhHapticDirector.Snapshot.VideoCovering);
            Assert.IsType<Action>(ended.GetValue(video)).Invoke();
            Assert.False(DtrhHapticDirector.Snapshot.VideoCovering);
            // WPF :346,607,817: the in-world Freeze holds the toy, lifts with the bubble or the run's end.
            w.HandleMessage("{type:'freeze-state',on:true}");
            Assert.True(DtrhHapticDirector.Snapshot.WorldFrozen);
            w.HandleMessage("{type:'freeze-state',on:false}");
            Assert.False(DtrhHapticDirector.Snapshot.WorldFrozen);
            w.HandleMessage("{type:'freeze-state',on:true}");
            w.HandleMessage("{type:'run-ended',abandoned:true}");
            Assert.False(DtrhHapticDirector.Snapshot.WorldFrozen);
            Assert.False(DtrhHapticDirector.Snapshot.RunActive);
            Assert.True(DtrhHapticDirector.Snapshot.Active);
            w.Close();
            Assert.False(DtrhHapticDirector.Snapshot.Active);
            Assert.Null(started.GetValue(video));
            Assert.Null(ended.GetValue(video));
        }
        finally
        {
            if (DtrhHapticDirector.Snapshot.Active) DtrhHapticDirector.OnClosed();
            ConditioningControlPanel.CoreEngine.Video = oldVideo;
        }
    });

    // Review P2: WPF DtrhHostService.cs:814-837,1073: the Freeze holds the primary video and the spoken line,
    // releases them with the bubble or the run's end, and a close while frozen releases them too.
    [Fact]
    public void Dtrh_WorldFreezePausesVideoAndVoiceUntilItLiftsOrTheHostCloses() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var old = GameWindow.DtrhFreezeMedia;
        var media = new List<bool>();
        try
        {
            GameWindow.DtrhFreezeMedia = media.Add;
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            w.HandleMessage("{type:'run-started'}");
            w.HandleMessage("{type:'freeze-state',on:true}");
            w.HandleMessage("{type:'freeze-state',on:true}");                    // idempotent, as WPF :816
            w.HandleMessage("{type:'freeze-state',on:false}");
            Assert.Equal(new[] { true, false }, media);
            w.HandleMessage("{type:'freeze-state',on:true}");
            w.HandleMessage("{type:'run-ended',abandoned:true}");
            Assert.Equal(new[] { true, false, true, false }, media);
            w.HandleMessage("{type:'run-started'}");
            w.HandleMessage("{type:'freeze-state',on:true}");
            w.Close();
            Assert.Equal(new[] { true, false, true, false, true, false }, media);
        }
        finally { GameWindow.DtrhFreezeMedia = old; }
    });

    [Fact]
    public void Dtrh_RunningDescentLocksMandatoryVideo() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var oldFloat = ConditioningControlPanel.CoreSettings.Current.MandatoryVideoFloating;
        try
        {
            ConditioningControlPanel.CoreSettings.Current.MandatoryVideoFloating = true;
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            Assert.False(MandatoryVideoOverlay.LockedRun);
            Assert.True(MandatoryVideoOverlay.Floats(false));
            w.HandleMessage("{type:'run-started'}");
            Assert.True(MandatoryVideoOverlay.LockedRun);
            Assert.False(MandatoryVideoOverlay.Floats(false));
            w.Close();
            Assert.False(MandatoryVideoOverlay.LockedRun);
        }
        finally { ConditioningControlPanel.CoreSettings.Current.MandatoryVideoFloating = oldFloat; }
    });

    // Review P1: a panic must not leave a run-end farewell wave to play after the mixer's 400 ms mute.
    // Panic then the 1,200 ms watchdog (teardown), and panic then a page that settles, both end without it.
    [Fact]
    public void Dtrh_PanicEndsTheRunWithoutAFarewellWave() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var old = GameWindow.DtrhHapticRunEnded;
        var farewells = new List<bool>();
        try
        {
            GameWindow.DtrhHapticRunEnded = farewells.Add;
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            w.HandleMessage("{type:'run-started'}");
            w.HandleMessage("{type:'run-ended',abandoned:true}");
            Assert.Equal(new[] { true }, farewells);                              // an ordinary end keeps the wave

            w.HandleMessage("{type:'run-started'}");
            w.HandleMessage("{type:'run-progress',score:10,durationSec:180}");
            Assert.True(GameWindow.HandleDtrhPanic());                            // end-run posted, watchdog armed
            w.Close();                                                            // what the watchdog does
            Assert.Equal(new[] { true, false }, farewells);                       // the teardown booking: no wave

            w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            w.HandleMessage("{type:'run-started'}");
            Assert.True(GameWindow.HandleDtrhPanic());
            w.HandleMessage("{type:'run-ended',abandoned:true}");                 // the page settled in time
            Assert.Equal(new[] { true, false, false }, farewells);
            w.Close();
        }
        finally { GameWindow.DtrhHapticRunEnded = old; }
    });
    // Review P1 (cloud): panic stops the real director before end-run; an unresponsive page that keeps
    // barking through the 1,200 ms watchdog wait cannot drive the toy.
    [Fact]
    public void Dtrh_PanicStopsTheToyBeforeAnUnresponsivePageSettles() => RunDtrh(lab: true, (_, _, _, _) =>
    {
        var settings = ConditioningControlPanel.CoreSettings.Current;
        var oldHapticSettings = settings.Haptics;
        var oldHaptics = ConditioningControlPanel.CoreHaptics.Service;
        var hs = new ConditioningControlPanel.Models.HapticSettings { Enabled = true };
        hs.EnsureV2Migrated();
        var haptics = new ConditioningControlPanel.Services.HapticService(hs);
        haptics.DeviceManager.Register(new ConnectedToy());
        var sequences = (System.Collections.ICollection)typeof(ConditioningControlPanel.Services.Haptics.Core.HapticMixer)
            .GetField("_sequences", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(haptics.Mixer)!;
        bool WaitLive(int n) { var until = DateTime.UtcNow.AddSeconds(5); while (sequences.Count != n && DateTime.UtcNow < until) System.Threading.Thread.Sleep(10); return sequences.Count == n; }
        try
        {
            settings.Haptics = hs;
            ConditioningControlPanel.CoreHaptics.Service = haptics;
            var w = GameWindow.Launch("dtrh")!;
            w.HandleMessage("{type:'ready'}");
            w.HandleMessage("{type:'run-started'}");
            Assert.True(DtrhHapticDirector.IsReady);
            Assert.True(WaitLive(1));                                             // the drop-in wave is on the toy

            Assert.True(GameWindow.HandleDtrhPanic());                            // end-run posted, page silent
            Assert.False(DtrhHapticDirector.Snapshot.Active);
            Assert.False(DtrhHapticDirector.IsReady);
            Assert.True(WaitLive(0));                                             // the wave was cut at once
            w.HandleMessage("{type:'haptic-state',running:true,depth:1,melt:1}");
            w.HandleMessage("{type:'bark',event:'detonated'}");
            System.Threading.Thread.Sleep(100);
            Assert.Equal(0, sequences.Count);                                     // nothing new reaches the toy
            w.Close();                                                            // what the watchdog does
        }
        finally
        {
            DtrhHapticDirector.OnClosed();
            ConditioningControlPanel.CoreHaptics.Service = oldHaptics;
            settings.Haptics = oldHapticSettings;
            haptics.Dispose();
        }
    });

    private sealed class ConnectedToy : ConditioningControlPanel.Services.Haptics.Core.IHapticProviderV2
    {
        public string Key => "test-connected";
        public string DisplayName => Key;
        public bool IsConnected => true;
        public IReadOnlyList<ConditioningControlPanel.Services.Haptics.Core.HapticDevice> Devices => Array.Empty<ConditioningControlPanel.Services.Haptics.Core.HapticDevice>();
#pragma warning disable CS0067
        public event EventHandler<ConditioningControlPanel.Services.Haptics.Core.HapticToyEvent>? ToyEvent;
        public event EventHandler? DevicesChanged;
        public event EventHandler<string>? Error;
#pragma warning restore CS0067
        public System.Threading.Tasks.Task<bool> ConnectAsync(System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.FromResult(true);
        public System.Threading.Tasks.Task DisconnectAsync() => System.Threading.Tasks.Task.CompletedTask;
        public System.Threading.Tasks.Task SetOutputsAsync(string id, IReadOnlyList<ConditioningControlPanel.Services.Haptics.Core.ActuatorOutput> outputs, System.Threading.CancellationToken ct) => System.Threading.Tasks.Task.CompletedTask;
        public System.Threading.Tasks.Task StopAllAsync() => System.Threading.Tasks.Task.CompletedTask;
        public System.Threading.Tasks.Task<bool> PingAsync() => System.Threading.Tasks.Task.FromResult(true);
        public void Dispose() { }
    }
}
