using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit e10 part A, Mod Creator part 1 against WPF 7.4.5: the DarkTextBox measure, the Aero2 look of the
/// code-built buttons, the play/stop sizes, the slot hint art, the two image dialogs, the file picker filters,
/// the video link boxes, the original-text browser and the UI Art copy. Stills of each section go to
/// CCP_TEST_EVIDENCE_DIR.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ModCreatorPart1LookTests
{
    private readonly ITestOutputHelper _out;
    public ModCreatorPart1LookTests(ITestOutputHelper output) => _out = output;

    private static object? Call(ModCreatorWindow w, string method, params object?[] args) =>
        typeof(ModCreatorWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w, args);
    private static T Field<T>(ModCreatorWindow w, string name) =>
        (T)typeof(ModCreatorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(w)!;
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static string Label(Button b) => b.Content as string ?? (b.Content as TextBlock)?.Text ?? "";

    private static Task Run(Func<ModCreatorWindow, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        var dir = Path.Combine(Path.GetTempPath(), "ccp-creator-look-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var w = new ModCreatorWindow();
        try { await body(w, dir); }
        finally { w.Close(); Dispatcher.UIThread.RunJobs(); Directory.Delete(dir, true); }
    });

    private static StackPanel Section(ModCreatorWindow w, string key)
    {
        Call(w, "NavigateToSection", key);
        Dispatcher.UIThread.RunJobs();
        return (StackPanel)Field<Dictionary<string, Border>>(w, "_sectionPanels")[key].Child!;
    }

    private static void Layout(Window w)
    {
        for (var i = 0; i < 3; i++) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Save(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        Layout(w);
        HeadlessRendering.RenderLiveTree(w);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static ControlTheme AppTheme(string key) => (ControlTheme)Application.Current!.FindResource(key)!;

    // ── item 4 ──────────────────────────────────────────────────────────────────────────────────
    /// <summary>WPF's DarkTextBox has no MinHeight and pads its text twice (Border + text view): measured
    /// headless on WPF, 8,5 at 13 px = 39.3, the 6,4 rows at 12 px = 34.0, the 4,2 slot names at 11 px = 24.6.</summary>
    [Fact]
    public Task DarkTextBoxesSizeToTheirTextWithWpfsDoublePadding() => Run((w, _) =>
    {
        w.Show();
        void Check(TextBox box)
        {
            Assert.Equal(0, box.MinHeight);
            var viewer = box.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "PART_ScrollViewer");
            Assert.Equal(box.Padding, viewer.Margin);
            var expected = box.BorderThickness.Top + box.BorderThickness.Bottom + 2 * (box.Padding.Top + box.Padding.Bottom) + viewer.Bounds.Height;
            Assert.Equal(expected, box.Bounds.Height, 1);
        }
        var phrases = Section(w, "phrases");
        phrases.GetLogicalDescendants().OfType<Expander>().First().IsExpanded = true;
        Call(w, "AddPhraseRow", Field<Dictionary<string, List<string>>>(w, "_phraseData").Keys.First(), "a phrase");
        Layout(w);
        var phraseBox = phrases.GetLogicalDescendants().OfType<TextBox>().First(b => b.Text == "a phrase");
        Check(phraseBox);
        var phraseHeight = phraseBox.Bounds.Height;
        var info = Section(w, "info");
        Layout(w);
        var plain = info.Children.OfType<TextBox>().First();
        Check(plain);
        Section(w, "achievements");
        Layout(w);
        var nameBox = Field<Dictionary<string, TextBox>>(w, "_imageNameBoxes").Values.First(b => b.IsEffectivelyVisible);
        Check(nameBox);
        _out.WriteLine($"heights: 8,5@13 {plain.Bounds.Height:0.0} (WPF 39.3); 6,4@12 {phraseHeight:0.0} (WPF 34.0); 4,2@11 {nameBox.Bounds.Height:0.0} (WPF 24.6)");
        Assert.True(phraseHeight < plain.Bounds.Height);
        Assert.True(nameBox.Bounds.Height < phraseHeight);
        return Task.CompletedTask;
    });

    // ── items 5 and 7 ───────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task CodeBuiltButtonsWearAero2OrWpfsOwnStyle() => Run(async (w, dir) =>
    {
        var aero = AppTheme("Aero2Button");
        var secondary = (ControlTheme)w.FindResource("SecondaryButton")!;
        // Sidebar (WPF :293-305): every one.
        var sidebar = Field<Dictionary<string, Button>>(w, "_sidebarButtons");
        Assert.All(sidebar.Values, b => Assert.Same(aero, b.Theme));

        var avatars = Section(w, "avatars");
        var addSet = avatars.Children.OfType<Button>().Single(b => Label(b) == "+ Add Custom Avatar Set");
        Assert.Same(aero, addSet.Theme);
        Click(addSet);
        var removeSet = avatars.GetLogicalDescendants().OfType<Button>().Single(b => b.Content is IconLabel);
        Assert.Same(aero, removeSet.Theme);

        var audio = Section(w, "audio");
        var voiceFile = Path.Combine(dir, "COMPLY.mp3");
        File.WriteAllBytes(voiceFile, new byte[16]);
        Call(w, "AddVoiceLineRow", voiceFile);
        foreach (var b in audio.GetLogicalDescendants().OfType<Button>())
            Assert.Same(aero, b.Theme);
        var voicePlay = audio.GetLogicalDescendants().OfType<Button>()
            .Single(b => b.Content is IconGlyph { Kind: IconKind.Play } && b.Width == 24);
        Assert.Equal(10, ((IconGlyph)voicePlay.Content!).Size);           // WPF :1201-1210 FontSize 10
        var slotPlay = audio.GetLogicalDescendants().OfType<Button>()
            .First(b => b.Content is IconGlyph { Kind: IconKind.Play } && b.Width == 28);
        Assert.Equal(12, ((IconGlyph)slotPlay.Content!).Size);            // WPF :1077-1088 FontSize 12
        Assert.Equal("Play preview", ToolTip.GetTip(slotPlay));
        Assert.Null(ToolTip.GetTip(voicePlay));                             // WPF sets none on a voice line

        var browser = Section(w, "browser");
        var addLink = browser.Children.OfType<Button>().Single(b => Label(b) == "+ Add Video Link");
        Assert.Same(aero, addLink.Theme);
        Click(addLink);
        Assert.All(browser.GetLogicalDescendants().OfType<Button>().Where(b => b is not global::Avalonia.Controls.Primitives.ToggleButton), b => Assert.Same(aero, b.Theme));

        var phrases = Section(w, "phrases");
        Assert.All(phrases.GetLogicalDescendants().OfType<Button>().Where(b => Label(b).StartsWith("+")), b => Assert.Same(secondary, b.Theme));
        Call(w, "AddPhraseRow", Field<Dictionary<string, List<string>>>(w, "_phraseData").Keys.First(), "x");
        var phraseDel = phrases.GetLogicalDescendants().OfType<Button>().Single(b => b.Content is IconGlyph);
        Assert.Same(aero, phraseDel.Theme);
        Assert.Equal(12, ((IconGlyph)phraseDel.Content!).Size);

        var replacements = Section(w, "replacements");
        Call(w, "AddReplacementRow", "from", "to");
        var replaceDel = replacements.GetLogicalDescendants().OfType<Button>().Single(b => b.Content is IconGlyph { Kind: IconKind.Dismiss });
        Assert.Same(aero, replaceDel.Theme);

        var advanced = Section(w, "advanced");
        Click(advanced.GetLogicalDescendants().OfType<Button>().First(b => Label(b) == "+ Add boost tooltip"));
        var advDel = advanced.GetLogicalDescendants().OfType<Button>().First(b => b.Content is IconGlyph { Kind: IconKind.Dismiss });
        Assert.Same(aero, advDel.Theme);
        Assert.Equal(12, ((IconGlyph)advDel.Content!).Size);                // the same WPF x at 16 as the phrase row

        var pools = Section(w, "pools");
        foreach (var add in pools.GetLogicalDescendants().OfType<Button>().Where(b => b.Theme == secondary).ToList())
            Click(add);
        var poolRemoves = pools.GetLogicalDescendants().OfType<Button>().Where(b => b.Content is IconGlyph { Kind: IconKind.Dismiss }).ToList();
        Assert.NotEmpty(poolRemoves);
        Assert.All(poolRemoves, b => Assert.Same(aero, b.Theme));

        var imageClear = Field<Dictionary<string, (Button Clear, TextBlock Plus, Image Hint)>>(w, "_imageSlotParts").Values.First().Clear;
        Assert.Same(aero, imageClear.Theme);
        await Task.CompletedTask;
    });

    [Fact]
    public Task StopGlyphTakesTheButtonsOwnSize() => Run((w, dir) =>
    {
        var voiceFile = Path.Combine(dir, "COMPLY.mp3");
        File.WriteAllBytes(voiceFile, new byte[16]);
        var audio = Section(w, "audio");
        Call(w, "AddVoiceLineRow", voiceFile);
        var voicePlay = audio.GetLogicalDescendants().OfType<Button>().Single(b => b.Content is IconGlyph { Kind: IconKind.Play } && b.Width == 24);
        // The stop look only: WPF puts "⏹" in at the button's FontSize and red.
        typeof(ModCreatorWindow).GetField("_activePlayButton", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(w, voicePlay);
        voicePlay.Content = new IconGlyph { Kind = IconKind.Stop, Size = voicePlay.FontSize };
        Call(w, "StopAudioPreview");
        Assert.Equal(10, ((IconGlyph)voicePlay.Content!).Size);
        Assert.Equal(IconKind.Play, ((IconGlyph)voicePlay.Content!).Kind);
        return Task.CompletedTask;
    });

    // ── item 9 ──────────────────────────────────────────────────────────────────────────────────
    /// <summary>WPF dims the embedded original behind every slot (ModResourceResolver, :1832-1837). Every slot key
    /// both heads ship resolves here too; the one key neither ships (intake/pass_card.png, WPF's is
    /// pass_card_default.png) stays empty on both.</summary>
    [Fact]
    public Task EverySlotShowsItsDimmedOriginal() => Run((w, _) =>
    {
        var parts = Field<Dictionary<string, (Button Clear, TextBlock Plus, Image Hint)>>(w, "_imageSlotParts");
        var empty = parts.Where(p => p.Value.Hint.Source == null).Select(p => p.Key).OrderBy(k => k).ToArray();
        Assert.Equal(new[] { "intake/pass_card.png", "preview" }, empty);
        Assert.All(parts.Values, p => Assert.Equal(0.2, p.Hint.Opacity));
        Assert.True(parts.Count > 100);
        return Task.CompletedTask;
    });

    // ── items 10 and 11 ─────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task ImageDialogsSayWhatWpfSays() => Run(async (w, dir) =>
    {
        w.Show();
        const string key = "nav/door_home.png";
        var image = Path.Combine(dir, "home.png");
        using (var bitmap = new WriteableBitmap(new PixelSize(6, 3), new Vector(96, 96))) bitmap.Save(image);
        foreach (var name in new[] { "home.jpg", "home" })
        {
            var wrong = Path.Combine(dir, name);
            File.Copy(image, wrong, true);
            var pick = (Task)Call(w, "SetImageSlot", key, wrong, true)!;
            var dialog = w.OwnedWindows.OfType<MessageDialog>().Single();
            Assert.Equal(ModImageSlotRules.DescribeExtensionMismatch(key, wrong), dialog.FindControl<TextBlock>("TxtMessage")!.Text);
            Assert.Equal("Wrong file type", dialog.Title);
            Click(dialog.FindControl<Button>("BtnOk")!); await pick;
        }
        Assert.StartsWith("\"home\" has no file extension.", ModImageSlotRules.DescribeExtensionMismatch(key, Path.Combine(dir, "home")));
        var large = Path.Combine(dir, "large.png"); File.Copy(image, large);
        using (var file = File.OpenWrite(large)) file.SetLength(ModImageSlotRules.WarnFileSizeBytes + 1);
        var bigPick = (Task)Call(w, "SetImageSlot", key, large, true)!;
        var ask = w.OwnedWindows.OfType<MessageDialog>().Single();
        Assert.Equal("\"large.png\" is 4.0 MB.\n\nLarge art bloats your .ccpmod and costs memory every time the app decodes it. " +
                     "Most of these slots are 1376x768 or smaller, which is well under 4 MB as a PNG.\n\nUse it anyway?",
            ask.FindControl<TextBlock>("TxtMessage")!.Text);
        Assert.Equal("Large image", ask.Title);
        Click(ask.FindControl<Button>("BtnCancel")!); await bigPick;
    });

    // ── item 12 ─────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void PickerFiltersAreWpfs()
    {
        var all = OperatingSystem.IsWindows() ? "*.*" : "*";
        var audio = ModCreatorWindow.PickerFilters("Select voice line audio files", new[] { "*.mp3", "*.wav", "*.ogg", "*.flac" }, "Audio Files", true);
        Assert.Equal(new[] { "Audio Files", "All Files" }, audio.Select(f => f.Name).ToArray());
        Assert.Equal(new[] { "*.mp3", "*.wav", "*.ogg", "*.flac" }, audio[0].Patterns);
        Assert.Equal(new[] { all }, audio[1].Patterns);
        var mod = ModCreatorWindow.PickerFilters("Load Mod Package", new[] { "*.ccpmod" }, "CCP Mod Files (*.ccpmod)", true);
        Assert.Equal(new[] { "CCP Mod Files (*.ccpmod)", "All Files" }, mod.Select(f => f.Name).ToArray());
        // Other partials' callers keep a single filter named after the title until their own lane ports them.
        Assert.Equal(new[] { "Pick" }, ModCreatorWindow.PickerFilters("Pick", new[] { "*.mp3" }, null, false).Select(f => f.Name).ToArray());
        var src = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "CCP.Avalonia", "Views", "Windows", "ModCreatorWindow.axaml.cs"));
        Assert.Contains("PickFilesAsync(\"Select voice line audio files\", AudioPatterns, multiple: true, \"Audio Files\", allFiles: true)", src);
        Assert.Contains("PickFilesAsync($\"Select audio for {displayName}\", AudioPatterns, multiple: false, \"Audio Files\", allFiles: true)", src);
        Assert.Contains("$\"{ext.TrimStart('.').ToUpperInvariant()} Files\"", src);
        Assert.Contains("\"CCP Mod Files (*.ccpmod)\", allFiles: true", src);
        Assert.Contains("new FilePickerFileType(\"CCP Mod Files (*.ccpmod)\")", src);
    }

    // ── item 13 ─────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task VideoLinkBoxesSizeToTheirText() => Run((w, _) =>
    {
        var browser = Section(w, "browser");
        Call(w, "AddVideoLinkRow", "Name", "https://example.invalid/v");
        var row = browser.GetLogicalDescendants().OfType<Grid>().Single(g => g.Children.OfType<TextBox>().Any(t => Equals(t.Tag, "VideoUrl")));
        Assert.All(row.Children.OfType<TextBox>(), t => Assert.Equal(global::Avalonia.Layout.HorizontalAlignment.Left, t.HorizontalAlignment));
        return Task.CompletedTask;
    });

    // ── items 15-21 ─────────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task OriginalTextBrowserLooksAsWpf() => Run((w, _) =>
    {
        var loc = LocalizationManager.Instance; var previous = loc.CurrentLanguage;
        loc.SetLanguage("en");
        try
        {
            w.Show();
            var section = Section(w, "replacements");
            var list = section.GetLogicalDescendants().OfType<ListBox>().Single();
            var browser = (StackPanel)list.Parent!;
            Assert.Equal(0, browser.Spacing);
            var title = (TextBlock)browser.Children[0];
            var total = ModTextCatalog.Build().Count;
            Assert.Equal($"Original texts ({total})", title.Text);
            Assert.Equal(13, title.FontSize);
            Assert.Equal(new Thickness(0, 2, 0, 8), ((TextBlock)browser.Children[1]).Margin);
            var bar = (Grid)browser.Children[2];
            Assert.Equal(new Thickness(0, 0, 0, 6), bar.Margin);
            var search = bar.Children.OfType<TextBox>().Single();
            Assert.Same(w.FindResource("DarkTextBox"), search.Theme);
            Assert.Equal(12, search.FontSize);
            Assert.Equal(new Thickness(6, 4, 6, 4), search.Padding);
            var export = bar.Children.OfType<Button>().Single();
            Assert.Same(w.FindResource("SecondaryButton"), export.Theme);
            Assert.Equal(new Thickness(10, 4, 10, 4), export.Padding);
            Assert.Equal("Save every original text as a .txt file for modders", ToolTip.GetTip(export));
            Assert.Equal("Export list", export.Content);
            Assert.Equal(240, list.Height);
            Assert.Equal(Color.Parse("#1A1A2E"), ((ISolidColorBrush)list.Background!).Color);
            Assert.Equal(new Thickness(0), list.BorderThickness);

            var header = list.Items.OfType<ListBoxItem>().First();
            var headerText = (TextBlock)header.Content!;
            Assert.Equal(Color.Parse("#FF69B4"), ((ISolidColorBrush)headerText.Foreground!).Color);
            Assert.Equal(FontWeight.Bold, headerText.FontWeight);
            Assert.Equal(12, headerText.FontSize);
            Assert.Equal(new Thickness(2, 8, 0, 2), headerText.Margin);
            Assert.Equal(1, header.Opacity);
            var item = list.Items.OfType<ListBoxItem>().First(i => i.Tag is ModTextEntry);
            var entry = (ModTextEntry)item.Tag!;
            var line = (Grid)item.Content!;
            Assert.Equal(entry.Text, ToolTip.GetTip(line));
            var text = line.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 0);
            var source = line.Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 1);
            Assert.Equal((entry.Text, 12d, TextTrimming.CharacterEllipsis), (text.Text, text.FontSize, text.TextTrimming));
            Assert.Equal(entry.Source, source.Text);
            Assert.Equal((10.5, new Thickness(10, 0, 4, 0)), (source.FontSize, source.Margin));
            Assert.Equal(Color.Parse("#9A9AB8"), ((ISolidColorBrush)source.Foreground!).Color);

            search.Text = "basic bimbo";
            Dispatcher.UIThread.RunJobs();
            var shown = ModTextCatalog.Search(ModTextCatalog.Build(), "basic bimbo").Count;
            Assert.Equal($"Original texts ({shown} of {total})", title.Text);
            search.Text = "";
            Dispatcher.UIThread.RunJobs();
            Save(w, "z22-textlist.png");
        }
        finally { loc.SetLanguage(previous); }
        return Task.CompletedTask;
    });

    [Fact]
    public void ExportErrorReadsAsWpfInEnglish()
    {
        var loc = LocalizationManager.Instance; var previous = loc.CurrentLanguage;
        try
        {
            loc.SetLanguage("en");
            Assert.Equal("Could not save the list: ", Loc.Get("mod_text_export_error"));
            Assert.Equal("Export list", Loc.Get("mod_text_export"));
            var src = File.ReadAllText(Path.Combine(ConditioningControlPanel.Tests.SourceRoots.RepoRoot, "CCP.Avalonia", "Views", "Windows", "ModCreatorWindow.TextList.cs"));
            Assert.Contains("Title = \"Export original texts\"", src);
            Assert.Contains("new FilePickerFileType(\"Text files (*.txt)\")", src);
        }
        finally { loc.SetLanguage(previous); }
    }

    // ── item 22 ─────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task UiArtCopyIsWpfsInEnglish() => Run((w, _) =>
    {
        var loc = LocalizationManager.Instance; var previous = loc.CurrentLanguage;
        loc.SetLanguage("en");
        try
        {
            var fresh = new ModCreatorWindow();
            try
            {
                var section = Section(fresh, "uiart");
                var descriptions = section.Children.OfType<TextBlock>().Where(t => t.FontSize == 12 && t.MaxWidth == 600).Select(t => t.Text).ToArray();
                Assert.Equal(5, descriptions.Length);
                Assert.StartsWith("The rest of the app's artwork: the nav rail doors,", descriptions[0]);
                Assert.Contains("\n\nSlots that get cropped to fit a chip, card or banner show a \"Frame\" button", descriptions[0]);
                Assert.EndsWith("so one file can be framed differently for each surface it paints and you keep your original.", descriptions[0]);
                Assert.Equal("The eight room icons down the left rail. Square transparent PNGs -- 64x64 is the shipped size, 128x128 supplies a crisper HiDPI version. Anything opaque or non-square will letterbox inside the rail button.", descriptions[1]);
                Assert.StartsWith("Hero and card art on the Play door.", descriptions[2]);
                Assert.EndsWith("the path is the compatibility surface, not the room.", descriptions[2]);
                Assert.StartsWith("Dashboard tiles, Velvet Vault faces and the premium quick-launch rail chips.", descriptions[3]);
                Assert.StartsWith("The three session-complete celebration cards", descriptions[4]);
                Assert.DoesNotContain(Loc.Get("mod_art_frame_intro"), descriptions);
                Assert.Equal(8, section.Children.OfType<WrapPanel>().First().Children.Count);
                Assert.Equal("Packed as resources/nav/door_home.png  (overrides Resources/nav/door_home.png)",
                    ToolTip.GetTip(section.Children.OfType<WrapPanel>().First().Children[0]));
            }
            finally { fresh.Close(); }
        }
        finally { loc.SetLanguage(previous); }
        return Task.CompletedTask;
    });

    // ── stills ──────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task SectionStills() => Run((w, dir) =>
    {
        w.Width = 1100; w.Height = 750;
        w.Show();
        Section(w, "messages");
        Save(w, "z22-messages.png");
        var phrases = Section(w, "phrases");
        var cat = Field<Dictionary<string, List<string>>>(w, "_phraseData").Keys.First();
        Call(w, "AddPhraseRow", cat, "Good girls click the bubble");
        Call(w, "AddPhraseRow", cat, "Sink a little deeper");
        phrases.GetLogicalDescendants().OfType<Expander>().First().IsExpanded = true;
        Save(w, "z22-phrases.png");
        Section(w, "replacements");
        Call(w, "AddReplacementRow", "BASIC BIMBO", "BASIC DOLL");
        Save(w, "z22-replacements.png");
        Section(w, "audio");
        var voiceFile = Path.Combine(dir, "COMPLY.mp3");
        File.WriteAllBytes(voiceFile, new byte[16]);
        Call(w, "AddVoiceLineRow", voiceFile);
        Save(w, "z22-audio.png");
        Section(w, "browser");
        Call(w, "AddVideoLinkRow", "Trance clip", "https://example.invalid/watch");
        Save(w, "z22-browser.png");
        Section(w, "uiart");
        Save(w, "z22-uiart.png");
        Section(w, "achievements");
        Save(w, "z22-achievements.png");
        Section(w, "pools");
        Save(w, "z22-pools.png");
        return Task.CompletedTask;
    });
}
