using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Bark;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class CompanionPhraseEditorTests
{
    [Fact]
    public void ActiveCountUsesEnabledRowsFromTheRealPhrasePool()
    {
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var before = CompanionPhraseEditorDialog.ActivePhraseCount();
        var probe = new CustomCompanionPhrase { Id = "active-count-probe", Text = "Probe", Enabled = true };
        service.Current.CustomCompanionPhrases.Add(probe);
        Assert.Equal(before + 1, CompanionPhraseEditorDialog.ActivePhraseCount());
        probe.Enabled = false;
        Assert.Equal(before, CompanionPhraseEditorDialog.ActivePhraseCount());
        service.Current.CustomCompanionPhrases.Remove(probe);
        Assert.Equal(before, CompanionPhraseEditorDialog.ActivePhraseCount());
    }

    [Fact]
    public void RealVoiceAndBarkRowsFilterAndPersistThroughTheToolbar() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var old = (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider,
            CoreMods.ActiveModPackageProvider, CoreBark.AllLinesProvider);
        var root = Path.Combine(Path.GetTempPath(), "ccp-phrase-" + Guid.NewGuid());
        var dir = Path.Combine(root, "resources", "sounds", "flashes_audio");
        Directory.CreateDirectory(dir);
        CompanionPhraseEditorDialog? dialog = null;
        try
        {
            File.WriteAllText(Path.Combine(dir, "Alpha.mp3"), "audio");
            var service = new SettingsService(); // real settings.json in the CCP_USERDATA_DIR sandbox
            CoreSettings.ServiceProvider = () => service;
            CoreSettings.Current.DisabledPhraseIds.Clear();
            CoreSettings.Current.RemovedPhraseIds.Clear();
            CoreMods.ActiveModIdProvider = () => "test";
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = "test" }, root, false);
            CoreBark.AllLinesProvider = () => new[] { new BarkLineInfo("Bark:test:hello", "test", "Greeting", "Hello", "hello.mp3", dir) };
            dialog = new CompanionPhraseEditorDialog();
            var rows = Rows(dialog);
            Assert.Contains(rows, p => p.Id == "VoiceLine:Alpha" && p.HasAudio);
            Assert.Contains(rows, p => p.Id == "Bark:test:hello" && p.GroupLabel == "Bark · Greeting");
            Shelf(dialog, "VoiceLine");
            Assert.Equal("VoiceLine:Alpha", Assert.Single(Rows(dialog)).Id);
            Click(dialog, "BtnSelect");
            Click(dialog, "BtnSelectAll");
            Click(dialog, "BtnDisableSelected");
            Assert.Contains("VoiceLine:Alpha", CoreSettings.Current.DisabledPhraseIds);
            Assert.DoesNotContain("Bark:test:hello", CoreSettings.Current.DisabledPhraseIds);
            Assert.True(service.HasPendingSave);  // the dialog asked to persist, not just mutate memory
            service.SaveImmediate();
            var reloaded = new SettingsService(); // from disk
            Assert.Contains("VoiceLine:Alpha", reloaded.Current.DisabledPhraseIds);
            CoreSettings.ServiceProvider = () => reloaded;
            dialog.Close();
            dialog = new CompanionPhraseEditorDialog(); // persisted model is re-read on open
            Assert.False(Assert.Single(Rows(dialog), p => p.Id == "VoiceLine:Alpha").IsEnabled);
            Click(dialog, "BtnSelect");
            Click(dialog, "BtnSelectAll");
            Click(dialog, "BtnEnableSelected");
            Assert.DoesNotContain("VoiceLine:Alpha", CoreSettings.Current.DisabledPhraseIds);
            Shelf(dialog, "Bark");
            Assert.Equal("Bark:test:hello", Assert.Single(Rows(dialog)).Id);
            dialog.FindControl<TextBox>("TxtSearch")!.Text = "missing";
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(Rows(dialog));
        }
        finally
        {
            dialog?.Close();
            (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider,
                CoreMods.ActiveModPackageProvider, CoreBark.AllLinesProvider) = old;
            Directory.Delete(root, true);
        }
    });

    [Fact]
    public void WorkshopManageButtonOpensThePhraseManager() => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var oldProvider = CoreSettings.ServiceProvider;
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var settings = service.Current;
        settings.Welcomed = true;
        settings.HasAcceptedAgeVerification = true;
        settings.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys);
        settings.AwarenessModeEnabled = false;
        var shell = new MainShellWindow();
        try
        {
            shell.Show();
            Dispatcher.UIThread.RunJobs();
            shell.ShowTab("companion");
            // WPF v2: Companion > AI adopts the Workshop Triggers cell (Pages/AiPage.xaml.cs:32).
            shell.Named<SectionTabStrip>("SectionStrip")!.PillFor("companionai")!
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            // The active room is now the AI page; the legacy CompanionRoomView stays collapsed.
            var room = shell.Named<AiPage>("CompanionAiTab")!;
            var cell = (WorkshopTriggersCell)room.FindControl<ContentControl>("TriggersHost")!.Content!;
            Assert.True(room.IsVisualAncestorOf(cell));
            cell.FindControl<Button>("BtnManagePhrases")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(shell.OwnedWindows.OfType<CompanionPhraseEditorDialog>());
            var count = cell.FindControl<TextBlock>("TxtPhraseCount")!;
            var before = Rows(dialog).Count(p => p.IsEnabled);
            // Include enabled and disabled custom rows; the manager and cell must agree.
            settings.CustomCompanionPhrases.Add(new CustomCompanionPhrase
            {
                Id = "count-probe", Text = "Count probe", Category = "General", Enabled = true
            });
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.GetF("label_active_phrase_count", before + 1), count.Text);
            settings.CustomCompanionPhrases[^1].Enabled = false;
            cell.RefreshPhraseCount();
            Assert.Equal(Loc.GetF("label_active_phrase_count", before), count.Text);
        }
        finally
        {
            foreach (var owned in shell.OwnedWindows.ToArray()) owned.Close();
            shell.RequestExit();
            CoreSettings.ServiceProvider = oldProvider;
        }
    });

    // WPF MainWindow.Patreon.cs:1396-1406 refreshes the badge after ShowDialog returns.
    [Fact]
    public Task ClosingManagePhrasesRefreshesTheBadgeAfterAToggle() => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        Setup();
        var service = new SettingsService();
        CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.CustomCompanionPhrases.Clear(); s.DisabledPhraseIds.Clear(); s.RemovedPhraseIds.Clear();
        CoreMods.ActiveModIdProvider = () => "phrase-close-test";
        CoreMods.ActiveModPackageProvider = () => null;
        CoreMods.PhrasesProvider = category => category == "Greeting" ? new[] { "hello" } : Array.Empty<string>();
        CoreBark.AllLinesProvider = () => Array.Empty<BarkLineInfo>();
        s.Welcomed = true; s.HasAcceptedAgeVerification = true;
        // WPF MainWindow.xaml.cs:620-621: an accepted profile with an empty library gets the launch assets nudge, whose
        // first card walks the panel to Library; the folder prompt (#4809) is a modal 500 ms after Show. Both spent.
        s.AssetsNudgeShown = s.FirstRunAssetsPromptShown = true;
        s.SeenFeatureIntros.AddRange(FeatureIntros.All.Keys); s.AwarenessModeEnabled = false;
        var shell = new MainShellWindow();
        try
        {
            shell.Show(); shell.ShowTab("companion"); shell.ShowTab("companionai");
            Dispatcher.UIThread.RunJobs(); shell.UpdateLayout();
            var page = shell.Named<AiPage>("CompanionAiTab")!;
            var cell = (WorkshopTriggersCell)page.FindControl<ContentControl>("TriggersHost")!.Content!;
            var badge = cell.FindControl<TextBlock>("TxtPhraseCount")!;
            Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("label_active_phrase_count", 1), badge.Text);
            cell.FindControl<Button>("BtnManagePhrases")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(shell.OwnedWindows.OfType<CompanionPhraseEditorDialog>());
            dialog.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "EnableChk").IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("Greeting:0", s.DisabledPhraseIds);
            Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("label_active_phrase_count", 1), badge.Text);
            Click(dialog, "BtnClose");
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
            Assert.Empty(shell.OwnedWindows.OfType<CompanionPhraseEditorDialog>());
            Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("label_active_phrase_count", 0), badge.Text);
        }
        finally
        {
            foreach (var owned in shell.OwnedWindows.ToArray()) owned.Close();
            shell.RequestExit(); service.SealForReset();
        }
    });

    private static CompanionPhrase[] Rows(CompanionPhraseEditorDialog dialog) =>
        dialog.FindControl<ListBox>("PhraseList")!.Items.OfType<PhraseRow>().Select(r => r.Phrase).ToArray();
    private static void Shelf(CompanionPhraseEditorDialog dialog, string key)
    {
        var rail = dialog.FindControl<ListBox>("RailList")!;
        rail.SelectedItem = rail.Items.OfType<PhraseShelf>().Single(s => s.Key == key);
        Dispatcher.UIThread.RunJobs();
    }
    private static void Click(CompanionPhraseEditorDialog dialog, string name) =>
        dialog.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Setup()
    {
        var builder = global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp();
        if (Application.Current == null)
            builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        else
            builder.AfterSetupCallback(builder); // a prior suite may have started headless without registering fonts
    }
}
