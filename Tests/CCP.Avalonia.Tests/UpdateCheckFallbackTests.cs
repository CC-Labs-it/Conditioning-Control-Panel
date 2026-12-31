using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Lane j7 (wave H, 2026-12-09): Settings > Updates "Check for updates" carries WPF 7.4.5's
/// server-banner fallback (App.xaml.cs:5990-6070). When the banner says a newer version is out
/// but the check finds none, or the check fails, the user is asked (msg_update_manual_fallback /
/// msg_update_check_failed_fallback) and Yes opens the releases page as a clean absolute URI;
/// without the banner the old "already on latest" / "check failed" lines stay.
/// </summary>
public sealed class UpdateCheckFallbackTests
{
    private static Task Run(Func<Window, List<(string Title, string Body)>, List<string>, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var saved = (AppUpdater.ManualCheck, AppUpdater.AskFallback, AppUpdater.ServerIndicatedUpdate, AppUpdater.OpenUrl);
        var asked = new List<(string, string)>();
        var opened = new List<string>();
        var owner = new Window();
        owner.Show();
        try
        {
            AppUpdater.OpenUrl = (_, url) => { opened.Add(url); return Task.CompletedTask; };
            await body(owner, asked, opened);
        }
        finally
        {
            (AppUpdater.ManualCheck, AppUpdater.AskFallback, AppUpdater.ServerIndicatedUpdate, AppUpdater.OpenUrl) = saved;
            owner.Close();
        }
    });

    [Fact]
    public Task AnEmptyCheckUnderTheBannerOffersTheReleasesPage() => Run(async (owner, asked, opened) =>
    {
        AppUpdater.ManualCheck = _ => Task.FromResult<UpdateInfo?>(null);
        AppUpdater.ServerIndicatedUpdate = () => true;
        AppUpdater.AskFallback = (_, t, b, _) => { asked.Add((t, b)); return Task.FromResult(true); };
        await AppUpdater.ManualCheckAsync(owner);
        Assert.Equal(new[] { (Loc.Get("dialog_update_available"), Loc.Get("msg_update_manual_fallback")) }, asked);
        Assert.Single(opened);
        Assert.Equal(AppUpdater.FallbackPage(OperatingSystem.IsWindows()), opened[0]);
    });

    [Fact]
    public Task AFailedCheckUnderTheBannerOffersItWithTheError() => Run(async (owner, asked, opened) =>
    {
        AppUpdater.ManualCheck = _ => throw new InvalidOperationException("offline");
        AppUpdater.ServerIndicatedUpdate = () => true;
        AppUpdater.AskFallback = (_, t, b, _) => { asked.Add((t, b)); return Task.FromResult(false); };
        await AppUpdater.ManualCheckAsync(owner);
        Assert.Equal(new[] { (Loc.Get("title_update_check_failed"), Loc.GetF("msg_update_check_failed_fallback", "offline")) }, asked);
        Assert.Empty(opened);   // No: nothing opens
    });

    [Fact]
    public Task WithoutTheBannerNoFallbackIsOffered() => Run(async (owner, asked, opened) =>
    {
        AppUpdater.ManualCheck = _ => throw new InvalidOperationException("offline");
        AppUpdater.ServerIndicatedUpdate = () => false;
        AppUpdater.AskFallback = (_, t, b, _) => { asked.Add((t, b)); return Task.FromResult(true); };
        var check = AppUpdater.ManualCheckAsync(owner);
        Dispatcher.UIThread.RunJobs();
        // The plain "check failed" dialog is up; close it to let the check finish.
        foreach (var w in owner.OwnedWindows) w.Close();
        await check;
        Assert.Empty(asked);
        Assert.Empty(opened);
    });

    [Fact]
    public Task TheBannerTagIsWhatTheCheckReads() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.Welcomed = true;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        CoreSettings.Current.FirstRunAssetsPromptShown = true;
        var shell = new MainShellWindow();
        try
        {
            Assert.False(AppUpdater.BannerSaysUpdate(shell));
            shell.ApplyServerUpdateBanner("9.9.9", null);
            Assert.True(AppUpdater.BannerSaysUpdate(shell));
        }
        finally { shell.Close(); CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    /// <summary>WPF App.xaml.cs:5601-5610: the background find reads "UPDATE" with tooltip_update_available_install
    /// (Linux keeps the download wording, the updater only notifies there); a server banner's UrgentUpdate tag and
    /// look survive a later ordinary find.</summary>
    [Fact]
    public Task TheBackgroundFindReadsUpdateAndNeverDowngradesTheBanner() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
        LocalizationManager.Instance.SetLanguage("en");
        var oldSettings = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        CoreSettings.Current.Welcomed = true;
        CoreSettings.Current.HasAcceptedAgeVerification = true;
        CoreSettings.Current.FirstRunAssetsPromptShown = true;
        var shell = new MainShellWindow();
        try
        {
            var pill = shell.Named<Button>("BtnUpdateAvailable")!;
            shell.ShowUpdatePill("9.9.9");
            Assert.Equal("UpdateAvailable", pill.Tag);
            Assert.Equal("UPDATE", pill.Content);
            Assert.Equal(OperatingSystem.IsWindows()
                ? "An update is waiting. Click to install it."
                : Loc.GetF("tooltip_update_to_version_download", "9.9.9"), ToolTip.GetTip(pill));

            shell.ApplyServerUpdateBanner("9.9.9", null);
            shell.ShowUpdatePill("9.9.9");
            Assert.Equal("UrgentUpdate", pill.Tag);
            Assert.Equal(Loc.GetF("btn_update_to_version", "9.9.9"), pill.Content);
            Assert.Equal(Loc.GetF("tooltip_update_to_version_install", "9.9.9"), ToolTip.GetTip(pill));
        }
        finally { shell.Close(); CoreSettings.ServiceProvider = oldSettings; }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true, "https://github.com/CC-Labs-it/Conditioning-Control-Panel/releases/latest")]
    [InlineData(false, "https://github.com/CC-Labs-it/Conditioning-Control-Panel/releases")]
    public void TheFallbackPageIsWpfsOnWindowsAndNeverTheWindowsBuildOnLinux(bool windows, string expected)
    {
        if (!windows && AppUpdater.LinuxPage != null) return;   // an offered Linux release wins; covered by InstallAsync
        Assert.Equal(expected, AppUpdater.FallbackPage(windows));
    }

    [Theory]
    [InlineData("https://github.com/x/releases/latest", "https://github.com/x/releases/latest")]
    [InlineData("https://github.com/x/\"evil", null)]
    [InlineData("https://github.com/x/\u0007", null)]
    [InlineData("file:///etc/passwd", null)]
    [InlineData("not a url", null)]
    public void TheLauncherGetsACleanAbsoluteUri(string candidate, string? expected)
        => Assert.Equal(expected, AppUpdater.SafeAbsoluteUri(candidate));
}
