using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;
using IconGlyph = ConditioningControlPanel.Avalonia.Controls.IconGlyph;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>The Workshop drawer's Library and Roster cells, reached the way a user does: shell ->
/// Companion tab -> open the drawer (WPF MainWindow.xaml.cs:3164 link pool editor,
/// MainWindow.CompanionTab.cs:85 UpdateCompanionCardsUI).</summary>
public sealed class WorkshopCellsTests
{
    private static void Setup()
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
    }

    private static T OpenCell<T>(MainShellWindow shell) where T : Control
    {
        shell.Show();
        CollapsedRoom.Show(shell);   // the drawer itself (the pages' adoption is CompanionPagesTests)
        shell.ShowTab("companion");
        Dispatcher.UIThread.RunJobs();
        shell.GetLogicalDescendants().OfType<WorkshopAccordion>().Single().ExpandAndReveal();
        Dispatcher.UIThread.RunJobs();
        return shell.GetLogicalDescendants().OfType<T>().Single();
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact]
    public Task LibraryEditsTheActiveModsLinkPool() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        if (CoreMods.Service is null) AvApp.StartMods();
        var s = CoreSettings.Current;
        var modId = CoreMods.Service!.ActiveModId;
        var before = s.VideoLinksByMod;
        s.VideoLinksByMod = new Dictionary<string, Dictionary<string, string>>
        {
            [modId] = new() { ["Kept"] = "https://hypnotube.com/video/kept-1.html", ["Browse"] = "https://hypnotube.com/videos/" },
        };
        var shell = new MainShellWindow();
        try
        {
            var cell = OpenCell<WorkshopLibraryCell>(shell);
            Assert.NotNull(TopLevel.GetTopLevel(cell));
            Assert.Single(cell.Rows);                                   // the listing page is dropped
            Assert.Equal("Kept", cell.Rows[0].NameBox.Text);
            var placeholder = cell.FindControl<TextBlock>("TxtNoVideoLinks")!;
            Assert.False(placeholder.IsVisible);
            Assert.Equal(s.ContentModeDisplay, cell.FindControl<TextBlock>("TxtHypnotubeModeLabel")!.Text);

            Click(cell.FindControl<Button>("BtnAddVideoLink")!);       // the user's add
            Assert.Equal(2, cell.Rows.Count);
            var added = cell.Rows[1];
            // The row's open button swaps WPF's ↗ / ⚠ glyph: Fluent Open / Warning (fluent-icons 2026-10-10).
            IconKind OpenGlyph() => ((IconGlyph)((Grid)added.UrlBox.Parent!).Children.OfType<Button>().First().Content!).Kind;
            Assert.Equal(IconKind.Open, OpenGlyph());
            added.UrlBox.Text = "not a link";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0.55, ((Control)added.UrlBox.Parent!).Opacity); // greyed, dropped on save
            Assert.Equal(IconKind.Warning, OpenGlyph());
            added.UrlBox.Text = "https://hypnotube.com/video/new-one-22.html";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1.0, ((Control)added.UrlBox.Parent!).Opacity);
            Assert.Equal(IconKind.Open, OpenGlyph());
            added.UrlBox.Focus();
            added.NameBox.Focus();                                      // leaving the box saves
            Dispatcher.UIThread.RunJobs();
            var saved = s.VideoLinksByMod[modId];
            Assert.Equal(2, saved.Count);
            Assert.Contains("https://hypnotube.com/video/new-one-22.html", saved.Values);
            Assert.DoesNotContain("", saved.Keys);                      // blank name auto-titled

            // Bin the first row: gone from the editor and from the saved pool.
            var row0 = (Grid)cell.Rows[0].NameBox.Parent!;
            Click(row0.Children.OfType<Button>().Last());
            Assert.Single(cell.Rows);
            Assert.False(s.VideoLinksByMod[modId].ContainsKey("Kept"));
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            s.VideoLinksByMod = before;
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    /// <summary>Preview bug 29: the VR tag sat in an Auto column of each row's own grid, so the one row that showed it
    /// squeezed its name and address boxes and the columns stopped lining up. Every row keeps the same name box and
    /// address box whether its tag shows or not, and the tag stays between the address and the open button.</summary>
    [Fact]
    public Task LibraryRowsLineUpWhetherOrNotTheVrTagShows() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        if (CoreMods.Service is null) AvApp.StartMods();
        var s = CoreSettings.Current;
        var modId = CoreMods.Service!.ActiveModId;
        var before = s.VideoLinksByMod;
        s.VideoLinksByMod = new Dictionary<string, Dictionary<string, string>>
        {
            [modId] = new()
            {
                ["Plain"] = "https://hypnotube.com/video/plain-1.html",
                ["With VR"] = "https://hypnotube.com/video/with-vr-2.html",
                ["Also plain"] = "https://hypnotube.com/video/also-plain-3.html",
            },
        };
        var shell = new MainShellWindow();
        try
        {
            var cell = OpenCell<WorkshopLibraryCell>(shell);
            Assert.Equal(3, cell.Rows.Count);
            var vrRow = (Grid)cell.Rows[1].UrlBox.Parent!;
            var tag = vrRow.Children.OfType<global::ConditioningControlPanel.Avalonia.Controls.VrTag>().Single();
            tag.IsVisible = true;   // what the day's VR index says for this address (App.Vr is not running here)
            Dispatcher.UIThread.RunJobs();
            Assert.True(tag.Bounds.Width > 0, "the tag never laid out - the test proves nothing");

            var first = cell.Rows[0];
            foreach (var (name, url) in cell.Rows)
            {
                Assert.Equal(first.NameBox.Bounds.Width, name.Bounds.Width, 1);
                Assert.Equal(first.UrlBox.Bounds.X, url.Bounds.X, 1);
                Assert.Equal(first.UrlBox.Bounds.Width, url.Bounds.Width, 1);
            }
            // The tag stays where it was: after the address box, before the open button.
            var open = vrRow.Children.OfType<Button>().First();
            Assert.True(tag.Bounds.X >= cell.Rows[1].UrlBox.Bounds.Right && tag.Bounds.Right <= open.Bounds.X,
                $"tag {tag.Bounds} url {cell.Rows[1].UrlBox.Bounds} open {open.Bounds}");
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            s.VideoLinksByMod = before;
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task RosterShowsLevelsAndRingsTheActiveCompanion() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = CoreSettings.Current;
        s.ActiveCompanionId = 2;
        s.CompanionProgressData[2] = new CompanionProgress { Level = 7 };
        var shell = new MainShellWindow();
        try
        {
            var cell = OpenCell<WorkshopRosterCell>(shell);
            var level = cell.FindControl<TextBlock>("TxtCompanion2Level")!;
            Assert.Equal("Lv.7", level.Text);
            Assert.False(string.IsNullOrEmpty(cell.FindControl<TextBlock>("TxtCompanion2Name")!.Text));
            Assert.NotEqual(Colors.Transparent, ((ISolidColorBrush)cell.FindControl<Border>("CompanionCard2")!.BorderBrush!).Color);
            Assert.Equal(Colors.Transparent, ((ISolidColorBrush)cell.FindControl<Border>("CompanionCard0")!.BorderBrush!).Color);
            Assert.NotNull(ToolTip.GetTip(cell.FindControl<Border>("CompanionCard2")!));

            shell.ShowTab("achievements");
            Dispatcher.UIThread.RunJobs();
            s.CompanionProgressData[2].Level = 9;   // changed while hidden
            shell.ShowTab("companion");             // re-read on return
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Lv.9", level.Text);
        }
        finally
        {
            shell.Close();
            Dispatcher.UIThread.RunJobs();
            CoreSettings.ServiceProvider = null;
        }
        return Task.CompletedTask;
    });
}
