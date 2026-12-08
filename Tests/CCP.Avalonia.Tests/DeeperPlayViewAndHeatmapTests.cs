using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Tours;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Deeper;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Parity lane N6 coverage:
/// - s19-deeper-play-view: play-only Deeper page (picker, browse, one-click maximize+play, layout toggle)
/// - s19-deeper-heatmap: hosted DeeperHeatStrip populated from the selected enhancement
/// - views-tab-settings: Deeper Editor tile opens the Deeper tab in full editor layout
/// </summary>
public sealed class DeeperPlayViewAndHeatmapTests
{
    private static void Setup() => AmbientBeatLoopsTests.Setup();

    private static void Click(Control host, string name)
    {
        host.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static string WriteEnhancement(
        string folder,
        string fileStem,
        string name,
        string creator,
        string mediaType,
        double durationSeconds,
        double effectStartSeconds,
        DateTime lastWriteUtc)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{fileStem}-{Guid.NewGuid():N}.ccpenh.json");
        var enh = new Enhancement
        {
            MediaType = mediaType,
            MediaSource = mediaType == MediaTypes.Audio ? "/tmp/none.mp3" : "https://hypnotube.com/video/123",
            Metadata = new EnhancementMetadata
            {
                Name = name,
                Creator = creator,
                MediaDurationSeconds = durationSeconds,
            },
            TimelineItems =
            {
                new TimelineItem
                {
                    Kind = TimelineItemKind.Effect,
                    EffectType = EffectTypes.Flash,
                    EffectDurationMs = 1500,
                    Start = effectStartSeconds,
                    Duration = 4,
                    EffectIntensity = 1.0,
                },
            },
        };
        File.WriteAllText(path, EnhancementSerializer.Save(enh));
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    [Fact]
    public Task PlayOnlyViewShowsPickerHostedHeatStripBrowseAndOneClickPlay() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var libDir = DeeperLocalLibrary.DefaultFolder;
        var externalDir = Directory.CreateTempSubdirectory("ccp-deeper-play-browse-");
        var now = DateTime.UtcNow.AddHours(1); // newer than any pre-existing library files
        var videoPath = WriteEnhancement(libDir, "pv-video", "PlayView Video", "Alice", MediaTypes.Video, 120, 10, now);
        var audioPath = WriteEnhancement(libDir, "pv-audio", "PlayView Audio", "Bob", MediaTypes.Audio, 65, 55, now.AddMinutes(-1));
        var externalPath = WriteEnhancement(externalDir.FullName, "pv-ext", "External File", "Cara", MediaTypes.Audio, 90, 45, now.AddMinutes(-2));
        var oldPicker = MainShellWindow.DeeperPlayBrowsePicker;
        var oldPerf = CoreSettings.Current.PerformanceMode;
        CoreSettings.Current.PerformanceMode = true;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();

            var tab = shell.Named<DeeperTabView>("DeeperTab")!;
            Assert.True(shell.DeeperPlayOnly);
            Assert.True(tab.DeeperPlayView.IsVisible);
            Assert.False(tab.DeeperFullBody.IsVisible);
            Assert.False(tab.DeeperHeroActions.IsVisible);
            Assert.False(tab.BtnDeeperBackToPlayView.IsVisible);

            // Hosted DeeperHeatStrip lives inside DeeperPlayView and is non-interactive.
            var strip = tab.DeeperPlayView.GetVisualDescendants().OfType<DeeperHeatStrip>().Single();
            Assert.Same(tab.DeeperPlayHeat, strip);
            Assert.False(strip.IsHitTestVisible);

            // Picker is newest first: our newest video file is auto-selected.
            var items = Assert.IsAssignableFrom<IReadOnlyList<EnhancementLibraryEntry>>(tab.CmbDeeperPlayFile.ItemsSource);
            Assert.True(items.Count >= 2);
            var selected = Assert.IsType<EnhancementLibraryEntry>(tab.CmbDeeperPlayFile.SelectedItem);
            Assert.True(DeeperTabViewModel.PathsEqual(videoPath, selected.FilePath));
            Assert.False(tab.TxtDeeperPlayEmpty.IsVisible);
            Assert.True(tab.BtnDeeperPlayStart.IsEnabled);

            // Heat map reflects the early effect (~bucket 10 of 120) and quiet tail.
            Assert.NotNull(strip.Values);
            Assert.Equal(120, strip.Values!.Length);
            Assert.True(strip.Values.Take(25).Max() > 0.9);
            Assert.Equal(0.0, strip.Values.Skip(80).Max());
            Assert.Equal("2:00", tab.TxtDeeperPlayHeatSpan.Text);
            Assert.Contains("Alice", tab.TxtDeeperPlayMeta.Text);
            Assert.Contains(Loc.Get("deeper_playview_type_video"), tab.TxtDeeperPlayMeta.Text);

            // Selecting the audio file updates the heat strip (late peak) and meta line.
            var audioItem = items.Single(x => DeeperTabViewModel.PathsEqual(x.FilePath, audioPath));
            tab.CmbDeeperPlayFile.SelectedItem = audioItem;
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(strip.Values);
            Assert.Equal(0.0, strip.Values!.Take(40).Max());
            Assert.True(strip.Values.Skip(90).Max() > 0.9);
            Assert.Equal("1:05", tab.TxtDeeperPlayHeatSpan.Text);
            Assert.Contains("Bob", tab.TxtDeeperPlayMeta.Text);
            Assert.Contains(Loc.Get("deeper_playview_type_audio"), tab.TxtDeeperPlayMeta.Text);

            // Browse picks an external file without copying it into the library, puts it at top, and updates heat strip.
            MainShellWindow.DeeperPlayBrowsePicker = _ => Task.FromResult<string?>(externalPath);
            Click(tab, "BtnDeeperPlayBrowse");
            var browsedItems = Assert.IsAssignableFrom<IReadOnlyList<EnhancementLibraryEntry>>(tab.CmbDeeperPlayFile.ItemsSource);
            Assert.True(DeeperTabViewModel.PathsEqual(externalPath, browsedItems[0].FilePath));
            Assert.True(DeeperTabViewModel.PathsEqual(externalPath, ((EnhancementLibraryEntry)tab.CmbDeeperPlayFile.SelectedItem!).FilePath));
            Assert.False(File.Exists(Path.Combine(libDir, Path.GetFileName(externalPath))));
            Assert.Equal("1:30", tab.TxtDeeperPlayHeatSpan.Text);
            Assert.Contains("Cara", tab.TxtDeeperPlayMeta.Text);
            Assert.True(strip.Values!.Skip(50).Take(20).Max() > 0.9);

            // One-click Play loads the chosen file, maximizes the player, and reuses the window on repeat click.
            Click(tab, "BtnDeeperPlayStart");
            var player = Assert.Single(shell.OwnedWindows.OfType<EnhancementPlayerWindow>());
            Assert.Equal(WindowState.Maximized, player.WindowState);
            Assert.True(DeeperTabViewModel.PathsEqual(externalPath, player.LoadedFilePath));
            Click(tab, "BtnDeeperPlayStart");
            Assert.Same(player, Assert.Single(shell.OwnedWindows.OfType<EnhancementPlayerWindow>()));
            player.Close();
        }
        finally
        {
            MainShellWindow.DeeperPlayBrowsePicker = oldPicker;
            CoreSettings.Current.PerformanceMode = oldPerf;
            if (shell != null)
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                shell.Close();
            }
            if (File.Exists(videoPath)) File.Delete(videoPath);
            if (File.Exists(audioPath)) File.Delete(audioPath);
            externalDir.Delete(true);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EmptyLibraryShowsEmptyHintDisablesPlayAndClearsHeatStrip() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var folder = DeeperLocalLibrary.DefaultFolder;
        var backup = folder + ".playview-empty-backup";
        var existed = Directory.Exists(folder);
        if (existed) Directory.Move(folder, backup);
        var oldSeeded = CoreSettings.Current.HasSeededDeeperDemos;
        CoreSettings.Current.HasSeededDeeperDemos = true;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();

