using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Chaos;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;
using ConditioningControlPanel.Services.Chaos;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Round 5 lane N26 (WPF Services/Chaos/EffectPayload.cs:262-389): one-shot bubble payload hosts
/// for HT link, bouncing text and whisper payloads, plus expiry, close and panic teardown.
/// </summary>
public sealed class BubbleOneShotPayloadHostsTests
{
    private sealed class FakeClock : TimeProvider
    {
        public long Now;
        public override long GetTimestamp() => Now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    }

    private static void EnsureApp()
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .WithInterFont()
                .With(AppFonts.Options())
                .ConfigureFonts(AppFonts.Register)
                .UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static void WithTempSettings(Action<SettingsService> body)
    {
        EnsureApp();
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-bubble-oneshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var svc = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => svc;
        try
        {
            body(svc);
        }
        finally
        {
            BubblePayloadHost.Stop();
            CoreSettings.ServiceProvider = oldProvider;
            Dispatcher.UIThread.RunJobs();
            SettingsService.DisarmAllPendingSaves();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    private static void WithBrowserShell(Action<MainShellWindow, WebHost, List<Uri>, List<string>> body)
    {
        WithTempSettings(settings =>
        {
            var media = BrowserMediaSession.Shared;
            var oldTeardown = media.TearDownTakeover;
            var lifetimeField = typeof(Application).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(f => typeof(IApplicationLifetime).IsAssignableFrom(f.FieldType));
            var oldLifetime = Application.Current!.ApplicationLifetime;
            (settings.Current.OfflineMode, settings.Current.ProtectBrowserVideoPlayback, settings.Current.Welcomed,
                settings.Current.HasAcceptedAgeVerification, settings.Current.WhatMovedCardShown, settings.Current.AvatarEnabled)
                = (false, false, true, true, 1, false);
            settings.Current.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
            var shell = new MainShellWindow();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime
            {
                MainWindow = shell,
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
            };
            lifetimeField.SetValue(Application.Current, lifetime);
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                var host = shell.Named<SettingsTabView>("SettingsTab")!
                    .FindControl<WebHost>("BrowserWebHost")!;
                var navigated = new List<Uri>();
                var scripts = new List<string>();
                host.ScriptInvoker = s => { scripts.Add(s); return Task.FromResult<string?>(null); };
                host.NavigationInvoker = uri => { navigated.Add(uri); return true; };
                host.NewScrolllerEngine()(true);
                media.OnMediaStopped("test-setup");
                LockCardWindow.EndWebVideo();
                // Production App.axaml.cs:1345-1346 delegate: async post through MainShellWindow.Current.
                media.TearDownTakeover = () => Dispatcher.UIThread.Post(() => MainShellWindow.Current?.EndWebVideoTakeover());
                body(shell, host, navigated, scripts);
            }
            finally
            {
                BubblePayloadHost.Stop();
                media.TearDownTakeover = oldTeardown;
                media.OnMediaStopped("test-teardown");
                LockCardWindow.EndWebVideo();
                FeatureIntroPopup.CancelPending();
                lifetimeField.SetValue(Application.Current, oldLifetime);
                shell.Close();
                Dispatcher.UIThread.RunJobs();
            }
        });
    }

    [Theory]
    [InlineData("panic-surface")]
    [InlineData("shell-close")]
    public void HtLinkPayloadOpensEmbeddedTakeoverAndTearsDownOnPanicOrClose(string teardownMode) => AvaloniaTestDispatcher.Run(() =>
    {
        WithBrowserShell((shell, host, navigated, scripts) =>
        {
            var media = BrowserMediaSession.Shared;
            var s = CoreSettings.Current;
            s.ActiveModId = "bubble-mod";
            s.VideoLinksByMod = new Dictionary<string, Dictionary<string, string>>
            {
                ["bubble-mod"] = new()
                {
                    ["Safe"] = "https://127.0.0.1/video/bubble-ht-1",
                    ["Insecure"] = "http://127.0.0.1/video/insecure",
                }
            };

            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Equal(new[] { new Uri("https://127.0.0.1/video/bubble-ht-1") }, navigated);
            Assert.Equal(BrowserMediaSession.MediaOwner.Chaos, media.Owner);
            Assert.True(media.IsTakeover);
            Assert.True(media.HoldsScreen);
            Assert.True(media.TickArmed);
            Assert.True(LockCardWindow.WebVideoClaimed);
            Assert.True(BubblePayloadHost.HtLinkOwnedActive);

            // Busy slot refuses a second stacked takeover.
            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Single(navigated);

            if (teardownMode == "panic-surface")
                PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null);
            else
                shell.Close();

            Assert.Null(media.Owner);
            Assert.False(media.IsTakeover);
            Assert.False(media.HoldsScreen);
            Assert.False(media.TickArmed);
            Assert.False(LockCardWindow.WebVideoClaimed);
            Assert.False(BubblePayloadHost.HtLinkOwnedActive);
            Assert.Contains(WebHostTakeover.StopScript, scripts);
        });
    });

