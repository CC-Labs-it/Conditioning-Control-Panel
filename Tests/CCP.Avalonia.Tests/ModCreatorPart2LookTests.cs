using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CCP.Avalonia.Testing;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using Xunit;
using IconKind = FluentIcons.Common.Symbol;

namespace CCP.Avalonia.Tests;

/// <summary>
/// Audit e11 lane z23, Mod Creator part 2 against WPF 7.4.5: the Animated Emotes UI layer
/// (ModCreatorWindow.Emotes.cs:55-380), the Mantras rows (Mantras.cs:71-450, 570-576) and the Event Audio
/// rows (EventAudio.cs:40-359). English is WPF's literal text character for character; the typographic
/// marks stay Fluent icons (decision 2026-10-10). Stills go to CCP_TEST_EVIDENCE_DIR.
/// </summary>
[Collection(RunsAloneCollection.Name)]
public sealed class ModCreatorPart2LookTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static object? Call(ModCreatorWindow w, string method, params object?[] args) =>
        typeof(ModCreatorWindow).GetMethod(method, Flags)!.Invoke(w, args);
    private static object? CallStatic(string method, params object?[] args) =>
        typeof(ModCreatorWindow).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, args);
    private static T Field<T>(ModCreatorWindow w, string name) =>
        (T)typeof(ModCreatorWindow).GetField(name, Flags)!.GetValue(w)!;
    private static T Member<T>(object o, string name) => (T)o.GetType().GetField(name)!.GetValue(o)!;
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static Color Rgb(IBrush? b) => ((ISolidColorBrush)b!).Color;
    private static ControlTheme AppTheme(string key) => (ControlTheme)Application.Current!.FindResource(key)!;

    private static Task Run(Func<ModCreatorWindow, string, Task> body) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        LifecycleTestPump.Setup();
        LocalizationManager.Instance.SetLanguage("en");
        var dir = Path.Combine(Path.GetTempPath(), "ccp-creator-z23-" + Guid.NewGuid().ToString("N"));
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

    private static void Save(Window w, string name)
    {
        if (Environment.GetEnvironmentVariable("CCP_TEST_EVIDENCE_DIR") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        for (var i = 0; i < 3; i++) { w.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
        HeadlessRendering.RenderLiveTree(w);
        using var frame = w.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name));
    }

    private static string Lines(TextBlock t) =>
        string.Concat(t.Inlines!.Select(i => i switch { Run r => r.Text, LineBreak => "\n", _ => "" }));

    private static string EmoteSet(string root, string name, string map)
    {
        var dir = Path.Combine(root, name); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "emotes.json"), map);
        File.WriteAllText(Path.Combine(dir, "idle.gif"), "clip");
        return dir;
    }

    // ── Emotes items 1, 2, 5-9 ──────────────────────────────────────────────────────────────────
    [Fact]
    public Task EmoteSectionAndRowAreBuiltAsWpf() => Run((w, _) =>
    {
        var secondary = (ControlTheme)w.FindResource("SecondaryButton")!;
        var section = Section(w, "emotes");
        Assert.Equal(
            "Import a PREPARED emote set folder: transparent GIF clips plus an emotes.json map, " +
            "and an optional clip_timing.json for talk timing. Sprites are produced by an external " +
            "pipeline, not this editor -- the folder layout is documented in MODDING.md. Each set " +
            "replaces the static avatar of one avatar set number (1-7) with animated clips: a " +
            "weighted idle rotation, talking clips synced to voicelines, and reaction emotes.",
            section.Children.OfType<TextBlock>().ElementAt(1).Text);
        var add = section.Children.OfType<Button>().Single();
        Assert.Equal("+ Add Emote Set", add.Content);
        Assert.Same(secondary, add.Theme);
        Assert.Equal(new Thickness(10, 4, 10, 4), add.Padding);
        Assert.Equal(new Thickness(0, 6, 0, 0), add.Margin);
        Assert.Equal(HorizontalAlignment.Left, add.HorizontalAlignment);

        Click(add);
        var row = Field<IList>(w, "_emoteRows")[0]!;
        var combo = Member<ComboBox>(row, "Set");
        Assert.Equal(70, combo.Width);
        Assert.Equal(new Thickness(0, 0, 8, 0), combo.Margin);
        Assert.Equal("Which avatar set number this emote set animates (matches the Avatars section sets).", ToolTip.GetTip(combo));
        var top = Assert.IsType<Grid>(combo.Parent);
        Assert.Equal(new[] { GridUnitType.Auto, GridUnitType.Auto, GridUnitType.Star, GridUnitType.Auto }, top.ColumnDefinitions.Select(c => c.Width.GridUnitType));

        var import = top.Children.OfType<Button>().Single(b => Equals(b.Content, "Import folder…"));
        Assert.Same(secondary, import.Theme);
        Assert.Equal(new Thickness(10, 3, 10, 3), import.Padding);
        Assert.Equal(new Thickness(0, 0, 10, 0), import.Margin);
        Assert.Equal("Select a prepared emote set folder (must contain emotes.json)", Loc.Get("mod_emote_picker"));

        var folder = Member<TextBlock>(row, "Folder");
        Assert.Equal("(no folder imported)", folder.Text);
        Assert.Equal(Color.Parse("#909090"), Rgb(folder.Foreground));
        Assert.Equal(12, folder.FontSize);
        Assert.Equal(2, Grid.GetColumn(folder));
        Assert.True(double.IsPositiveInfinity(folder.MaxWidth));

        var remove = top.Children.OfType<Button>().Single(b => b.Content is IconGlyph);
        Assert.Same(AppTheme("Aero2Button"), remove.Theme);
        Assert.Equal((24d, 24d), (remove.Width, remove.Height));
        Assert.Equal(new Thickness(6, 0, 0, 0), remove.Margin);
        Assert.Equal(Color.FromRgb(255, 100, 100), Rgb(remove.Foreground));
        Assert.Equal(IconKind.Dismiss, ((IconGlyph)remove.Content!).Kind);
        Assert.Equal(10, ((IconGlyph)remove.Content!).Size);
        Assert.Equal("Remove this emote set", ToolTip.GetTip(remove));
        Assert.Equal(3, Grid.GetColumn(remove));

        var stats = Member<TextBlock>(row, "Stats");
        Assert.False(stats.IsVisible);                       // WPF :203 collapsed until a folder is set
        Assert.Equal(Color.Parse("#606080"), Rgb(stats.Foreground));
        Assert.Equal(new Thickness(0, 5, 0, 0), stats.Margin);
        Assert.False(Member<TextBlock>(row, "Issues").IsVisible);

        Click(remove);
        Assert.Empty(Field<IList>(w, "_emoteRows"));
        return Task.CompletedTask;
    });

    // ── Emotes items 3, 4: the boxes only, no status bar write ──────────────────────────────────
    [Fact]
    public Task EmoteBoxesNeverWriteTheStatusBar() => Run((w, _) =>
    {
        var section = Section(w, "emotes");
        var status = Field<TextBlock>(w, "_txtStatus");
        status.Text = "before";
        var add = section.Children.OfType<Button>().Single();
        for (var i = 0; i < 8; i++) Click(add);
        Assert.Equal(7, Field<IList>(w, "_emoteRows").Count);
        Assert.Equal("before", status.Text);
        var second = Member<ComboBox>(Field<IList>(w, "_emoteRows")[1]!, "Set");
        second.SelectedIndex = 0;
        Assert.Equal(1, second.SelectedIndex);
        Assert.Equal("before", status.Text);
        Assert.Equal("All avatar set numbers (1-7) already have an emote set row.", Loc.Get("mod_emote_all_used"));
        Assert.Equal("Set 2 is already used by another emote set row. Pick a different set number.", Loc.GetF("mod_emote_taken", 2));
        return Task.CompletedTask;
    });

    // ── Emotes items 9-11 ───────────────────────────────────────────────────────────────────────
    [Fact]
    public Task EmoteIssueLinesReadAsWpf() => Run((w, root) =>
    {
        Section(w, "emotes");
        Call(w, "AddEmoteRow", 1, EmoteSet(root, "bad", "{mood:{happy:'missing'}}"));
        var row = Field<IList>(w, "_emoteRows")[0]!;
        Assert.Equal("bad", Member<TextBlock>(row, "Folder").Text);
        var stats = Member<TextBlock>(row, "Stats");
        Assert.True(stats.IsVisible);
        Assert.StartsWith("1 GIF clip(s), ", stats.Text);
        var issues = Member<TextBlock>(row, "Issues");
        Assert.True(issues.IsVisible);
        Assert.Equal(new Thickness(0, 4, 0, 0), issues.Margin);
        Assert.Equal(
            " Referenced clips missing from the folder: missing.gif\n" +
            " No talking pool defined and no talkA.gif - the avatar will not animate while speaking.\n" +
            " clip_timing.json is missing - fallback talk timing will be used.\n" +
            "This set is invalid and will NOT be exported until fixed.",
            Lines(issues));
        var marks = issues.Inlines!.OfType<InlineUIContainer>().Select(c => (IconGlyph)c.Child!).ToList();
        Assert.Equal(new[] { IconKind.Dismiss, IconKind.Warning, IconKind.Warning }, marks.Select(m => m.Kind));
        var red = Color.FromRgb(255, 100, 100);
        var orange = Color.FromRgb(255, 165, 0);
        Assert.Equal(new[] { red, orange, orange }, marks.Select(m => Rgb(m.Foreground)));
        var runs = issues.Inlines!.OfType<Run>().ToList();
        Assert.Equal(new[] { red, orange, orange, red }, runs.Select(r => Rgb(r.Foreground)));
        Assert.Equal(FontWeight.SemiBold, runs[^1].FontWeight);

        // A clean set with only warnings: orange lines and no closing line.
        Call(w, "SetEmoteFolder", row, EmoteSet(root, "good", "{talking:{pool:['idle']}}"));
        Assert.Equal(" clip_timing.json is missing - fallback talk timing will be used.", Lines(issues));
        // A folder gone from disk.
        Call(w, "SetEmoteFolder", row, Path.Combine(root, "gone"));
        Assert.StartsWith(" Folder not found on disk.\n", Lines(issues));

        // The rest of WPF's issue texts (Emotes.cs:297, 303, 324, 339, 343).
        Assert.Equal("emotes.json is missing from the folder.", Loc.Get("mod_emote_map_missing"));
        Assert.Equal("emotes.json is not valid JSON: x", Loc.GetF("mod_emote_map_invalid", "x"));
        Assert.Equal("GIFs not referenced by emotes.json (copied but never played): a, b", Loc.GetF("mod_emote_unused", "a, b"));
        Assert.Equal("Folder is large (62.4 MB) - consider trimming clips (soft limit 50 MB).", Loc.GetF("mod_emote_large", "62.4 MB"));
        Assert.Equal("Could not read the folder: x", Loc.GetF("mod_emote_read_error", "x"));
        return Task.CompletedTask;
    });

    // ── Mantras items 12-14, 18, 20 ─────────────────────────────────────────────────────────────
    [Fact]
    public Task MantraCopyAndHelpLinesReadAsWpf() => Run((w, dir) =>
    {
        var section = Section(w, "mantras");
        Assert.Equal(
            "Voiced mantra prompts for Takeover's \"say it for me\" flow. She speaks the prompt line, " +
            "the user repeats the phrase aloud, and she answers with the response. Audio is optional per " +
            "line - entries without clips are delivered as text only. The prompt text must contain the " +
            "phrase word-for-word.",
            section.Children.OfType<TextBlock>().ElementAt(1).Text);
        foreach (var help in new[]
                 {
                     "Shared \"louder / say it again\" lines played when the attempt misses or is too quiet.",
                     "Shared \"too shy?\" lines played when no speech is heard at all.",
                 })
        {
            var line = section.Children.OfType<TextBlock>().Single(t => t.Text == help);
            Assert.Equal(Color.Parse("#606080"), Rgb(line.Foreground));
            Assert.Equal(11, line.FontSize);
            Assert.Equal(new Thickness(0, 0, 0, 6), line.Margin);
            Assert.Equal(TextWrapping.Wrap, line.TextWrapping);
            Assert.Equal(600, line.MaxWidth);
        }
        Call(w, "AddMantraCard", null, null);
        var labels = section.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Prompt text (what she says - must contain the phrase)", labels);
        Assert.Contains("Response text (her line when the user nails it)", labels);

        // Item 18: the missing-clip tooltip.
        var card = Field<IList>(w, "_mantraCards")[0]!;
        var prompt = card.GetType().GetField("PromptAudio")!.GetValue(card)!;
        CallStatic("MantraLinkLoadedAudio", prompt, "absent.wav", dir);
        var label = (TextBlock)prompt.GetType().GetField("Label")!.GetValue(prompt)!;
        Assert.Equal("absent.wav (missing)", label.Text);
        Assert.Equal("Referenced by the loaded mod, but the clip was not found in the package.", ToolTip.GetTip(label));

        // Item 20: WPF's box, the intro, "- " bullets and the outro, with the long no-phrase reason.
        var phrase = (TextBox)card.GetType().GetField("PhraseBox")!.GetValue(card)!;
        var promptBox = (TextBox)card.GetType().GetField("PromptBox")!.GetValue(card)!;
        phrase.Text = "";
        promptBox.Text = "Say it";
        var skipped = w.WriteMantrasTo(Path.Combine(dir, "out"));
        Assert.Equal(new[] { "\"Say it\" - no phrase set (the phrase is the recognition target and is required)." }, skipped);
        Assert.Equal(
            "Some mantras were skipped during export:\n\n- a\n- b\n\nFix them and export again to include them.",
            CallStatic("MantraSkippedMessage", new List<string> { "a", "b" }));
        return Task.CompletedTask;
    });

    // ── Mantras items 15-17 (icons kept) and the unstyled buttons ───────────────────────────────
    [Fact]
    public Task MantraButtonsWearWpfsStockTemplateAndSizes() => Run((w, _) =>
    {
        var aero = AppTheme("Aero2Button");
        var section = Section(w, "mantras");
        Call(w, "AddMantraCard", null, null);
        Click(section.Children.OfType<Button>().Single(b => Equals(b.Content, "+ Add retry line")));
        var buttons = section.GetLogicalDescendants().OfType<Button>().Where(b => b is not ToggleButton).ToList();
        Assert.All(buttons, b => Assert.Same(aero, b.Theme));
        var cardRemove = buttons.Single(b => b.Content is StackPanel);
        var parts = ((StackPanel)cardRemove.Content!).Children;
        Assert.Equal(11, ((IconGlyph)parts[0]).Size);                     // WPF :191-196 "✕ Remove" at 11 px
        Assert.Equal("Remove", ((TextBlock)parts[1]).Text);
        var play = buttons.First(b => b.Content is IconGlyph { Kind: IconKind.Play });
        Assert.Equal("Play preview", ToolTip.GetTip(play));
        Assert.Equal(11, ((IconGlyph)play.Content!).Size);
        var clear = buttons.First(b => b.Content is IconGlyph { Kind: IconKind.Dismiss });
        Assert.Equal("Remove audio", ToolTip.GetTip(clear));
        Assert.Equal(10, ((IconGlyph)clear.Content!).Size);
        return Task.CompletedTask;
    });

    // ── Mantras item 19 ─────────────────────────────────────────────────────────────────────────
    [Fact]
    public void MantraBrowseOffersWpfsAudioFilterAndAllFiles() => AvaloniaTestDispatcher.Run(() =>
    {
        LifecycleTestPump.Setup();
        LocalizationManager.Instance.SetLanguage("en");
        var root = Path.Combine(Path.GetTempPath(), "ccp-creator-z23-pick-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var path = Path.Combine(root, "clip.mp3"); File.WriteAllText(path, "audio");
        var file = DispatchProxy.Create<IStorageFile, NewEnhancementSourceTests.ItemProxy>();
        ((NewEnhancementSourceTests.ItemProxy)(object)file).PathValue = new Uri(path);
        var provider = DispatchProxy.Create<IStorageProvider, NewEnhancementSourceTests.PickerProxy>();
        var picker = (NewEnhancementSourceTests.PickerProxy)(object)provider; picker.Result = file;
        using var scope = NewEnhancementSourceTests.BindStorageProvider(new NewEnhancementSourceTests.Factory(provider));
        var w = new ModCreatorWindow(); w.Show();
        try
        {
            var section = Section(w, "mantras");
            Call(w, "AddMantraCard", null, null);
            Click(section.GetLogicalDescendants().OfType<Button>().First(b => Equals(b.Content, "Browse")));
            Dispatcher.UIThread.RunJobs();
            var filters = Assert.IsType<FilePickerOpenOptions>(picker.Options).FileTypeFilter!;
            Assert.Equal(new[] { "Audio Files", "All Files" }, filters.Select(f => f.Name));
            Assert.Equal(new[] { "*.mp3", "*.wav" }, filters[0].Patterns);
            Assert.Equal("Select prompt audio", picker.Options!.Title);
        }
        finally { w.Close(); Dispatcher.UIThread.RunJobs(); Directory.Delete(root, true); }
    });

    // ── Event Audio items 32-38 ─────────────────────────────────────────────────────────────────
    [Fact]
    public Task EventAudioRowsReadAsWpf() => Run((w, dir) =>
    {
        var aero = AppTheme("Aero2Button");
        var section = Section(w, "eventaudio");
        Assert.Equal(
            "Attach spoken audio to exact companion phrases. The mp3's filename is derived " +
            "from the phrase text via a slug (lowercase, punctuation stripped), and at runtime " +
            "the clip plays whenever the companion speaks a line whose slug matches. The text " +
            "must EXACTLY match a phrase the companion actually says - usually one of the " +
            "entries in your Phrases section.",
            section.Children.OfType<TextBlock>().ElementAt(1).Text);
        var import = section.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, "Import folder…"));
        Assert.Equal("Add one line per *.mp3 in a folder, using each filename as the phrase text.", ToolTip.GetTip(import));
        Assert.Equal("Select a folder of event-audio mp3 files", Loc.Get("mod_event_folder"));

        var input = Path.Combine(dir, "in"); Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Hello World.mp3"), "audio");
        w.ImportEventAudioFrom(input);
        var status = Field<TextBlock>(w, "_eventAudioStatusLabel");
        Assert.Equal("Imported 1 file(s), 1 flagged with non-slug names.", status.Text);
        var flag = section.GetLogicalDescendants().OfType<DockPanel>().Single();
        var flagIcon = flag.Children.OfType<IconGlyph>().Single();
        Assert.Equal(IconKind.Warning, flagIcon.Kind);
        Assert.Equal(10, flagIcon.Size);
        Assert.Equal(Color.FromRgb(255, 165, 80), Rgb(flagIcon.Foreground));
        var flagText = flag.Children.OfType<TextBlock>().Single();
        Assert.Equal("Filename isn't a clean slug - probably not generated for event audio. Edit the text to the exact phrase the companion says.", flagText.Text);
        Assert.Equal(new Thickness(2, 2, 0, 0), flag.Margin);
        Assert.Equal(560, flag.MaxWidth);

        Assert.All(section.GetLogicalDescendants().OfType<Button>(), b => Assert.Same(aero, b.Theme));
        var play = section.GetLogicalDescendants().OfType<Button>().Single(b => b.Content is IconGlyph { Kind: IconKind.Play });
        Assert.Equal("Play preview", ToolTip.GetTip(play));

        var empty = Path.Combine(dir, "empty"); Directory.CreateDirectory(empty);
        w.ImportEventAudioFrom(empty);
        Assert.Equal("No *.mp3 files found in that folder.", status.Text);

        // Two rows on one slug: WPF :356-358.
        File.WriteAllText(Path.Combine(dir, "a.mp3"), "a");
        Call(w, "ClearEventAudioSection");
        Call(w, "AddEventAudioRow", "A", Path.Combine(dir, "a.mp3"), false, false);
        Call(w, "AddEventAudioRow", "a", Path.Combine(dir, "a.mp3"), false, false);
        w.WriteEventAudioTo(Path.Combine(dir, "out"));
        Assert.Equal("Exported 1 event audio clip(s). Skipped 1 duplicate slug(s): a.", status.Text);

        // A row loaded from a pack (WPF :137).
        w.LoadEventAudioFrom(Path.Combine(dir, "out"));
        var fixedBox = section.GetLogicalDescendants().OfType<TextBox>().Single();
        Assert.Equal("Loaded from the pack: the slug filename is shown as the text. Slugs can't be reversed to the original phrase.", ToolTip.GetTip(fixedBox));
        return Task.CompletedTask;
    });

    [Fact]
    public void EventAudioAttachFilterIsNamedAsWpfs() => AvaloniaTestDispatcher.Run(() =>
    {
        LifecycleTestPump.Setup();
        LocalizationManager.Instance.SetLanguage("en");
        var root = Path.Combine(Path.GetTempPath(), "ccp-creator-z23-ev-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var path = Path.Combine(root, "clip.mp3"); File.WriteAllText(path, "audio");
        var file = DispatchProxy.Create<IStorageFile, NewEnhancementSourceTests.ItemProxy>();
        ((NewEnhancementSourceTests.ItemProxy)(object)file).PathValue = new Uri(path);
        var provider = DispatchProxy.Create<IStorageProvider, NewEnhancementSourceTests.PickerProxy>();
        var picker = (NewEnhancementSourceTests.PickerProxy)(object)provider; picker.Result = file;
        using var scope = NewEnhancementSourceTests.BindStorageProvider(new NewEnhancementSourceTests.Factory(provider));
        var w = new ModCreatorWindow(); w.Show();
        try
        {
            var section = Section(w, "eventaudio");
            Click(section.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, "+ Add line")));
            Click(section.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, "Attach mp3…")));
            Dispatcher.UIThread.RunJobs();
            var filter = Assert.Single(Assert.IsType<FilePickerOpenOptions>(picker.Options).FileTypeFilter!);   // WPF :233, no All Files
            Assert.Equal("MP3 Files", filter.Name);
            Assert.Equal("Select event audio (mp3)", picker.Options!.Title);
        }
        finally { w.Close(); Dispatcher.UIThread.RunJobs(); Directory.Delete(root, true); }
    });

    // ── Stills ──────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public Task StillsOfEmotesMantrasAndEventAudio() => Run((w, dir) =>
    {
        w.Width = 1100; w.Height = 860;
        w.Show();
        Section(w, "emotes");
        Call(w, "AddEmoteRow", 1, EmoteSet(dir, "bad set", "{mood:{happy:'missing'}}"));
        Call(w, "AddEmoteRow", 2, EmoteSet(dir, "good set", "{talking:{pool:['idle']}}"));
        Call(w, "AddEmoteRow", 3, null);
        Save(w, "z23-emotes.png");

        var mantras = Section(w, "mantras");
        Call(w, "AddMantraCard", null, null);
        var card = Field<IList>(w, "_mantraCards")[0]!;
        ((TextBox)card.GetType().GetField("PhraseBox")!.GetValue(card)!).Text = "good girls obey";
        ((TextBox)card.GetType().GetField("PromptBox")!.GetValue(card)!).Text = "Say it for me";
        var prompt = card.GetType().GetField("PromptAudio")!.GetValue(card)!;
        CallStatic("MantraLinkLoadedAudio", prompt, "absent.wav", dir);
        Click(mantras.Children.OfType<Button>().Single(b => Equals(b.Content, "+ Add retry line")));
        Save(w, "z23-mantras.png");

        Section(w, "eventaudio");
        var input = Path.Combine(dir, "in"); Directory.CreateDirectory(input);
        File.WriteAllText(Path.Combine(input, "Hello World.mp3"), "audio");
        File.WriteAllText(Path.Combine(input, "good_girl.mp3"), "audio");
        w.ImportEventAudioFrom(input);
        Save(w, "z23-eventaudio.png");
        return Task.CompletedTask;
    });
}
