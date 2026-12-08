using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

public sealed class ModCreatorDraftTests
{
    private static object? Call(ModCreatorWindow w, string method, params object?[] args) =>
        typeof(ModCreatorWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, args);

    private static T Field<T>(ModCreatorWindow w, string name) =>
        (T)typeof(ModCreatorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Task RunAsync(Func<string, string, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        var root = Path.Combine(Path.GetTempPath(), "ccp-modcreator-draft-" + Guid.NewGuid().ToString("N"));
        var storeDir = Path.Combine(root, "store");
        var volatileDir = Path.Combine(root, "volatile");
        Directory.CreateDirectory(volatileDir);
        var prevMotion = CoreSettings.Current.MotionLevel;
        CoreSettings.Current.MotionLevel = MotionLevel.Off;
        ModCreatorWindow.DraftStoreFactory = () => new ModCreatorDraftStore(storeDir, volatileDir);
        try
        {
            await body(root, storeDir, volatileDir);
        }
        finally
        {
            CoreSettings.Current.MotionLevel = prevMotion;
            Dispatcher.UIThread.RunJobs();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    });

    private static string WriteTinyPng(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bmp = new WriteableBitmap(new PixelSize(4, 4), new Vector(96, 96));
        bmp.Save(path);
        return path;
    }

    [Fact]
    public void DefaultDraftStoreRoot_TargetsSandboxedUserDataNotRealProfile()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            Assert.Equal(TestUserDataProfile.Root, CorePaths.UserData);
            Assert.Equal(Path.Combine(TestUserDataProfile.Root, "mod-creator"), ModCreatorWindow.DefaultDraftStoreRoot);
        });
    }

    [Fact]
    public Task EditAutosaveAndClose_ReopenShowsStrip_RestoreRecoversFieldsMediaAndSideFiles() => RunAsync(async (root, storeDir, volatileDir) =>
    {
        var volatileImg = WriteTinyPng(Path.Combine(volatileDir, "logo.png"));
        var volatileAudio = Path.Combine(volatileDir, "giggle.wav");
        File.WriteAllText(volatileAudio, "audio-bytes");
        var volatileVoice = Path.Combine(volatileDir, "GoodGirl.mp3");
        File.WriteAllText(volatileVoice, "voice-bytes");
        var eventClip = Path.Combine(root, "greet.mp3");
        File.WriteAllText(eventClip, "event-audio-bytes");

        var first = new ModCreatorWindow();
        try
        {
            first.Show();
            Assert.False(first.FindControl<Border>("DraftStrip")!.IsVisible);
            Assert.False(first.DraftGate.Dirty);

            var txtName = Field<TextBox>(first, "_txtModName");
            var txtAuthor = Field<TextBox>(first, "_txtAuthor");
            var txtCompanion = Field<TextBox>(first, "_txtCompanionName");
            var txtBrowserUrl = Field<TextBox>(first, "_txtBrowserUrl");
            var chkBambi = Field<CheckBox>(first, "_chkShowBambiCloud");

            txtName.Text = "Neon Dream";
            txtAuthor.Text = "Alice";
            txtCompanion.Text = "Nova";
            txtBrowserUrl.Text = "https://example.test";
            chkBambi.IsChecked = false;
            await (Task)Call(first, "SetImageSlot", "logo.png", volatileImg, false)!;
            Call(first, "SetAudioSlot", "sounds/giggle1.wav", volatileAudio);
            Call(first, "AddVoiceLineRow", volatileVoice);
            Call(first, "AddEventAudioRow", "greeting", eventClip, true, false);

            Assert.True(first.DraftGate.Dirty);
            Assert.True(first.DraftGate.ChangedSinceOpen);
            Assert.True(first.IsDraftTimerActive);

            // Trigger autosave off the UI thread and wait for it to finish.
            first.TriggerDraftAutosaveForTest();
            Assert.False(first.IsDraftTimerActive);
            await first.WaitPendingDraftSaveForTestAsync();
            Dispatcher.UIThread.RunJobs();

            var store = new ModCreatorDraftStore(storeDir, volatileDir);
            var autosaved = store.Load();
            Assert.NotNull(autosaved);
            Assert.Equal("Neon Dream", autosaved!.Manifest!.Name);
            // Volatile files were copied out of the volatile folder into the store.
            Assert.NotEqual(volatileImg, autosaved.Images["logo.png"]);
            Assert.True(File.Exists(autosaved.Images["logo.png"]));
            Assert.True(File.Exists(autosaved.Audio["sounds/giggle1.wav"]));
            Assert.Single(autosaved.VoiceLines);
            Assert.True(File.Exists(autosaved.VoiceLines[0]));
        }
        finally
        {
            first.Close();
            Dispatcher.UIThread.RunJobs();
        }

        // Remove original volatile sources to prove restore works from the draft's copied files.
        Directory.Delete(volatileDir, recursive: true);
        Directory.CreateDirectory(volatileDir);

        var afterClose = new ModCreatorDraftStore(storeDir, volatileDir).Load();
        Assert.NotNull(afterClose);
        Assert.False(string.IsNullOrEmpty(afterClose!.SideDir));
        Assert.True(File.Exists(Path.Combine(storeDir, afterClose.SideDir!, "resources", "sounds", "event_audio", "greeting.mp3")));

        // Reopen: inline restore strip is shown and offers Restore / Discard without mutating the form yet.
        var second = new ModCreatorWindow();
        try
        {
            second.Show();
            var strip = second.FindControl<Border>("DraftStrip")!;
            var stripText = second.FindControl<TextBlock>("TxtDraftStrip")!;
            Assert.True(strip.IsVisible);
            Assert.True(second.DraftGate.Pending);
            Assert.False(string.IsNullOrWhiteSpace(stripText.Text));
            Assert.NotEqual("Neon Dream", Field<TextBox>(second, "_txtModName").Text);

            Click(second.FindControl<Button>("BtnDraftRestore")!);
            Dispatcher.UIThread.RunJobs();

            Assert.False(strip.IsVisible);
            Assert.False(second.DraftGate.Pending);
            Assert.Equal(Loc.Get("mod_draft_restored"), second.FindControl<TextBlock>("TxtStatus")!.Text);

            var restored = second.BuildManifestFromForm();
            Assert.Equal("Neon Dream", restored.Name);
            Assert.Equal("Alice", restored.Author);
            Assert.Equal("Nova", restored.Identity?.CompanionName);
            Assert.Equal("https://example.test", restored.Browser?.DefaultUrl);
            Assert.False(restored.Browser?.ShowBambiCloudOption);

            var images = Field<Dictionary<string, string?>>(second, "_imageSlots");
            var audio = Field<Dictionary<string, string?>>(second, "_audioSlots");
            Assert.True(File.Exists(images["logo.png"]));
            Assert.True(File.Exists(audio["sounds/giggle1.wav"]));
            Assert.Single(Field<List<(string FilePath, StackPanel Row)>>(second, "_voiceLines"));

            // Verify side files (event audio) were restored as well.
            var verifyOut = Path.Combine(root, "verify-side");
            Call(second, "WriteEventAudioTo", verifyOut);
            Assert.True(File.Exists(Path.Combine(verifyOut, "sounds", "event_audio", "greeting.mp3")));
        }
        finally
        {
            second.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task Discard_DeletesDraftAndHidesStrip_ReopenShowsNoStrip() => RunAsync((_, storeDir, volatileDir) =>
    {
        var store = new ModCreatorDraftStore(storeDir, volatileDir);
        store.Save(new ModCreatorDraft
        {
            SavedAtUtc = DateTime.UtcNow,
            Manifest = new ModManifest { Name = "Draft To Discard", Author = "Bob" },
        });
        Assert.True(File.Exists(store.DraftPath));

        var first = new ModCreatorWindow();
        try
        {
            first.Show();
            var strip = first.FindControl<Border>("DraftStrip")!;
            Assert.True(strip.IsVisible);
            Assert.True(first.DraftGate.Pending);

            Click(first.FindControl<Button>("BtnDraftDiscard")!);
            Dispatcher.UIThread.RunJobs();

            Assert.False(strip.IsVisible);
            Assert.False(first.DraftGate.Pending);
            Assert.False(File.Exists(store.DraftPath));
        }
        finally
        {
            first.Close();
            Dispatcher.UIThread.RunJobs();
        }

        var second = new ModCreatorWindow();
        try
        {
            second.Show();
            Assert.False(second.FindControl<Border>("DraftStrip")!.IsVisible);
            Assert.False(second.DraftGate.Pending);
        }
        finally
        {
            second.Close();
            Dispatcher.UIThread.RunJobs();
        }

        return Task.CompletedTask;
    });

    [Fact]
    public Task PendingOfferGate_NeverOverwritesOfferedDraftOnEditAutosaveOrClose() => RunAsync(async (_, storeDir, volatileDir) =>
    {
        var store = new ModCreatorDraftStore(storeDir, volatileDir);
        store.Save(new ModCreatorDraft
        {
            SavedAtUtc = DateTime.UtcNow.AddMinutes(-1),
            Manifest = new ModManifest { Name = "Original Offered Mod", Author = "Carol" },
        });

        var w = new ModCreatorWindow();
        try
        {
            w.Show();
            Assert.True(w.FindControl<Border>("DraftStrip")!.IsVisible);
            Assert.True(w.DraftGate.Pending);

            // Editing while the offer strip is up must NEVER overwrite the offered draft on autosave or close.
            Field<TextBox>(w, "_txtModName").Text = "Unsettled Throwaway Edit";
            Assert.True(w.DraftGate.Dirty);
            Assert.False(w.DraftGate.MaySave(closing: false));
            Assert.False(w.DraftGate.MaySave(closing: true));

            w.TriggerDraftAutosaveForTest();
            await w.WaitPendingDraftSaveForTestAsync();
        }
        finally
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }

        var stillOffered = store.Offer();
        Assert.NotNull(stillOffered);
        Assert.Equal("Original Offered Mod", stillOffered!.Manifest!.Name);
        Assert.Equal("Carol", stillOffered.Manifest.Author);
    });

    [Fact]
    public Task FailedRestore_RollsBackWhenSnapshotWorksAndLocksGateWhenRollbackFails() => RunAsync((_, storeDir, volatileDir) =>
    {
        var store = new ModCreatorDraftStore(storeDir, volatileDir);
        store.Save(new ModCreatorDraft
        {
            SavedAtUtc = DateTime.UtcNow,
            Manifest = new ModManifest { Name = "Saved Draft", Author = "Dana" },
        });

        // Case 1: Restore throws once, rollback succeeds -> form put back, strip stays, Pending stays true, Broken stays false.
        var w1 = new ModCreatorWindow();
        try
        {
            w1.Show();
            Field<TextBox>(w1, "_txtModName").Text = "Current Form Before Restore";
            var calls = 0;
            w1.BeforeApplyDraftHook = () => { if (++calls == 1) throw new InvalidOperationException("boom"); };

            Click(w1.FindControl<Button>("BtnDraftRestore")!);
            Dispatcher.UIThread.RunJobs();

            Assert.True(w1.FindControl<Border>("DraftStrip")!.IsVisible);
            Assert.True(w1.DraftGate.Pending);
            Assert.False(w1.DraftGate.Broken);
            Assert.Equal("Current Form Before Restore", Field<TextBox>(w1, "_txtModName").Text);
            Assert.Equal(Loc.Get("mod_draft_restore_failed"), w1.FindControl<TextBlock>("TxtStatus")!.Text);
        }
        finally
        {
            w1.Close();
            Dispatcher.UIThread.RunJobs();
        }
        // Offered draft on disk was preserved.
        Assert.Equal("Saved Draft", store.Offer()!.Manifest!.Name);

        // Case 2: Both restore and rollback throw -> Broken locks out all future saves even after discard + edit.
        var w2 = new ModCreatorWindow();
        try
        {
            w2.Show();
            w2.BeforeApplyDraftHook = () => throw new InvalidOperationException("always fails");

            Click(w2.FindControl<Button>("BtnDraftRestore")!);
            Dispatcher.UIThread.RunJobs();

            Assert.True(w2.DraftGate.Pending);
            Assert.True(w2.DraftGate.Broken);
            Assert.True(w2.FindControl<Border>("DraftStrip")!.IsVisible);

            Click(w2.FindControl<Button>("BtnDraftDiscard")!);
            Field<TextBox>(w2, "_txtModName").Text = "Half-Filled Form";
            Assert.False(w2.DraftGate.MaySave(closing: false));
            Assert.False(w2.DraftGate.MaySave(closing: true));
        }
        finally
        {
            w2.Close();
            Dispatcher.UIThread.RunJobs();
        }
        // Broken form never wrote a draft on close.
        Assert.Null(store.Offer());

        return Task.CompletedTask;
    });

    [Fact]
    public Task ExportValidationAndSuccess_BlocksInvalidAndClearsDraftOnSuccess() => RunAsync(async (root, storeDir, volatileDir) =>
    {
        var store = new ModCreatorDraftStore(storeDir, volatileDir);
        var volatileImg = WriteTinyPng(Path.Combine(volatileDir, "logo.png"));
        var seeded = new ModCreatorDraft
        {
            SavedAtUtc = DateTime.UtcNow.AddMinutes(-2),
            Manifest = new ModManifest { Name = "Earlier Draft", Author = "Eve" },
        };
        seeded.Images["logo.png"] = volatileImg;
        store.Save(seeded);
        var copiedImg = store.Load()!.Images["logo.png"];
        Assert.True(File.Exists(copiedImg));

        var exportPath = Path.Combine(root, "exported.ccpmod");
        var w = new ModCreatorWindow();
        try
        {
            w.Show();
            Assert.True(w.FindControl<Border>("DraftStrip")!.IsVisible);

            // Missing name + author: validation blocks export and leaves draft intact.
            Assert.False(await w.ExportToFileAsync(exportPath, showDialogs: false));
            Assert.False(File.Exists(exportPath));
            Assert.NotNull(store.Offer());
            Assert.True(w.FindControl<Border>("DraftStrip")!.IsVisible);

            // Missing author only: still blocked.
            Field<TextBox>(w, "_txtModName").Text = "Shippable Mod";
            Assert.False(await w.ExportToFileAsync(exportPath, showDialogs: false));
            Assert.False(File.Exists(exportPath));
            Assert.NotNull(store.Offer());

            // Valid name + author: export succeeds, clears draft, hides strip, stamps last-export.
            Field<TextBox>(w, "_txtAuthor").Text = "Eve";
            Assert.True(await w.ExportToFileAsync(exportPath, showDialogs: false));
            Assert.True(File.Exists(exportPath));
            using (var zip = ZipFile.OpenRead(exportPath))
                Assert.NotNull(zip.GetEntry("mod.json"));

            Assert.False(File.Exists(store.DraftPath));
            Assert.Null(store.Offer());
            Assert.False(w.FindControl<Border>("DraftStrip")!.IsVisible);
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.DraftGate.Pending);
            Assert.False(w.DraftGate.ChangedSinceOpen);
            Assert.False(w.IsDraftTimerActive);
        }
        finally
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }

        // Reopen after export: no strip, and stale copied files are pruned on open.
        var after = new ModCreatorWindow();
        try
        {
            after.Show();
            Assert.False(after.FindControl<Border>("DraftStrip")!.IsVisible);
            Assert.False(File.Exists(copiedImg));
        }
        finally
        {
            after.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task EditSignal_OnlyRealValueChangesTriggerDirty_AndPreviewOrExportButtonsStayPassive() => RunAsync((root, _, _) =>
    {
        // Direct signal rules (parity with WPF ModCreatorDraftReviewTests + Avalonia Button hierarchy).
        Assert.True(ModCreatorEditSignal.IsEdit(TextBox.TextChangedEvent, new TextBox()));
        Assert.False(ModCreatorEditSignal.IsEdit(TextBox.TextChangedEvent, new TextBox { IsReadOnly = true }));

        Assert.True(ModCreatorEditSignal.IsEdit(ToggleButton.IsCheckedChangedEvent, new CheckBox()));
        Assert.True(ModCreatorEditSignal.IsEdit(ToggleButton.IsCheckedChangedEvent, new RadioButton()));
        Assert.False(ModCreatorEditSignal.IsEdit(ToggleButton.IsCheckedChangedEvent, new ToggleButton()));

        Assert.True(ModCreatorEditSignal.IsEdit(SelectingItemsControl.SelectionChangedEvent, new ComboBox(), 1));
        Assert.False(ModCreatorEditSignal.IsEdit(SelectingItemsControl.SelectionChangedEvent, new ComboBox(), 0));
        Assert.False(ModCreatorEditSignal.IsEdit(SelectingItemsControl.SelectionChangedEvent, new ListBox(), 1));

        Assert.True(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new Button { Content = "Attach mp3" }));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new RepeatButton()));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new ToggleButton()));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new CheckBox()));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new HyperlinkButton()));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new SafeHyperlinkButton()));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new Button { Content = "▶" }));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new Button { Content = "⏹" }));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new Button { Content = new IconGlyph { Kind = IconKind.Play } }));
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, new Button { Content = new IconGlyph { Kind = IconKind.Stop } }));

        var passive = new Button { Content = "Export list" };
        ModCreatorEditSignal.MarkPassive(passive);
        Assert.False(ModCreatorEditSignal.IsEdit(Button.ClickEvent, passive));

        var passiveSearch = new TextBox();
        ModCreatorEditSignal.MarkPassive(passiveSearch);
        Assert.False(ModCreatorEditSignal.IsEdit(TextBox.TextChangedEvent, passiveSearch));

        // Live window check: clicking an IconGlyph play preview button inside ContentScroll never marks dirty.
        var w = new ModCreatorWindow();
        try
        {
            w.Show();
            var contentPanel = w.FindControl<StackPanel>("ContentPanel")!;
            var previewBtn = new Button { Content = new IconGlyph { Kind = IconKind.Play, Size = 12 } };
            contentPanel.Children.Add(previewBtn);
            Click(previewBtn);
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.IsDraftTimerActive);

            // Clicking a sidebar button (outside ContentScroll) never marks dirty either.
            var sidebarBtn = w.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Tag, "theme"));
            Click(sidebarBtn);
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.IsDraftTimerActive);
        }
        finally
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }

        return Task.CompletedTask;
    });

    [Fact]
    public Task TeardownAndPanic_DisposesTimerCancelsAnimationsAndLeavesNoLeakedWrites() => RunAsync((_, storeDir, volatileDir) =>
    {
        var store = new ModCreatorDraftStore(storeDir, volatileDir);
        store.Save(new ModCreatorDraft
        {
            SavedAtUtc = DateTime.UtcNow,
            Manifest = new ModManifest { Name = "Motion Draft", Author = "Frank" },
        });

        CoreSettings.Current.MotionLevel = MotionLevel.Full;
        var w = new ModCreatorWindow();
        try
        {
            w.Show();
            // Dismiss offer so edits arm the debounce timer; under Full motion the hide animation is active.
            var strip = w.FindControl<Border>("DraftStrip")!;
            Click(w.FindControl<Button>("BtnDraftDiscard")!);
            Assert.True(w.HasDraftTimer);
            Assert.True(w.HasDraftStripAnimation);
            Assert.True(strip.IsVisible);

            Field<TextBox>(w, "_txtModName").Text = "Before Panic";
            Assert.True(w.IsDraftTimerActive);

            // Panic stops the pending autosave timer, cancels any active strip animation, and snaps the strip hidden.
            ModCreatorWindow.StopPreviewsForPanic();
            Assert.False(w.IsDraftTimerActive);
            Assert.False(w.HasDraftStripAnimation);
            Assert.False(strip.IsVisible);
            Assert.False(strip.IsHitTestVisible);
            Assert.Equal(0, strip.Opacity);

            // Re-arm timer, then close: OnClosing flushes once, OnClosed disposes timer cleanly.
            Field<TextBox>(w, "_txtModName").Text = "Final Before Close";
            Assert.True(w.IsDraftTimerActive);
        }
        finally
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.False(w.HasDraftTimer);
        Assert.False(w.IsDraftTimerActive);
        Assert.False(w.HasDraftStripAnimation);
        Assert.Equal("Final Before Close", store.Offer()!.Manifest!.Name);

        // Calling the tick handler after close is a safe no-op and never writes over disk.
        store.Discard();
        w.TriggerDraftAutosaveForTest();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(store.Load());

        return Task.CompletedTask;
    });

    [Fact]
    public Task NoEdit_WritesNoDraftOnClose() => RunAsync((_, storeDir, volatileDir) =>
    {
        var store = new ModCreatorDraftStore(storeDir, volatileDir);
        var w = new ModCreatorWindow();
        try
        {
            w.Show();
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.DraftGate.ChangedSinceOpen);
        }
        finally
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.False(File.Exists(store.DraftPath));
        return Task.CompletedTask;
    });

    [Fact]
    public Task RemoveRowButton_MarksDraftDirtyAndPersistsDeletionAcrossReopen() => RunAsync((_, _, _) =>
    {
        var first = new ModCreatorWindow();
        try
        {
            first.Show();
            Field<TextBox>(first, "_txtModName").Text = "Trimmed Mod";
            Call(first, "AddReplacementRow", "Flash Images", "Neon Flashes");
            Call(first, "AddReplacementRow", "Keep Me", "Kept");
        }
        finally
        {
            first.Close();
            Dispatcher.UIThread.RunJobs();
        }

        var second = new ModCreatorWindow();
        try
        {
            second.Show();
            Click(second.FindControl<Button>("BtnDraftRestore")!);
            Dispatcher.UIThread.RunJobs();
            Assert.False(second.DraftGate.Dirty);
            Assert.Equal(2, second.BuildManifestFromForm().TextReplacements!.Count);

            var replacementsPanel = Field<StackPanel>(second, "_replacementsPanel");
            var firstRow = (Grid)replacementsPanel.Children[0];
            var delBtn = firstRow.Children.OfType<Button>().Single();
            Click(delBtn);

            Assert.True(second.DraftGate.Dirty);
            Assert.True(second.IsDraftTimerActive);
            var afterDelete = second.BuildManifestFromForm().TextReplacements!;
            Assert.Single(afterDelete);
            Assert.Equal("Kept", afterDelete["Keep Me"]);
        }
        finally
        {
            second.Close();
            Dispatcher.UIThread.RunJobs();
        }

        var third = new ModCreatorWindow();
        try
        {
            third.Show();
            Click(third.FindControl<Button>("BtnDraftRestore")!);
            Dispatcher.UIThread.RunJobs();
            var persisted = third.BuildManifestFromForm().TextReplacements!;
            Assert.Single(persisted);
            Assert.False(persisted.ContainsKey("Flash Images"));
            Assert.Equal("Kept", persisted["Keep Me"]);
        }
        finally
        {
            third.Close();
            Dispatcher.UIThread.RunJobs();
        }

        return Task.CompletedTask;
    });

    [Fact]
    public Task PassiveControls_GuideLinkCancelledArtFramingAndCatalogSearch_DoNotMarkDirty() => RunAsync(async (_, _, _) =>
    {
        var framingAsset = Path.Combine(AppContext.BaseDirectory, "Assets", "framing-adam7.png");
        var w = new ModCreatorWindow();
        try
        {
            w.Show();
            await (Task)Call(w, "SetImageSlot", "features/fyp.png", framingAsset, false)!;
            w.TriggerDraftAutosaveForTest();
            await w.WaitPendingDraftSaveForTestAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.IsDraftTimerActive);

            // ModdingGuideLink (SafeHyperlinkButton) is passive.
            var guideLink = w.GetLogicalDescendants().OfType<SafeHyperlinkButton>()
                .Single(b => b.Name == "ModdingGuideLink");
            guideLink.LaunchLink = (_, _) => Task.FromResult(true);
            Click(guideLink);
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.IsDraftTimerActive);

            // Clicking an Art Framing button and cancelling the dialog stays passive.
            var frameBtn = Field<Dictionary<string, Button>>(w, "_frameButtons")["features/fyp.png"];
            Assert.True(frameBtn.IsVisible);
            Click(frameBtn);
            var dialog = Assert.Single(w.OwnedWindows);
            Dispatcher.UIThread.RunJobs();
            Click(dialog.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, Loc.Get("btn_cancel"))));
            Dispatcher.UIThread.RunJobs();
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.IsDraftTimerActive);

            // Typing into the Original Texts catalog search box stays passive.
            var searchBox = w.GetLogicalDescendants().OfType<TextBox>()
                .Single(tb => tb.PlaceholderText == Loc.Get("mod_text_search"));
            searchBox.Text = "Flash";
            Dispatcher.UIThread.RunJobs();
            Assert.False(w.DraftGate.Dirty);
            Assert.False(w.IsDraftTimerActive);
        }
        finally
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }
    });

    [Fact]
    public Task ApplyDraft_IgnoresTraversalSideDir_AndResetFormClearsSideDir() => RunAsync((root, storeDir, volatileDir) =>
    {
        var escapeClip = Path.Combine(root, "escape", "resources", "sounds", "event_audio", "greeting.mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(escapeClip)!);
        File.WriteAllText(escapeClip, "escape-bytes");

        var store = new ModCreatorDraftStore(storeDir, volatileDir);
        var w = new ModCreatorWindow();
        try
        {
            w.Show();

            Call(w, "ApplyDraft", new ModCreatorDraft
            {
                Manifest = new ModManifest { Name = "Traversal" },
                SideDir = "../escape",
            }, store);
            Assert.Null(Field<string?>(w, "_draftSideDir"));
            var verifyOut = Path.Combine(root, "verify-escape");
            Call(w, "WriteEventAudioTo", verifyOut);
            Assert.False(File.Exists(Path.Combine(verifyOut, "sounds", "event_audio", "greeting.mp3")));

            Call(w, "ApplyDraft", new ModCreatorDraft
            {
                Manifest = new ModManifest { Name = "NestedSlash" },
                SideDir = "side-a/b",
            }, store);
            Assert.Null(Field<string?>(w, "_draftSideDir"));

            Call(w, "ApplyDraft", new ModCreatorDraft
            {
                Manifest = new ModManifest { Name = "NestedBackslash" },
                SideDir = @"side-a\b",
            }, store);
            Assert.Null(Field<string?>(w, "_draftSideDir"));

            Call(w, "ApplyDraft", new ModCreatorDraft
            {
                Manifest = new ModManifest { Name = "ValidSide" },
                SideDir = "side-valid123",
            }, store);
            Assert.Equal("side-valid123", Field<string?>(w, "_draftSideDir"));

            Call(w, "ResetForm");
            Assert.Null(Field<string?>(w, "_draftSideDir"));
        }
        finally
        {
            w.Close();
            Dispatcher.UIThread.RunJobs();
        }

        return Task.CompletedTask;
    });

    [Fact]
    public void RenderProofRendering_SkipsDefaultDraftStoreAndSubscriptions()
    {
        AvaloniaTestDispatcher.Run(() =>
        {
            var prevFactory = ModCreatorWindow.DraftStoreFactory;
            var prevRendering = global::ConditioningControlPanel.Avalonia.RenderProof.Rendering;
            var defaultRoot = ModCreatorWindow.DefaultDraftStoreRoot;
            var rootExisted = Directory.Exists(defaultRoot);
            var sentinelDir = Path.Combine(defaultRoot, "files");
            var sentinelFile = Path.Combine(sentinelDir, "renderproof-sentinel.txt");
            Directory.CreateDirectory(sentinelDir);
            File.WriteAllText(sentinelFile, "keep");

            ModCreatorWindow? w = null;
            try
            {
                ModCreatorWindow.DraftStoreFactory = null;
                global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = true;
                w = new ModCreatorWindow();
                w.Show();

                Assert.Null(Field<object?>(w, "_draftStore"));
                Assert.Null(Field<IDisposable?>(w, "_draftTextSub"));
                Assert.False(w.HasDraftTimer);
                Assert.False(w.FindControl<Border>("DraftStrip")!.IsVisible);
                Assert.True(File.Exists(sentinelFile));
            }
            finally
            {
                w?.Close();
                Dispatcher.UIThread.RunJobs();
                global::ConditioningControlPanel.Avalonia.RenderProof.Rendering = prevRendering;
                ModCreatorWindow.DraftStoreFactory = prevFactory;
                if (File.Exists(sentinelFile)) File.Delete(sentinelFile);
                if (!rootExisted && Directory.Exists(defaultRoot))
                    Directory.Delete(defaultRoot, recursive: true);
            }
        });
    }
}
