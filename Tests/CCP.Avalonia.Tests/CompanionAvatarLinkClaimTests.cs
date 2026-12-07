using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Browser;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>WPF CompanionLinkLauncher.cs:48-59 and BrowserMediaService.cs:196,400,459,523:
/// watch chips claim BrowserMediaSession.Shared as AvatarLink takeover during load, release
/// on refusal/failure/offline/missing-engine, and never clear a newer session.</summary>
public sealed class CompanionAvatarLinkClaimTests
{
    private static async Task WithShellAsync(Func<MainShellWindow, WebHost, List<string>, Task> body)
    {
        ChatThresholdLinksTests.Setup();
        var previousSettings = CoreSettings.ServiceProvider;
        var previousNavigate = CompanionLinkLauncher.Navigate;
        var previousTeardown = BrowserMediaSession.Shared.TearDownTakeover;
        var settings = new SettingsService();
        CoreSettings.ServiceProvider = () => settings;
        settings.Current.OfflineMode = false;
        (settings.Current.Welcomed, settings.Current.HasAcceptedAgeVerification,
            settings.Current.WhatMovedCardShown, settings.Current.AvatarEnabled) = (true, true, 1, false);
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            var host = shell.Named<SettingsTabView>("SettingsTab")!.FindControl<WebHost>("BrowserWebHost")!;
            var scripts = new List<string>();
            CompanionLinkLauncher.Navigate = shell.NavigateCompanionUrlAsync;
            await body(shell, host, scripts);
        }
        finally
        {
            BrowserMediaSession.Shared.TearDownTakeover = previousTeardown;
            BrowserMediaSession.Shared.OnMediaStopped("test");
            LockCardWindow.EndWebVideo();
            CompanionLinkLauncher.Navigate = previousNavigate;
            CoreSettings.ServiceProvider = previousSettings;
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public Task WatchChipClaimsAvatarLinkTakeoverDuringLoadAndTearsDownOnForceEnd() => AvaloniaTestDispatcher.RunAsync(() =>
        WithShellAsync(async (shell, host, scripts) =>
        {
            var media = BrowserMediaSession.Shared;
            host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>(null); };
            host.NavigationInvoker = _ => true;
            var report = host.NewScrolllerEngine();

            var opening = CompanionLinkLauncher.OpenAsync("https://127.0.0.1/video");
            Assert.False(opening.IsCompleted);

            // Claimed while waiting on the gate so Autonomy and BubbleCount wait during load.
            Assert.True(media.HoldsScreen);
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            Assert.True(media.IsTakeover);
            Assert.True(media.TickArmed);
            Assert.True(shell.Autonomy.IsBusy());
            Assert.True(BubbleCountHost.Instance.OtherInteractionActive);

            // Outgoing page pagehide during load must not clear the AvatarLink claim.
            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"stopped\",\"reason\":\"navigated\"}");
            Assert.True(media.HoldsScreen);
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);

            report(true);
            await opening;
            Assert.True(media.HoldsScreen);
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            Assert.True(media.IsTakeover);

            // Playback reports preserve AvatarLink ownership and takeover state.
            host.OnWebMessage("{\"type\":\"ccpMedia\",\"state\":\"playing\",\"pos\":0,\"dur\":120}");
            Assert.True(media.IsPlaying);
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            Assert.True(media.IsTakeover);

            // ForceEnd drives TearDownTakeover -> EndWebVideoTakeover (stop script, drop lock card, end session).
            media.TearDownTakeover = shell.EndWebVideoTakeover;
            media.ForceEnd("takeover-overran");
            Assert.Contains(WebHostTakeover.StopScript, scripts);
            Assert.False(LockCardWindow.WebVideoClaimed);
            Assert.False(media.HoldsScreen);
            Assert.False(media.IsTakeover);
            Assert.Null(media.Owner);
        }));

    [Fact]
    public Task OfflineMissingEngineRefusedGateAndThrowingNavigationReleaseClaim() => AvaloniaTestDispatcher.RunAsync(() =>
        WithShellAsync(async (shell, host, scripts) =>
        {
            var media = BrowserMediaSession.Shared;

            // Offline mode never leaves a claim behind.
            CoreSettings.Current.OfflineMode = true;
            Assert.False(await shell.NavigateCompanionUrlAsync("https://127.0.0.1/offline"));
            Assert.False(media.HoldsScreen);
            Assert.Null(media.Owner);
            Assert.False(media.TickArmed);
            CoreSettings.Current.OfflineMode = false;

            // Missing engine (no native view, no NavigationInvoker) releases immediately.
            Assert.False(await shell.NavigateCompanionUrlAsync("https://127.0.0.1/no-engine"));
            Assert.False(media.HoldsScreen);
            Assert.Null(media.Owner);
            Assert.False(media.TickArmed);

            // The claim holds during the gate wait and releases when the page is refused after it. The Home host
            // loads past a failed gate since f95c387b06 (WPF never gates Home, BrowserService.cs:126-187), so the
            // refusal here is the engine's own.
            host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>(null); };
            host.NavigationInvoker = _ => false;
            var report = host.NewScrolllerEngine();
            var refused = shell.NavigateCompanionUrlAsync("https://127.0.0.1/refused");
            Assert.True(media.HoldsScreen);
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            report(false);
            Assert.False(await refused);
            Assert.False(media.HoldsScreen);
            Assert.Null(media.Owner);
            Assert.False(media.TickArmed);
            Assert.False(LockCardWindow.WebVideoClaimed);

            // Invalid URI exception releases both the media session and lock-card takeover.
            await Assert.ThrowsAsync<UriFormatException>(() => shell.NavigateCompanionUrlAsync("not a valid uri"));
            Assert.False(media.HoldsScreen);
            Assert.Null(media.Owner);
            Assert.False(media.TickArmed);
            Assert.False(LockCardWindow.WebVideoClaimed);
        }));

    [Fact]
    public Task SupersededChipRemoteTakeoverReloadAndPanicManageOwnershipCleanly() => AvaloniaTestDispatcher.RunAsync(() =>
        WithShellAsync(async (shell, host, scripts) =>
        {
            var media = BrowserMediaSession.Shared;
            host.ScriptInvoker = script => { scripts.Add(script); return Task.FromResult<string?>(null); };
            host.NavigationInvoker = _ => true;

            // A second watch chip replaces the first; the first returning null must not clear the second.
            var report = host.NewScrolllerEngine();
            var first = shell.NavigateCompanionUrlAsync("https://127.0.0.1/first");
            var second = shell.NavigateCompanionUrlAsync("https://127.0.0.1/second");
            Assert.Null(await first);
            Assert.True(media.HoldsScreen);
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            Assert.True(media.IsTakeover);
            report(true);
            Assert.True(await second);
            Assert.True(media.HoldsScreen);
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);

            // A remote video superseding a pending watch chip keeps its Remote ownership.
            host.NewScrolllerEngine();
            var pendingForRemote = shell.NavigateCompanionUrlAsync("https://127.0.0.1/chip-before-remote");
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            Assert.Null(shell.PlayHypnotubeFromRemote("https://127.0.0.1/remote-video"));
            Assert.Null(await pendingForRemote);
            Assert.True(media.HoldsScreen);
            Assert.Equal(BrowserMediaSession.MediaOwner.Remote, media.Owner);
            Assert.True(media.IsTakeover);
            shell.StopBrowserVideoFromRemote();
            Assert.False(media.HoldsScreen);

            // A non-takeover navigation (site home) cancelling a pending watch chip releases the stale claim.
            host.NewScrolllerEngine();
            var pendingForHome = shell.NavigateCompanionUrlAsync("https://127.0.0.1/chip-before-home");
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            Assert.True(shell.NavigateToUrlInBrowser("https://127.0.0.1/home", autoPlayFullscreen: false));
            Assert.Null(await pendingForHome);
            Assert.False(media.HoldsScreen);
            Assert.Null(media.Owner);

            // Panic cancels a pending watch chip and clears the session and its tick.
            host.NewScrolllerEngine();
            var pendingForPanic = shell.NavigateCompanionUrlAsync("https://127.0.0.1/chip-before-panic");
            Assert.Equal(BrowserMediaSession.MediaOwner.AvatarLink, media.Owner);
            PanicSurfaces.All.Single(s => s.Id == "browser-media").Stop(shell);
            // Released by the panic itself, before the cancelled navigation returns.
            Assert.False(media.HoldsScreen);
            Assert.False(media.TickArmed);
            Assert.Null(await pendingForPanic);
            Assert.False(media.HoldsScreen);
            Assert.False(media.TickArmed);
        }));
}
