using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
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
/// WPF 1d6b12dcdb (OpenPageRelabelTests) and 5c660cad5e: a language switch with a page open
/// relabels the window title, the section crumb and pills, the General startup-video line and the
/// feature hero titles, and leaves no LanguageChanged subscription behind.
/// </summary>
public sealed class OpenPageRelabelTests
{
    private static Delegate[] LanguageHandlers(LocalizationManager loc) =>
        (typeof(LocalizationManager)
            .GetField("LanguageChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(loc) as Delegate)?.GetInvocationList() ?? Array.Empty<Delegate>();

    /// <summary>A shell on its own settings file (never the shared settings.json), English first.</summary>
    private static Task WithShell(Action<MainShellWindow, AppSettings> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        var previousProvider = CoreSettings.ServiceProvider;
        var dir = Path.Combine(Path.GetTempPath(), "ccp-relabel-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var service = new SettingsService(Path.Combine(dir, "settings.json"))
            { SaveDebounceDueTimeMilliseconds = System.Threading.Timeout.Infinite };
        CoreSettings.ServiceProvider = () => service;
        var st = service.Current;
        (st.Welcomed, st.HasAcceptedAgeVerification, st.WhatMovedCardShown, st.AvatarEnabled) = (true, true, 1, false);
        st.StartupVideoPath = null;
        loc.SetLanguage("en");
        var shell = new MainShellWindow();
        object?[] owned = Array.Empty<object?>();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            body(shell, st);
        }
        finally
        {
            owned = new object?[] { shell.PageStrip, shell.AppSettingsPage?.FindControl<GeneralSettingsSection>("SectionGeneral") };
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            loc.SetLanguage(previousLanguage);
            CoreSettings.ServiceProvider = previousProvider;
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
        // A closed shell leaves no language handler on its strip or its General section.
        Assert.DoesNotContain(LanguageHandlers(loc), d => d.Target != null && Array.IndexOf(owned, d.Target) >= 0);
        return Task.CompletedTask;
    });

    [Fact]
    public Task LanguageSwitchRelabelsOpenPageTitleCrumbAndPillsWithoutCrossfade() => WithShell((shell, _) =>
    {
        var loc = LocalizationManager.Instance;
        var strip = shell.PageStrip!;
        strip.MotionOverride = MotionLevel.Full;

        shell.ShowTab("presets");
        Dispatcher.UIThread.RunJobs();
        var englishPills = strip.PillKeys.Select(k => strip.Part(k)!.Label.Text).ToArray();
        Assert.Contains(Loc.Get("nav_door_studio"), shell.Title!);
        Assert.StartsWith(Loc.Get("nav_door_studio"), strip.CrumbText);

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
            Assert.True(strip.CrumbFadeCompletion.IsCompleted, "a language relabel does not crossfade the crumb");

            Assert.NotEqual(englishPills, strip.PillKeys.Select(k => strip.Part(k)!.Label.Text).ToArray());
            foreach (var key in strip.PillKeys)
            {
                var part = strip.Part(key)!;
                var expected = Loc.Get(part.Tab.LabelKey);
                Assert.Equal(expected, part.Label.Text);
                Assert.Contains(expected, ToolTip.GetTip(part.Pill)?.ToString() ?? string.Empty);
                Assert.Contains(studioLabel, AutomationProperties.GetHelpText(part.Pill) ?? string.Empty);
            }
        }

        // Settings: crumb and window title both follow "Settings › General" (the 7.4 desk-run bug).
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
    public void RelabelMakesTheNextShowWriteTheLabelsAgain() => AvaloniaTestDispatcher.Run(() =>
    {
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        try
        {
            // A strip outside the tree hears no language switch: Show alone keeps the built pills.
            var strip = new SectionTabStrip { MotionOverride = MotionLevel.Off };
            loc.SetLanguage("en");
            strip.Show(NavSections.Studio, "presets");
            var enCrumb = strip.CrumbText;
            var enPills = strip.PillKeys.Select(k => strip.Part(k)!.Label.Text).ToArray();
            loc.SetLanguage("de");
            strip.Show(NavSections.Studio, "presets");
            Assert.Equal(enPills, strip.PillKeys.Select(k => strip.Part(k)!.Label.Text).ToArray());
            strip.Relabel();
            strip.Show(NavSections.Studio, "presets");
            Assert.NotEqual(enCrumb, strip.CrumbText);
            Assert.NotEqual(enPills, strip.PillKeys.Select(k => strip.Part(k)!.Label.Text).ToArray());
        }
        finally { loc.SetLanguage(previousLanguage); }
    });

    [Fact]
    public Task StartupVideoLineFollowsLanguageSwitch() => WithShell((shell, st) =>
    {
        var loc = LocalizationManager.Instance;
        var tempVideo = Path.GetTempFileName();
        try
        {
            shell.ShowTab("appsettings");
            shell.AppSettingsPage!.FocusSection("general");
            Dispatcher.UIThread.RunJobs();

            var general = shell.AppSettingsPage.FindControl<GeneralSettingsSection>("SectionGeneral")!;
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

            // A path whose file is gone reads "(random)" in the new language (WPF StartupVideoText).
            st.StartupVideoPath = Path.Combine(Path.GetTempPath(), "no-such-startup-clip-99999.mp4");
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.Get("label_random"), txt.Text);

            st.StartupVideoPath = tempVideo;
            loc.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Path.GetFileName(tempVideo), txt.Text);
        }
        finally { File.Delete(tempVideo); }
    });

    /// <summary>WPF 5c660cad5e fixed EmojiTextBlock losing its {loc} binding; Avalonia heroes are
    /// IconLabel or a plain {loc:Str} TextBlock, so this pins that they survive repeated switches.</summary>
    [Fact]
    public Task FeatureHeroTitlesFollowEveryLanguageSwitch() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        AmbientBeatLoopsTests.Setup();
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        loc.SetLanguage("en");

        var flash = new FlashFeatureControl();
        var brainDrain = new BrainDrainFeatureControl();
        var host = new Window { Width = 900, Height = 700, Content = new StackPanel { Children = { flash, brainDrain } } };
        try
        {
            host.Show();
            host.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var flashHero = flash.GetVisualDescendants().OfType<IconLabel>().First(l => l.Key == "section_flash_images");
            var brainHero = brainDrain.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == Loc.Get("section_brain_drain"));

            foreach (var lang in new[] { "de", "ja", "en", "de" })
            {
                loc.SetLanguage(lang);
                Dispatcher.UIThread.RunJobs();
                host.UpdateLayout();
                Assert.Equal(IconText.Bare(Loc.Get("section_flash_images")), flashHero.Label.Text);
                Assert.Contains(flashHero.Children, c => c is IconGlyph);
                Assert.Equal(Loc.Get("section_brain_drain"), brainHero.Text);
            }
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
            loc.SetLanguage(previousLanguage);
        }
        return Task.CompletedTask;
    });
}
