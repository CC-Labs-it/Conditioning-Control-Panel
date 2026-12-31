using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.AppSettings;
using ConditioningControlPanel.Avalonia.Views.Controls.Studio;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.UI;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Port of WPF 1d6b12dcdb and verification of 5c660cad5e: switching language with a page open
/// updates the window title, section breadcrumb, section pills/tooltips (preserving Lockdown
/// behavior), the General settings startup-video line, and feature hero titles without leaking
/// LanguageChanged subscriptions.
/// </summary>
public sealed class OpenPageRelabelTests
{
    private static int LanguageHandlerCount(LocalizationManager loc, GeneralSettingsSection section) =>
        (typeof(LocalizationManager)
            .GetField("LanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(loc) as Delegate)?.GetInvocationList().Count(handler => ReferenceEquals(handler.Target, section)) ?? 0;

    private static Task WithShell(Action<MainShellWindow> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        var previousProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var st = CoreSettings.Current;
        (st.Welcomed, st.HasAcceptedAgeVerification, st.WhatMovedCardShown, st.AvatarEnabled) = (true, true, 1, false);
        loc.SetLanguage("en");
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            body(shell);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            loc.SetLanguage(previousLanguage);
            CoreSettings.ServiceProvider = previousProvider;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LanguageSwitchRelabelsOpenPageTitleCrumbAndPillsWithoutCrossfade() => WithShell(shell =>
    {
        var loc = LocalizationManager.Instance;
        var strip = shell.PageStrip!;
        strip.MotionOverride = MotionLevel.Full;

        shell.ShowTab("presets");
        Dispatcher.UIThread.RunJobs();
        var englishTitle = shell.Title!;
        var englishCrumb = strip.CrumbText;
        var englishPills = strip.PillKeys.Select(k => strip.Part(k)!.Label.Text).ToArray();
        var englishTips = strip.PillKeys.Select(k => ToolTip.GetTip(strip.PillFor(k)!)?.ToString()).ToArray();
        Assert.Contains(Loc.Get("nav_door_studio"), englishTitle);
        Assert.StartsWith(Loc.Get("nav_door_studio"), englishCrumb);
        var opening = strip.CrumbFadeCompletion;   // the page's own fade, which may still run on a busy PC

        foreach (var lang in new[] { "de", "ja" })
        {
            loc.SetLanguage(lang);
            Dispatcher.UIThread.RunJobs();

            var studioLabel = Loc.Get("nav_door_studio");
            var presetsLabel = Loc.Get(NavStripTable.PageLabelKey("presets")!);
            Assert.Contains(studioLabel, shell.Title!);
            Assert.Contains(presetsLabel, shell.Title!);
            Assert.StartsWith(studioLabel, strip.CrumbText);
            Assert.Contains(presetsLabel, strip.CrumbText);
            Assert.True(ReferenceEquals(opening, strip.CrumbFadeCompletion), "Language relabel should not crossfade the crumb.");

            var relabeledPills = strip.PillKeys.Select(k => strip.Part(k)!.Label.Text).ToArray();
            var relabeledTips = strip.PillKeys.Select(k => ToolTip.GetTip(strip.PillFor(k)!)?.ToString()).ToArray();
            Assert.NotEqual(englishPills, relabeledPills);
            Assert.NotEqual(englishTips, relabeledTips);
            foreach (var key in strip.PillKeys)
            {
                var part = strip.Part(key)!;
                var expectedLabel = Loc.Get(part.Tab.LabelKey);
                Assert.Equal(expectedLabel, part.Label.Text);
                Assert.Contains(expectedLabel, ToolTip.GetTip(part.Pill)?.ToString() ?? string.Empty);
                Assert.Contains(studioLabel, AutomationProperties.GetHelpText(part.Pill) ?? string.Empty);
            }
        }

        // Settings page: both crumb and window title must follow Settings › General across switches.
        loc.SetLanguage("en");
        Dispatcher.UIThread.RunJobs();
        shell.ShowTab("appsettings");
        shell.AppSettingsPage!.FocusSection("general");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(Loc.Get("set2_section_general"), strip.CrumbText);
        Assert.Contains(Loc.Get("set2_section_general"), shell.Title!);

        foreach (var lang in new[] { "de", "ja" })
        {
            loc.SetLanguage(lang);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(Loc.Get("nav_door_settings"), strip.CrumbText);
            Assert.Contains(Loc.Get("set2_section_general"), strip.CrumbText);
            Assert.Contains(Loc.Get("nav_door_settings"), shell.Title!);
            Assert.Contains(Loc.Get("set2_section_general"), shell.Title!);
        }
    });

    [Fact]
    public Task LockdownGamesPillStaysRefusedAndRelabelsOnLanguageSwitch() => WithShell(shell =>
    {
        var loc = LocalizationManager.Instance;
        var oldLock = PanelDoorLink.IsLockedDown;
        var oldHook = PanelDoorLink.OpenLauncherDoor;
        var standalone = new SectionTabStrip { MotionOverride = MotionLevel.Off };
        var host = new Window { Content = standalone, Width = 1400, Height = 180 };
        try
        {
            PanelDoorLink.OpenLauncherDoor = _ => { };
            PanelDoorLink.IsLockedDown = () => true;

            // Standalone strip draws the Play/Games pill (CanOpen defaults to true): relabeling on
            // language switch updates its label/tooltip while preserving Lockdown refusal.
            host.Show();
            standalone.Show(NavSections.Play, "playeyes");
            host.UpdateLayout();
            var requests = 0;
            standalone.TabRequested += tab => { Assert.Equal("play", tab.Key); requests++; };
            var englishGames = standalone.Part("play")!.Label.Text;

            loc.SetLanguage("it");
            Dispatcher.UIThread.RunJobs();
            var italianGames = Loc.Get("nav_tab_games");
            Assert.Equal(italianGames, standalone.Part("play")!.Label.Text);
            Assert.NotEqual(englishGames, italianGames);
            Assert.Contains(italianGames, ToolTip.GetTip(standalone.PillFor("play")!)?.ToString() ?? string.Empty);

            standalone.PillFor("play")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(standalone.ConfirmationPopup);
            Assert.Equal(1, requests);

            PanelDoorLink.IsLockedDown = () => false;
            standalone.PillFor("play")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("play", standalone.ConfirmingKey);
            Assert.Equal(1, requests);

            // In the shell, a refused Games door shows the Lockdown note in the new language.
            PanelDoorLink.IsLockedDown = () => true;
            shell.ShowTab("playeyes");
            Dispatcher.UIThread.RunJobs();
            shell.ShowTab("play");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("playeyes", shell.CurrentTab);
            Assert.True(shell.PageStrip!.MovedNoteShown);
            Assert.Equal(Loc.Get(PanelDoorLink.LockdownLineKey), shell.PageStrip.MovedNoteTextForTests);

            // Detached Relabel() seam (WPF 1d6b12dcdb): Show alone keeps old pills; Relabel + Show updates both.
            var detached = new SectionTabStrip { MotionOverride = MotionLevel.Off };
            loc.SetLanguage("en");
            detached.Show(NavSections.Studio, "presets");
            var enCrumb = detached.CrumbText;
            var enPills = detached.PillKeys.Select(k => detached.Part(k)!.Label.Text).ToArray();
            loc.SetLanguage("de");
            detached.Show(NavSections.Studio, "presets");
            Assert.Equal(enPills, detached.PillKeys.Select(k => detached.Part(k)!.Label.Text).ToArray());
            detached.Relabel();
            detached.Show(NavSections.Studio, "presets");
            Assert.NotEqual(enCrumb, detached.CrumbText);
            Assert.NotEqual(enPills, detached.PillKeys.Select(k => detached.Part(k)!.Label.Text).ToArray());
        }
        finally
        {
            host.Close();
            PanelDoorLink.IsLockedDown = oldLock;
            PanelDoorLink.OpenLauncherDoor = oldHook;
        }
    });

    [Fact]
    public Task StartupVideoLineFollowsLanguageSwitchAndUnsubscribesOnClose() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        var previousProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var st = CoreSettings.Current;
        (st.Welcomed, st.HasAcceptedAgeVerification, st.WhatMovedCardShown, st.AvatarEnabled) = (true, true, 1, false);
        st.StartupVideoPath = null;
        loc.SetLanguage("en");

        var tempVideo = Path.GetTempFileName();
        MainShellWindow? shell = null;
        GeneralSettingsSection? general = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("appsettings");
            shell.AppSettingsPage!.FocusSection("general");
            Dispatcher.UIThread.RunJobs();

            general = Assert.IsType<GeneralSettingsSection>(shell.AppSettingsPage.FindControl<GeneralSettingsSection>("SectionGeneral"));
            Assert.Equal(1, LanguageHandlerCount(loc, general));
            var txt = general.FindControl<TextBlock>("TxtStartupVideo")!;
            var englishRandom = Loc.Get("label_random");
            Assert.Equal(englishRandom, txt.Text);

            foreach (var lang in new[] { "de", "ja" })
            {
                loc.SetLanguage(lang);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Loc.Get("label_random"), txt.Text);
                Assert.NotEqual(englishRandom, txt.Text);
            }

            // WPF 7.4.7 (ccp-bugs #1821): a missing path reads "not found, pick it again" in the new language.
            st.StartupVideoPath = Path.Combine(Path.GetTempPath(), "no-such-startup-clip-99999.mp4");
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.GetF("startup_video_missing", "no-such-startup-clip-99999.mp4"), txt.Text);

            // An existing file keeps its filename across language switches.
            st.StartupVideoPath = tempVideo;
            loc.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Path.GetFileName(tempVideo), txt.Text);
        }
        finally
        {
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            loc.SetLanguage(previousLanguage);
            CoreSettings.ServiceProvider = previousProvider;
            if (File.Exists(tempVideo)) File.Delete(tempVideo);
        }

        // The online meter has its own process-wide listener. Check this section instance.
        Assert.Equal(0, LanguageHandlerCount(loc, general!));
        return Task.CompletedTask;
    });

    [Fact]
    public Task FeatureHeroTitlesFollowEveryLanguageSwitch() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        var previousProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        loc.SetLanguage("en");

        var flash = new FlashFeatureControl();
        var brainDrain = new BrainDrainFeatureControl();
        var host = new Window
        {
            Width = 900,
            Height = 700,
            Content = new StackPanel { Children = { flash, brainDrain } },
        };
        try
        {
            host.Show();
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            // Roomy pages (owner 2026-12-24): the title is the big button, which writes the bare words.
            TextBlock Title(Control page, string key) => page.FindControl<CheckBox>("ChkEnable")!.GetVisualDescendants().OfType<TextBlock>()
                .First(t => t.Text == IconText.Bare(Loc.Get(key)));
            var flashHero = Title(flash, "section_flash_images");
            var brainHero = Title(brainDrain, "section_brain_drain");

            foreach (var lang in new[] { "en", "de", "ja", "en", "de" })
            {
                loc.SetLanguage(lang);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();

                Assert.Equal(IconText.Bare(Loc.Get("section_flash_images")), flashHero.Text);
                Assert.Equal(IconText.Bare(Loc.Get("section_brain_drain")), brainHero.Text);
            }
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
            loc.SetLanguage(previousLanguage);
            CoreSettings.ServiceProvider = previousProvider;
        }
        return Task.CompletedTask;
    });
}