    [Fact]
    public void HtLinkPayloadRespectsGatesAndLeavesUserMediaUntouchedOnStop() => AvaloniaTestDispatcher.Run(() =>
    {
        WithBrowserShell((_, host, navigated, _) =>
        {
            var media = BrowserMediaSession.Shared;
            var s = CoreSettings.Current;
            s.ActiveModId = "bubble-mod";
            var pool = new Dictionary<string, Dictionary<string, string>>
            {
                ["bubble-mod"] = new() { ["Clip"] = "https://127.0.0.1/video/bubble-gate" }
            };
            s.VideoLinksByMod = pool;

            // Protected playing user video blocks HT link takeover.
            (s.ProtectBrowserVideoPlayback, s.BrowserVideoGraceSeconds) = (true, 0);
            media.OnMediaPlaying(120);
            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Empty(navigated);
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
            BubblePayloadHost.Stop();
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
            Assert.True(media.IsPlaying);
            media.OnMediaStopped("reset");
            s.ProtectBrowserVideoPlayback = false;

            // Offline mode skips without claiming the slot.
            s.OfflineMode = true;
            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Empty(navigated);
            Assert.Null(media.Owner);
            Assert.False(media.TickArmed);
            s.OfflineMode = false;

            // Failed navigation rolls back slot and timer cleanly.
            host.NavigationInvoker = _ => false;
            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Null(media.Owner);
            Assert.False(media.HoldsScreen);
            Assert.False(media.TickArmed);
            Assert.False(LockCardWindow.WebVideoClaimed);

            // Missing browser engine skips without opening an external browser.
            host.NavigationInvoker = uri => { navigated.Add(uri); return true; };
            host.ScriptInvoker = null;
            var oldShell = ExternalOpener.Shell;
            var external = new List<string>();
            ExternalOpener.Shell = u => { external.Add(u); return true; };
            try
            {
                BubblePayloadHost.Fire(new HtLinkPayload());
                Assert.Empty(navigated);
                Assert.Empty(external);
                Assert.Null(media.Owner);
                Assert.False(media.TickArmed);
            }
            finally { ExternalOpener.Shell = oldShell; }
        });
    });

