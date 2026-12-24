using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// The dashboard's FAVORITES + RECENT column through the shell (WPF MainWindow.FavoritesRail.cs):
/// a visit lands in RECENT, the rail row's right-click menu pins it into FAVORITES (and out of
/// RECENT), the chip wears its feature art, and clicking it navigates like the rail does.
/// </summary>
public sealed class FavoritesRailShellTests
{
    [Fact]
    public async Task VisitPinAndClickTravelThroughTheRealRail()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var s = CoreSettings.Current;
            var premBefore = CoreEntitlement.HasPremiumProvider;
            var freeBefore = CoreEntitlement.IsFreeTodayProvider;
            bool premium = false;
            CoreEntitlement.HasPremiumProvider = () => premium;
            CoreEntitlement.IsFreeTodayProvider = _ => false;
            var favBefore = s.RailFavorites.ToList();
            var recentBefore = s.RailRecent.ToList();
            MainShellWindow? w = null;
            try
            {
                s.RailFavorites.Clear();
                s.RailRecent.Clear();
                w = new MainShellWindow();
                w.Show();
                Dispatcher.UIThread.RunJobs();
                var dash = w.Named<SettingsTabView>("SettingsTab")!;
                var favs = dash.FindControl<StackPanel>("FavoritesList")!;
                var recent = dash.FindControl<StackPanel>("RecentList")!;
                Assert.Empty(favs.Children);
                Assert.True(dash.FindControl<TextBlock>("FavoritesEmpty")!.IsVisible);

                w.ShowTab("awareness");          // a visit
                w.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(new[] { "tab.awareness" }, Tags(recent));
                Assert.False(dash.FindControl<TextBlock>("RecentEmpty")!.IsVisible);

                // A repeat show must not replace either stack's visuals or build any chips.
                var chips = recent.Children.ToArray();
                int builds = w.RailChipBuildCount;
                w.ShowTab("settings");
                w.ShowTab("progression");
                w.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(builds, w.RailChipBuildCount);
                Assert.Equal(chips, recent.Children.ToArray());

                // Right-click the Companion page's Awareness door (the chip's menu until 24 December 2026, WPF ea2d4cfca; Haptics was
                // the locked example until toys went free): the menu reads "Pin to favorites" and pins it.
                w.ShowTab("companion");
                Dispatcher.UIThread.RunJobs();
                foreach (var page in new[] { "personality", "permissions", "companionlinks", "companionai", "bambitakeover", "shelistening" })
                    Assert.NotNull(w.Door(page).ContextMenu);
                s.RailRecent.Remove("tab.companion");   // the way to the door is no part of this list
                var row = w.Door("awareness");
                var menu = row.ContextMenu!;
                row.RaiseEvent(new ContextRequestedEventArgs());   // what a right-click raises
                Dispatcher.UIThread.RunJobs();
                var item = Assert.IsType<MenuItem>(Assert.Single(menu.Items));
                Assert.Equal(global::ConditioningControlPanel.Localization.Loc.Get("rail_pin"), item.Header);
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Dispatcher.UIThread.RunJobs();

                Assert.Equal(new[] { "tab.awareness" }, Tags(favs));
                Assert.Empty(recent.Children);   // a pinned destination leaves RECENT
                var chip = (Button)favs.Children[0];
                Assert.IsType<ImageBrush>(chip.Background);   // features/awareness.png, cover-cropped
                Assert.True(HasPadlock(chip), "a locked destination's chip wears no padlock");

                // Visits change only RECENT; a pinned chip retains its visual and context menu.
                int pinnedBuilds = w.RailChipBuildCount;
                w.ShowTab("appsettings");
                w.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                Assert.Same(chip, favs.Children[0]);
                Assert.Equal(pinnedBuilds + 1, w.RailChipBuildCount);
                var recentChip = Assert.Single(recent.Children);
                w.ShowTab("studio");
                w.ShowTab("appsettings"); // reorder existing recents
                w.ShowTab("settings");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(recentChip, recent.Children);
                Assert.Same(recentChip, recent.Children[0]);

                s.RailFavorites.Add("tab.haptics");
                w.RefreshNavPremiumTags();
                Assert.False(HasPadlock((Button)favs.Children[1]), "free Haptics must not wear a padlock");

                // A tier change repaints through RefreshNavPremiumTags (App.axaml.cs RepaintVeils),
                // exactly as WPF NavPremiumTags.cs:158 repaints the chips.
                premium = true;
                w.RefreshNavPremiumTags();
                chip = (Button)favs.Children[0];
                Assert.False(HasPadlock(chip), "padlock kept after the door opened");

                chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("awareness", w.CurrentTab);
            }
            finally
            {
                w?.Close();
                CoreEntitlement.HasPremiumProvider = premBefore;
                CoreEntitlement.IsFreeTodayProvider = freeBefore;
                s.RailFavorites.Clear(); s.RailFavorites.AddRange(favBefore);
                s.RailRecent.Clear(); s.RailRecent.AddRange(recentBefore);
            }
            return Task.CompletedTask;
        });
    }

    /// <summary>WPF MainWindow.Marquee.cs:464 BannerWebLink_Click: the One Account beat's link opens
    /// the web app through the one opener and retires the beat. Driven by the keyboard (P17).</summary>
    [Fact]
    public async Task BannerWebLinkOpensTheWebAppAndRetiresTheBeat()
    {
        await AvaloniaTestDispatcher.RunAsync(() =>
        {
            if (Application.Current is null)
                global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp()
                    .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                    .SetupWithoutStarting();

            var seen = CoreSettings.Current.SeenFeatureIntros;
            bool hadKey = seen.Remove(MainShellWindow.WebBannerSeenKey);
            var previous = global::ConditioningControlPanel.Avalonia.Platform.ExternalOpener.Shell;
            // Guard only: the open itself is SafeHyperlinkButton's (ExternalOpenerTests); never a real browser.
            global::ConditioningControlPanel.Avalonia.Platform.ExternalOpener.Shell = _ => true;
            MainShellWindow? w = null;
            try
            {
                w = new MainShellWindow();
                w.Show();
                Dispatcher.UIThread.RunJobs();
                var link = w.Named<Button>("BannerWebLink")!;
                // The inline link must fit inside its line (review P2: "web app" drew as "web ap"),
                // also once the header narrows (the Sparkle wallet column took ~150 DIP; test order
                // moves the natural width), where WPF's CharacterEllipsis trims the link's tail.
                var line = w.Named<TextBlock>("TxtBannerWeb")!;
                AssertLinkInsideLine(link, line);
                w.Named<Border>("HeaderBannerHost")!.MaxWidth = 340;
                Dispatcher.UIThread.RunJobs();
                w.UpdateLayout();
                Assert.True(line.Bounds.Width < 330, $"header did not narrow: {line.Bounds}");
                AssertLinkInsideLine(link, line);
                Assert.True(link.Focus());
                w.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(MainShellWindow.WebBannerSeenKey, seen);
            }
            finally
            {
                w?.Close();
                global::ConditioningControlPanel.Avalonia.Platform.ExternalOpener.Shell = previous;
                if (!hadKey) seen.Remove(MainShellWindow.WebBannerSeenKey);
                else if (!seen.Contains(MainShellWindow.WebBannerSeenKey)) seen.Add(MainShellWindow.WebBannerSeenKey);
            }
            return Task.CompletedTask;
        });
    }

    private static void AssertLinkInsideLine(Button link, TextBlock line)
    {
        // TranslatePoint is null once Avalonia's trimming dropped the link out of the line.
        var right = link.TranslatePoint(new Point(link.Bounds.Width, 0), line);
        Assert.True(right is { } r && link.Bounds.Width > 0 && r.X <= line.Bounds.Width + 0.5,
            $"banner link {link.Bounds} (right edge {right}) overruns or left its line {line.Bounds}");
    }

    private static bool HasPadlock(Button chip) =>
        ((Grid)chip.Content!).Children.OfType<TextBlock>().Any(t => t.Text == "🔒");

    private static IEnumerable<string?> Tags(Panel p) => p.Children.Select(c => c.Tag as string).ToArray();
}
