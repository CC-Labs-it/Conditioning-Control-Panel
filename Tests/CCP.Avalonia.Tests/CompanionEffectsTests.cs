using System.Linq;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Controls;
using Avalonia.Threading;
using ConditioningControlPanel.Avalonia.Views.Overlays;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Commands;
using ConditioningControlPanel.Services.Companion.Brain;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>CompanionBrain slice 4 on this head: the brain's commands reach Core's gate, a surface
/// this head lacks is refused (never faked), and the capability list holds only what opens here.</summary>
public sealed class CompanionEffectsTests
{
    [Fact]
    public void SeedWiresTheGateAndLeavesAMissingSurfaceRefused()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            CompanionEffects.Seed();
            Assert.NotNull(CompanionBrain.CommandExecutor);
            Assert.NotNull(CompanionBrain.ActivitiesProvider);
            Assert.NotNull(SpiralCommand.Surface);
            Assert.NotNull(MediaCommand.HypnoTubeSurface);
            // No main window / click-through / browser here: surfaces refuse instead of claiming they ran.
            Assert.False(FlashImageCommand.Surface!(3, 1000, 100));
            Assert.False(SpiralCommand.Surface!(true, 20));
            Assert.False(MediaCommand.HypnoTubeSurface!("https://hypnotube.com/video/example-1.html"));
        });
    }

    [Fact]
    public void ActivitiesOfferOnlyWhatOpensHere()
    {
        var (provider, signedIn, lab, premium) = (CoreSettings.ServiceProvider, CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider, CoreEntitlement.HasPremiumProvider);
        try
        {
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreEntitlement.HasLabProvider = () => true;
            CoreEntitlement.HasPremiumProvider = () => true;   // DtRH is Basic (owner 2026-10-31); the race stays Prime
            CoreAccount.IsLoggedInProvider = () => true;
            var all = CompanionEffects.Activities();
            // WPF CompanionActivities.cs:15 offers every LauncherCatalogue game, Classic included (:249), and the one
            // Breakout card (declutter 2026-11-15) beside the unlisted demo, as WPF LauncherCatalogue.Games does;
            // the Back Room leads (WPF LauncherCatalogue.cs:243, free and never locked; its tile joined this head's
            // Destinations in ffe82797ae), then T&C ahead of the demo (WPF :248-250), and the Arcademy behind its open door (WPF :298, ArcademyExposed).
            Assert.Equal(new[] { "game.backroom", "game.tc", "game.breakoutdemo", "game.breakout", "game.piecebypiece", "game.race", "game.raceclassic", "game.dtrh", "game.arcademy", "game.goon", "game.vr", "game.intake", "page.studio", "page.presets", "page.quests", "page.assets" },
                all.Select(a => a.Id));
            var race = all.Single(a => a.Id == "game.race");
            var intake = all.Single(a => a.Id == "game.intake");
            var dtrh = all.Single(a => a.Id == "game.dtrh");
            var goon = all.Single(a => a.Id == "game.goon");
            Assert.True(race.Allowed && intake.Allowed && dtrh.Allowed && goon.Allowed);
            CoreEntitlement.HasLabProvider = () => false;
            Assert.False(race.Allowed);                             // the Companion respects the same Prime door
            Assert.True(all.Single(a => a.Id == "game.raceclassic").Allowed);   // Classic is free (LauncherCatalogue.cs:249)
            Assert.True(goon.Allowed);                              // Goon Game is free to join (LauncherCatalogue.cs:330)
            CoreEntitlement.HasLabProvider = () => true;
            Assert.True(race.Allowed);                              // the cached activity rechecks entitlement
            CoreAccount.IsLoggedInProvider = () => false;          // the tile would ask to sign in
            Assert.False(intake.Allowed);
            Assert.False(race.Allowed);
            Assert.True(all.Single(a => a.Id == "game.breakoutdemo").Allowed && all.Single(a => a.Id == "game.breakout").Allowed);   // the free demo and the free board need no account
            Assert.False(dtrh.Allowed);
            Assert.False(goon.Allowed);
            CoreAccount.IsLoggedInProvider = () => true;
            service.Current.AudioOnlySession = true;
            Assert.False(intake.Allowed);
            Assert.False(race.Allowed);
            Assert.False(goon.Allowed);
        }
        finally
        {
            (CoreSettings.ServiceProvider, CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider, CoreEntitlement.HasPremiumProvider) = (provider, signedIn, lab, premium);
        }
    }

    /// <summary>Audit c19 item 2: each game's offer follows WPF's own launcher entry. T&amp;C is offered only with its
    /// game tree on disk (WPF LauncherCatalogue.cs:250), and the Graded Intake opens for a Basic account whose weekly
    /// pass is spent, because WPF locks it on !IntakePass.CanStartIntake (:311), not below Prime.</summary>
    [Fact]
    public void GameOffersFollowWpfAvailabilityAndIntakeLock()
    {
        var saved = (CoreSettings.ServiceProvider, CoreAccount.IsLoggedInProvider, CoreAccount.HasPremiumAccessProvider,
            CoreAccount.HasLabAccessProvider, CoreEntitlement.HasLabProvider, CoreEntitlement.HasPremiumProvider,
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.TcTreePresent);
        try
        {
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreAccount.IsLoggedInProvider = () => true;
            CoreAccount.HasPremiumAccessProvider = () => true;    // Basic
            CoreAccount.HasLabAccessProvider = () => false;
            CoreEntitlement.HasPremiumProvider = () => true;
            CoreEntitlement.HasLabProvider = () => false;
            service.Current.IntakePassSpentWeek = ConditioningControlPanel.Services.IntakePassService.CurrentWeekKey();
            var all = CompanionEffects.Activities();
            Assert.True(all.Single(a => a.Id == "game.intake").Allowed);
            var tc = all.Single(a => a.Id == "game.tc");
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.TcTreePresent = () => false;
            Assert.False(tc.Allowed);
            ConditioningControlPanel.Avalonia.Views.Games.GameWindow.TcTreePresent = () => true;
            Assert.True(tc.Allowed);
            CoreAccount.HasPremiumAccessProvider = () => false;   // free, pass spent: the tile's padlock
            CoreEntitlement.HasPremiumProvider = () => false;
            Assert.False(all.Single(a => a.Id == "game.intake").Allowed);
        }
        finally
        {
            (CoreSettings.ServiceProvider, CoreAccount.IsLoggedInProvider, CoreAccount.HasPremiumAccessProvider,
                CoreAccount.HasLabAccessProvider, CoreEntitlement.HasLabProvider, CoreEntitlement.HasPremiumProvider,
                ConditioningControlPanel.Avalonia.Views.Games.GameWindow.TcTreePresent) = saved;
        }
    }

    /// <summary>Audit #1982: a refused AI pink filter (nothing could show) leaves the user's saved
    /// Pink filter switch and opacity exactly as they were.</summary>
    [Fact]
    public void RefusedPinkFilterLeavesTheSavedSettingsAlone()
    {
        var (provider, lab) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider);
        AvaloniaTestDispatcher.Run(() =>
        {
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            service.Current.CompanionPrompt.AllowAiToControlEffects = true;
            service.Current.PinkFilterEnabled = false;
            service.Current.PinkFilterOpacity = 10;
            CoreAccount.HasLabAccessProvider = () => true;
            try
            {
                CompanionEffects.Seed();
                Assert.False(PinkCommand.Surface!(true, 25));   // no host here: the tint cannot show
                Assert.False(service.Current.PinkFilterEnabled);
                Assert.Equal(10, service.Current.PinkFilterOpacity);
                // Main bafe52cfc: an AI "off" carries no opacity and never zeroes the user's.
                PinkCommand.Surface!(false, null);
                Assert.Equal(10, service.Current.PinkFilterOpacity);
            }
            finally
            {
                (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider) = (provider, lab);
            }
        });
    }

    [Fact]
    public void PinkCommandShowsWithEngineOffAndPanicClearsIt() => AvaloniaTestDispatcher.Run(() =>
    {
        if (Application.Current is null)
            AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var (provider, lab, engine) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreSession.IsEngineRunningProvider);
        var (skip, query, start, remoteRefresh) = (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, CompanionEffects.StartEffect, RemoteCommands.RefreshOverlays);
        var service = new SettingsService();
        var host = new Window();
        try
        {
            CoreSettings.ServiceProvider = () => service;
            CoreAccount.HasLabAccessProvider = () => true;
            CoreSession.IsEngineRunningProvider = () => false;
            service.Current.CompanionPrompt.AllowAiToControlEffects = true;
            service.Current.GentleVisuals = false;
            PinkFilterOverlay.Stop();
            PinkFilterOverlay.SkipPlatformChecksForTests = true;
            CompanionEffects.StartEffect = action => action();
            var screen = (global::Avalonia.Platform.Screen)System.Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
                new object[] { new global::Avalonia.Platform.PlatformHandle(new System.IntPtr(1), "headless-test") })!;
            typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, 1.0);
            typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
            typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, true);
            ScreenList.QueryOverride = _ => new[] { screen };
            host.Show();
            RemoteCommands.RefreshOverlays = () => PinkFilterOverlay.Refresh(host);
            RemoteCommands.StopOverlays(); // A new AI command can start after an earlier engine stop.
            Assert.True(CompanionEffects.ApplyPink(host, true, 25));
            Assert.True(PinkFilterOverlay.IsShowing);
            Assert.Equal(25, service.Current.PinkFilterOpacity);
            PanicSurfaces.All.Single(s => s.Id == "voice-overlays").Stop(null);
            Assert.False(PinkFilterOverlay.IsShowing);
            PinkFilterOverlay.Refresh(host);
            Assert.False(PinkFilterOverlay.IsShowing);

            System.Action? pending = null;
            CompanionEffects.StartEffect = action => pending = action;
            Assert.True(CompanionEffects.ApplyPink(host, true, 30));
            PanicSurfaces.All.Single(s => s.Id == "voice-overlays").Stop(null);
            pending!();
            Assert.False(PinkFilterOverlay.IsShowing);
            CompanionEffects.StartEffect = action => action();

            Assert.True(CompanionEffects.ApplyPink(host, true, 25));
            RemoteCommands.StopOverlays();
            Assert.False(PinkFilterOverlay.IsShowing);
            RemoteCommands.ReleaseOverlayStop();
            PinkFilterOverlay.Refresh(host);
            Assert.False(PinkFilterOverlay.IsShowing);
        }
        finally
        {
            RemoteCommands.RefreshOverlays = remoteRefresh;
            RemoteCommands.ReleaseOverlayStop();
            PinkFilterOverlay.Stop(); host.Close();
            (PinkFilterOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, CompanionEffects.StartEffect) = (skip, query, start);
            (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreSession.IsEngineRunningProvider) = (provider, lab, engine);
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async System.Threading.Tasks.Task PinkCommandStartsEnabledSpiralWithEngineOff(bool pinkOn)
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-ai-pink-spiral-");
        var gif = System.IO.Path.Combine(dir.FullName, "spiral.gif");
        System.IO.File.WriteAllBytes(gif, System.Convert.FromBase64String(
            "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                if (SpiralOverlay.Decoding is { } prior) await prior;
                var (provider, lab, engine) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreSession.IsEngineRunningProvider);
                var (pinkChecks, spiralChecks, query, start, remoteRefresh) = (PinkFilterOverlay.SkipPlatformChecksForTests,
                    SpiralOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, CompanionEffects.StartEffect, RemoteCommands.RefreshOverlays);
                var service = new SettingsService();
                var host = new Window();
                try
                {
                    PinkFilterOverlay.Stop(); SpiralOverlay.CloseAll();
                    CoreSettings.ServiceProvider = () => service;
                    CoreAccount.HasLabAccessProvider = () => true;
                    CoreSession.IsEngineRunningProvider = () => false;
                    service.Current.CompanionPrompt.AllowAiToControlEffects = true;
                    service.Current.GentleVisuals = false;
                    service.Current.SpiralEnabled = true;
                    service.Current.SpiralRandomize = false;
                    service.Current.SpiralPath = gif;
                    PinkFilterOverlay.SkipPlatformChecksForTests = true;
                    SpiralOverlay.SkipPlatformChecksForTests = true;
                    CompanionEffects.StartEffect = action => action();
                    var screen = (global::Avalonia.Platform.Screen)System.Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
                        new object[] { new global::Avalonia.Platform.PlatformHandle(new System.IntPtr(1), "headless-test") })!;
                    typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, 1.0);
                    typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
                    typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
                    typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, true);
                    ScreenList.QueryOverride = _ => new[] { screen };
                    host.Show();
                    Assert.True(CompanionEffects.ApplyPink(host, pinkOn, pinkOn ? 25 : null));
                    if (SpiralOverlay.Decoding is { } pending) await pending;
                    Assert.True(SpiralOverlay.IsShowing);
                    Assert.Equal(pinkOn, PinkFilterOverlay.IsShowing);
                    // A remote stop must close the actual window, even when gentle fade is enabled.
                    var window = SpiralOverlay.Shown[0];
                    service.Current.GentleVisuals = true;
                    RemoteCommands.RefreshOverlays = () => { PinkFilterOverlay.Refresh(host); SpiralOverlay.Refresh(host); };
                    RemoteCommands.StopOverlays();
                    Assert.False(window.IsVisible);
                    Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsReconciling || PinkFilterOverlay.IsShowing);

                    service.Current.GentleVisuals = false;
                    Assert.True(CompanionEffects.ApplyPink(host, pinkOn, pinkOn ? 25 : null));
                    if (SpiralOverlay.Decoding is { } restart) await restart;
                    Assert.True(SpiralOverlay.IsShowing);
                    var second = System.IO.Path.Combine(dir.FullName, "second.gif");
                    System.IO.File.Copy(gif, second, true);
                    service.Current.SpiralPath = second;
                    SpiralOverlay.Refresh(host);
                    var pendingStop = SpiralOverlay.Decoding;
                    Assert.NotNull(pendingStop);
                    PanicSurfaces.All.Single(s => s.Id == "voice-overlays").Stop(null);
                    await pendingStop!;
                    Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsReconciling || PinkFilterOverlay.IsShowing);
                    SpiralOverlay.Refresh(host);
                    Assert.False(SpiralOverlay.IsShowing || SpiralOverlay.IsReconciling);
                }
                finally
                {
                    SpiralOverlay.CloseAll(); PinkFilterOverlay.Stop(); host.Close();
                    (PinkFilterOverlay.SkipPlatformChecksForTests, SpiralOverlay.SkipPlatformChecksForTests,
                        ScreenList.QueryOverride, CompanionEffects.StartEffect, RemoteCommands.RefreshOverlays)
                        = (pinkChecks, spiralChecks, query, start, remoteRefresh);
                    (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreSession.IsEngineRunningProvider) = (provider, lab, engine);
                }
            });
        }
        finally { dir.Delete(true); }
    }

    /// <summary>The AI's lock card follows the user's strict switch. A second request while one is open never stacks: as WPF
    /// (App.AiEffects.cs:54 -> LockCardService.ShowLockCard, #676) it waits in the shared interaction queue and shows once the
    /// first card has closed.</summary>
    [Fact]
    public void LockCardSurfaceReportsOnlyACardThatShowed()
    {
        var (provider, lab) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider);
        AvaloniaTestDispatcher.Run(() =>
        {
            if (global::Avalonia.Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            service.Current.CompanionPrompt.AllowAiToControlEffects = true;
            CoreAccount.HasLabAccessProvider = () => true;
            try
            {
                CompanionEffects.Seed();
                Assert.True(MantraLockScreenCommand.Surface!("good girls obey", 1));
                Assert.True(LockCardWindow.IsAnyOpen());
                Assert.True(MantraLockScreenCommand.Surface!("again", 1));   // queued, not stacked
                Assert.Equal(1, InteractionQueueCoordinator.Shared.QueuedCount);
                Assert.Equal("good girls obey", LockCardWindow.Primary!.PhraseShown);
                Assert.True(MantraLockScreenCommand.Surface!("third", 1));   // one pending card per type: dropped
                Assert.Equal(1, InteractionQueueCoordinator.Shared.QueuedCount);
                LockCardWindow.Primary!.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("again", LockCardWindow.Primary!.PhraseShown);
                LockCardWindow.ForceCloseAll();
                Dispatcher.UIThread.RunJobs();
                Assert.False(LockCardWindow.IsAnyOpen());

                // Held behind the portal panic bind, then a panic: the start must be dropped when released.
                System.Action? held = null;
                CompanionEffects.StartEffect = start => held = start;
                Assert.True(MantraLockScreenCommand.Surface!("held", 1));   // requested, not yet shown
                Assert.False(LockCardWindow.IsAnyOpen());
                MainShellWindow.CancelPendingAi();
                held!();
                Assert.False(LockCardWindow.IsAnyOpen());
                CompanionEffects.StartEffect = MainShellWindow.StartEffect;

                // Owner 2026-10-22 (main 61eeb4d0d): an AI card follows the user's own Strict Lock Card
                // switch, never forced strict.
                service.Current.LockCardStrict = false;
                Assert.True(MantraLockScreenCommand.Surface!("not strict", 1));
                Assert.False(LockCardWindow.Primary!.IsStrict);
                LockCardWindow.ForceCloseAll();
                service.Current.LockCardStrict = true;
                Assert.True(MantraLockScreenCommand.Surface!("strict", 1));
                Assert.True(LockCardWindow.Primary!.IsStrict);
                LockCardWindow.ForceCloseAll();

                service.Current.CompanionPrompt.AllowAiToControlEffects = false;
                Assert.False(MantraLockScreenCommand.Surface!("no consent", 1));
                Assert.False(LockCardWindow.IsAnyOpen());
            }
            finally
            {
                CompanionEffects.StartEffect = MainShellWindow.StartEffect;
                LockCardWindow.ForceCloseAll();
                (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider) = (provider, lab);
            }
        });
    }

    /// <summary>WPF LockCardService.cs:216-223: with no lock card phrase enabled every card is refused, the AI's
    /// included (App.AiEffects.cs:54 goes through ShowLockCard); a queued AI card meets the same check when it comes up.</summary>
    [Fact]
    public void AiLockCardIsRefusedWhenNoPhraseIsEnabled()
    {
        var (provider, lab) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider);
        AvaloniaTestDispatcher.Run(() =>
        {
            if (global::Avalonia.Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            service.Current.CompanionPrompt.AllowAiToControlEffects = true;
            CoreAccount.HasLabAccessProvider = () => true;
            var saved = service.Current.LockCardPhrases;
            try
            {
                CompanionEffects.Seed();
                Assert.NotEmpty(LockCardScheduler.EnabledPhrases());
                service.Current.LockCardPhrases = new() { ["one"] = false, ["two"] = false };
                Assert.False(MantraLockScreenCommand.Surface!("the AI's own phrase", 1));
                Assert.False(LockCardWindow.IsAnyOpen());

                // Queued behind an open card while phrases were on; switched off before it came up: dropped.
                service.Current.LockCardPhrases = new() { ["one"] = true, ["two"] = false };
                Assert.True(MantraLockScreenCommand.Surface!("first", 1));
                Assert.True(MantraLockScreenCommand.Surface!("queued", 1));
                Assert.Equal(1, InteractionQueueCoordinator.Shared.QueuedCount);
                service.Current.LockCardPhrases["one"] = false;
                LockCardWindow.Primary!.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.False(LockCardWindow.IsAnyOpen());
            }
            finally
            {
                service.Current.LockCardPhrases = saved;
                LockCardWindow.ForceCloseAll();
                InteractionQueueCoordinator.Shared.ForceReset();
                Dispatcher.UIThread.RunJobs();
                (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider) = (provider, lab);
            }
        });
    }

    [Fact]
    public void RefusedSpiralLeavesTheSavedSettingsAlone()
    {
        var (provider, lab) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider);
        AvaloniaTestDispatcher.Run(() =>
        {
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            service.Current.CompanionPrompt.AllowAiToControlEffects = true;
            service.Current.SpiralEnabled = false;
            service.Current.SpiralOpacity = 15;
            CoreAccount.HasLabAccessProvider = () => true;
            try
            {
                CompanionEffects.Seed();
                Assert.NotNull(SpiralCommand.Surface);
                Assert.False(SpiralCommand.Surface!(true, 25));   // no host here: spiral cannot show
                Assert.False(service.Current.SpiralEnabled);
                Assert.Equal(15, service.Current.SpiralOpacity);
                // Main bafe52cfc: an AI "off" carries no opacity and never zeroes the user's.
                SpiralCommand.Surface!(false, null);
                Assert.Equal(15, service.Current.SpiralOpacity);
            }
            finally
            {
                (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider) = (provider, lab);
            }
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task SpiralCommandShowsWithEngineOffAndPanicAndRemoteStopClearIt()
    {
        var dir = System.IO.Directory.CreateTempSubdirectory("ccp-ai-spiral-");
        var gif = System.IO.Path.Combine(dir.FullName, "spiral.gif");
        System.IO.File.WriteAllBytes(gif, System.Convert.FromBase64String(
            "R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"));
        try
        {
            await AvaloniaTestDispatcher.RunAsync(async () =>
            {
                if (Application.Current is null)
                    AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                        .SetupWithoutStarting();
                if (SpiralOverlay.Decoding is { } prior) await prior;
                var (provider, lab, engine) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreSession.IsEngineRunningProvider);
                var (pinkChecks, spiralChecks, query, start, remoteRefresh) = (PinkFilterOverlay.SkipPlatformChecksForTests,
                    SpiralOverlay.SkipPlatformChecksForTests, ScreenList.QueryOverride, CompanionEffects.StartEffect, RemoteCommands.RefreshOverlays);
                var service = new SettingsService();
                var host = new Window();
                try
                {
                    PinkFilterOverlay.Stop(); SpiralOverlay.CloseAll();
                    CoreSettings.ServiceProvider = () => service;
                    CoreAccount.HasLabAccessProvider = () => true;
                    CoreSession.IsEngineRunningProvider = () => false;
                    service.Current.CompanionPrompt.AllowAiToControlEffects = true;
                    service.Current.GentleVisuals = false;
                    service.Current.SpiralEnabled = false;
                    service.Current.SpiralOpacity = 10;
                    service.Current.SpiralRandomize = false;
                    service.Current.SpiralPath = gif;
                    PinkFilterOverlay.SkipPlatformChecksForTests = true;
                    SpiralOverlay.SkipPlatformChecksForTests = true;
                    CompanionEffects.StartEffect = action => action();
                    var screen = (global::Avalonia.Platform.Screen)System.Activator.CreateInstance(typeof(global::Avalonia.Platform.PlatformScreen),
                        new object[] { new global::Avalonia.Platform.PlatformHandle(new System.IntPtr(1), "headless-test") })!;
                    typeof(global::Avalonia.Platform.Screen).GetProperty("Scaling")!.SetValue(screen, 1.0);
                    typeof(global::Avalonia.Platform.Screen).GetProperty("Bounds")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
                    typeof(global::Avalonia.Platform.Screen).GetProperty("WorkingArea")!.SetValue(screen, new PixelRect(0, 0, 800, 600));
                    typeof(global::Avalonia.Platform.Screen).GetProperty("IsPrimary")!.SetValue(screen, true);
                    ScreenList.QueryOverride = _ => new[] { screen };
                    host.Show();

                    // Zero target screens: refuses and rolls back settings without leaving a stale decode.
                    ScreenList.QueryOverride = _ => System.Array.Empty<global::Avalonia.Platform.Screen>();
                    Assert.False(CompanionEffects.ApplySpiral(host, true, 40));
                    Assert.False(service.Current.SpiralEnabled);
                    Assert.Equal(10, service.Current.SpiralOpacity);
                    ScreenList.QueryOverride = _ => new[] { screen };

                    // Starts after an earlier remote overlay stop, even with the engine off.
                    RemoteCommands.StopOverlays();
                    Assert.True(CompanionEffects.ApplySpiral(host, true, 22));
                    if (SpiralOverlay.Decoding is { } decoding) await decoding;
                    Assert.True(SpiralOverlay.IsShowing);
                    Assert.True(service.Current.SpiralEnabled);
                    Assert.Equal(22, service.Current.SpiralOpacity);

                    // AI "off" preserves saved opacity and refreshes an enabled pink filter (WPF ApplyOverlay).
                    service.Current.PinkFilterEnabled = true;
                    service.Current.PinkFilterOpacity = 20;
                    Assert.True(CompanionEffects.ApplySpiral(host, false, null));
                    Assert.False(SpiralOverlay.IsShowing);
                    Assert.Equal(22, service.Current.SpiralOpacity);
                    Assert.True(PinkFilterOverlay.IsShowing);

                    // Panic clears the AI overlay hold and keeps the spiral off across refreshes.
                    service.Current.PinkFilterEnabled = false;
                    Assert.True(CompanionEffects.ApplySpiral(host, true, 25));
                    if (SpiralOverlay.Decoding is { } restart) await restart;
                    Assert.True(SpiralOverlay.IsShowing);
                    PanicSurfaces.All.Single(s => s.Id == "voice-overlays").Stop(null);
                    Assert.False(SpiralOverlay.IsShowing);
                    SpiralOverlay.Refresh(host);
                    Assert.False(SpiralOverlay.IsShowing);

                    // Held behind Wayland portal bind, then panic stops overlays before release: dropped cleanly.
                    System.Action? pending = null;
                    CompanionEffects.StartEffect = action => pending = action;
                    Assert.True(CompanionEffects.ApplySpiral(host, true, 30));
                    PanicSurfaces.All.Single(s => s.Id == "voice-overlays").Stop(null);
                    pending!();
                    Assert.False(SpiralOverlay.IsShowing);
                    Assert.Equal(25, service.Current.SpiralOpacity);
                    CompanionEffects.StartEffect = action => action();

                    // Remote stop closes the actual window even under GentleVisuals, and clears AiHold.
                    Assert.True(CompanionEffects.ApplySpiral(host, true, 18));
                    if (SpiralOverlay.Decoding is { } gentleRun) await gentleRun;
                    var window = SpiralOverlay.Shown[0];
                    service.Current.GentleVisuals = true;
                    RemoteCommands.RefreshOverlays = () => SpiralOverlay.Refresh(host);
                    RemoteCommands.StopOverlays();
                    Assert.False(window.IsVisible);
                    Assert.False(SpiralOverlay.IsShowing || PinkFilterOverlay.AiHold);
                    RemoteCommands.ReleaseOverlayStop();
                    SpiralOverlay.Refresh(host);
                    Assert.False(SpiralOverlay.IsShowing);

                    // Gate off refuses without showing.
                    service.Current.GentleVisuals = false;
                    service.Current.CompanionPrompt.AllowAiToControlEffects = false;
                    Assert.False(CompanionEffects.ApplySpiral(host, true, 20));
                    Assert.False(SpiralOverlay.IsShowing);
                }
                finally
                {
                    RemoteCommands.RefreshOverlays = remoteRefresh;
                    RemoteCommands.ReleaseOverlayStop();
                    SpiralOverlay.CloseAll(); PinkFilterOverlay.Stop(); host.Close();
                    (PinkFilterOverlay.SkipPlatformChecksForTests, SpiralOverlay.SkipPlatformChecksForTests,
                        ScreenList.QueryOverride, CompanionEffects.StartEffect) = (pinkChecks, spiralChecks, query, start);
                    (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider, CoreSession.IsEngineRunningProvider) = (provider, lab, engine);
                }
            });
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void HypnoTubeSurfaceRespectsGuardsPanicAndPlayerAskedCap()
    {
        var (provider, lab) = (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider);
        var (start, nav, remote) = (CompanionEffects.StartEffect, CompanionEffects.NavigateHypnoTube, CompanionEffects.RemoteControllerConnected);
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
            string? opened = null;
            var remoteConnected = false;
            try
            {
                CoreSettings.ServiceProvider = () => service;
                CoreAccount.HasLabAccessProvider = () => true;
                service.Current.CompanionPrompt.AllowAiToControlEffects = true;
                service.Current.ProtectBrowserVideoPlayback = true;
                service.Current.BrowserVideoGraceSeconds = 0;   // isolate from prior tests that ended BrowserMediaSession.Shared
                service.Current.VideoMaxDurationSeconds = 5;
                CompanionEffects.Seed();
                CompanionEffects.StartEffect = action => action();
                CompanionEffects.RemoteControllerConnected = () => remoteConnected;
                CompanionEffects.NavigateHypnoTube = url => { opened = url; return true; };

                const string url = "https://hypnotube.com/video/example-123.html";
                Assert.True(MediaCommand.HypnoTubeSurface!(url));
                Assert.Equal(url, opened);

                // Remote controller connected refuses.
                opened = null;
                remoteConnected = true;
                Assert.False(MediaCommand.HypnoTubeSurface!(url));
                Assert.Null(opened);
                remoteConnected = false;

                // Active browser media playback and its post-playback cool-off refuse.
                media.OnMediaPlaying(120);
                Assert.False(MediaCommand.HypnoTubeSurface!(url));
                Assert.Null(opened);
                media.OnMediaStopped("done");
                service.Current.BrowserVideoGraceSeconds = 30;
                Assert.False(MediaCommand.HypnoTubeSurface!(url));
                Assert.Null(opened);
                service.Current.BrowserVideoGraceSeconds = 0;

                // Open lock card refuses.
                LockCardWindow.ShowOnAllMonitors("good girl", 1, strictMode: false);
                Assert.False(MediaCommand.HypnoTubeSurface!(url));
                Assert.Null(opened);
                LockCardWindow.ForceCloseAll();

                // A mandatory video's verdict screen refuses (shared LockCardWindow.InteractionBusy gate).
                var verdicts = (System.Collections.Generic.List<Window>)typeof(MandatoryVideoOverlay)
                    .GetField("_messages", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .GetValue(MandatoryVideoOverlay.Instance)!;
                var verdict = new Window();
                verdicts.Add(verdict);
                try { Assert.False(MediaCommand.HypnoTubeSurface!(url)); }
                finally { verdicts.Remove(verdict); }
                Assert.Null(opened);

                // Deferred behind portal bind, then cancelled by panic: dropped cleanly.
                System.Action? held = null;
                CompanionEffects.StartEffect = action => held = action;
                Assert.True(MediaCommand.HypnoTubeSurface!(url));
                Assert.Null(opened);
                MainShellWindow.CancelPendingAi();
                held!();
                Assert.Null(opened);
                CompanionEffects.StartEffect = action => action();

                // AI effect gate off refuses.
                service.Current.CompanionPrompt.AllowAiToControlEffects = false;
                Assert.False(MediaCommand.HypnoTubeSurface!(url));
                Assert.Null(opened);

                // WPF App.AiEffects.cs:98-101 (owner 2026-10-13): playerAskedFor takeover plays whole past VideoMaxDurationSeconds.
                var tornDown = false;
                var prevTearDown = media.TearDownTakeover;
                try
                {
                    media.TearDownTakeover = () => tornDown = true;
                    media.ReplaceSession(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, takeover: true, playerAskedFor: true);
                    media.OnMediaPlaying(120);
                    media.OnMediaProgress(10, 120, playedSeconds: 10);
                    Assert.False(tornDown);
                    Assert.True(media.IsTakeover);
                }
                finally
                {
                    media.TearDownTakeover = prevTearDown;
                    media.OnMediaStopped("test-cleanup");
                }
            }
            finally
            {
                LockCardWindow.ForceCloseAll();
                media.OnMediaStopped("test-cleanup");
                (CompanionEffects.StartEffect, CompanionEffects.NavigateHypnoTube, CompanionEffects.RemoteControllerConnected) = (start, nav, remote);
                (CoreSettings.ServiceProvider, CoreAccount.HasLabAccessProvider) = (provider, lab);
            }
        });
    }

    [Fact]
    public void PlayHypnoTubeFromAiDrivesShellBrowserAndNeverFallsBackExternally()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                AppBuilder.Configure<global::ConditioningControlPanel.Avalonia.App>()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var (provider, oldShellOpener) = (CoreSettings.ServiceProvider, ConditioningControlPanel.Avalonia.Platform.ExternalOpener.Shell);
            var service = new SettingsService();
            var media = ConditioningControlPanel.Services.Browser.BrowserMediaSession.Shared;
            var prevTearDown = media.TearDownTakeover;
            var externalOpened = new System.Collections.Generic.List<string>();
            MainShellWindow? shell = null;
            const string page = "https://127.0.0.1/video/example-123.html";
            try
            {
                CoreSettings.ServiceProvider = () => service;
                service.Current.Welcomed = true;
                service.Current.HasAcceptedAgeVerification = true;
                service.Current.OfflineMode = false;
                service.Current.ProtectBrowserVideoPlayback = false;
                service.Current.VideoMaxDurationSeconds = 5;
                ConditioningControlPanel.Avalonia.Platform.ExternalOpener.Shell = target => { externalOpened.Add(target); return true; };

                shell = new MainShellWindow();
                shell.Show();
                global::Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var web = shell.Named<ConditioningControlPanel.Avalonia.Views.Tabs.SettingsTabView>("SettingsTab")!
                    .FindControl<ConditioningControlPanel.Avalonia.Views.Controls.WebHost>("BrowserWebHost")!;

                // No engine: PlayHypnoTubeFromAi refuses, and non-userInitiated NavigateToUrlInBrowser never falls back to ExternalOpener.
                Assert.False(web.HasEngine);
                Assert.False(shell.PlayHypnoTubeFromAi(page));
                Assert.False(shell.NavigateToUrlInBrowser(page, autoPlayFullscreen: true, userInitiated: false));
                Assert.Empty(externalOpened);
                Assert.False(media.HoldsScreen);

                // With an engine: failed navigation clears the claimed BrowserMediaSession and does not fall back externally.
                web.ScriptInvoker = _ => System.Threading.Tasks.Task.FromResult<string?>(null);
                web.NewScrolllerEngine()(true);
                web.NavigationInvoker = _ => false;
                Assert.True(web.HasEngine);
                Assert.False(shell.PlayHypnoTubeFromAi(page));
                Assert.False(media.HoldsScreen);
                Assert.Empty(externalOpened);

                // Offline refuses cleanly.
                web.NavigationInvoker = _ => true;
                service.Current.OfflineMode = true;
                Assert.False(shell.PlayHypnoTubeFromAi(page));
                Assert.False(media.HoldsScreen);
                service.Current.OfflineMode = false;

                // Screen-owning web host (Graded Intake) refuses cleanly.
                var intake = new IntakeHostWindow();
                try
                {
                    intake.Show();
                    Assert.False(shell.PlayHypnoTubeFromAi(page));
                    Assert.False(media.HoldsScreen);
                }
                finally { intake.Close(); }

                // Success: opens in embedded browser and claims Autonomy takeover with playerAskedFor: true (no length cut).
                var tornDown = false;
                media.TearDownTakeover = () => tornDown = true;
                Assert.True(shell.PlayHypnoTubeFromAi(page));
                Assert.True(media.IsTakeover);
                Assert.Equal(ConditioningControlPanel.Services.Browser.BrowserMediaSession.MediaOwner.Autonomy, media.Owner);
                Assert.Equal(new System.Uri(page), web.Source);
                media.OnMediaPlaying(120);
                media.OnMediaProgress(10, 120, playedSeconds: 10);
                Assert.False(tornDown);
                Assert.True(media.IsTakeover);
                Assert.Empty(externalOpened);
            }
            finally
            {
                media.TearDownTakeover = prevTearDown;
                media.OnMediaStopped("test-cleanup");
                LockCardWindow.EndWebVideo();
                shell?.Close();
                ConditioningControlPanel.Avalonia.Platform.ExternalOpener.Shell = oldShellOpener;
                CoreSettings.ServiceProvider = provider;
            }
        });
    }
}
