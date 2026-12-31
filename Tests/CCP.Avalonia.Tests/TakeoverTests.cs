using System;
using System.Linq;
using System.IO;
using Avalonia.Media;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services.Companion;
using ConditioningControlPanel.Avalonia.Views.AvatarTube;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using DndGuard = ConditioningControlPanel.Services.UI.DndGuard;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>Takeover on this head (shell-autonomy): the switch arms Core AutonomyScheduler only with
/// consent + entitlement, the state hero follows it, Lockdown refuses stopping it (#514) and panic
/// stops it (brief safety rule) without unticking the saved switch.</summary>
public sealed class TakeoverTests
{
    // The first setup owns process-wide fonts. Use the shipped bootstrap even in a focused run,
    // so these tests and later panic tests can resolve Inter and the WPF font fallbacks.

    [Fact]
    public async Task SwitchArmsItLockdownHoldsItPanicStopsIt()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            s.PanicKeyEnabled = true;
            s.PanicKey = "F8";
            s.AutonomyConsentGiven = true;
            s.AutonomyResumeOnStartup = false;
            var shell = new MainShellWindow();
            shell.Show();
            _ = shell.Named<Control>("BambiTakeoverTab");   // the status lines below live in this cold tab
            Border Pill() => shell.GetVisualDescendants().OfType<Border>().First(b => b.Name == "TakeoverActivePill");
            string? Text(string name) => shell.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Name == name).Text;
            LockdownService? ld = null;
            try
            {
                // No entitlement: the setting saves, nothing arms.
                CoreEntitlement.HasPremiumProvider = () => false;
                shell.SetAutonomyEnabled(true);
                Assert.False(shell.Autonomy.IsEnabled);

                CoreEntitlement.HasPremiumProvider = () => true;
                Assert.True(shell.SetAutonomyEnabled(true));
                Dispatcher.UIThread.RunJobs();
                Assert.True(shell.Autonomy.IsEnabled);
                Assert.True(Pill().IsVisible);

                // Lockdown: neither the switch nor the panic key stops a running Takeover.
                ld = LockdownService.Current = new LockdownService();
                ld.Activate(TimeSpan.FromMinutes(30));
                var escapes = 0;
                ld.EscapeAttempted += _ => escapes++;
                Assert.True(shell.SetAutonomyEnabled(false));
                Assert.Equal(0, escapes);   // WPF #514: the message only, no Stop tripwire
                shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
                Assert.True(shell.Autonomy.IsEnabled);
                Assert.True(s.AutonomyModeEnabled);
                void RightClickPill()
                {
                    shell.UpdateLayout();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    var at = Pill().TranslatePoint(new Rect(Pill().Bounds.Size).Center, shell)!.Value;
                    shell.MouseDown(at, global::Avalonia.Input.MouseButton.Right);
                    shell.MouseUp(at, global::Avalonia.Input.MouseButton.Right);
                    Dispatcher.UIThread.RunJobs();
                }
                RightClickPill();   // ccp-bugs #2014: the pill's right click is the tab's Stop, Lockdown included
                Assert.True(shell.Autonomy.IsEnabled && s.AutonomyModeEnabled);
                ld.Deactivate();
                foreach (var owned in shell.OwnedWindows.ToArray()) owned.Close();   // Lockdown's "you cannot stop" messages
                Dispatcher.UIThread.RunJobs();
                RightClickPill();
                Assert.False(shell.Autonomy.IsEnabled || s.AutonomyModeEnabled || Pill().IsVisible);
                Assert.True(shell.SetAutonomyEnabled(true));
                Dispatcher.UIThread.RunJobs();

                // Panic stops her; the saved switch stays as the user set it.
                shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 10));
                Dispatcher.UIThread.RunJobs();
                Assert.False(shell.Autonomy.IsEnabled);
                Assert.True(s.AutonomyModeEnabled);
                Assert.False(Pill().IsVisible);
                // The tab shows her stopped, too.
                Assert.Equal("○ DORMANT", Text("TxtTakeoverStatus"));

            }
            finally
            {
                shell.Autonomy.Stop();
                ld?.Dispose();
                LockdownService.Current = null;
                CoreEntitlement.HasPremiumProvider = null;
                s.AutonomyModeEnabled = s.AutonomyConsentGiven = false;
                CoreEngine.Stop();
                shell.RequestExit();
            }
            return Task.CompletedTask;
        });
    }

    private sealed class FakeBubbleCountHost : IBubbleCountHost
    {
        public void Show(string path, int difficulty, bool strict, Action<bool> onComplete) { }
        public void ShowMessage(string text, int ms, Action then) { }
        public void CloseAll() { }
        public double LastVideoDurationSeconds => 0;
    }

    /// <summary>takeover-actions: the actions ported to this head do what WPF's PerformAction does,
    /// the ones with no surface are never picked, panic hands the pink pulse back, and the voice
    /// hint follows the mic state.</summary>
    [Fact]
    public async Task PortedActionsPerformMissingOnesAreNeverPicked()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            s.PanicKeyEnabled = true;
            s.PanicKey = "F8";
            s.AutonomyConsentGiven = true;
            s.AutonomyResumeOnStartup = false;
            var shell = new MainShellWindow();
            shell.Show();
            var oldBubbleCount = CoreEngine.BubbleCount;
            var (pinkOn, pinkOpacity) = (s.PinkFilterEnabled, s.PinkFilterOpacity);
            try
            {
                // No surface on this head: never picked (WPF skips an unavailable action).
                foreach (var a in new[] { AutonomyActionType.SpiralPulse, AutonomyActionType.BrainDrainPulse,
                             AutonomyActionType.WebVideo, AutonomyActionType.WallpaperShuffle, AutonomyActionType.SpokenMantra })
                    Assert.False(shell.Autonomy.CanPerform(a), a.ToString());
                Assert.False(shell.Autonomy.CanPerform(AutonomyActionType.MindWipe));   // CoreMindWipe unseeded
                Assert.False(shell.Autonomy.CanPerform(AutonomyActionType.PinkFilterPulse));   // no compositor headless

                CoreEntitlement.HasPremiumProvider = () => true;
                Assert.True(shell.SetAutonomyEnabled(true));
                Dispatcher.UIThread.RunJobs();

                // Bubble Count: a forced game (WPF TriggerGame(forceTest: true)), engine off, card off.
                var bc = CoreEngine.BubbleCount = new BubbleCountScheduler(new FakeBubbleCountHost());
                s.BubbleCountEnabled = false;
                Assert.True(shell.Autonomy.CanPerform(AutonomyActionType.BubbleCount));
                shell.PerformAutonomy(AutonomyActionType.BubbleCount);
                Assert.True(bc.IsBusy);
                bc.ForceCleanup();

                // Pink pulse: boosted and held up with the engine off, then handed back on panic.
                s.PinkFilterEnabled = false;
                s.PinkFilterOpacity = 10;
                shell.PerformAutonomy(AutonomyActionType.PinkFilterPulse);
                Assert.True(s.PinkFilterEnabled);
                Assert.Equal(30, s.PinkFilterOpacity);
                Assert.True(PinkFilterOverlay.PulseHold);
                shell.HandlePanicKeyPress(new DateTime(2026, 1, 1, 12, 0, 0));
                Dispatcher.UIThread.RunJobs();
                Assert.False(shell.Autonomy.IsEnabled);
                Assert.False(s.PinkFilterEnabled);
                Assert.Equal(10, s.PinkFilterOpacity);
                Assert.False(PinkFilterOverlay.PulseHold);

                // Voice hint (WPF RefreshAutonomyVoiceHint): off, then on with no speech engine.
                var tab = shell.Named<global::ConditioningControlPanel.Avalonia.Views.Tabs.BambiTakeoverTabView>("BambiTakeoverTab")!;   // a cold tab: Named creates it
                var hint = tab.GetLogicalDescendants().OfType<TextBlock>().First(x => x.Name == "TxtAutonomyVoiceHint");
                s.AutonomyCanTriggerVoiceCommand = false;
                tab.RefreshAutonomyVoiceHint();
                Assert.Equal(global::ConditioningControlPanel.Localization.Loc.Get("takeover_voice_hint_off"), hint.Text);
                s.AutonomyCanTriggerVoiceCommand = s.MicConsentGiven = true;
                tab.RefreshAutonomyVoiceHint();
                Assert.Equal(global::ConditioningControlPanel.Localization.Loc.Get("takeover_voice_hint_no_mic"), hint.Text);
            }
            finally
            {
                shell.Autonomy.Stop();
                CoreEngine.BubbleCount = oldBubbleCount;
                CoreEntitlement.HasPremiumProvider = null;
                s.AutonomyModeEnabled = s.AutonomyConsentGiven = false;
                s.AutonomyCanTriggerVoiceCommand = s.MicConsentGiven = false;
                Dispatcher.UIThread.RunJobs();
                PinkFilterOverlay.PulseHold = false;
                (s.PinkFilterEnabled, s.PinkFilterOpacity) = (pinkOn, pinkOpacity);
                CoreEngine.Stop();
                shell.RequestExit();
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>Headless shell with Takeover armed, a stepped pulse clock and the pink/bubble state
    /// saved; <paramref name="body"/> gets the shell and the queued 30 s timer callbacks.</summary>
    private static Task WithArmedShell(Action<MainShellWindow, System.Collections.Generic.List<Action>> body) =>
        AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var s = CoreSettings.Current;
            var resume = s.AutonomyResumeOnStartup;
            s.AutonomyConsentGiven = true;
            s.AutonomyResumeOnStartup = false;
            var (pinkOn, pinkOpacity) = (s.PinkFilterEnabled, s.PinkFilterOpacity);
            var (start, stop) = (CoreBubbles.StartAction, CoreBubbles.StopAction);
            var shell = new MainShellWindow();
            shell.Show();
            var timers = new System.Collections.Generic.List<Action>();
            shell.PulseTimer = (a, _) => timers.Add(a);
            try
            {
                CoreEntitlement.HasPremiumProvider = () => true;
                Assert.True(shell.SetAutonomyEnabled(true));
                Dispatcher.UIThread.RunJobs();
                body(shell, timers);
            }
            finally
            {
                shell.Autonomy.Stop();
                Dispatcher.UIThread.RunJobs();
                PinkFilterOverlay.PulseHold = false;
                (s.PinkFilterEnabled, s.PinkFilterOpacity) = (pinkOn, pinkOpacity);
                (CoreBubbles.StartAction, CoreBubbles.StopAction) = (start, stop);
                s.AutonomyResumeOnStartup = resume;
                CoreEntitlement.HasPremiumProvider = null;
                s.AutonomyModeEnabled = s.AutonomyConsentGiven = false;
                CoreEngine.Stop();
                shell.RequestExit();
            }
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    public Task PinkPulseReturnsOnlyTheOverlayItStarted(bool aiFirst, bool cancel, bool remoteJoins) => WithArmedShell((shell, timers) =>
    {
        var s = CoreSettings.Current;
        var saved = (s.PinkFilterEnabled, s.PinkFilterOpacity, s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize,
            s.GentleVisuals, s.CompanionPrompt.AllowAiToControlEffects);
        var lab = CoreAccount.HasLabAccessProvider;
        var engine = CoreSession.IsEngineRunningProvider;
        var query = ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride;
        var (pinkChecks, spiralChecks, start, video) = (PinkFilterOverlay.SkipPlatformChecksForTests,
            SpiralOverlay.SkipPlatformChecksForTests, global::ConditioningControlPanel.Avalonia.CompanionEffects.StartEffect, SpiralOverlay.VideoStart);
        var dir = Directory.CreateTempSubdirectory("ccp-ai-pulse-");
        var path = Path.Combine(dir.FullName, "spiral.mp4");
        File.WriteAllBytes(path, new byte[] { 1 });
        try
        {
            CoreEngine.Stop();
            PinkFilterOverlay.Stop(); SpiralOverlay.CloseAll();
            CoreSession.IsEngineRunningProvider = () => false;
            CoreAccount.HasLabAccessProvider = () => true;
            s.CompanionPrompt.AllowAiToControlEffects = true;
            (s.PinkFilterEnabled, s.PinkFilterOpacity, s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize, s.GentleVisuals)
                = (false, 10, true, path, false, false);
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            SpiralOverlay.SkipPlatformChecksForTests = true;
            global::ConditioningControlPanel.Avalonia.CompanionEffects.StartEffect = action => action();
            SpiralOverlay.VideoStart = (_, _) => new MemoryStream();
            var screen = (global::Avalonia.Platform.Screen)Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
                new object[] { new global::Avalonia.Platform.PlatformHandle(new IntPtr(1), "headless-test") })!;
            typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, 1.0);
            typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, true);
            ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = _ => new[] { screen };
            if (aiFirst) Assert.True(global::ConditioningControlPanel.Avalonia.CompanionEffects.ApplyPink(shell, true, 25));
            var count = timers.Count;
            shell.PerformAutonomy(AutonomyActionType.PinkFilterPulse);
            Assert.Equal(count + 1, timers.Count);
            Assert.True(PinkFilterOverlay.PulseHold);
            if (!aiFirst) Assert.True(global::ConditioningControlPanel.Avalonia.CompanionEffects.ApplyPink(shell, true, 25));
            Assert.True(PinkFilterOverlay.IsShowing && SpiralOverlay.IsShowing);
            if (remoteJoins) RemoteCommands.EnsureOverlayRunning();
            if (cancel) shell.CancelAutonomyPulses(); else timers.Last()();
            Assert.False(PinkFilterOverlay.PulseHold);
            Assert.Equal(aiFirst, PinkFilterOverlay.AiHold);
            Assert.Equal(aiFirst, PinkFilterOverlay.IsShowing);
            Assert.Equal(aiFirst, SpiralOverlay.IsShowing);
            if (remoteJoins) Assert.True(RemoteCommands.OverlayRunning);
            PanicSurfaces.All.Single(x => x.Id == "voice-overlays").Stop(shell);
            Assert.False(PinkFilterOverlay.AiHold || PinkFilterOverlay.IsShowing || SpiralOverlay.IsShowing);
        }
        finally
        {
            shell.CancelAutonomyPulses();
            PinkFilterOverlay.PulseHold = false;
            PinkFilterOverlay.Stop(); SpiralOverlay.CloseAll();
            RemoteCommands.StopOverlays(); RemoteCommands.ReleaseOverlayStop();
            (s.PinkFilterEnabled, s.PinkFilterOpacity, s.SpiralEnabled, s.SpiralPath, s.SpiralRandomize,
                s.GentleVisuals, s.CompanionPrompt.AllowAiToControlEffects) = saved;
            CoreAccount.HasLabAccessProvider = lab; CoreSession.IsEngineRunningProvider = engine;
            ConditioningControlPanel.Avalonia.Views.Features.ScreenList.QueryOverride = query;
            (PinkFilterOverlay.SkipPlatformChecksForTests, SpiralOverlay.SkipPlatformChecksForTests,
                global::ConditioningControlPanel.Avalonia.CompanionEffects.StartEffect, SpiralOverlay.VideoStart)
                = (pinkChecks, spiralChecks, start, video);
            dir.Delete(true);
        }
    });

    [Fact]
    // The "switched off during the announcement" recheck is Core's (AutonomySchedulerTests.MindWipeDisabledDuringAnnouncementDoesNotRun).
    public Task PopQuizDefersTakeoverAndShellPerformsMindWipe() => WithArmedShell((shell, _) =>
    {
        Assert.False(shell.Autonomy.IsBusy());
        var quiz = new PopQuizWindow();
        try
        {
            quiz.Show();
            Assert.True(shell.Autonomy.IsBusy());
        }
        finally { quiz.Close(); }
        Assert.False(shell.Autonomy.IsBusy());
        var s = CoreSettings.Current;
        var saved = (s.MindWipeEnabled, s.AutonomyCanTriggerMindWipe);
        var provider = CoreMindWipe.TriggerOnceProvider;
        int calls = 0;
        CoreMindWipe.TriggerOnceProvider = () => calls++;
        try
        {
            (s.MindWipeEnabled, s.AutonomyCanTriggerMindWipe) = (true, true);
            shell.PerformAutonomy(AutonomyActionType.MindWipe);
            Assert.Equal(1, calls);
        }
        finally
        {
            (s.MindWipeEnabled, s.AutonomyCanTriggerMindWipe) = saved;
            CoreMindWipe.TriggerOnceProvider = provider;
        }
    });

    [Fact]
    public Task DoNotDisturbChecksEachMediaSwitchAtPerformTime() => WithArmedShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        var saved = (DndGuard.ForegroundProcess, CoreFlash.ShowProvider, s.DndProcessList, s.DndSuppressFlashes, s.DndSuppressVideos);
        var (flashes, videos) = (0, 0);
        try
        {
            DndGuard.ForegroundProcess = () => "player.exe";
            DndGuard.ResetCacheForTests();
            s.DndProcessList = new() { "player" };
            CoreFlash.ShowProvider = () => flashes++;
            shell.TriggerTakeoverVideo = () => videos++;
            (s.DndSuppressFlashes, s.DndSuppressVideos) = (true, false);
            shell.PerformAutonomy(AutonomyActionType.Flash);
            shell.PerformAutonomy(AutonomyActionType.Video);
            Assert.Equal((0, 1), (flashes, videos));
            (s.DndSuppressFlashes, s.DndSuppressVideos) = (false, true);
            shell.PerformAutonomy(AutonomyActionType.Flash);
            shell.PerformAutonomy(AutonomyActionType.Video);
            Assert.Equal((1, 1), (flashes, videos));
        }
        finally
        {
            (DndGuard.ForegroundProcess, CoreFlash.ShowProvider, s.DndProcessList, s.DndSuppressFlashes, s.DndSuppressVideos) = saved;
            DndGuard.ResetCacheForTests();
        }
    });

    /// <summary>WPF AutonomyService.cs:860-872: CanTakeAction waits on InteractionQueue.IsBusy (a claim or a queued
    /// item the direct reads miss) and on browser playback; :1216: a Takeover video is skipped at perform time while
    /// browser media plays.</summary>
    [Fact]
    public Task BusyCountsTheSharedQueueAndAVideoDefersToBrowserPlaybackAtPerformTime() => WithArmedShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        var protect = s.ProtectBrowserVideoPlayback;
        var shared = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
        var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared = new();
        var videos = 0;
        shell.TriggerTakeoverVideo = () => videos++;
        try
        {
            Assert.False(shell.Autonomy.IsBusy());
            // A web-video claim holds the shared slot with no browser session and nothing on screen yet.
            LockCardWindow.BeginWebVideoTakeover();
            Assert.False(media.HoldsScreen);
            Assert.True(LockCardWindow.InteractionBusy);
            Assert.True(shell.Autonomy.IsBusy());
            LockCardWindow.EndWebVideo();
            Assert.False(shell.Autonomy.IsBusy());

            shell.PerformAutonomy(AutonomyActionType.Video);
            Assert.Equal(1, videos);

            s.ProtectBrowserVideoPlayback = true;
            media.OnMediaPlaying(120);
            Assert.True(media.ShouldDeferInterruptions);
            Assert.True(shell.Autonomy.IsBusy());
            shell.PerformAutonomy(AutonomyActionType.Video, announced: true);
            Assert.Equal(1, videos);   // skipped, as WPF TriggerVideoSafely
        }
        finally
        {
            media.OnMediaStopped("test");
            ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared = shared;
            LockCardWindow.EndWebVideo();
            s.ProtectBrowserVideoPlayback = protect;
        }
    });

    [Fact]
    public Task CountdownBindsOnOpenDrainsAndRetiresOnPanicAndClose() => WithArmedShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        var old = (s.ShowTakeoverCountdownBar, s.AutonomyRandomTriggerEnabled);
        var now = new DateTime(2026, 1, 1, 14, 0, 0);
        shell.Autonomy.Clock = () => now;
        s.AutonomyRandomTriggerEnabled = s.ShowTakeoverCountdownBar = true;
        shell.Autonomy.RefreshRandomTimer();
        var interval = shell.Autonomy.NextRandomFire - now;
        var tube = new AvatarTubeWindow(shell);
        try
        {
            tube.Show();   // real OnOpened hookup, including when Takeover was already running
            Assert.True(tube.TakeoverCountdownRunning);
            var bar = tube.FindControl<Border>("TakeoverCountdownBar")!;
            var fill = tube.FindControl<Border>("TakeoverCountdownFill")!;
            Assert.True(bar.IsVisible);
            Assert.Equal(new RelativePoint(0, 0.5, RelativeUnit.Relative), fill.RenderTransformOrigin);
            Assert.Equal(1, Assert.IsType<ScaleTransform>(fill.RenderTransform).ScaleX);
            now += interval / 2;
            tube.TakeoverCountdownTick();
            Assert.Equal(0.5, Assert.IsType<ScaleTransform>(fill.RenderTransform).ScaleX, 6);
            s.ShowTakeoverCountdownBar = false;
            tube.TakeoverCountdownTick();
            Assert.False(bar.IsVisible);
            s.ShowTakeoverCountdownBar = true;
            s.AutonomyRandomTriggerEnabled = false;
            shell.Autonomy.RefreshRandomTimer();
            tube.TakeoverCountdownTick();
            Assert.False(bar.IsVisible);
            s.AutonomyRandomTriggerEnabled = true;
            shell.Autonomy.RefreshRandomTimer();
            tube.InitTakeoverCountdownBar();   // idempotent rebind
            Assert.True(bar.IsVisible);
            PanicSurfaces.StopAll("test", shell);
            Assert.False(bar.IsVisible);
            Assert.False(tube.TakeoverCountdownRunning);
            shell.Autonomy.Start(withTimer: false);
            Assert.True(tube.TakeoverCountdownRunning);
            tube.Close();
            Assert.False(tube.TakeoverCountdownRunning);
            shell.Autonomy.Stop();
            shell.Autonomy.Start(withTimer: false);
            Assert.False(tube.TakeoverCountdownRunning);   // no dangling EnabledChanged handler
        }
        finally { tube.Close(); (s.ShowTakeoverCountdownBar, s.AutonomyRandomTriggerEnabled) = old; }
    });

    [Fact]
    public Task AnnouncementsUseModEventAudioAndPanicStopsTheClip() => WithArmedShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        var oldSettings = (s.AvatarEnabled, s.AvatarMuted, s.MasterVolume, s.AutonomyAnnouncementChance, s.AutonomyCanTriggerFlash);
        var oldMods = (CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider);
        var oldAudio = CoreAudio.PlayStoppableProvider;
        var root = Path.Combine(Path.GetTempPath(), "ccp-announcement-" + Guid.NewGuid());
        var folder = Path.Combine(root, "resources", "sounds", "event_audio");
        Directory.CreateDirectory(folder);
        int plays = 0, stops = 0;
        string? played = null, said = null;
        try
        {
            foreach (var slug in new[] { "time for a little surprise", "here comes something pretty", "look at the screen for me",
                         "ooh i want to show you something", "pretty picture time" })
                File.WriteAllText(Path.Combine(folder, slug + ".mp3"), "audio");
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = "test" }, root, false);
            CoreMods.ActiveModIdProvider = () => "test";
            CoreAudio.PlayStoppableProvider = (path, _, tag, _, _) =>
            {
                Assert.Equal("phrase-audio", tag);
                played = path; plays++;
                return () => stops++;
            };
            s.AvatarMuted = false;
            s.MasterVolume = 100;
            s.AutonomyCanTriggerFlash = true;
            shell.SetAvatarEnabled(true);
            shell.Autonomy.Clock = () => new DateTime(2026, 1, 1, 14, 0, 0);
            shell.Autonomy.CanPerform = a => a == AutonomyActionType.Flash;
            shell.Autonomy.AnnouncementMade += (_, line) => said = line;
            s.AutonomyAnnouncementChance = 100;
            shell.Autonomy.TestTrigger();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, plays);
            Assert.Equal(CompanionEventAudio.Resolve(said), played);
            while (shell.Tube!.TypewriterFrame is { } typed) typed();   // priority lines type (WPF Speech.cs:373,515)
            Assert.Equal(said, shell.Tube!.FindControl<TextBlock>("TxtSpeech")!.Text);
            PanicSurfaces.StopAll("test", shell);
            Assert.Equal(1, stops);
            Directory.Delete(folder, true);
            shell.Autonomy.Start(withTimer: false);
            shell.Autonomy.TestTrigger();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, plays);   // missing event clip stays text-only, without a fallback giggle
            while (shell.Tube!.TypewriterFrame is { } typed2) typed2();
            Assert.Equal(said, shell.Tube!.FindControl<TextBlock>("TxtSpeech")!.Text);
        }
        finally
        {
            shell.Tube?.PanicSilence();
            (CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider) = oldMods;
            CoreAudio.PlayStoppableProvider = oldAudio;
            (s.AvatarEnabled, s.AvatarMuted, s.MasterVolume, s.AutonomyAnnouncementChance, s.AutonomyCanTriggerFlash) = oldSettings;
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task DiagnosticTestShowsStatusBeforeActingAndPanicCancelsIt() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var s = CoreSettings.Current;
        var saved = (s.AutonomyModeEnabled, s.AutonomyConsentGiven, s.AutonomyResumeOnStartup, s.AutonomyAnnouncementChance, s.AutonomyCanTriggerFlash);
        var premium = CoreEntitlement.HasPremiumProvider;
        s.AutonomyResumeOnStartup = false;
        var shell = new MainShellWindow();
        shell.Show();
        try
        {
            CoreEntitlement.HasPremiumProvider = () => false;
            var test = shell.TestAutonomy();
            var dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal("Autonomy Not Running", dialog.Title);
            Assert.Contains("requires Patreon access", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            Assert.Contains("Diagnostic Status:\nService Enabled: False", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            dialog.Close();
            await test;
            CoreEntitlement.HasPremiumProvider = () => true;
            test = shell.TestAutonomy();
            dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            Assert.Contains("Click the green \"Start\" button", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            dialog.Close();
            await test;
            s.AutonomyModeEnabled = s.AutonomyConsentGiven = true;
            s.AutonomyAnnouncementChance = 0;
            shell.Autonomy.Start(withTimer: false);
            int actions = 0;
            shell.Autonomy.Perform = (_, _) => actions++;
            shell.Autonomy.CanPerform = a => a == AutonomyActionType.Flash;
            s.AutonomyCanTriggerFlash = true;
            test = shell.TestAutonomy();
            dialog = Assert.Single(shell.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal("Autonomy Test", dialog.Title);
            Assert.Contains("Triggering test action...\n\nCurrent Status:\nService Enabled: True", dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            Assert.Equal(0, actions);
            dialog.Close();
            await test;
            Assert.Equal(1, actions);
            test = shell.TestAutonomy();
            PanicSurfaces.StopAll("test", shell);
            await test;
            Assert.Empty(shell.OwnedWindows.OfType<MessageDialog>());
            Assert.Equal(1, actions);
        }
        finally
        {
            shell.Autonomy.Stop();
            foreach (var dialog in shell.OwnedWindows.ToList()) dialog.Close();
            CoreEntitlement.HasPremiumProvider = premium;
            (s.AutonomyModeEnabled, s.AutonomyConsentGiven, s.AutonomyResumeOnStartup, s.AutonomyAnnouncementChance, s.AutonomyCanTriggerFlash) = saved;
            shell.RequestExit();
        }
    });

    [Fact]
    public Task AskCardsWaitForTakeoverActionAndPanicClearsIt() => WithArmedShell((shell, _) =>
    {
        var flash = CoreFlash.ShowProvider;
        var restore = CompanionBrainHostTests.SaveAskSeams();
        try
        {
            global::ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
            global::ConditioningControlPanel.Avalonia.App.SeedCompanionTubeSeams();
            var probe = ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.BusyProvider!;
            Assert.False(probe());
            CoreFlash.ShowProvider = () =>
            {
                Assert.True(probe());
                Assert.False(ConditioningControlPanel.Services.Companion.Asks.CompanionAskService.Instance.CanOfferFor("what can I do"));
                PanicSurfaces.StopAll("test", shell);
                Assert.False(probe());
            };
            shell.PerformAutonomy(AutonomyActionType.Flash);
            Assert.False(probe());
        }
        finally
        {
            CoreFlash.ShowProvider = flash;
            restore();
        }
    });

    [Fact]
    public Task CompanionBonusOnlyDuringTakeoverDispatchAndStopsOnPanic() => WithArmedShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        var oldPerk = s.CompanionPerk;
        var oldProgress = s.CompanionProgressData;
        var oldEnvironment = Environment.GetEnvironmentVariable("CCP_COMPANION_V2");
        var flash = CoreFlash.ShowProvider;
        var modifiers = new System.Collections.Generic.List<double>();
        Action<CompanionId, double, double> onAward = (_, _, modifier) => modifiers.Add(modifier);
        try
        {
            Environment.SetEnvironmentVariable("CCP_COMPANION_V2", "1");
            s.CompanionPerk = CompanionBonusType.AutonomyBonus;
            s.CompanionProgressData = new();
            CompanionCore.XPAwarded += onAward;
            CompanionCore.AddCompanionXP(1, "outside");
            CoreFlash.ShowProvider = () => CompanionCore.AddCompanionXP(1, "takeover");
            shell.PerformAutonomy(AutonomyActionType.Flash);
            CoreFlash.ShowProvider = () => throw new InvalidOperationException();
            Assert.Throws<InvalidOperationException>(() => shell.PerformAutonomy(AutonomyActionType.Flash));
            CompanionCore.AddCompanionXP(1, "after exception");
            CoreFlash.ShowProvider = () =>
            {
                PanicSurfaces.StopAll("test", shell);
                CompanionCore.AddCompanionXP(1, "after panic");
            };
            shell.PerformAutonomy(AutonomyActionType.Flash);
            shell.PerformAutonomy(AutonomyActionType.Flash);
            Assert.Equal(new[] { 1.0, 1.5, 1.0, 1.0 }, modifiers);
        }
        finally
        {
            CompanionCore.XPAwarded -= onAward;
            CoreFlash.ShowProvider = flash;
            s.CompanionPerk = oldPerk;
            s.CompanionProgressData = oldProgress;
            Environment.SetEnvironmentVariable("CCP_COMPANION_V2", oldEnvironment);
        }
    });

    /// <summary>overlay-takeover-announcer: an announced action queues the "TAKEOVER" cue (WPF
    /// AutonomyService.cs:961, #534 silent roll shows none), cues play in turn on the real timings,
    /// the window hides when idle, and panic drops the queue and closes the window.</summary>
    [Fact]
    public Task AnnouncedActionQueuesTheCueAndPanicClearsIt() => WithArmedShell((shell, _) =>
    {
        var now = TimeSpan.FromSeconds(100);
        var (clock, require) = (TakeoverAnnouncerOverlay.Clock, TakeoverAnnouncerOverlay.UsePlatform);
        TakeoverAnnouncerOverlay.Clock = () => now;
        TakeoverAnnouncerOverlay.UsePlatform = false;
        var (flash, sub, oneShot) = (CoreFlash.ShowProvider, CoreSubliminal.ShowProvider, SubliminalWhisperShow.OneShot);
        CoreFlash.ShowProvider = () => { };   // performable actions the scheduler can pick (P04), drawn by nothing
        CoreSubliminal.ShowProvider = _ => { };
        SubliminalWhisperShow.OneShot = _ => { };
        try
        {
            shell.PerformAutonomy(AutonomyActionType.Flash, announced: false);
            Assert.Null(TakeoverAnnouncerOverlay.Queue.Current);

            shell.Autonomy.Perform!(AutonomyActionType.Flash, true);   // the scheduler's announced run
            Dispatcher.UIThread.RunJobs();
            shell.PerformAutonomy(AutonomyActionType.Subliminal, announced: true);
            var w = TakeoverAnnouncerOverlay.Window!;
            Assert.True(w.IsVisible);
            Assert.Equal("TAKEOVER", w.Eyebrow!.Text);
            Assert.Equal("FLASH", w.Effect!.Text);
            Assert.Equal(0, w.Opacity);
            Assert.True(w.SparkCount >= 22);

            now += TimeSpan.FromMilliseconds(150);
            // The cue drives itself off the window's frames (RequestAnimationFrame): tick until it runs.
            // The clock is frozen, so extra ticks repaint the same frame; later steps call Frame() directly.
            for (var i = 0; i < 50 && w.Opacity != 1; i++)
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }
            Assert.Equal(1, w.Opacity);
            Assert.Equal(1f, w.Bloom, 3);

            now += TimeSpan.FromMilliseconds(1950);   // fade-out done: the queued cue starts
            TakeoverAnnouncerOverlay.Frame();
            Assert.Equal("SUBLIMINAL", w.Effect!.Text);
            Assert.Equal(0, w.Opacity);

            now += TimeSpan.FromMilliseconds(2100);   // queue empty: hidden, window kept alive
            TakeoverAnnouncerOverlay.Frame();
            Assert.False(w.IsVisible);
            Assert.Same(w, TakeoverAnnouncerOverlay.Window);

            shell.PerformAutonomy(AutonomyActionType.Flash, announced: true);
            shell.PerformAutonomy(AutonomyActionType.Subliminal, announced: true);
            PanicSurfaces.StopAll("test", shell);
            Assert.Null(TakeoverAnnouncerOverlay.Queue.Current);
            Assert.Equal(0, TakeoverAnnouncerOverlay.Queue.Pending);
            Assert.Null(TakeoverAnnouncerOverlay.Window);
            Assert.False(w.IsVisible);
        }
        finally
        {
            TakeoverAnnouncerOverlay.CloseActive();
            (TakeoverAnnouncerOverlay.Clock, TakeoverAnnouncerOverlay.UsePlatform) = (clock, require);
            (CoreFlash.ShowProvider, CoreSubliminal.ShowProvider, SubliminalWhisperShow.OneShot) = (flash, sub, oneShot);
        }
    });

    /// <summary>GAPS Z5-R. WPF AutonomyService.cs:1040 calls FlashSubliminal() (restCard false): a Takeover
    /// Subliminal is a one-shot whose card always shows, never Core's ambient show, which rests the card while
    /// Super Afterglow runs alone (the one-shot draw itself is pinned in AfterglowOverlayTests).</summary>
    [Fact]
    public Task TakeoverSubliminalIsAOneShotNeverTheAmbientShow() => WithArmedShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        var (sub, oneShot, pool) = (CoreSubliminal.ShowProvider, SubliminalWhisperShow.OneShot, s.SubliminalPool);
        var calls = new System.Collections.Generic.List<string>();
        try
        {
            s.SubliminalPool = new System.Collections.Generic.Dictionary<string, bool> { ["takeover phrase"] = true };
            CoreSubliminal.ShowProvider = text => calls.Add("ambient " + text);
            SubliminalWhisperShow.OneShot = text => calls.Add("one-shot " + text);
            shell.PerformAutonomy(AutonomyActionType.Subliminal);
            Assert.Equal(new[] { "one-shot takeover phrase" }, calls);
        }
        finally
        {
            (CoreSubliminal.ShowProvider, SubliminalWhisperShow.OneShot, s.SubliminalPool) = (sub, oneShot, pool);
        }
    });

    /// <summary>WPF TakeoverAnnouncerOverlay.cs:140-142 AllowsTransparency: with no X11 compositor the
    /// full-screen cue window would paint opaque over the desktop, so no window opens and nothing queues.</summary>
    [Fact]
    public Task NoCompositorRefusesTheCueWindow() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var (require, composited) = (TakeoverAnnouncerOverlay.UsePlatform, TakeoverAnnouncerOverlay.Composited);
        TakeoverAnnouncerOverlay.UsePlatform = false;
        TakeoverAnnouncerOverlay.Composited = () => false;
        try
        {
            TakeoverAnnouncerOverlay.Announce("FLASH");
            Assert.Null(TakeoverAnnouncerOverlay.Window);
            Assert.Null(TakeoverAnnouncerOverlay.Queue.Current);
        }
        finally
        {
            TakeoverAnnouncerOverlay.CloseActive();
            (TakeoverAnnouncerOverlay.UsePlatform, TakeoverAnnouncerOverlay.Composited) = (require, composited);
        }
        return Task.CompletedTask;
    });

    /// <summary>P40: the 0.2 s topmost re-raise reads real elapsed time (one slow 0.25 s frame still
    /// raises, though spark dt is capped at 0.1 s), and the alpha is written only when it changes.</summary>
    [Fact]
    public Task CueReRaisesOnRealTimeAndWritesAlphaOnlyOnChange() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var w = new TakeoverAnnouncerWindow(live: true);
        try
        {
            w.Display("FLASH");
            w.Advance(TimeSpan.Zero, TimeSpan.Zero);
            w.Advance(TimeSpan.FromSeconds(0.25), TimeSpan.FromSeconds(0.25));   // one slow frame
            Assert.Equal(1, w.Raises);

            var writes = w.AlphaWrites;
            w.Advance(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(0.5));   // hold: alpha stays 1
            w.Advance(TimeSpan.FromSeconds(0.6), TimeSpan.FromSeconds(0.6));
            Assert.Equal(writes, w.AlphaWrites);
        }
        finally { w.Close(); }
        return Task.CompletedTask;
    });

    /// <summary>WPF PulsePinkFilter's own restore after 30 s, and #441a: a slider moved during the
    /// pulse is kept rather than snapped back.</summary>
    [Fact]
    public Task PinkPulseEndsAfter30sAndKeepsASliderMove() => WithArmedShell((shell, timers) =>
    {
        var s = CoreSettings.Current;
        (s.PinkFilterEnabled, s.PinkFilterOpacity) = (false, 10);
        shell.PerformAutonomy(AutonomyActionType.PinkFilterPulse);
        Assert.Equal(30, s.PinkFilterOpacity);
        Assert.Single(timers)();
        Assert.False(s.PinkFilterEnabled);
        Assert.Equal(10, s.PinkFilterOpacity);
        Assert.False(PinkFilterOverlay.PulseHold);

        timers.Clear();
        shell.PerformAutonomy(AutonomyActionType.PinkFilterPulse);
        s.PinkFilterOpacity = 20;   // the user drags the slider mid-pulse
        Assert.Single(timers)();
        Assert.False(s.PinkFilterEnabled);
        Assert.Equal(20, s.PinkFilterOpacity);
    });

    /// <summary>Exit (app or shell close) during a pulse saves the user's own tint, not the boost.</summary>
    [Fact]
    public Task ExitDuringPinkPulseSavesTheUsersTint() => WithArmedShell((shell, _) =>
    {
        var s = CoreSettings.Current;
        (s.PinkFilterEnabled, s.PinkFilterOpacity) = (false, 10);
        shell.PerformAutonomy(AutonomyActionType.PinkFilterPulse);
        Assert.True(s.PinkFilterEnabled);
        (bool, int) saved = default;
        global::ConditioningControlPanel.Avalonia.App.SaveSettingsOnExit(shell, () => saved = (s.PinkFilterEnabled, s.PinkFilterOpacity));
        Assert.Equal((false, 10), saved);

        shell.PerformAutonomy(AutonomyActionType.PinkFilterPulse);
        shell.Close();   // the Closed handler hands the pulse back too
        Assert.Equal((false, 10), (s.PinkFilterEnabled, s.PinkFilterOpacity));
    });

    /// <summary>WPF: a running session owns the overlays, so the pink pulse is skipped.</summary>
    [Fact]
    public Task PinkPulseSkipsWhileASessionRuns() => WithArmedShell((shell, timers) =>
    {
        var s = CoreSettings.Current;
        (s.PinkFilterEnabled, s.PinkFilterOpacity) = (false, 10);
        var runner = global::ConditioningControlPanel.Avalonia.App.Sessions = new SessionRunner(new SessionLogService());
        try
        {
            shell.StartSession(new global::ConditioningControlPanel.Models.Session { Id = "pulse_test", Name = "Pulse", Icon = "x", DurationMinutes = 1 });
            Assert.True(runner.IsRunning);
            shell.PerformAutonomy(AutonomyActionType.PinkFilterPulse);
            Assert.False(s.PinkFilterEnabled);
            Assert.Equal(10, s.PinkFilterOpacity);
            Assert.Empty(timers);
        }
        finally
        {
            runner.Stop();
            CoreSession.IsSessionRunningProvider = null;
            global::ConditioningControlPanel.Avalonia.App.Sessions = null;
            foreach (var w in shell.OwnedWindows.ToList()) w.Close();
        }
    });

    /// <summary>WPF StartStop.cs:485: stopping the engine cancels Takeover's pulses, so a restart
    /// inside 30 s can pulse again and the old timer cannot end the new run's bubbles.</summary>
    [Fact]
    public Task EngineStopRetiresPulses() => WithArmedShell((shell, timers) =>
    {
        int starts = 0, stops = 0;
        CoreBubbles.StartAction = () => starts++;
        CoreBubbles.StopAction = () => stops++;
        shell.PerformAutonomy(AutonomyActionType.StartBubbles);
        shell.OnEngineStopped();
        var stopsAfterEngineStop = stops;
        shell.PerformAutonomy(AutonomyActionType.StartBubbles);   // restart within 30 s
        Assert.Equal(2, starts);
        Assert.Equal(2, timers.Count);
        timers[0]();   // the old run's timer
        Assert.Equal(stopsAfterEngineStop, stops);
        timers[1]();
        Assert.Equal(stopsAfterEngineStop + 1, stops);
    });

    /// <summary>A Takeover preset comment is WPF Giggle (Speech.cs:240): dropped while an AI request
    /// is in flight or an AI bubble shows, kept out of chat history, sound on every fifth.</summary>
    [Fact]
    public Task PresetCommentIsWpfGiggle() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var tube = new global::ConditioningControlPanel.Avalonia.Views.AvatarTube.AvatarTubeWindow(null);
        try
        {
            tube.Show();
            var text = tube.FindControl<TextBlock>("TxtSpeech")!;
            var history = tube.ChatHistory.Count;
            tube.StartThinkingAnimation();   // an AI request in flight
            tube.Giggle("preset zero");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("preset zero", text.Text);
            tube.StopThinkingAnimation();
            tube.EndSpeechBubble();   // the thinking bubble's line ends; its 2 s gap runs at once here
            tube.SpeechDelayScheduler = (_, fire) => { fire(); return () => { }; };

            tube.Giggle("preset one");
            Dispatcher.UIThread.RunJobs();
            while (tube.TypewriterFrame is { } frame) frame();
            Assert.Equal("preset one", text.Text);
            Assert.Equal(history, tube.ChatHistory.Count);

            tube.GigglePriority("ai reply", false, aiGenerated: true);
            Dispatcher.UIThread.RunJobs();
            tube.Giggle("preset two");   // an AI bubble is up
            Dispatcher.UIThread.RunJobs();
            while (tube.TypewriterFrame is { } typed) typed();   // priority lines type (WPF Speech.cs:373,515)
            Assert.Equal("ai reply", text.Text);

            var sounds = Enumerable.Range(0, 10).Select(_ => tube.NextPresetGiggleSound()).ToArray();
            Assert.Equal(2, sounds.Count(x => x));
        }
        finally { tube.Close(); }
        return Task.CompletedTask;
    });
}