    [Fact]
    public void HtLinkPayloadLeavesUserVideoRunningAfterFullscreenExit() => AvaloniaTestDispatcher.Run(() =>
    {
        WithBrowserShell((_, _, navigated, _) =>
        {
            var media = BrowserMediaSession.Shared;
            var s = CoreSettings.Current;
            s.ActiveModId = "bubble-mod";
            s.VideoLinksByMod = new Dictionary<string, Dictionary<string, string>>
            {
                ["bubble-mod"] = new() { ["Clip"] = "https://127.0.0.1/video/bubble-fs-exit" }
            };

            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Single(navigated);
            media.OnMediaPlaying(90);
            media.OnFullscreenExited();
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);

            // Bubble stop must not tear down media the user kept watching.
            BubblePayloadHost.Stop();
            Assert.Equal(BrowserMediaSession.MediaOwner.User, media.Owner);
            Assert.True(media.IsPlaying);
        });
    });

    [Theory]
    [InlineData("expiry")]
    [InlineData("bounces")]
    [InlineData("panic-surface")]
    [InlineData("host-close")]
    public void BouncingTextPayloadShowsOneShotAndCleansUpCompletely(string teardownMode) => AvaloniaTestDispatcher.Run(() =>
    {
        WithTempSettings(settings =>
        {
            var oldHost = BubblePayloadHost.HostProvider;
            var oldClock = ChaosBouncingTextEffect.Clock;
            var oldSkip = BouncingTextOverlay.SkipPlatformChecksForTests;
            var oldManual = BouncingTextOverlay.ManualFramesForTests;
            var oldRaise = BouncingTextOverlay.RaiseAll;
            var oldMult = EffectPayload.GlobalDurationMult;
            var clock = new FakeClock();
            var host = new Window();
            try
            {
                host.Show();
                settings.Current.BouncingTextEnabled = false;
                settings.Current.BouncingTextPool = new Dictionary<string, bool>
                {
                    ["OBEY"] = true,
                    ["DISABLED"] = false,
                };
                BubblePayloadHost.HostProvider = () => host;
                ChaosBouncingTextEffect.Clock = clock;
                BouncingTextOverlay.SkipPlatformChecksForTests = true;
                BouncingTextOverlay.ManualFramesForTests = true;
                BouncingTextOverlay.RaiseAll = () => { };
                EffectPayload.GlobalDurationMult = 1.0;

                BubblePayloadHost.Fire(new BouncingTextPayload());
                Assert.True(BouncingTextOverlay.IsRunning);
                Assert.True(ChaosBouncingTextEffect.IsActive);
                Assert.False(settings.Current.BouncingTextEnabled); // persistent setting untouched
                Assert.All(BouncingTextOverlay.Engine.Logos, l => Assert.Equal("OBEY", l.Text));

                switch (teardownMode)
                {
                    case "expiry":
                        clock.Now = TimeSpan.FromSeconds(BouncingTextPayload.DURATION_SEC - 0.1).Ticks;
                        ChaosBouncingTextEffect.CheckExpiry();
                        Assert.True(BouncingTextOverlay.IsRunning);
                        clock.Now = TimeSpan.FromSeconds(BouncingTextPayload.DURATION_SEC).Ticks;
                        ChaosBouncingTextEffect.CheckExpiry();
                        break;
                    case "bounces":
                        for (int i = 0; i < BouncingTextPayload.MAX_BOUNCES; i++)
                        {
                            var logo = BouncingTextOverlay.Engine.Logos[0];
                            logo.PosX = BouncingTextOverlay.Engine.MinX - 10;
                            logo.VelX = -100;
                            BouncingTextOverlay.Advance(0.016);
                            Assert.Equal(i < BouncingTextPayload.MAX_BOUNCES - 1, BouncingTextOverlay.IsRunning);
                        }
                        break;
                    case "panic-surface":
                        PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null);
                        break;
                    case "host-close":
                        host.Close();
                        break;
                }

                Assert.False(BouncingTextOverlay.IsRunning);
                Assert.False(ChaosBouncingTextEffect.IsActive);

                // After teardown, a user-started bouncer must not be killed by stale timers or another bubble stop.
                if (teardownMode != "host-close")
                {
                    BouncingTextOverlay.Start(host);
                    Assert.True(BouncingTextOverlay.IsRunning);
                    clock.Now += TimeSpan.FromSeconds(60).Ticks;
                    ChaosBouncingTextEffect.CheckExpiry();
                    BubblePayloadHost.Stop();
                    Assert.True(BouncingTextOverlay.IsRunning);
                }
            }
            finally
            {
                BouncingTextOverlay.Stop();
                host.Close();
                BubblePayloadHost.HostProvider = oldHost;
                ChaosBouncingTextEffect.Clock = oldClock;
                BouncingTextOverlay.SkipPlatformChecksForTests = oldSkip;
                BouncingTextOverlay.ManualFramesForTests = oldManual;
                BouncingTextOverlay.RaiseAll = oldRaise;
                EffectPayload.GlobalDurationMult = oldMult;
            }
        });
    });

    [Fact]
    public async Task BouncingTextPayloadRealTimerExpiresCleanlyAndDoesNotHijackUserBouncer() => await AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-bubble-bounce-real-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var svc = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => svc;
        var oldHost = BubblePayloadHost.HostProvider;
        var oldSkip = BouncingTextOverlay.SkipPlatformChecksForTests;
        var oldManual = BouncingTextOverlay.ManualFramesForTests;
        var oldRaise = BouncingTextOverlay.RaiseAll;
        var oldMult = EffectPayload.GlobalDurationMult;
        var host = new Window();
        try
        {
            host.Show();
            svc.Current.BouncingTextPool = new Dictionary<string, bool> { ["GOOD"] = true };
            BubblePayloadHost.HostProvider = () => host;
            BouncingTextOverlay.SkipPlatformChecksForTests = true;
            BouncingTextOverlay.ManualFramesForTests = true;
            BouncingTextOverlay.RaiseAll = () => { };
            EffectPayload.GlobalDurationMult = 0; // 0.5 s floor

            // User-started bouncer is never hijacked.
            BouncingTextOverlay.Start(host);
            BubblePayloadHost.Fire(new BouncingTextPayload());
            Assert.False(ChaosBouncingTextEffect.IsActive);
            BubblePayloadHost.Stop();
            Assert.True(BouncingTextOverlay.IsRunning);
            BouncingTextOverlay.Stop();

            // Real DispatcherTimer stops the one-shot bouncer at the 0.5 s floor.
            BubblePayloadHost.Fire(new BouncingTextPayload());
            Assert.True(BouncingTextOverlay.IsRunning);
            Assert.True(ChaosBouncingTextEffect.IsActive);
            for (int i = 0; i < 250 && ChaosBouncingTextEffect.IsActive; i++) await Task.Delay(20);
            Assert.False(BouncingTextOverlay.IsRunning);
            Assert.False(ChaosBouncingTextEffect.IsActive);
        }
        finally
        {
            BubblePayloadHost.Stop();
            BouncingTextOverlay.Stop();
            host.Close();
            BubblePayloadHost.HostProvider = oldHost;
            BouncingTextOverlay.SkipPlatformChecksForTests = oldSkip;
            BouncingTextOverlay.ManualFramesForTests = oldManual;
            BouncingTextOverlay.RaiseAll = oldRaise;
            EffectPayload.GlobalDurationMult = oldMult;
            CoreSettings.ServiceProvider = oldProvider;
            Dispatcher.UIThread.RunJobs();
            SettingsService.DisarmAllPendingSaves();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    });

    [Theory]
    [InlineData("panic-surface")]
    [InlineData("host-close")]
    public void WhisperPayloadPlaysOneShotAudioAndCardAndPanicOrCloseTearsDownEverything(string teardownMode) => AvaloniaTestDispatcher.Run(() =>
    {
        WithTempSettings(settings =>
        {
            var oldHost = BubblePayloadHost.HostProvider;
            var oldAfter = SubliminalWhisperShow.After;
            var oldRoll = SubliminalWhisperShow.Roll;
            var oldStoppable = CoreAudio.PlayStoppableProvider;
            var oldDuck = CoreAudio.DuckProvider;
            var oldUnduck = CoreAudio.UnduckProvider;
            var oldAvail = SubliminalOverlay.IsAvailable;
            var oldConfigure = SubliminalOverlay.ConfigureClassic;
            var oldStack = SubliminalOverlay.StackOverVideo;
            var oldReqFrame = SubliminalOverlayWindow.RequestFrame;

            var host = new Window();
            var timers = new List<(int Ms, Action Then)>();
            var events = new List<string>();
            int audioStopped = 0;

            try
            {
                host.Show();
                var s = settings.Current;
                s.SubliminalEnabled = false;
                s.SubAudioEnabled = true;
                s.SubAudioMuted = false;
                s.AudioDuckingEnabled = true;
                s.DuckingLevel = 70;
                s.SubliminalSolidMode = false;
                s.UnifiedOverlayHost = false;
                s.SubliminalStealsFocus = false;
                s.SubliminalPool = new Dictionary<string, bool> { ["Freeze"] = true };

                BubblePayloadHost.HostProvider = () => host;
                SubliminalWhisperShow.After = (ms, then) => timers.Add((ms, then));
                SubliminalWhisperShow.Roll = () => 0.5; // passes Reset roll (90%)
                CoreAudio.DuckProvider = lvl => events.Add("duck:" + lvl);
                CoreAudio.UnduckProvider = _ => events.Add("unduck");
                CoreAudio.PlayStoppableProvider = (path, _, tag, _, _) =>
                {
                    events.Add($"play:{Path.GetFileName(path)}:{tag}");
                    return () => { audioStopped++; events.Add("stop-audio"); };
                };
                SubliminalOverlay.IsAvailable = () => true;
                SubliminalOverlay.ConfigureClassic = (_, _) => true;
                SubliminalOverlay.StackOverVideo = _ => { };
                SubliminalOverlayWindow.RequestFrame = (_, _) => { }; // hold card open until teardown

                // 1. Mid-flight teardown before the 50 ms lead timer fires drops both audio and pending card timers.
                BubblePayloadHost.Fire(new AudioPayload());
                Assert.False(s.SubliminalEnabled); // persistent setting untouched
                Assert.False(CoreSubliminal.IsRunning);
                Assert.Equal(new[] { "duck:70", "play:freeze.mp3:whisper" }, events);
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);
                var cancelledLead = Assert.Single(timers, t => t.Ms == SubliminalWhisper.HapticLeadMs);
                timers.Clear();
                BubblePayloadHost.Stop();
                Assert.Equal(1, audioStopped);
                cancelledLead.Then();
                Dispatcher.UIThread.RunJobs();
                Assert.Empty(timers);
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);

                // 2. Full flow: advance lead + visual gap so the card opens, then tear down via panic or host close.
                events.Clear();
                BubblePayloadHost.Fire(new AudioPayload());
                Assert.Equal(new[] { "duck:70", "play:freeze.mp3:whisper" }, events);
                var lead = Assert.Single(timers, t => t.Ms == SubliminalWhisper.HapticLeadMs);
                timers.Remove(lead);
                lead.Then();
                var gap = Assert.Single(timers, t => t.Ms == SubliminalWhisper.VisualAfterHapticMs);
                timers.Remove(gap);
                gap.Then();
                Dispatcher.UIThread.RunJobs();
                Assert.True(SubliminalOverlay.ActiveCardCount > 0);

                if (teardownMode == "panic-surface")
                    PanicSurfaces.All.Single(x => x.Id == "bubble-host").Stop(null);
                else
                    host.Close();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(2, audioStopped);
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);
            }
            finally
            {
                BubblePayloadHost.Stop();
                SubliminalWhisperShow.StopAll();
                SubliminalOverlay.CloseAll();
                host.Close();
                BubblePayloadHost.HostProvider = oldHost;
                SubliminalWhisperShow.After = oldAfter;
                SubliminalWhisperShow.Roll = oldRoll;
                CoreAudio.PlayStoppableProvider = oldStoppable;
                CoreAudio.DuckProvider = oldDuck;
                CoreAudio.UnduckProvider = oldUnduck;
                SubliminalOverlay.IsAvailable = oldAvail;
                SubliminalOverlay.ConfigureClassic = oldConfigure;
                SubliminalOverlay.StackOverVideo = oldStack;
                SubliminalOverlayWindow.RequestFrame = oldReqFrame;
            }
        });
    });

    [Fact]
    public void WhisperPayloadFallsBackWhenMutedAndSkipsEmptyPoolAndPreservesAmbientPlayback() => AvaloniaTestDispatcher.Run(() =>
    {
        WithTempSettings(settings =>
        {
            var oldHost = BubblePayloadHost.HostProvider;
            var oldAfter = SubliminalWhisperShow.After;
            var oldStoppable = CoreAudio.PlayStoppableProvider;
            var oldAvail = SubliminalOverlay.IsAvailable;
            var oldConfigure = SubliminalOverlay.ConfigureClassic;
            var oldStack = SubliminalOverlay.StackOverVideo;
            var oldReqFrame = SubliminalOverlayWindow.RequestFrame;
            var host = new Window();
            int ambientAudioStopped = 0;
            try
            {
                host.Show();
                var s = settings.Current;
                s.SubliminalEnabled = false;
                s.SubAudioEnabled = true;
                s.SubAudioMuted = true;
                s.SubliminalSolidMode = false;
                s.UnifiedOverlayHost = false;
                s.SubliminalStealsFocus = false;
                BubblePayloadHost.HostProvider = () => host;
                SubliminalWhisperShow.After = (_, _) => { };
                SubliminalOverlay.IsAvailable = () => true;
                SubliminalOverlay.ConfigureClassic = (_, _) => true;
                SubliminalOverlay.StackOverVideo = _ => { };
                SubliminalOverlayWindow.RequestFrame = (_, _) => { };

                // Empty/disabled pool does nothing.
                s.SubliminalPool = new Dictionary<string, bool> { ["OFF"] = false };
                BubblePayloadHost.Fire(new AudioPayload());
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);

                // Muted whispers still deliver the visual card, then bubble stop closes it.
                s.SubliminalPool = new Dictionary<string, bool> { ["GOOD GIRL"] = true };
                BubblePayloadHost.Fire(new AudioPayload());
                Dispatcher.UIThread.RunJobs();
                Assert.True(SubliminalOverlay.ActiveCardCount > 0);
                BubblePayloadHost.Stop();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);

                // An ambient subliminal started after bubble stop is not torn down by a later bubble stop.
                s.SubAudioMuted = false;
                CoreAudio.PlayStoppableProvider = (_, _, _, _, _) => () => ambientAudioStopped++;
                SubliminalWhisperShow.Phrase("Freeze");
                SubliminalOverlay.Show(host, "AMBIENT");
                Assert.True(SubliminalOverlay.ActiveCardCount > 0);
                BubblePayloadHost.Stop();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, ambientAudioStopped);
                Assert.True(SubliminalOverlay.ActiveCardCount > 0);
            }
            finally
            {
                BubblePayloadHost.Stop();
                SubliminalWhisperShow.StopAll();
                SubliminalOverlay.CloseAll();
                host.Close();
                BubblePayloadHost.HostProvider = oldHost;
                SubliminalWhisperShow.After = oldAfter;
                CoreAudio.PlayStoppableProvider = oldStoppable;
                SubliminalOverlay.IsAvailable = oldAvail;
                SubliminalOverlay.ConfigureClassic = oldConfigure;
                SubliminalOverlay.StackOverVideo = oldStack;
                SubliminalOverlayWindow.RequestFrame = oldReqFrame;
            }
        });
    });

    [Fact]
    public void HtLinkPayloadStopTearsDownSynchronouslyUnderProductionTeardownAndGuardsClosedShell() => AvaloniaTestDispatcher.Run(() =>
    {
        WithBrowserShell((shell, _, navigated, scripts) =>
        {
            var media = BrowserMediaSession.Shared;
            var s = CoreSettings.Current;
            s.ActiveModId = "bubble-mod";
            s.VideoLinksByMod = new Dictionary<string, Dictionary<string, string>>
            {
                ["bubble-mod"] = new() { ["Clip"] = "https://127.0.0.1/video/bubble-sync" }
            };

            // 1. Stop tears down synchronously (before RunJobs) and does not queue a stale post that kills a newer takeover.
            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.True(LockCardWindow.WebVideoClaimed);
            BubblePayloadHost.Stop();
            Assert.False(LockCardWindow.WebVideoClaimed);
            Assert.Null(media.Owner);
            Assert.Contains(WebHostTakeover.StopScript, scripts);

            scripts.Clear();
            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Equal(2, navigated.Count);
            Assert.True(LockCardWindow.WebVideoClaimed);
            Dispatcher.UIThread.RunJobs();
            Assert.True(LockCardWindow.WebVideoClaimed);
            Assert.Equal(BrowserMediaSession.MediaOwner.Chaos, media.Owner);
            Assert.True(BubblePayloadHost.HtLinkOwnedActive);
            Assert.DoesNotContain(WebHostTakeover.StopScript, scripts);

            // 2. Shell close still clears LockCardWindow.WebVideoClaimed even when MainShellWindow.Current is already null.
            var lifetime = (ClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            lifetime.MainWindow = null;
            Assert.Null(MainShellWindow.Current);
            shell.Close();
            Assert.Null(media.Owner);
            Assert.False(LockCardWindow.WebVideoClaimed);
            Assert.False(BubblePayloadHost.HtLinkOwnedActive);
            Assert.Contains(WebHostTakeover.StopScript, scripts);

            // 3. Firing against a closed shell (PlatformImpl == null) is a clean no-op with zero media claim.
            navigated.Clear();
            lifetime.MainWindow = shell;
            Assert.Null(shell.PlatformImpl);
            BubblePayloadHost.Fire(new HtLinkPayload());
            Assert.Empty(navigated);
            Assert.Null(media.Owner);
            Assert.False(LockCardWindow.WebVideoClaimed);
            Assert.False(BubblePayloadHost.HtLinkOwnedActive);
        });
    });

    [Theory]
    [InlineData("stop-all")]
    [InlineData("finish-video-freeze")]
    public void WhisperPayloadStopAllAndFinishVideoFreezeCloseBubbleCardCleanly(string mode) => AvaloniaTestDispatcher.Run(() =>
    {
        WithTempSettings(settings =>
        {
            var oldHost = BubblePayloadHost.HostProvider;
            var oldAfter = SubliminalWhisperShow.After;
            var oldAvail = SubliminalOverlay.IsAvailable;
            var oldConfigure = SubliminalOverlay.ConfigureClassic;
            var oldStack = SubliminalOverlay.StackOverVideo;
            var oldReqFrame = SubliminalOverlayWindow.RequestFrame;
            var host = new Window();
            try
            {
                host.Show();
                var s = settings.Current;
                s.SubliminalEnabled = false;
                s.SubAudioEnabled = true;
                s.SubAudioMuted = true;
                s.SubliminalSolidMode = false;
                s.UnifiedOverlayHost = false;
                s.SubliminalStealsFocus = false;
                s.SubliminalPool = new Dictionary<string, bool> { ["GOOD GIRL"] = true };
                BubblePayloadHost.HostProvider = () => host;
                SubliminalWhisperShow.After = (_, _) => { };
                SubliminalOverlay.IsAvailable = () => true;
                SubliminalOverlay.ConfigureClassic = (_, _) => true;
                SubliminalOverlay.StackOverVideo = _ => { };
                SubliminalOverlayWindow.RequestFrame = (_, _) => { };

                BubblePayloadHost.Fire(new AudioPayload());
                Dispatcher.UIThread.RunJobs();
                Assert.True(SubliminalOverlay.ActiveCardCount > 0);

                if (mode == "stop-all") SubliminalWhisperShow.StopAll();
                else SubliminalWhisperShow.FinishVideoFreeze(cancelled: true);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);

                SubliminalWhisperShow.StopBubbleWhisper();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);
            }
            finally
            {
                BubblePayloadHost.Stop();
                SubliminalWhisperShow.StopAll();
                SubliminalOverlay.CloseAll();
                host.Close();
                BubblePayloadHost.HostProvider = oldHost;
                SubliminalWhisperShow.After = oldAfter;
                SubliminalOverlay.IsAvailable = oldAvail;
                SubliminalOverlay.ConfigureClassic = oldConfigure;
                SubliminalOverlay.StackOverVideo = oldStack;
                SubliminalOverlayWindow.RequestFrame = oldReqFrame;
            }
        });
    });

    [Fact]
    public async Task WhisperPayloadDelayedResetOffThreadRespectsStopAndAsyncFinishClearsStopHandle() => await AvaloniaTestDispatcher.RunAsync(async () =>
    {
        EnsureApp();
        var oldProvider = CoreSettings.ServiceProvider;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-bubble-whisper-race-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var svc = new SettingsService(Path.Combine(dir, "settings.json"));
        CoreSettings.ServiceProvider = () => svc;

        var oldHost = BubblePayloadHost.HostProvider;
        var oldAfter = SubliminalWhisperShow.After;
        var oldRoll = SubliminalWhisperShow.Roll;
        var oldStoppable = CoreAudio.PlayStoppableProvider;
        var oldDuck = CoreAudio.DuckProvider;
        var oldUnduck = CoreAudio.UnduckProvider;
        using var coreMods = new CoreModsSnapshot();
        var oldMods = global::ConditioningControlPanel.Avalonia.App.Mods;
        if (oldMods is null) global::ConditioningControlPanel.Avalonia.App.StartMods();
        var mods = global::ConditioningControlPanel.Avalonia.App.Mods!;
        var startModId = mods.ActiveModId;
        mods.ActivateMod(BuiltInMods.BambiSleepId);
        var host = new Window();
        var timers = new List<(int Ms, Action Then)>();
        var events = new List<string>();
        int bubbleStops = 0;
        int ambientStops = 0;
        try
        {
            host.Show();
            var s = svc.Current;
            s.SubAudioEnabled = true;
            s.SubAudioMuted = false;
            s.AudioDuckingEnabled = true;
            s.DuckingLevel = 70;
            s.SubliminalPool = new Dictionary<string, bool> { ["Bambi Freeze"] = true };
            BubblePayloadHost.HostProvider = () => host;
            SubliminalWhisperShow.After = (ms, then) => timers.Add((ms, then));
            SubliminalWhisperShow.Roll = () => 0.5;
            CoreAudio.DuckProvider = lvl => events.Add("duck:" + lvl);
            CoreAudio.UnduckProvider = _ => events.Add("unduck");

            // 1. ThreadPool-dispatched Freeze -> Reset timer dropped cleanly after StopAll / BubblePayloadHost.Stop.
            CoreAudio.PlayStoppableProvider = (path, _, _, _, _) =>
            {
                events.Add("play:" + Path.GetFileName(path));
                return () => bubbleStops++;
            };
            BubblePayloadHost.Fire(new AudioPayload());
            var resetTimer = Assert.Single(timers, t => t.Ms >= 4000);
            timers.Clear();
            events.Clear();
            BubblePayloadHost.Stop();
            Assert.Equal(1, bubbleStops);

            await Task.Run(() => resetTimer.Then());
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(events);
            Assert.Empty(timers);

            // 2. Synchronous/async onFinished during PlayStoppable clears _stopBubbleWhisper cleanly so later stop does not invoke stale stop.
            bubbleStops = 0;
            CoreAudio.PlayStoppableProvider = (_, _, _, _, done) =>
            {
                done?.Invoke();
                return () => bubbleStops++;
            };
            BubblePayloadHost.Fire(new AudioPayload());
            CoreAudio.PlayStoppableProvider = (_, _, _, _, _) => () => ambientStops++;
            SubliminalWhisperShow.Phrase("Bambi Reset");
            BubblePayloadHost.Stop();
            Assert.Equal(0, bubbleStops);
            Assert.Equal(0, ambientStops);
        }
        finally
        {
            BubblePayloadHost.Stop();
            SubliminalWhisperShow.StopAll();
            SubliminalOverlay.CloseAll();
            host.Close();
            if (mods.ActiveModId != startModId) mods.ActivateMod(startModId);
            typeof(global::ConditioningControlPanel.Avalonia.App)
                .GetProperty(nameof(global::ConditioningControlPanel.Avalonia.App.Mods), BindingFlags.Static | BindingFlags.NonPublic)!
                .SetValue(null, oldMods);
            BubblePayloadHost.HostProvider = oldHost;
            SubliminalWhisperShow.After = oldAfter;
            SubliminalWhisperShow.Roll = oldRoll;
            CoreAudio.PlayStoppableProvider = oldStoppable;
            CoreAudio.DuckProvider = oldDuck;
            CoreAudio.UnduckProvider = oldUnduck;
            CoreSettings.ServiceProvider = oldProvider;
            Dispatcher.UIThread.RunJobs();
            SettingsService.DisarmAllPendingSaves();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    });

    [Fact]
    public void WhisperPayloadSkipsClosedHostAndRetiresPreviousWhisperWhenSwitchingHosts() => AvaloniaTestDispatcher.Run(() =>
    {
        WithTempSettings(settings =>
        {
            var oldHost = BubblePayloadHost.HostProvider;
            var oldAfter = SubliminalWhisperShow.After;
            var oldRoll = SubliminalWhisperShow.Roll;
            var oldStoppable = CoreAudio.PlayStoppableProvider;
            var oldDuck = CoreAudio.DuckProvider;
            var oldAvail = SubliminalOverlay.IsAvailable;
            var oldConfigure = SubliminalOverlay.ConfigureClassic;
            var oldStack = SubliminalOverlay.StackOverVideo;
            var oldReqFrame = SubliminalOverlayWindow.RequestFrame;

            var closedHost = new Window();
            var hostA = new Window();
            var hostB = new Window();
            var timers = new List<(int Ms, Action Then)>();
            int played = 0;
            int stopped = 0;
            try
            {
                closedHost.Show();
                closedHost.Close();
                Assert.Null(closedHost.PlatformImpl);
                hostA.Show();
                hostB.Show();

                var s = settings.Current;
                s.SubliminalEnabled = false;
                s.SubAudioEnabled = true;
                s.SubAudioMuted = false;
                s.SubliminalSolidMode = false;
                s.UnifiedOverlayHost = false;
                s.SubliminalStealsFocus = false;
                s.SubliminalPool = new Dictionary<string, bool> { ["Freeze"] = true };

                SubliminalWhisperShow.After = (ms, then) => timers.Add((ms, then));
                SubliminalWhisperShow.Roll = () => 0.99; // skip reset roll
                CoreAudio.DuckProvider = _ => { };
                CoreAudio.PlayStoppableProvider = (_, _, _, _, _) => { played++; return () => stopped++; };
                SubliminalOverlay.IsAvailable = () => true;
                SubliminalOverlay.ConfigureClassic = (_, _) => true;
                SubliminalOverlay.StackOverVideo = _ => { };
                SubliminalOverlayWindow.RequestFrame = (_, _) => { };

                // 1. Firing on a closed host is a clean no-op with zero timers, audio, or cards.
                BubblePayloadHost.HostProvider = () => closedHost;
                BubblePayloadHost.Fire(new AudioPayload());
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(0, played);
                Assert.Empty(timers);
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);

                // 2. Switching from hostA to hostB retires hostA's whisper and unsubscribes hostA.Closed.
                BubblePayloadHost.HostProvider = () => hostA;
                BubblePayloadHost.Fire(new AudioPayload());
                Assert.Equal(1, played);
                var leadA = Assert.Single(timers, t => t.Ms == SubliminalWhisper.HapticLeadMs);
                timers.Clear();

                BubblePayloadHost.HostProvider = () => hostB;
                BubblePayloadHost.Fire(new AudioPayload());
                Assert.Equal(2, played);
                Assert.Equal(1, stopped); // hostA whisper retired before hostB started

                // Stale hostA timer does nothing, and closing hostA leaves hostB's active whisper intact.
                leadA.Then();
                hostA.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(1, stopped);

                // hostB's lead + visual gap still opens its card, and closing hostB tears it down completely.
                var leadB = Assert.Single(timers, t => t.Ms == SubliminalWhisper.HapticLeadMs);
                timers.Remove(leadB);
                leadB.Then();
                var gapB = Assert.Single(timers, t => t.Ms == SubliminalWhisper.VisualAfterHapticMs);
                timers.Remove(gapB);
                gapB.Then();
                Dispatcher.UIThread.RunJobs();
                Assert.True(SubliminalOverlay.ActiveCardCount > 0);

                hostB.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(2, stopped);
                Assert.Equal(0, SubliminalOverlay.ActiveCardCount);
            }
            finally
            {
                BubblePayloadHost.Stop();
                SubliminalWhisperShow.StopAll();
                SubliminalOverlay.CloseAll();
                hostA.Close();
                hostB.Close();
                BubblePayloadHost.HostProvider = oldHost;
                SubliminalWhisperShow.After = oldAfter;
                SubliminalWhisperShow.Roll = oldRoll;
                CoreAudio.PlayStoppableProvider = oldStoppable;
                CoreAudio.DuckProvider = oldDuck;
                SubliminalOverlay.IsAvailable = oldAvail;
                SubliminalOverlay.ConfigureClassic = oldConfigure;
                SubliminalOverlay.StackOverVideo = oldStack;
                SubliminalOverlayWindow.RequestFrame = oldReqFrame;
            }
        });
    });
}