            var tab = shell.Named<DeeperTabView>("DeeperTab")!;
            Assert.True(shell.DeeperPlayOnly);
            Assert.True(tab.TxtDeeperPlayEmpty.IsVisible);
            Assert.False(tab.BtnDeeperPlayStart.IsEnabled);
            Assert.Null(tab.DeeperPlayHeat.Values);
            Assert.Equal("", tab.TxtDeeperPlayMeta.Text);
            Assert.Equal("", tab.TxtDeeperPlayHeatSpan.Text);
        }
        finally
        {
            shell?.Close();
            CoreSettings.Current.HasSeededDeeperDemos = oldSeeded;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            if (existed) Directory.Move(backup, folder);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task DeeperEditorTileAndTutorialOpenEditorLayoutWithoutStickingForNextVisit() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var oldShell = TutorialHeadHooks.ShellProvider;
        var oldPerf = CoreSettings.Current.PerformanceMode;
        CoreSettings.Current.PerformanceMode = true;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();

            // Clicking Home's DEEPER EDITOR tile opens the full editor layout.
            var card = shell.SettingsPage!.CardDeeperEditor;
            card.RaiseEvent(new RoutedEventArgs(FeatureCard.ClickEvent, card));
            Dispatcher.UIThread.RunJobs();

            var tab = shell.Named<DeeperTabView>("DeeperTab")!;
            Assert.Equal("deeper", shell.CurrentTab);
            Assert.False(shell.DeeperPlayOnly);
            Assert.False(tab.DeeperPlayView.IsVisible);
            Assert.True(tab.DeeperFullBody.IsVisible);
            Assert.True(tab.DeeperHeroActions.IsVisible);
            Assert.True(tab.BtnDeeperBackToPlayView.IsVisible);

            // Navigating away and returning through normal ShowTab("deeper") lands on play-only view.
            shell.ShowTab("settings");
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.DeeperPlayOnly);
            Assert.True(tab.DeeperPlayView.IsVisible);
            Assert.False(tab.DeeperFullBody.IsVisible);
            Assert.False(tab.DeeperHeroActions.IsVisible);

            // Starting the Deeper tutorial opens the full layout so library targets are visible.
            TutorialHead.Seed();
            TutorialHead.ResetForTests();
            TutorialHeadHooks.ShellProvider = () => shell;
            shell.StartDeeperTabTutorial();
            Dispatcher.UIThread.RunJobs();
            Assert.False(shell.DeeperPlayOnly);
            Assert.True(tab.DeeperFullBody.IsVisible);
            Assert.True(tab.DeeperHeroActions.IsVisible);
            TutorialHead.ResetForTests();
        }
        finally
        {
            TutorialHead.ResetForTests();
            TutorialHeadHooks.ShellProvider = oldShell;
            CoreSettings.Current.PerformanceMode = oldPerf;
            shell.Close();
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task LayoutRoundTripRefreshesHeatStripAndWindowCloseCleansUpHandlersAndTimers() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var libDir = DeeperLocalLibrary.DefaultFolder;
        var now = DateTime.UtcNow.AddHours(2);
        var path = WriteEnhancement(libDir, "pv-roundtrip", "RoundTrip Enh", "Dana", MediaTypes.Video, 100, 5, now);
        var oldPerf = CoreSettings.Current.PerformanceMode;
        CoreSettings.Current.PerformanceMode = true;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();
            var tab = shell.Named<DeeperTabView>("DeeperTab")!;
            Assert.True(shell.DeeperPlayOnly);
            Assert.Equal(0.0, tab.DeeperPlayHeat.Values!.Skip(80).Max());

            // Play-only -> full editor layout via the editor link button.
            Click(tab, "BtnDeeperOpenFullLayout");
            Assert.False(shell.DeeperPlayOnly);
            Assert.False(tab.DeeperPlayView.IsVisible);
            Assert.True(tab.DeeperFullBody.IsVisible);
            Assert.True(tab.DeeperHeroActions.IsVisible);
            Assert.True(tab.BtnDeeperBackToPlayView.IsVisible);

            // Edit the file on disk while in editor layout, then return to play view.
            var edited = EnhancementSerializer.LoadFromFile(path);
            edited.TimelineItems.Add(new TimelineItem
            {
                Kind = TimelineItemKind.Effect,
                EffectType = EffectTypes.Flash,
                EffectDurationMs = 1500,
                Start = 90,
                Duration = 4,
                EffectIntensity = 1.0,
            });
            File.WriteAllText(path, EnhancementSerializer.Save(edited));

            // Arm both DeeperTabView timers (_searchDebounce and _revealTimer) before closing.
            tab.FindControl<TextBox>("TxtDeeperSearch")!.Text = "RoundTrip";
            tab.FindControl<TextBox>("TxtDeeperSearch")!.RaiseEvent(new TextChangedEventArgs(TextBox.TextChangedEvent));
            tab.RevealLibraryRow(path);

            // Full editor layout -> play-only view via the hero Back to Play button.
            Click(tab, "BtnDeeperBackToPlayView");
            Assert.True(shell.DeeperPlayOnly);
            Assert.True(tab.DeeperPlayView.IsVisible);
            Assert.False(tab.DeeperFullBody.IsVisible);
            Assert.False(tab.DeeperHeroActions.IsVisible);
            Assert.False(tab.BtnDeeperBackToPlayView.IsVisible);
            Assert.True(tab.DeeperPlayHeat.Values!.Skip(95).Max() > 0.9);

            // Closing the window must stop timers and unsubscribe static handlers even if DetachedFromVisualTree did not fire.
            shell.Close();
            Dispatcher.UIThread.RunJobs();

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var searchTimer = (DispatcherTimer?)typeof(DeeperTabView).GetField("_searchDebounce", flags)!.GetValue(tab);
            var revealTimer = (DispatcherTimer?)typeof(DeeperTabView).GetField("_revealTimer", flags)!.GetValue(tab);
            var hooked = (bool)typeof(DeeperTabView).GetField("_subscriptionsHooked", flags)!.GetValue(tab)!;
            var topLevel = typeof(DeeperTabView).GetField("_hookedTopLevel", flags)!.GetValue(tab);
            var hubClosed = (bool)typeof(MainShellWindow).GetField("_deeperHubClosed", flags)!.GetValue(shell)!;

            Assert.False(searchTimer?.IsEnabled ?? false);
            Assert.False(revealTimer?.IsEnabled ?? false);
            Assert.False(hooked);
            Assert.Null(topLevel);
            Assert.True(hubClosed);

            // Static broadcasts after Close must not throw or resurrect subscriptions.
            CoreMods.RaiseModChanged(null, new ModPackage(new ModManifest(), null, false));
            Dispatcher.UIThread.RunJobs();
            Assert.False((bool)typeof(DeeperTabView).GetField("_subscriptionsHooked", flags)!.GetValue(tab)!);
        }
        finally
        {
            CoreSettings.Current.PerformanceMode = oldPerf;
            shell.Close();
            if (File.Exists(path)) File.Delete(path);
        }
        return Task.CompletedTask;
    });
}
