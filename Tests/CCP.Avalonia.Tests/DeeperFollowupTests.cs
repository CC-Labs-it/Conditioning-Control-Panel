using System;
using System.Linq;
using System.IO;
using Avalonia.Media;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models.Deeper;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Deeper;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Tours;
using ConditioningControlPanel.Avalonia.Platform;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed partial class DeeperFollowupTests
{
    private static void Setup()
    {
        AmbientBeatLoopsTests.Setup(); // shared Skia + bundled-font setup for Linux headless
    }

    private static void Click(Control host, string name)
    {
        host.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [Fact]
    public void EmptyActionsDependOnTotalFilesAndAnUnreadableFolderReadsEmpty()
    {
        var folder = DeeperLocalLibrary.DefaultFolder;
        var backup = folder + ".empty-model-backup";
        var existed = Directory.Exists(folder);
        if (existed) Directory.Move(folder, backup);
        try
        {
            var model = new DeeperTabViewModel();
            model.ReloadLibrary();
            Assert.True(model.ShowLibraryEmptyActions);
            Directory.CreateDirectory(folder);
            var enhancement = new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "clip.wav" };
            File.WriteAllText(Path.Combine(folder, "one.ccpenh.json"), EnhancementSerializer.Save(enhancement));
            model.ReloadLibrary();
            Assert.Single(model.FilteredEntries);
            Assert.False(model.ShowLibraryEmptyActions);
            model.SetSearch("no matching rows");
            Assert.Empty(model.FilteredEntries);
            Assert.False(model.ShowLibraryEmptyActions);
            Directory.Delete(folder, true);
            File.WriteAllText(folder, "blocked folder");
            model.ReloadLibrary();
            // WPF EnhancementLibrary.ScanLibrary + MainWindow.DeeperHub.cs:383-392: an unreadable folder lists
            // nothing, so the hub shows the plain empty library with its actions; WPF has no error line.
            Assert.Empty(model.FilteredEntries);
            Assert.True(model.ShowLibraryEmpty);
            Assert.True(model.ShowLibraryEmptyActions);
            Assert.Equal(Loc.Get("deeper_library_empty"), model.LibraryEmptyText);
        }
        finally
        {
            if (File.Exists(folder)) File.Delete(folder);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            if (existed) Directory.Move(backup, folder);
        }
    }

    // WPF MainWindow.DeeperHub.cs:383-403 and Views/Tabs/DeeperTabView.xaml:751-774.
    [Fact]
    public Task EmptyLibraryActionsImportHideWhenFilteredAndShowForAnUnreadableFolder() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var folder = DeeperLocalLibrary.DefaultFolder;
        var backup = folder + ".empty-actions-backup";
        var existed = Directory.Exists(folder);
        if (existed) Directory.Move(folder, backup);
        var oldPicker = MainShellWindow.DeeperImportPicker;
        MainShellWindow? shell = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            shell.ShowTab("deeper");
            var view = shell.Named<DeeperTabView>("DeeperTab")!;
            var model = (DeeperTabViewModel)view.DataContext!;
            var actions = view.FindControl<StackPanel>("DeeperLibraryEmptyActions")!;
            Assert.True(actions.IsVisible);
            Click(view, "BtnDeeperEmptyNew");
            var create = Assert.Single(shell.OwnedWindows.OfType<ConditioningControlPanel.Avalonia.Views.Deeper.NewEnhancementDialog>());
            create.Close(false);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(view.FindControl<Button>("BtnDeeperEmptyCatalogue"));
            var calls = 0;
            MainShellWindow.DeeperImportPicker = owner =>
            {
                Assert.Same(shell, owner);
                calls++;
                return Task.FromResult(Array.Empty<string>()); // cancellation leaves the library empty
            };
            Click(view, "BtnDeeperEmptyImport");
            Assert.Equal(1, calls);
            Assert.True(actions.IsVisible);
            Directory.CreateDirectory(folder);
            var enhancement = new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "clip.wav" };
            enhancement.Metadata.Name = "Existing enhancement";
            File.WriteAllText(Path.Combine(folder, "existing.ccpenh.json"), EnhancementSerializer.Save(enhancement));
            var notified = false;
            model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.ShowLibraryEmptyActions)) notified = true; };
            model.ReloadLibrary();
            Dispatcher.UIThread.RunJobs();
            Assert.True(notified);
            Assert.False(actions.IsVisible);
            model.SetSearch("no matching rows");
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(model.FilteredEntries);
            Assert.True(model.ShowLibraryEmpty);
            Assert.False(actions.IsVisible);
            Directory.Delete(folder, true);
            File.WriteAllText(folder, "blocked library folder");
            model.ReloadLibrary();
            Dispatcher.UIThread.RunJobs();
            Assert.True(actions.IsVisible);
            Assert.Null(view.FindControl<Control>("TxtDeeperLibraryError"));
            Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(),
                t => t.IsEffectivelyVisible && t.Text == Loc.Get("deeper_import_library_not_ready"));
        }
        finally
        {
            MainShellWindow.DeeperImportPicker = oldPicker;
            shell?.Close();
            if (File.Exists(folder)) File.Delete(folder);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            if (existed) Directory.Move(backup, folder);
        }
        return Task.CompletedTask;
    });

    [Fact]
    public Task BothTourButtonsStartDeeperAndPanicEndsTheOverlay() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        Setup();
        var oldShell = TutorialHeadHooks.ShellProvider;
        var oldSeen = CoreSettings.Current.HasSeenDeeperWelcome;
        var oldPerformance = CoreSettings.Current.PerformanceMode;
        CoreSettings.Current.PerformanceMode = true;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            shell.ShowTab("deeper");
            TutorialHead.Seed();
            TutorialHead.ResetForTests();
            TutorialHeadHooks.ShellProvider = () => shell;
            var view = shell.Named<DeeperTabView>("DeeperTab")!;
            foreach (var name in new[] { "BtnDeeperTutorial", "BtnDeeperWelcomeTour" })
            {
                CoreSettings.Current.HasSeenDeeperWelcome = false;
                Click(view, name);
                Assert.True(CoreTutorial.IsActive);
                Assert.Equal("deeper", shell.CurrentTab);
                Assert.Equal(TutorialHead.Service.StepsFor(TutorialType.Deeper)[0].Id, CoreTutorial.CurrentStep!.Id);
                if (name == "BtnDeeperWelcomeTour")
                {
                    Assert.True(CoreSettings.Current.HasSeenDeeperWelcome);
                    Assert.False(view.FindControl<Border>("DeeperWelcomeCard")!.IsVisible);
                }
                var overlay = (TutorialOverlay?)typeof(TutorialHead).GetField("_shellOverlay", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null);
                Assert.NotNull(overlay);
                // A live card is never a shown window: it sits in the shell's OverlayLayer.
                Assert.True(overlay!.IsOnStage);
                Assert.Same(shell, overlay.StageWindow);
                PanicSurfaces.All.Single(s => s.Id == "tour").Stop(shell);
                Dispatcher.UIThread.RunJobs();
                Assert.False(CoreTutorial.IsActive);
                Assert.False(overlay.IsOnStage);
            }
        }
        finally
        {
            TutorialHead.ResetForTests();
            TutorialHeadHooks.ShellProvider = oldShell;
            shell.Close();
            CoreSettings.Current.HasSeenDeeperWelcome = oldSeen;
            CoreSettings.Current.PerformanceMode = oldPerformance;
        }
        return Task.CompletedTask;
    });
    [Fact]
    public Task ImportButtonAndWindowDropPromoteOnceAndRevealTheRow() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var oldPicker = MainShellWindow.DeeperImportPicker;
        var oldFolder = CoreSettings.Current.DeeperLastDirectory;
        var oldRecent = CoreSettings.Current.DeeperRecentFiles.ToList();
        var oldPerformance = CoreSettings.Current.PerformanceMode;
        CoreSettings.Current.PerformanceMode = true;
        var source = Directory.CreateTempSubdirectory("ccp-deeper-picker-");
        var shell = new MainShellWindow();
        string? saved = null;
        try
        {
            var input = Path.Combine(source.FullName, "incoming.json");
            var enhancement = new Enhancement { MediaType = MediaTypes.Audio, MediaSource = "input.mp3" };
            enhancement.Metadata.Name = "Import-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(input, EnhancementSerializer.Save(enhancement));
            var calls = 0;
            MainShellWindow.DeeperImportPicker = owner =>
            {
                Assert.Same(shell, owner);
                calls++;
                return Task.FromResult(new[] { input });
            };
            shell.Show();
            shell.ShowTab("deeper");
            var view = shell.Named<DeeperTabView>("DeeperTab")!;
            var model = (DeeperTabViewModel)view.DataContext!;
            Click(view, "BtnDeeperImport");
            var row = Assert.Single(model.FilteredEntries.Where(r => r.Name == enhancement.Metadata.Name));
            saved = row.Entry.FilePath;
            Assert.True(File.Exists(saved));
            Assert.True(row.IsHighlighted);
            Assert.False(row.IsSelected);  // WPF reveals without opening/selecting the row
            Assert.Equal(source.FullName, CoreSettings.Current.DeeperLastDirectory);
            model.ReloadLibrary();
            Assert.True(model.FilteredEntries.Single(r => r.Entry.FilePath == saved).IsHighlighted);
            Click(view, "BtnDeeperImport");
            Assert.Equal(2, calls);
            Assert.Single(model.FilteredEntries.Where(r => r.Name == enhancement.Metadata.Name));
            await shell.ImportDroppedFilesAsync(new[] { saved });
            Assert.Single(model.FilteredEntries.Where(r => r.Name == enhancement.Metadata.Name));
            Assert.True(model.FilteredEntries.Single(r => r.Entry.FilePath == saved).IsHighlighted);
            view.FinishImportReveal();
            Assert.DoesNotContain(model.FilteredEntries, r => r.IsHighlighted);

            // A filtered-out import must not change the user's search or create a row flash.
            model.SetSearch("unrelated-filter");
            shell.ImportEnhancementFiles(new[] { saved });
            Assert.Empty(model.FilteredEntries);
        }
        finally
        {
            MainShellWindow.DeeperImportPicker = oldPicker;
            shell.Close();
            if (saved != null) File.Delete(saved);
            source.Delete(true);
            CoreSettings.Current.DeeperLastDirectory = oldFolder;
            CoreSettings.Current.DeeperRecentFiles = oldRecent;
            CoreSettings.Current.PerformanceMode = oldPerformance;
        }
    });

}
