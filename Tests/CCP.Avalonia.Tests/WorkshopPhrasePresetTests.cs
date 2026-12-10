using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Pages;
using ConditioningControlPanel.Avalonia.Views.Controls.Companion.Runtime;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Services;
using Xunit;

namespace CCP.Avalonia.Tests;

public sealed class WorkshopPhrasePresetTests
{
    // WPF Assets.cs:1790, Patreon.cs:1403-1406: the saved count and badge use enabled rows.
    [Fact]
    public Task CountTracksEnabledRowsOnRefreshSaveAndApply() => Run(async (drawer, parts, owner, s) =>
    {
        s.CustomCompanionPhrases.Clear(); s.RemovedPhraseIds.Clear();
        CoreMods.ActiveModIdProvider = () => "shell-assets-test";
        CoreMods.ActiveModPackageProvider = () => null;
        CoreMods.PhrasesProvider = category => category == "Greeting" ? new[] { "a", "b", "c" } : Array.Empty<string>();
        CoreBark.AllLinesProvider = () => Array.Empty<ConditioningControlPanel.Services.Bark.BarkLineInfo>();
        s.DisabledPhraseIds.Add("Greeting:0"); s.RemovedPhraseIds.Add("Greeting:2");
        drawer.RefreshPhrasePresets();
        var count = parts.Triggers.FindControl<TextBlock>("TxtPhraseCount")!;
        Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("label_active_phrase_count", 1), count.Text);
        Click(CellButton(parts.Triggers, "Save")); Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(owner.OwnedWindows);
        Click(CellButton(dialog, "Save")); await Task.Yield(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, Assert.Single(s.PhrasePresets).ActivePhraseCount);
        var other = new PhrasePreset { Name = "All", DisabledPhraseIds = new(), RemovedPhraseIds = new() };
        s.PhrasePresets.Add(other); drawer.RefreshPhrasePresets();
        parts.Triggers.FindControl<ComboBox>("CmbPhrasePresets")!.SelectedItem = other;
        Assert.Equal(ConditioningControlPanel.Localization.Loc.GetF("label_active_phrase_count", 3), count.Text);
    });

    [Fact]
    public Task TriggerEditorUsesTheSelectedLanguage() => Run(async (drawer, parts, owner, s) =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("de");
            Click(parts.Triggers.FindControl<Button>("BtnEditTriggersCompanion")!);
            Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(owner.OwnedWindows);
            Assert.Equal("Trigger-Phrasen-Manager", dialog.Title);
            Click(dialog.FindControl<Button>("BtnCancel")!);
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
        }
        finally { loc.SetLanguage(previous); }
    });

    [Fact]
    public Task TriggerEditorFailureUsesLocalizedTitleAndFormattedMessage() => Run(async (drawer, parts, owner, s) =>
    {
        var loc = LocalizationManager.Instance;
        var previousLanguage = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("de");
            // Corrupt the backing field to exercise the catch path without adding a product seam.
            s.CustomTriggers.Clear();
            typeof(AppSettings).GetField("_userAddedCustomTriggers",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(s, null);
            Click(parts.Triggers.FindControl<Button>("BtnEditTriggersCompanion")!);
            Dispatcher.UIThread.RunJobs();
            var editor = Assert.Single(owner.OwnedWindows);
            editor.FindControl<TextBox>("TxtNewItem")!.Text = "probe";
            Click(editor.FindControl<Button>("BtnAdd")!);
            Click(editor.FindControl<Button>("BtnSave")!);
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
            var dialog = Assert.Single(owner.OwnedWindows);
            Assert.Equal("Fehler", dialog.Title);
            Assert.Equal("Fehler beim Öffnen des Trigger-Editors: " + new NullReferenceException().Message,
                dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            Click(dialog.FindControl<Button>("BtnOk")!);
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            s.UserAddedCustomTriggers = new();
            loc.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public Task StandaloneRosterSwitchesAndCloudRestoreRefreshesTriggerSettings() => Run((drawer, parts, owner, s) =>
    {
        s.ActiveCompanionId = 0;
        var card = parts.Roster.FindControl<Border>("CompanionCard2")!;
        var pointer = new global::Avalonia.Input.Pointer(global::Avalonia.Input.Pointer.GetNextFreeId(), global::Avalonia.Input.PointerType.Mouse, true);
        card.RaiseEvent(new global::Avalonia.Input.PointerPressedEventArgs(card, pointer, owner, default, 0,
            new global::Avalonia.Input.PointerPointProperties(global::Avalonia.Input.RawInputModifiers.LeftMouseButton,
                global::Avalonia.Input.PointerUpdateKind.LeftButtonPressed), global::Avalonia.Input.KeyModifiers.None, 1));
        Assert.Equal(2, s.ActiveCompanionId);
        var restored = new AppSettings { TriggerModeEnabled = true, TriggerIntervalSeconds = 144 };
        CoreSettings.Service!.RestoreFrom(restored);
        Dispatcher.UIThread.RunJobs();
        Assert.True(parts.Triggers.FindControl<CheckBox>("ChkTriggerModeCompanion")!.IsChecked);
        Assert.Equal(144, parts.Triggers.FindControl<Slider>("SliderTriggerIntervalCompanion")!.Value);
        Assert.False(CoreSettings.Service.HasPendingSave);
        return Task.CompletedTask;
    });

    [Fact]
    public Task PanicDiscardsTriggerEditsWithoutOpeningAnUnsavedPrompt() => Run(async (drawer, parts, owner, s) =>
    {
        s.CustomTriggers = new() { "KEEP" };
        Click(parts.Triggers.FindControl<Button>("BtnEditTriggersCompanion")!);
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(owner.OwnedWindows);
        dialog.FindControl<TextBox>("TxtNewItem")!.Text = "UNSAVED";
        Click(dialog.FindControl<Button>("BtnAdd")!);
        global::ConditioningControlPanel.Avalonia.Views.Windows.PanicSurfaces.All
            .Single(surface => surface.Id == "workshop-trigger-editor").Stop(null);
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
        Assert.Empty(owner.OwnedWindows);
        Assert.Equal(new[] { "KEEP" }, s.CustomTriggers);
    });

    [Fact]
    public Task TriggerSettingsRestoreWithoutWritingAndUserChangesReachSettings() => Run((drawer, parts, owner, s) =>
    {
        var service = CoreSettings.Service!;
        Assert.False(service.HasPendingSave);
        s.TriggerModeEnabled = true; s.TriggerIntervalSeconds = 123;
        owner.Content = null; owner.Content = drawer;
        Assert.False(service.HasPendingSave); // restoring flips the toggle but must not ask to persist
        var cell = parts.Triggers;
        var toggle = cell.FindControl<CheckBox>("ChkTriggerModeCompanion")!;
        var slider = cell.FindControl<Slider>("SliderTriggerIntervalCompanion")!;
        Assert.True(toggle.IsChecked);
        Assert.Equal(123, slider.Value);
        Assert.Equal("123s", cell.FindControl<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtTriggerIntervalCompanion")!.Text);
        toggle.IsChecked = false;
        Assert.False(s.TriggerModeEnabled);
        Assert.True(service.HasPendingSave);
        Assert.False(cell.FindControl<StackPanel>("TriggerSettingsPanelCompanion")!.IsVisible);
        slider.Value = 137.8;
        Assert.Equal(137, s.TriggerIntervalSeconds);
        Assert.Equal("137s", cell.FindControl<global::ConditioningControlPanel.Avalonia.Controls.Rows.RowValue>("TxtTriggerIntervalCompanion")!.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task TriggerEditorDeduplicatesAndSavesOnlyEnabledWithUserProvenance() => Run(async (drawer, parts, owner, s) =>
    {
        s.CustomTriggers = new() { "KEEP", "keep", "REMOVE", "  " };
        s.UserAddedCustomTriggers.Add("REMOVE");
        Click(parts.Triggers.FindControl<Button>("BtnEditTriggersCompanion")!);
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.IsType<global::ConditioningControlPanel.Avalonia.Views.Dialogs.TextEditorDialog>(Assert.Single(owner.OwnedWindows));
        var items = dialog.FindControl<ItemsControl>("ItemList")!.Items
            .Cast<global::ConditioningControlPanel.Avalonia.Views.Dialogs.TextItem>().ToArray();
        Assert.Equal(2, items.Length);
        items.Single(i => i.Text == "REMOVE").IsEnabled = false;
        dialog.FindControl<TextBox>("TxtNewItem")!.Text = "unique user phrase";
        Click(dialog.FindControl<Button>("BtnAdd")!);
        Click(dialog.FindControl<Button>("BtnSave")!);
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "KEEP", "UNIQUE USER PHRASE" }, s.CustomTriggers);
        Assert.Contains("UNIQUE USER PHRASE", s.UserAddedCustomTriggers);
        Assert.DoesNotContain("REMOVE", s.UserAddedCustomTriggers);
    });

    [Fact] // WPF MainWindow.Patreon.cs:1557 MarkSilentLines(App.Subliminal.HasRecordedVoice)
    public Task TriggerEditorMarksLinesWithNoRecordedVoice() => Run(async (drawer, parts, owner, s) =>
    {
        const string phrase = "NO CLIP RECORDED FOR THIS TRIGGER 4C72";
        s.CustomTriggers = new() { phrase };
        Click(parts.Triggers.FindControl<Button>("BtnEditTriggersCompanion")!);
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.IsType<global::ConditioningControlPanel.Avalonia.Views.Dialogs.TextEditorDialog>(Assert.Single(owner.OwnedWindows));
        var item = Assert.Single(dialog.FindControl<ItemsControl>("ItemList")!.Items
            .Cast<global::ConditioningControlPanel.Avalonia.Views.Dialogs.TextItem>());
        Assert.Equal(phrase, item.Text);
        Assert.True(item.IsSilent);
        Assert.True(dialog.FindControl<TextBlock>("TxtSilentHint")!.IsVisible);
        Click(dialog.FindControl<Button>("BtnCancel")!);
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { phrase }, s.CustomTriggers);
    });

    [Fact]
    public Task CancellingEmptyTriggerEditorKeepsEmptyPool() => Run(async (drawer, parts, owner, s) =>
    {
        s.CustomTriggers.Clear();
        Click(parts.Triggers.FindControl<Button>("BtnEditTriggersCompanion")!);
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(owner.OwnedWindows);
        Assert.Empty(dialog.FindControl<ItemsControl>("ItemList")!.Items);
        Click(dialog.FindControl<Button>("BtnCancel")!);
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
        Assert.Empty(s.CustomTriggers);
    });

    [Fact]
    public Task SaveButtonOpensTheWpfNamePromptAndStoresAnIndependentSnapshot() => Run(async (drawer, parts, owner, s) =>
    {
        s.DisabledPhraseIds.Add("original");
        Click(CellButton(parts.Triggers, "Save"));
        Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(owner.OwnedWindows);
        Assert.Equal("Save Phrase Preset", dialog.Title);
        Assert.Equal(350, dialog.Width);
        Assert.Equal(150, dialog.Height);
        var input = dialog.GetVisualDescendants().OfType<TextBox>().Single();
        Assert.Equal("Preset 1", input.Text);
        input.Text = "  My phrases  ";
        Click(CellButton(dialog, "Save"));
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
        var preset = Assert.Single(s.PhrasePresets);
        Assert.Equal("My phrases", preset.Name);
        Assert.Equal(preset.Id, s.CurrentPhrasePresetId);
        Assert.Contains("original", preset.DisabledPhraseIds);
        s.DisabledPhraseIds.Add("later");
        Assert.DoesNotContain("later", preset.DisabledPhraseIds);
    });

    [Fact]
    public Task RestoreOnlySelectsTheSavedId_UserSelectionAppliesTheCoreCopy() => Run((drawer, parts, owner, s) =>
    {
        var saved = new PhrasePreset { Name = "Saved", DisabledPhraseIds = new() { "saved" } };
        var other = new PhrasePreset { Name = "Other", DisabledPhraseIds = new() { "other" } };
        other.CustomPhrases.AddRange(s.CustomCompanionPhrases);
        other.CustomPhrases.Add(new CustomCompanionPhrase { Id = "preset-count", Text = "Preset phrase", Enabled = true });
        s.PhrasePresets.AddRange(new[] { saved, other });
        s.CurrentPhrasePresetId = saved.Id;
        s.DisabledPhraseIds.Add("live");
        // A real remount refreshes the already-built control from the settings the host restored.
        owner.Content = null; owner.Content = drawer; owner.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        var combo = parts.Triggers.FindControl<ComboBox>("CmbPhrasePresets")!;
        Assert.Equal(saved, combo.SelectedItem);
        Assert.Contains("live", s.DisabledPhraseIds);
        Assert.DoesNotContain("saved", s.DisabledPhraseIds);
        var count = parts.Triggers.FindControl<TextBlock>("TxtPhraseCount")!;
        var before = count.Text;
        combo.SelectedItem = other;
        Assert.NotEqual(before, count.Text);
        Assert.Equal(Loc.GetF("label_active_phrase_count", CompanionPhraseEditorDialog.ActivePhraseCount()), count.Text);
        Assert.Equal(other.Id, s.CurrentPhrasePresetId);
        Assert.Contains("other", s.DisabledPhraseIds);
        s.DisabledPhraseIds.Add("later");
        Assert.DoesNotContain("later", other.DisabledPhraseIds);
        return Task.CompletedTask;
    });

    [Fact]
    public Task DeleteRequiresConfirmationAndCancellationKeepsThePreset() => Run(async (drawer, parts, owner, s) =>
    {
        var preset = new PhrasePreset { Name = "Keep until confirmed" };
        s.PhrasePresets.Add(preset); s.CurrentPhrasePresetId = preset.Id;
        owner.Content = null; owner.Content = drawer; owner.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        Click(CellButton(parts.Triggers, "Delete")); Dispatcher.UIThread.RunJobs();
        var dialog = Assert.Single(owner.OwnedWindows);
        Assert.Equal("Delete Preset", dialog.Title);
        Click(dialog.FindControl<Button>("BtnCancel")!);
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
        Assert.Single(s.PhrasePresets);
        Click(CellButton(parts.Triggers, "Delete")); Dispatcher.UIThread.RunJobs();
        dialog = Assert.Single(owner.OwnedWindows);
        Click(dialog.FindControl<Button>("BtnOk")!);
        await Task.Yield(); Dispatcher.UIThread.RunJobs();
        Assert.Empty(s.PhrasePresets);
        Assert.Null(s.CurrentPhrasePresetId);
        Assert.Null(parts.Triggers.FindControl<ComboBox>("CmbPhrasePresets")!.SelectedItem);
    });

    [Fact]
    public Task ReturningToTheCompanionTabRereadsPresets() => AvaloniaTestDispatcher.RunAsync(() =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var previous = CoreSettings.ServiceProvider;
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.PhrasePresets.Clear(); s.CurrentPhrasePresetId = null;
        var shell = new global::ConditioningControlPanel.Avalonia.Views.Windows.MainShellWindow();
        try
        {
            // Companion v2 (WPF CompanionTabView.xaml.cs:36-40): the Triggers cell, and its preset combo,
            // live on Companion > AI (WPF AiPage.OnShown adopts tab.Vm.Shelf.Triggers).
            shell.Show(); shell.ShowTab("companion"); Dispatcher.UIThread.RunJobs();
            shell.ShowTab("companionai"); Dispatcher.UIThread.RunJobs(); shell.UpdateLayout();
            var combo = shell.Named<AiPage>("CompanionAiTab")!.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => c.Name == "CmbPhrasePresets");
            shell.ShowTab("achievements"); Dispatcher.UIThread.RunJobs();
            var added = new PhrasePreset { Name = "Added elsewhere" };
            s.PhrasePresets.Add(added); s.CurrentPhrasePresetId = added.Id;
            shell.ShowTab("companion"); Dispatcher.UIThread.RunJobs();   // WPF ShowTab("companion") -> InitializePhrasePresets
            Assert.Contains(added, combo.Items.OfType<PhrasePreset>());
            Assert.Equal(added, combo.SelectedItem);
        }
        finally
        {
            foreach (var w in shell.OwnedWindows.ToArray()) w.Close();
            shell.Close(); Dispatcher.UIThread.RunJobs();
            service.SealForReset(); CoreSettings.ServiceProvider = previous;
        }
        return Task.CompletedTask;
    });

    private static Task Run(Func<WorkshopAccordion, WorkshopShelfParts, Window, AppSettings, Task> body) =>
        AvaloniaTestDispatcher.RunAsync(async () =>
    {
        if (Application.Current is null)
            global::ConditioningControlPanel.Avalonia.Program.BuildAvaloniaApp().UseSkia()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        var previous = CoreSettings.ServiceProvider;
        var service = new SettingsService(); CoreSettings.ServiceProvider = () => service;
        var s = service.Current;
        s.PhrasePresets.Clear(); s.CurrentPhrasePresetId = null; s.DisabledPhraseIds.Clear();
        var drawer = new WorkshopAccordion();
        var vm = Assert.IsType<WorkshopRuntimeVm>(drawer.DataContext); vm.IsExpanded = true;
        var owner = new Window { Content = drawer, Width = 1160, Height = 700 };
        owner.Show(); owner.UpdateLayout(); Dispatcher.UIThread.RunJobs();
        try { await body(drawer, vm.Parts, owner, s); }
        finally
        {
            foreach (var child in owner.OwnedWindows.ToArray()) child.Close();
            owner.Close(); service.SealForReset(); CoreSettings.ServiceProvider = previous;
        }
    });

    private static Button CellButton(Control cell, string label) => cell.GetVisualDescendants().OfType<Button>()
        .Single(b => b.Content is TextBlock t && t.Text == label || b.Content is string text && text == label);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
