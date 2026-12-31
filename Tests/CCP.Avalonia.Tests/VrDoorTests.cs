using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Launcher;
using ConditioningControlPanel.Services.Vr;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// WPF 7.4.7's VR doors on this head (lane zvr-doors): the Ctrl+K pill and game row, the Premium shelf card, the
/// launcher tile, the Play wall card and the catalogue picker's "Send to headset" all reach the VR page
/// (ShowTab("vr")); plus the catalogue half of the nudge, ported from WPF VrNudgeWiringTests where it is not WPF UI.
/// </summary>
public sealed class VrDoorTests
{
    private static void Run(Action<MainShellWindow> body)
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();
            var service = new SettingsService();
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.Welcomed = true;
            CoreSettings.Current.HasAcceptedAgeVerification = true;
            CoreSettings.Current.WhatMovedCardShown = 1;
            CoreSettings.Current.AssetsNudgeShown = true;
            // Motion off: a launcher hide is not held for the exit beat (as LauncherWindowTests).
            CoreSettings.Current.MotionLevel = MotionLevel.Off;
            var (oldIn, oldLab) = (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider);
            var oldGames = SettingsPaletteIndex.GameAvailableProvider;
            var shell = new MainShellWindow { Width = 1400, Height = 900 };
            try
            {
                shell.Show();
                Dispatcher.UIThread.RunJobs();
                body(shell);
            }
            finally
            {
                LauncherWindow.Instance?.Close();
                ConditioningControlPanel.Avalonia.Platform.StartupLadder.ResetForTests();
                (CoreAccount.IsLoggedInProvider, CoreEntitlement.HasLabProvider) = (oldIn, oldLab);
                SettingsPaletteIndex.GameAvailableProvider = oldGames;
                foreach (var child in shell.OwnedWindows.ToList()) child.Close();
                shell.Close();
                Dispatcher.UIThread.RunJobs();
                CoreSettings.ServiceProvider = null;
            }
        });
    }

    private static void Away(MainShellWindow shell)
    {
        shell.ShowTab("settings");
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(VrWire.PanelTabKey, shell.CurrentTab);
    }

    [Fact]
    public void The_vr_tab_is_a_real_page_and_every_panel_door_opens_it() => Run(shell =>
    {
        CoreAccount.IsLoggedInProvider = () => true;
        CoreEntitlement.HasLabProvider = () => true;

        // ShowTab("vr") lands on the VrTabView panel (TabPanels "vr" -> "VrTab").
        shell.ShowTab(VrWire.PanelTabKey);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("vr", shell.CurrentTab);
        Assert.IsType<VrTabView>(shell.TabRoot("vr"));

        // Ctrl+K: the "vr" pill (tab.vr) navigates like a rail click.
        Away(shell);
        var pill = SettingsPaletteIndex.All.Single(e => e.Id == "tab.vr");
        Assert.Equal("vr", pill.TabKey);
        SettingsPaletteWindow.Navigate(shell, pill);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("vr", shell.CurrentTab);

        // Ctrl+K: the "vr" game row is listed on this head and starts the way the launcher tile does.
        Away(shell);
        SettingsPaletteIndex.GameAvailableProvider = LauncherWindow.CanStartGame;
        var row = SettingsPaletteIndex.All.Single(e => e.Id == "game.vr");
        Assert.Equal("vr", row.GameId);
        Assert.True(row.IsAvailable!());
        SettingsPaletteWindow.Navigate(shell, row);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("vr", shell.CurrentTab);
        Assert.True(shell.IsVisible);

        // The Premium shelf's "vr" card is on this build and opens the page.
        Away(shell);
        Assert.Contains(ExclusiveFeature.All, f => f.Key == "vr");
        Assert.True(ExclusivesTabView.IsOnThisBuild("vr"));
        shell.OpenExclusiveFeature("vr");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("vr", shell.CurrentTab);

        // The launcher tile's own open.
        Away(shell);
        LauncherWindow.Destinations["vr"].Open(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("vr", shell.CurrentTab);

        // The Play wall's VR card (WPF PlayTabView.Cards.cs BtnPlayVr_Click).
        Away(shell);
        var play = shell.Named<PlayTabView>("PlayTab")!;
        Assert.NotNull(play.FindControl<Control>("SlotVr"));
        Assert.NotNull(play.FindControl<Border>("PlayVrHeroPlate"));
        var open = play.FindControl<Button>("BtnPlayVr")!;
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("vr", shell.CurrentTab);
    });

    /// <summary>WPF LauncherCatalogue :311: always available, padlocked below Lab, and the click still opens the page.</summary>
    [Fact]
    public void The_launcher_tile_is_listed_and_wears_the_prime_padlock_below_lab() => Run(shell =>
    {
        Assert.True(LauncherWindow.CanStartGame("vr"));
        Assert.Contains(LauncherWindow.VisibleCards, c => c.Id == "vr");
        CoreEntitlement.HasLabProvider = () => false;
        Assert.True(LauncherWindow.Destinations["vr"].Locked());
        Assert.True(LauncherWindow.VrLocked());
        CoreEntitlement.HasLabProvider = () => true;
        Assert.False(LauncherWindow.Destinations["vr"].Locked());

        // Locked, the tile still opens the page (its Prime card explains), as the intake tab does.
        CoreEntitlement.HasLabProvider = () => false;
        Away(shell);
        LauncherWindow.Destinations["vr"].Open(shell);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("vr", shell.CurrentTab);

        // The Play wall's band follows the same Lab gate (WPF MainWindow.PlayTab.cs:144).
        var play = shell.Named<PlayTabView>("PlayTab")!;
        play.RefreshPlayCards();
        Assert.True(play.FindControl<Border>("PlayLockVr")!.IsVisible);
        CoreEntitlement.HasLabProvider = () => true;
        play.RefreshPlayCards();
        Assert.False(play.FindControl<Border>("PlayLockVr")!.IsVisible);
    });

    /// <summary>WPF CataloguePickerDialog.xaml.cs:119: a row with VR wears the tag beside its title and a "Send to
    /// headset" button that closes with HeadsetEntry instead of a download; a row without VR has neither.</summary>
    [Fact]
    public void The_picker_offers_send_to_headset_only_on_a_row_with_vr() => Run(shell =>
    {
        var entries = new List<CatalogueEntry>
        {
            Entry("No VR", null),
            Entry("With VR", new VrCaps(Session: true, Show: false, Play: true)),
        };
        var dlg = new CataloguePickerDialog(entries, "107110");
        try
        {
            dlg.Show(shell);
            Dispatcher.UIThread.RunJobs();
            var tags = dlg.GetVisualDescendants().OfType<VrTag>().ToList();
            Assert.Single(tags);
            var sends = dlg.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "BtnSendToHeadset").ToList();
            var send = Assert.Single(sends);
            send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Same(entries[1], dlg.HeadsetEntry);
            Assert.Null(dlg.SelectedEntry);
        }
        finally { dlg.Close(); }
    });

    [Fact]
    public void The_vr_tag_hides_when_asked_and_uses_immutable_brushes()
    {
        Assert.IsAssignableFrom<IImmutableBrush>(VrTag.Fill);
        Assert.IsAssignableFrom<IImmutableBrush>(VrTag.Rim);
        Assert.IsAssignableFrom<IImmutableBrush>(VrTag.Ink);
        AvaloniaTestDispatcher.Run(() =>
        {
            Assert.False(VrTag.For(false).IsVisible);
            Assert.True(VrTag.For(true).IsVisible);
        });
    }

    // ---- ported from WPF Tests/ConditioningControlPanel.Tests/VrNudgeWiringTests.cs ----

    private static CatalogueEntry Entry(string title, VrCaps? vr) =>
        new("id-" + title, title, "", "maker", null, new List<string>(), null, 0,
            "https://hypnotube.com/video/107110", null, "") { Vr = vr };

    [Fact]
    public void An_entry_with_its_own_vr_field_wins_over_the_index()
    {
        var entries = new List<CatalogueEntry>
        {
            Entry("No VR", null),
            Entry("With VR", new VrCaps(Session: true, Show: false, Play: true)),
        };
        var row = MainShellWindow.VrEntryFor("107110", entries);
        Assert.NotNull(row);
        Assert.Equal("107110", row!.Ht);
        Assert.Equal("With VR", row.Title);
        Assert.True(row.Caps.Play);
    }

    [Fact]
    public void No_video_id_or_no_vr_anywhere_offers_nothing()
    {
        Assert.Null(MainShellWindow.VrEntryFor(null, new List<CatalogueEntry> { Entry("x", new VrCaps(true, true, true)) }));
        Assert.Null(MainShellWindow.VrEntryFor("107110", new List<CatalogueEntry> { Entry("x", null) }));
    }

    [Fact]
    public void A_video_is_queued_as_a_plain_session_and_a_level_only_track_as_a_level()
    {
        var noShow = new VrIndexEntry("9815", new VrCaps(Session: true, Show: false, Play: false), "Nine");
        Assert.Equal(VrMode.Session, VrService.BestIntentFor(noShow)!.Mode);
        Assert.Equal(VrWire.ShowPlain, VrService.BestIntentFor(noShow)!.Show);
        var levelOnly = new VrIndexEntry("42488", new VrCaps(Session: false, Show: false, Play: true), "Seven");
        Assert.Equal(VrMode.Play, VrService.BestIntentFor(levelOnly)!.Mode);
    }

    [Fact]
    public void The_toast_carries_vr_as_its_quiet_second_action_and_never_a_toast_of_its_own()
    {
        var root = RepoRoot();
        var deeper = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.DeeperTab.cs"));
        Assert.Contains("vrLabel, vrAction);", deeper);
        Assert.Contains("await WarmVrHeadsetAsync(url, s.Entries);", deeper);
        Assert.Contains("SendCatalogueEntryToHeadset(dlg.HeadsetEntry, videoId)", deeper);
        var nudge = File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Windows", "MainShellWindow.Vr.Nudge.cs"));
        Assert.DoesNotContain("Notifications.Show", nudge);
        Assert.DoesNotContain("PlayOneShot", nudge);
        Assert.Contains("ShowTab(VrWire.PanelTabKey)", nudge);
        // The shared tag rides on the Deeper library rows and the companion's video links too (WPF DeeperTabView.xaml:201,
        // MainWindow.xaml.cs:3414).
        Assert.Contains("<fx:VrTag", File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Tabs", "DeeperTabView.axaml")));
        Assert.Contains("VrTag.For(false)", File.ReadAllText(Path.Combine(root, "CCP.Avalonia", "Views", "Controls", "Companion", "Runtime", "WorkshopLibraryCell.axaml.cs")));
    }

    private static string RepoRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));
}
