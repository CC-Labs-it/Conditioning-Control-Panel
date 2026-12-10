using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Games;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>shell-autonomy WebVideo parity (WPF AutonomyService.cs SelectAction :1203,
/// TriggerWebVideoFullscreen :1581, ForceEndWebVideoTakeover :1684): gating, rotation,
/// atomic slot claim, rollback on failure, and clean teardown on Panic, Six-Blink Stop and Autonomy Stop.</summary>
public sealed class TakeoverWebVideoTests
{
    private sealed class StubVideoHost : IMandatoryVideoHost
    {
        public int FloatingLimit => 1;
        public int FloatingUp => 0;
        public void Show(string path, bool strict) { }
        public double CloseAll() => 0;
        public void ShowMessage(AttentionVerdict verdict, int ms, Action then) { }
    }

    private static Task WithShellAsync(Func<MainShellWindow, WebHost, List<Uri>, List<string>, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var tempDir = Directory.CreateTempSubdirectory("ccp-autonomy-webvideo-");
            var settings = new SettingsService(Path.Combine(tempDir.FullName, "settings.json"));
            var prevSettings = CoreSettings.ServiceProvider;
            var prevPremium = CoreEntitlement.HasPremiumProvider;
            var prevVideo = CoreEngine.Video;
            CoreSettings.ServiceProvider = () => settings;
            CoreEntitlement.HasPremiumProvider = () => true;

            var s = settings.Current;
            (s.Welcomed, s.HasAcceptedAgeVerification, s.WhatMovedCardShown, s.AvatarEnabled) = (true, true, 1, false);
            s.OfflineMode = false;
            s.AutonomyModeEnabled = true;
            s.AutonomyConsentGiven = true;
            s.AutonomyResumeOnStartup = false;
            s.AutonomyAnnouncementChance = 0;
            s.ProtectBrowserVideoPlayback = false;
            s.BrowserVideoGraceSeconds = 0;
            s.AutonomyCanTriggerFlash = s.AutonomyCanTriggerVideo = s.AutonomyCanTriggerSubliminal = false;
            s.AutonomyCanTriggerBubbles = s.AutonomyCanComment = s.AutonomyCanTriggerMindWipe = false;
            s.AutonomyCanTriggerLockCard = s.AutonomyCanTriggerPinkFilter = s.AutonomyCanTriggerBouncingText = false;
            s.AutonomyCanTriggerWallpaper = s.AutonomyCanTriggerVoiceCommand = false;
            s.AutonomyCanTriggerWebVideo = true;

            var shell = new MainShellWindow();
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                var tab = shell.Named<SettingsTabView>("SettingsTab")!;
                var host = tab.FindControl<WebHost>("BrowserWebHost")!;
                var navigated = new List<Uri>();
                var scripts = new List<string>();
                host.ScriptInvoker = js => { scripts.Add(js); return Task.FromResult<string?>(null); };
                host.NewScrolllerEngine()(true);
                host.NavigationInvoker = uri => { navigated.Add(uri); return true; };
                shell.BrowserAutoPlayDelay = () => Task.CompletedTask;
                shell.AutonomyVideoLinks = () => new Dictionary<string, string>
                {
                    ["Video One"] = "https://127.0.0.1/video/one.html",
                    ["Video Two"] = "https://127.0.0.1/video/two.html",
                };
                s.AutonomyModeEnabled = true;
                s.AutonomyConsentGiven = true;
                Assert.True(shell.Autonomy.Start(withTimer: false));
                Dispatcher.UIThread.RunJobs();
                await body(shell, host, navigated, scripts);
            }
            finally
            {
                shell.Autonomy.Stop();
                BrowserMediaSession.Shared.OnMediaStopped("test-cleanup");
                LockCardWindow.EndWebVideo();
                shell.RequestExit();
                Dispatcher.UIThread.RunJobs();
                CoreEngine.Video = prevVideo;
                CoreEntitlement.HasPremiumProvider = prevPremium;
                CoreSettings.ServiceProvider = prevSettings;
                SettingsService.DisarmAllPendingSaves();
                try { tempDir.Delete(true); } catch (IOException) { }
            }
        });

    [Fact]
    public Task CanPerformAutonomy_GatesEngineOfflineMediaVideoBusyHostsAndEmptyPool() =>
        WithShellAsync((shell, host, _, _) =>
        {
            var s = CoreSettings.Current;
            var media = BrowserMediaSession.Shared;
            bool Can() => shell.Autonomy.CanPerform(AutonomyActionType.WebVideo);

            Assert.True(Can());

            // Missing browser engine refuses.
            var savedInvoker = host.ScriptInvoker;
            host.ScriptInvoker = null;
            Assert.False(Can());
            host.ScriptInvoker = savedInvoker;
            Assert.True(Can());

            // OfflineMode refuses.
            s.OfflineMode = true;
            Assert.False(Can());
            s.OfflineMode = false;
            Assert.True(Can());

            // Live user browser playback refuses even when ProtectBrowserVideoPlayback is off.
            media.OnMediaPlaying(120);
            Assert.False(Can());
            media.OnMediaStopped("ended");
            Assert.True(Can());

            // Cool-off window refuses when ProtectBrowserVideoPlayback is on.
            s.ProtectBrowserVideoPlayback = true;
            s.BrowserVideoGraceSeconds = 60;
            Assert.True(media.ShouldDeferNewVideo);
            Assert.False(Can());
            s.ProtectBrowserVideoPlayback = false;
            Assert.True(Can());

            // Active browser takeover / claimed slot refuses.
            Assert.True(media.BeginTakeover(BrowserMediaSession.MediaOwner.Remote));
            Assert.False(Can());
            media.OnMediaStopped("done");
            Assert.True(Can());

            // Active mandatory video refuses.
            var video = new MandatoryVideoScheduler(new StubVideoHost(), library: () => new[] { "/v/clip.mp4" });
            CoreEngine.Video = video;
            try
            {
                video.Trigger();
                Assert.True(video.IsPlaying);
                Assert.False(Can());
            }
            finally
            {
                video.ForceCleanup();
                CoreEngine.Video = null;
            }
            Assert.True(Can());

            // Busy fullscreen interaction (LockCard web claim or PopQuiz) refuses.
            LockCardWindow.BeginWebVideoTakeover();
            Assert.False(Can());
            LockCardWindow.EndWebVideo();
            Assert.True(Can());

            // Screen-owning web host (Graded Intake) refuses.
            var intake = new IntakeHostWindow();
            try
            {
                intake.Show();
                Assert.False(Can());
            }
            finally { intake.Close(); }
            Assert.True(Can());

            // Remote control overlay refuses.
            var overlay = shell.Named<Border>("RemoteControlOverlay")!;
            overlay.IsVisible = true;
            Assert.False(Can());
            overlay.IsVisible = false;
            Assert.True(Can());

            // Empty pool or non-HTTPS-only pool refuses.
            var prevLinks = shell.AutonomyVideoLinks;
            shell.AutonomyVideoLinks = () => new Dictionary<string, string>();
            Assert.False(Can());
            shell.AutonomyVideoLinks = () => new Dictionary<string, string> { ["Http"] = "http://127.0.0.1/video.html" };
            Assert.False(Can());
            shell.AutonomyVideoLinks = prevLinks;
            Assert.True(Can());

            return Task.CompletedTask;
        });

    [Fact]
    public Task PerformAutonomy_ClaimsNavigatesAutoPlaysAndReleasesOnVideoEnd() =>
        WithShellAsync((shell, host, navigated, scripts) =>
        {
            var s = CoreSettings.Current;
            var media = BrowserMediaSession.Shared;

            // Setting disabled: scheduler does not pick WebVideo, and a queued dispatch after unticking skips.
            s.AutonomyCanTriggerWebVideo = false;
            shell.Autonomy.TestTrigger();
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(navigated);
            Assert.Null(media.Owner);

            // Setting enabled: scheduler picks WebVideo, claims slot and navigates.
            s.AutonomyCanTriggerWebVideo = true;
            shell.AutonomyVideoLinks = () => new Dictionary<string, string>
            {
                ["Single Clip"] = "https://127.0.0.1/video/single.html",
            };
            shell.Autonomy.TestTrigger();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(new[] { new Uri("https://127.0.0.1/video/single.html") }, navigated);
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.True(media.IsTakeover);
            Assert.True(media.HoldsScreen);
            Assert.True(media.TickArmed);
            Assert.True(LockCardWindow.WebVideoClaimed);
            Assert.True(shell.Autonomy.IsBusy());

            // Outgoing page pagehide during load must not drop the Autonomy claim.
            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"stopped\",\"reason\":\"navigated\"}");
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.True(media.HoldsScreen);
            Assert.True(LockCardWindow.WebVideoClaimed);

            // Navigation completes -> autoplay fullscreen script runs.
            host.OnNavigationCompleted(new Uri("https://127.0.0.1/video/single.html"), success: true);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(scripts, js => js.Contains("video.requestFullscreen") || js.Contains("__ccpCutRequest"));

            // Playback starts, then ends cleanly -> slot and lock-card claim release.
            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"playing\",\"pos\":0,\"dur\":45}");
            Assert.True(media.IsPlaying);
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);

            host.OnWebMessage("{\"type\":\"videoEnded\"}");
            Assert.Null(media.Owner);
            Assert.False(media.IsPlaying);
            Assert.False(media.IsTakeover);
            Assert.False(media.HoldsScreen);
            Assert.False(media.TickArmed);
            Assert.False(LockCardWindow.WebVideoClaimed);
            Assert.True(shell.Autonomy.CanPerform(AutonomyActionType.WebVideo));

            return Task.CompletedTask;
        });

    [Fact]
    public Task PerformAutonomy_RotatesWithoutRepeatsThenResetsAndRespectsEmptyUserOverride() =>
        WithShellAsync((shell, host, navigated, _) =>
        {
            var pool = new Dictionary<string, string>
            {
                ["Clip A"] = "https://127.0.0.1/video/a.html",
                ["Clip B"] = "https://127.0.0.1/video/b.html",
                ["Clip C"] = "https://127.0.0.1/video/c.html",
                ["Insecure"] = "http://127.0.0.1/video/bad.html",
            };
            shell.AutonomyVideoLinks = () => pool;

            for (var i = 0; i < 3; i++)
            {
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                host.OnNavigationCompleted(navigated[^1], success: true);
                host.OnWebMessage("{\"type\":\"videoEnded\"}");
            }

            Assert.Equal(3, navigated.Count);
            Assert.Equal(3, navigated.Distinct().Count());
            Assert.DoesNotContain(new Uri("http://127.0.0.1/video/bad.html"), navigated);

            // All 3 shown: 4th trigger resets the rotation and picks one of the 3 HTTPS links again.
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            Assert.Equal(4, navigated.Count);
            Assert.Contains(navigated[3].AbsoluteUri, new[]
            {
                "https://127.0.0.1/video/a.html",
                "https://127.0.0.1/video/b.html",
                "https://127.0.0.1/video/c.html",
            });
            host.OnNavigationCompleted(navigated[^1], success: true);
            host.OnWebMessage("{\"type\":\"videoEnded\"}");

            // Explicit emptied per-mod user override stops playback instead of falling back to built-ins (ccp-bugs #1754),
            // both with CoreMods.Service detached and with a live ModService attached.
            shell.AutonomyVideoLinks = null;
            CoreSettings.Current.ActiveModId = "custom-mod";
            CoreSettings.Current.VideoLinksByMod = new Dictionary<string, Dictionary<string, string>>
            {
                ["custom-mod"] = new(),
            };
            Assert.False(shell.Autonomy.CanPerform(AutonomyActionType.WebVideo));
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            Assert.Equal(4, navigated.Count);
            Assert.Null(BrowserMediaSession.Shared.Owner);

            var prevModService = CoreMods.Service;
            using (new CoreModsSnapshot())
            {
                try
                {
                    var mods = new ModService();
                    CoreMods.Attach(mods);
                    mods.SetUserVideoLinks(new Dictionary<string, string>());
                    Assert.False(shell.Autonomy.CanPerform(AutonomyActionType.WebVideo));
                    shell.PerformAutonomy(AutonomyActionType.WebVideo);
                    Assert.Equal(4, navigated.Count);
                    Assert.Null(BrowserMediaSession.Shared.Owner);
                }
                finally
                {
                    typeof(CoreMods).GetProperty(nameof(CoreMods.Service))!.SetValue(null, prevModService);
                }
            }

            return Task.CompletedTask;
        });

    [Fact]
    public Task PerformAutonomy_RefusesOfflineActiveMediaMandatoryVideoAndRollsBackFailedNavigation() =>
        WithShellAsync((shell, host, navigated, _) =>
        {
            var s = CoreSettings.Current;
            var media = BrowserMediaSession.Shared;
            var externalOpened = new List<string>();
            var prevExternal = ExternalOpener.Shell;
            ExternalOpener.Shell = u => { externalOpened.Add(u); return true; };
            try
            {
                // Offline mode refuses silently without claiming slot, opening external browser or showing a toast.
                s.OfflineMode = true;
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Empty(navigated);
                Assert.Empty(externalOpened);
                Assert.Null(media.Owner);
                Assert.False(media.HoldsScreen);
                Assert.False(LockCardWindow.WebVideoClaimed);
                s.OfflineMode = false;

                // User-started browser playback is never interrupted.
                media.OnMediaPlaying(90);
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Empty(navigated);
                Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
                media.OnMediaStopped("ended");

                // Another active takeover (Chaos) is never interrupted.
                Assert.True(media.BeginTakeover(BrowserMediaSession.MediaOwner.Chaos));
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Empty(navigated);
                Assert.Equal(BrowserMediaSession.MediaOwner.Chaos, media.Owner);
                media.OnMediaStopped("ended");

                // Mandatory video playing refuses without claiming browser media.
                var video = new MandatoryVideoScheduler(new StubVideoHost(), library: () => new[] { "/v/clip.mp4" });
                CoreEngine.Video = video;
                try
                {
                    video.Trigger();
                    shell.PerformAutonomy(AutonomyActionType.WebVideo);
                    Assert.Empty(navigated);
                    Assert.Null(media.Owner);
                }
                finally
                {
                    video.ForceCleanup();
                    CoreEngine.Video = null;
                }

                // Navigation failure rolls back claim and lock-card slot without burning the clip from rotation.
                shell.AutonomyVideoLinks = () => new Dictionary<string, string>
                {
                    ["Only Clip"] = "https://127.0.0.1/video/only.html",
                };
                host.NavigationInvoker = _ => false;
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Null(media.Owner);
                Assert.False(media.HoldsScreen);
                Assert.False(media.TickArmed);
                Assert.False(LockCardWindow.WebVideoClaimed);

                host.NavigationInvoker = uri => { navigated.Add(uri); return true; };
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Equal(new[] { new Uri("https://127.0.0.1/video/only.html") }, navigated);
                Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            }
            finally
            {
                ExternalOpener.Shell = prevExternal;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public Task PanicSixBlinkStopAndAutonomyStop_EndTakeoverCleanlyWithoutTouchingOtherOwners() =>
        WithShellAsync((shell, host, _, scripts) =>
        {
            var media = BrowserMediaSession.Shared;

            void LaunchTakeoverFullscreen()
            {
                scripts.Clear();
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
                Assert.True(media.IsTakeover);
                Assert.True(LockCardWindow.WebVideoClaimed);
                host.OnNativeFullscreenEntered();
                Dispatcher.UIThread.RunJobs();   // #6481 defers the fullscreen request to the next dispatcher pass
                Assert.NotNull(shell.BrowserTakeoverWindow);
            }

            void AssertCleanlyStopped()
            {
                Assert.Null(shell.BrowserTakeoverWindow);
                Assert.Null(media.Owner);
                Assert.False(media.IsTakeover);
                Assert.False(media.HoldsScreen);
                Assert.False(media.TickArmed);
                Assert.False(LockCardWindow.WebVideoClaimed);
            }

            // 1. Panic tears down takeover window, stops playback and clears session + Autonomy.
            LaunchTakeoverFullscreen();
            PanicSurfaces.StopAll("test", shell);
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.Autonomy.IsEnabled);
            AssertCleanlyStopped();
            Assert.Contains(WebHostTakeover.StopScript, scripts);

            // 2. Six-Blink Stop with engine OFF tears down Autonomy WebVideo synchronously.
            Assert.False(CoreEngine.IsRunning);
            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            LaunchTakeoverFullscreen();
            MainShellWindow.StopAllForRecalibration(shell);
            Assert.False(shell.Autonomy.IsEnabled);
            AssertCleanlyStopped();
            Assert.Contains(WebHostTakeover.StopScript, scripts);

            // 3. Autonomy Stop (master toggle) tears down Autonomy WebVideo synchronously.
            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            LaunchTakeoverFullscreen();
            Assert.False(shell.SetAutonomyEnabled(false));
            Assert.False(shell.Autonomy.IsEnabled);
            AssertCleanlyStopped();
            Assert.Contains(WebHostTakeover.StopScript, scripts);

            // 4. Direct Autonomy.Stop() tears down Autonomy WebVideo synchronously on UI thread.
            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            LaunchTakeoverFullscreen();
            shell.Autonomy.Stop();
            AssertCleanlyStopped();
            Assert.Contains(WebHostTakeover.StopScript, scripts);

            // 5. Stopping Autonomy never touches user-started media, fsExit-released user playback, or AI chat videos.
            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            media.OnMediaPlaying(120);
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
            Assert.False(shell.SetAutonomyEnabled(false));
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
            Assert.True(media.IsPlaying);
            media.OnMediaStopped("done");

            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"playing\",\"pos\":0,\"dur\":60}");
            host.OnWebMessage("{\"type\":\"fsExit\"}");
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
            Assert.False(media.IsTakeover);
            Assert.False(shell.SetAutonomyEnabled(false));
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
            Assert.True(media.IsPlaying);
            media.OnMediaStopped("done");

            // End an Autonomy WebVideo via videoEnded (leaving _autonomyWebVideoActive armed with the stale claim)
            // before AI chat starts its own HypnoTube video; stopping Autonomy must not touch the AI video.
            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            host.OnNavigationCompleted(new Uri("https://127.0.0.1/video/one.html"), success: true);
            host.OnWebMessage("{\"type\":\"videoEnded\"}");
            Assert.Null(media.Owner);

            Assert.True(shell.PlayHypnoTubeFromAi("https://127.0.0.1/video/ai-asked.html"));
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.True(media.IsTakeover);
            Assert.False(shell.SetAutonomyEnabled(false));
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.True(media.IsTakeover);
            Assert.True(media.HoldsScreen);

            return Task.CompletedTask;
        });

    [Fact]
    public Task ActiveGamesChaosExitAndClose_BlockAutonomyWebVideoAndArcademyOwnsScreen() =>
        WithShellAsync((shell, _, navigated, _) =>
        {
            var media = BrowserMediaSession.Shared;
            bool Can() => shell.Autonomy.CanPerform(AutonomyActionType.WebVideo);

            // Arcademy owns the screen for remote, AI and Autonomy WebVideo.
            var arcademy = new GameWindow(new GameWindow.Game("arcademy", "launcher_game_arcademy_title", "arcademy/index.html"));
            try
            {
                arcademy.Show();
                Assert.False(Can());
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Empty(navigated);
                Assert.Null(media.Owner);
                Assert.Equal(Loc.GetF("remote_browser_screen_busy", "The Arcademy"),
                    shell.PlayHypnotubeFromRemote("https://127.0.0.1/video/remote.html"));
                Assert.False(shell.PlayHypnoTubeFromAi("https://127.0.0.1/video/ai.html"));
            }
            finally { arcademy.Close(); }
            Assert.True(Can());

            // Non-screen-owning game (Breakout) still blocks Autonomy WebVideo so RunLadder Panic stays intact.
            var breakout = new GameWindow(new GameWindow.Game("breakout", "title", "index.html"));
            try
            {
                breakout.Show();
                Assert.False(Can());
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Empty(navigated);
                Assert.Null(media.Owner);
            }
            finally { breakout.Close(); }
            Assert.True(Can());

            // Active Chaos run blocks Autonomy WebVideo.
            ChaosRunHost.StartRun(new ChaosRunConfig { DurationSec = 60, WaveCount = 3, BoonDraftEnabled = false });
            try
            {
                Assert.True(ChaosRunHost.IsActive);
                Assert.False(Can());
                shell.PerformAutonomy(AutonomyActionType.WebVideo);
                Assert.Empty(navigated);
                Assert.Null(media.Owner);
            }
            finally { ChaosRunHost.ForceShutdown(); }
            Assert.True(Can());

            // Exit requested blocks CanPerformWebVideo and TriggerAutonomyWebVideo.
            shell.MarkExitRequestedForTest();
            Assert.False(Can());
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            Assert.Empty(navigated);
            Assert.Null(media.Owner);

            // Closed window blocks CanPerformWebVideo and TriggerAutonomyWebVideo.
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Can());
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            Assert.Empty(navigated);
            Assert.Null(media.Owner);

            return Task.CompletedTask;
        });

    [Fact]
    public Task BrowserMediaStopped_PreservesExternalLockCardClaimAndIgnoresStaleOutgoingMessages() =>
        WithShellAsync((shell, host, navigated, _) =>
        {
            var media = BrowserMediaSession.Shared;

            // When BrowserMediaSession.HoldsScreen is already false (e.g. user watch link or cross-origin/audio-only
            // ccpRemixMedia), ccpMedia stopped must not wipe LockCardWindow.WebVideoClaimed.
            Assert.False(media.HoldsScreen);
            LockCardWindow.BeginWebVideoTakeover();
            LockCardWindow.CompleteWebVideoNavigation(true);
            Assert.True(LockCardWindow.WebVideoClaimed);
            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"stopped\",\"reason\":\"ended\"}");
            Assert.True(LockCardWindow.WebVideoClaimed);
            LockCardWindow.EndWebVideo();

            // Stale outgoing-page non-navigated stopped and videoEnded arriving before replacement navigation completes
            // must not wipe the new takeover claim or LockCardWindow claim.
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            Assert.Single(navigated);
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.True(media.HoldsScreen);
            Assert.True(LockCardWindow.WebVideoClaimed);

            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"stopped\",\"reason\":\"paused\"}");
            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"stopped\",\"reason\":\"ended\"}");
            host.OnWebMessage("{\"type\":\"videoEnded\"}");
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.True(media.HoldsScreen);
            Assert.True(LockCardWindow.WebVideoClaimed);

            // Once the new page finishes navigating, real videoEnded (e.g. playlist noPlayButton) ends cleanly.
            host.OnNavigationCompleted(navigated[0], success: true);
            host.OnWebMessage("{\"type\":\"videoEnded\"}");
            Assert.Null(media.Owner);
            Assert.False(media.HoldsScreen);
            Assert.False(LockCardWindow.WebVideoClaimed);

            return Task.CompletedTask;
        });

    [Fact]
    public Task PrePlayFsExitTeardownThrowAndStaleStopPost_KeepSessionCleanAndSafe() =>
        WithShellAsync((shell, host, navigated, _) =>
        {
            var media = BrowserMediaSession.Shared;

            // 1. fsExit before playback starts leaves Owner==Autonomy with !IsTakeover and !IsPlaying:
            // Six-Blink Stop and Autonomy.Stop must still release BrowserMediaSession.Shared and LockCardWindow.
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            host.OnNavigationCompleted(navigated[^1], success: true);
            host.OnWebMessage("{\"type\":\"fsExit\"}");
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.False(media.IsTakeover);
            Assert.False(media.IsPlaying);
            Assert.True(media.HoldsScreen);

            MainShellWindow.StopAllForRecalibration(shell);
            Assert.Null(media.Owner);
            Assert.False(media.HoldsScreen);
            Assert.False(LockCardWindow.WebVideoClaimed);

            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            host.OnNavigationCompleted(navigated[^1], success: true);
            host.OnWebMessage("{\"type\":\"fsExit\"}");
            shell.Autonomy.Stop();
            Assert.Null(media.Owner);
            Assert.False(media.HoldsScreen);
            Assert.False(LockCardWindow.WebVideoClaimed);

            // 2. A throw from EndWebVideoTakeover must not abort SetAutonomyEnabled(false) or StopAutonomyForPanic,
            // and must still release BrowserMediaSession.Shared.
            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            var savedScriptInvoker = host.ScriptInvoker;
            host.ScriptInvoker = _ => throw new InvalidOperationException("simulated teardown throw");
            try
            {
                shell.StopAutonomyForPanic();
                Assert.False(shell.Autonomy.IsEnabled);
                Assert.True(shell.AutonomyStoppedForPanic);
                Assert.Null(media.Owner);
                Assert.False(media.HoldsScreen);
                Assert.False(LockCardWindow.WebVideoClaimed);
            }
            finally { host.ScriptInvoker = savedScriptInvoker; }

            // 3. A stale queued EnabledChanged(false) post after synchronous stop+restart must not cancel the new run's WebVideo.
            Assert.True(shell.SetAutonomyEnabled(true));
            Dispatcher.UIThread.RunJobs();
            shell.Autonomy.Stop();
            Assert.True(shell.Autonomy.Start(withTimer: false));
            shell.PerformAutonomy(AutonomyActionType.WebVideo);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
            Assert.True(media.HoldsScreen);
            Assert.True(LockCardWindow.WebVideoClaimed);

            return Task.CompletedTask;
        });
}
