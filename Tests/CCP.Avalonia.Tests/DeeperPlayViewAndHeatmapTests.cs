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
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Features;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services.Deeper;
using ConditioningControlPanel.Services.Safety;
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
        var oldPicker = MainShellWindow.DeeperPlayBrowsePicker;
        var oldPerf = CoreSettings.Current.PerformanceMode;
        DirectoryInfo? externalDir = null;
        string? videoPath = null;
        string? audioPath = null;
        MainShellWindow? shell = null;
        try
        {
            externalDir = Directory.CreateTempSubdirectory("ccp-deeper-play-browse-");
            var now = DateTime.UtcNow.AddHours(1); // newer than any pre-existing library files
            videoPath = WriteEnhancement(libDir, "pv-video", "PlayView Video", "Alice", MediaTypes.Video, 120, 10, now);
            audioPath = WriteEnhancement(libDir, "pv-audio", "PlayView Audio", "Bob", MediaTypes.Audio, 65, 55, now.AddMinutes(-1));
            var externalPath = WriteEnhancement(externalDir.FullName, "pv-ext", "External File", "Cara", MediaTypes.Audio, 90, 45, now.AddMinutes(-2));
            CoreSettings.Current.PerformanceMode = true;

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
                Dispatcher.UIThread.RunJobs();
            }
            if (videoPath != null && File.Exists(videoPath)) try { File.Delete(videoPath); } catch { }
            if (audioPath != null && File.Exists(audioPath)) try { File.Delete(audioPath); } catch { }
            if (externalDir != null && externalDir.Exists) try { externalDir.Delete(true); } catch { }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task EmptyLibraryShowsEmptyHintDisablesPlayAndClearsHeatStrip() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var folder = DeeperLocalLibrary.DefaultFolder;
        var backup = $"{folder}.playview-empty-backup-{Guid.NewGuid():N}";
        var moved = false;
        var oldSeeded = CoreSettings.Current.HasSeededDeeperDemos;
        MainShellWindow? shell = null;
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Move(folder, backup);
                moved = true;
            }
            CoreSettings.Current.HasSeededDeeperDemos = true;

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
            Dispatcher.UIThread.RunJobs();
            CoreSettings.Current.HasSeededDeeperDemos = oldSeeded;
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            catch { }
            if (moved && Directory.Exists(backup)) Directory.Move(backup, folder);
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
        var oldPerf = CoreSettings.Current.PerformanceMode;
        string? path = null;
        MainShellWindow? shell = null;
        try
        {
            var now = DateTime.UtcNow.AddHours(2);
            path = WriteEnhancement(libDir, "pv-roundtrip", "RoundTrip Enh", "Dana", MediaTypes.Video, 100, 5, now);
            CoreSettings.Current.PerformanceMode = true;
            shell = new MainShellWindow();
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
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            if (path != null && File.Exists(path)) try { File.Delete(path); } catch { }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BrowseAbortsOnMidFlightPanicAndPreventsConcurrentPickers() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var oldPicker = MainShellWindow.DeeperPlayBrowsePicker;
        var oldPerf = CoreSettings.Current.PerformanceMode;
        DirectoryInfo? externalDir = null;
        MainShellWindow? shell = null;
        try
        {
            externalDir = Directory.CreateTempSubdirectory("ccp-deeper-play-panic-");
            var externalPath = WriteEnhancement(externalDir.FullName, "pv-panic-ext", "Panic Ext", "Eve", MediaTypes.Video, 60, 10, DateTime.UtcNow);
            var corruptPath = Path.Combine(externalDir.FullName, "corrupt.ccpenh.json");
            File.WriteAllText(corruptPath, "{ not valid json");

            CoreSettings.Current.PerformanceMode = true;
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();

            var tab = shell.Named<DeeperTabView>("DeeperTab")!;
            var pathField = typeof(MainShellWindow).GetField("_deeperPlayPath", flags)!;
            var browsedField = typeof(MainShellWindow).GetField("_deeperPlayBrowsedEntry", flags)!;
            var initialPath = (string?)pathField.GetValue(shell);

            // First browse: double-click is ignored while picker is in flight, and mid-flight panic aborts mutation.
            var tcs1 = new TaskCompletionSource<string?>();
            var pickerCalls = 0;
            MainShellWindow.DeeperPlayBrowsePicker = _ => { pickerCalls++; return tcs1.Task; };

            Click(tab, "BtnDeeperPlayBrowse");
            Click(tab, "BtnDeeperPlayBrowse");
            Assert.Equal(1, pickerCalls);

            PanicAftermath.ArmQuiet();
            tcs1.SetResult(externalPath);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(initialPath, (string?)pathField.GetValue(shell));
            Assert.Null(browsedField.GetValue(shell));
            Assert.Empty(shell.OwnedWindows.OfType<MessageDialog>());

            // Second browse with corrupt file aborted by another mid-flight panic must not pop a warning dialog.
            var tcs2 = new TaskCompletionSource<string?>();
            MainShellWindow.DeeperPlayBrowsePicker = _ => tcs2.Task;
            Click(tab, "BtnDeeperPlayBrowse");
            PanicAftermath.ArmQuiet();
            tcs2.SetResult(corruptPath);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(initialPath, (string?)pathField.GetValue(shell));
            Assert.Empty(shell.OwnedWindows.OfType<MessageDialog>());
        }
        finally
        {
            PanicAftermath.EndQuiet();
            MainShellWindow.DeeperPlayBrowsePicker = oldPicker;
            MainShellWindow.CloseDeeperEditorErrors();
            CoreSettings.Current.PerformanceMode = oldPerf;
            if (shell != null)
            {
                foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
                shell.Close();
                Dispatcher.UIThread.RunJobs();
            }
            if (externalDir != null && externalDir.Exists) try { externalDir.Delete(true); } catch { }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task PlayStartAfterShellCloseDoesNotLaunchPlayer() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var libDir = DeeperLocalLibrary.DefaultFolder;
        var oldPerf = CoreSettings.Current.PerformanceMode;
        string? path = null;
        MainShellWindow? shell = null;
        try
        {
            path = WriteEnhancement(libDir, "pv-closed-start", "Closed Start", "Fay", MediaTypes.Video, 60, 10, DateTime.UtcNow.AddHours(3));
            CoreSettings.Current.PerformanceMode = true;
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            Dispatcher.UIThread.RunJobs();

            var factoryCalled = false;
            shell.DeeperPlayerFactory = () => { factoryCalled = true; return new EnhancementPlayerWindow(null, null); };

            shell.Close();
            Dispatcher.UIThread.RunJobs();

            shell.BtnDeeperPlayStart_Click(null, new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(factoryCalled);
            Assert.Null(typeof(MainShellWindow).GetField("_deeperPlayer", flags)!.GetValue(shell));
            Assert.Empty(shell.OwnedWindows.OfType<EnhancementPlayerWindow>());
            Assert.Empty(shell.OwnedWindows.OfType<MessageDialog>());
        }
        finally
        {
            CoreSettings.Current.PerformanceMode = oldPerf;
            shell?.Close();
            Dispatcher.UIThread.RunJobs();
            if (path != null && File.Exists(path)) try { File.Delete(path); } catch { }
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task QueuedWebcamSettingsRefreshAfterWindowCloseIsSkipped() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var settings = CoreSettings.Current;
        var oldConsent = settings.WebcamConsentGiven;
        Window? host = null;
        try
        {
            var view = new DeeperTabView();
            host = new Window { Content = view };
            host.Show();
            Dispatcher.UIThread.RunJobs();

            var vm = (DeeperTabViewModel)view.DataContext!;
            var vmNotifies = 0;
            vm.PropertyChanged += (_, _) => vmNotifies++;

            // Queue OnWebcamSettingsChanged on the UI thread, then close the host before pumping.
            settings.WebcamConsentGiven = !oldConsent;
            Assert.True((bool)typeof(DeeperTabView).GetField("_webcamRefreshQueued", flags)!.GetValue(view)!);

            host.Close();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, vmNotifies);
            Assert.False((bool)typeof(DeeperTabView).GetField("_webcamRefreshQueued", flags)!.GetValue(view)!);
            Assert.Null(typeof(DeeperTabView).GetField("_hookedSettings", flags)!.GetValue(view));

            // Direct calls after Close must also bail out via TopLevel.GetTopLevel(this) PlatformImpl == null.
            view.RefreshWebcamColumn();
            view.RefreshWebcamStatus();
            Assert.Equal(0, vmNotifies);
        }
        finally
        {
            host?.Close();
            settings.WebcamConsentGiven = oldConsent;
            Dispatcher.UIThread.RunJobs();
        }
        return Task.CompletedTask;
    });
}
