using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

// WPF MainWindow.Browser.cs:786-821: a watch link plays once the page is parsed, completion is the fallback.
public sealed class BrowserDomAutoPlayTests
{
    private sealed class Page
    {
        public readonly List<string> Scripts = new();
        public string? Document;   // what the document-state probe answers
        TaskCompletionSource? _tick;
        public WebHost Host = null!;

        public void Attach(MainShellWindow shell)
        {
            Host = shell.Named<SettingsTabView>("SettingsTab")!.FindControl<WebHost>("BrowserWebHost")!;
            Host.ScriptInvoker = s =>
            {
                Scripts.Add(s);
                return Task.FromResult(s == MainShellWindow.BrowserDocumentStateScript ? Document : null);
            };
            Host.NavigationInvoker = _ => true;
            Host.NewScrolllerEngine()(true);
            shell.BrowserAutoPlayDelay = () => Task.CompletedTask;
            shell.BrowserDomPollDelay = () => (_tick = new TaskCompletionSource()).Task;
        }

        // A later time origin than the request: the document belongs to this navigation.
        public void Parsed(string url, string state) => Document = System.Text.Json.JsonSerializer.Serialize(
            new { url, state, started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000 });

        public void Tick()
        {
            for (var i = 0; i < 3; i++) { var t = _tick; _tick = null; t?.TrySetResult(); Dispatcher.UIThread.RunJobs(); }
        }

        public void Start(string url) => Host.OnNavigationStarted(null, new WebViewNavigationStartingEventArgs { Request = new Uri(url) });
    }

    private static async Task WithShell(Func<MainShellWindow, Page, SettingsService, Task> body)
    {
        ChatThresholdLinksTests.Setup();
        var previousSettings = CoreSettings.ServiceProvider;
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
            var page = new Page();
            page.Attach(shell);
            await body(shell, page, settings);
        }
        finally
        {
            CoreSettings.ServiceProvider = previousSettings;
            LockCardWindow.EndWebVideo();
            shell.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [Fact]
    public Task ParsedVideoPagePlaysBeforeCompletionWithTheSavedMuteFirst() => AvaloniaTestDispatcher.RunAsync(() => WithShell((shell, page, settings) =>
    {
        settings.Current.BrowserVideoMuted = true;
        const string video = "https://127.0.0.1/video";
        Assert.True(shell.NavigateToUrlInBrowser(video, true));
        page.Start(video);
        page.Parsed(video, "loading");
        page.Tick();
        Assert.DoesNotContain(WebHostTakeover.VideoAutoPlayScript, page.Scripts);
        page.Parsed(video, "interactive");
        page.Tick();
        var play = page.Scripts.IndexOf(WebHostTakeover.VideoAutoPlayScript);
        Assert.True(play >= 0, "no autoplay before NavigationCompleted");
        var mute = page.Scripts.IndexOf(WebHostMedia.MuteScript(true));
        Assert.InRange(mute, 0, play - 1);
        // The completion fallback does not play a second time.
        page.Host.OnNavigationCompleted(new Uri(video));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(page.Scripts, s => s == WebHostTakeover.VideoAutoPlayScript);
        return Task.CompletedTask;
    }));

    [Fact]
    public Task RedirectedVideoPlaysButALinkFollowedAfterCommitDisarms() => AvaloniaTestDispatcher.RunAsync(() => WithShell((shell, page, _) =>
    {
        const string video = "https://127.0.0.1/video", redirected = "https://127.0.0.1/watch/video", other = "https://127.0.0.1/other";
        Assert.True(shell.NavigateToUrlInBrowser(video, true));
        page.Start(video);
        page.Start(redirected);
        page.Parsed(redirected, "interactive");
        page.Tick();
        Assert.Single(page.Scripts, s => s == WebHostTakeover.VideoAutoPlayScript);

        page.Scripts.Clear();
        Assert.True(shell.NavigateToUrlInBrowser(video, true));
        page.Start(video);
        page.Parsed(video, "loading");   // committed, still loading
        page.Tick();
        page.Start(other);               // an in-page link, not a redirect
        page.Parsed(other, "interactive");
        page.Tick();
        page.Host.OnNavigationCompleted(new Uri(other));
        page.Tick();
        Assert.DoesNotContain(WebHostTakeover.VideoAutoPlayScript, page.Scripts);
        Assert.False(LockCardWindow.WebVideoClaimed);

        // A parsed document outside the chain never plays.
        page.Scripts.Clear();
        Assert.True(shell.NavigateToUrlInBrowser(video, true));
        page.Start(video);
        page.Parsed(other, "complete");
        page.Tick();
        Assert.DoesNotContain(WebHostTakeover.VideoAutoPlayScript, page.Scripts);
        return Task.CompletedTask;
    }));
}
