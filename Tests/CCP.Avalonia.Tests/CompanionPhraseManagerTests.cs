using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Dialogs;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using ConditioningControlPanel.Services.Bark;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CCP.Avalonia.Tests;

/// <summary>The phrase manager of 7.5.2: the category rail, one switch per category, the search over everything,
/// Select mode, adding on one line, playing a sound, and ten languages.</summary>
public sealed class CompanionPhraseManagerTests
{
    // ---------------------------------------------------------------- the rail

    [Fact]
    public void The_rail_starts_with_All_and_Your_own_and_keeps_the_barks_folded() => WithPhrases(dialog =>
    {
        var rail = Rail(dialog);
        Assert.Equal(new[] { CompanionPhraseEditorDialog.AllKey, CompanionPhraseEditorDialog.OwnKey }, rail.Take(2).Select(s => s.Key));
        Assert.DoesNotContain(rail, s => s is PhraseTrigger);
        var barks = Assert.Single(rail, s => s.Key == CompanionPhraseEditorDialog.BarkCategory);
        Assert.Equal(3, barks.Total);
        Assert.Equal(Loc.GetF("phr_count", 3, 4), rail.Single(s => s.Key == "Greeting").CountText);   // one is off, one is yours

        Pick(dialog, barks);
        Assert.Equal(new[] { "Idle", "SessionStarted" }, Rail(dialog).OfType<PhraseTrigger>().Select(t => t.Key.Split(':')[1]).OrderBy(x => x));
        Assert.Equal(3, Rows(dialog).Length);
        Pick(dialog, Rail(dialog).OfType<PhraseTrigger>().Single(t => t.Key.EndsWith("SessionStarted")));
        Assert.Equal("Bark:s:1", Assert.Single(Rows(dialog)).Id);
        Assert.Equal(Loc.Get("phr_bark_session_started"), Text(dialog, "TxtShelfTitle"));
    });

    [Fact]
    public void Pressing_Barks_opens_it_and_a_second_press_folds_it() => WithPhrases(dialog =>
    {
        var rail = dialog.FindControl<ListBox>("RailList")!;
        void Press()
        {
            rail.ScrollIntoView(Rail(dialog).First(s => s.Folds));
            HeadlessFrame.Publish(dialog);
            Tap(dialog, rail.ContainerFromItem(Rail(dialog).First(s => s.Folds))!);
        }
        Press();
        Assert.Equal(2, Rail(dialog).OfType<PhraseTrigger>().Count());
        Press();
        Assert.Empty(Rail(dialog).OfType<PhraseTrigger>());
        Press();
        Assert.Equal(2, Rail(dialog).OfType<PhraseTrigger>().Count());
    });

    [Fact]
    public void Everything_is_listed_once_in_All_and_your_own_also_in_its_category() => WithPhrases(dialog =>
    {
        var all = Rows(dialog);
        Assert.Equal(all.Length, all.Select(p => p.Id).Distinct().Count());
        Assert.Equal(CompanionPhraseEditorDialog.LoadPhrases().Count, all.Length);
        dialog.Open("Greeting");
        Assert.Contains(Rows(dialog), p => p.Id == "own1");
        dialog.Open(CompanionPhraseEditorDialog.OwnKey);
        Assert.Equal(new[] { "own2", "own1" }, Rows(dialog).Select(p => p.Id));   // the newest first
    });

    // ---------------------------------------------------------------- one switch for a category

    [Fact]
    public void One_switch_turns_a_whole_category_on_and_off_with_a_single_save() => WithPhrases(dialog =>
    {
        var s = CoreSettings.Current;
        dialog.Open("Greeting");
        var whole = dialog.FindControl<CheckBox>("ChkWhole")!;
        Assert.True(whole.IsVisible);
        Assert.Null(whole.IsChecked);   // some on, some off

        var saves = Saves();
        Click(whole);
        Assert.Equal(saves + 1, Saves());
        Assert.True(whole.IsChecked);
        Assert.All(Rows(dialog), p => Assert.True(p.IsEnabled));
        Assert.Empty(s.DisabledPhraseIds);

        saves = Saves();
        Click(whole);
        Assert.Equal(saves + 1, Saves());
        Assert.False(whole.IsChecked);
        Assert.Equal(new[] { "Greeting:0", "Greeting:1", "Greeting:2" }, s.DisabledPhraseIds.OrderBy(x => x));
        Assert.False(s.CustomCompanionPhrases.Single(c => c.Id == "own1").Enabled);
        Assert.Equal(Loc.GetF("phr_count", 0, 4), Text(dialog, "TxtShelfCount"));

        dialog.Open(CompanionPhraseEditorDialog.AllKey);   // no single press that silences everything
        Assert.False(whole.IsVisible);
    });

    // ---------------------------------------------------------------- search

    [Fact]
    public void Search_looks_through_every_category_and_says_where_each_result_lives() => WithPhrases(dialog =>
    {
        dialog.Open("Greeting");
        dialog.FindControl<TextBox>("TxtSearch")!.Text = "hello";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "own1", "Greeting:0", "Bark:s:1" }, Rows(dialog).Select(p => p.Id));
        Assert.Equal(Loc.GetF("phr_found", 3), Text(dialog, "TxtShelfTitle"));
        var heads = Heads(dialog);
        Assert.Equal(new[]
        {
            Loc.Get("phr_own"), Loc.Get("phr_cat_greeting"),
            Loc.Get("phr_cat_bark") + ": " + Loc.Get("phr_bark_session_started"),
        }, heads.Select(h => h.Name));
        Assert.All(heads, h => Assert.Equal(Loc.GetF("phr_found", 1), h.CountText));

        // The name above a result opens its category and ends the search.
        var list = dialog.FindControl<ListBox>("PhraseList")!;
        Click(list.ContainerFromItem(heads[2])!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "HeadBtn"));
        Assert.Equal("", dialog.FindControl<TextBox>("TxtSearch")!.Text ?? "");
        Assert.Equal("Bark:s:1", Assert.Single(Rows(dialog)).Id);

        dialog.FindControl<TextBox>("TxtSearch")!.Text = "nothing says this";
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(Rows(dialog));
        Assert.Equal(Loc.GetF("phr_none_found", "nothing says this"), Text(dialog, "TxtEmpty"));
        Assert.True(dialog.FindControl<StackPanel>("EmptyState")!.IsVisible);
    });

    // ---------------------------------------------------------------- Select mode

    [Fact]
    public void Select_shows_ticks_and_one_bar_and_Done_puts_them_away() => WithPhrases(dialog =>
    {
        var s = CoreSettings.Current;
        dialog.Open("Greeting");
        HeadlessFrame.Publish(dialog);
        var list = dialog.FindControl<ListBox>("PhraseList")!;
        CheckBox[] Ticks() => list.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Name == "PickChk" && c.IsEffectivelyVisible).ToArray();
        CheckBox[] Switches() => list.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Name == "EnableChk" && c.IsEffectivelyVisible).ToArray();
        Assert.Empty(Ticks());
        Assert.Equal(4, Switches().Length);
        Assert.False(dialog.FindControl<Border>("PickBar")!.IsVisible);

        Click(dialog, "BtnSelect");
        HeadlessFrame.Publish(dialog);
        Assert.Equal(4, Ticks().Length);
        Assert.Empty(Switches());
        Assert.True(dialog.FindControl<Border>("PickBar")!.IsVisible);
        Assert.Equal(Loc.Get("msg_no_phrases"), Text(dialog, "TxtPicked"));
        Assert.False(dialog.FindControl<Button>("BtnRemoveSelected")!.IsEnabled);

        Tap(dialog, list.ContainerFromItem(list.Items[0]!)!);
        Assert.Equal(Loc.GetF("phr_selected", 1), Text(dialog, "TxtPicked"));
        Click(dialog, "BtnSelectAll");
        Assert.Equal(Loc.GetF("phr_selected", 4), Text(dialog, "TxtPicked"));
        var saves = Saves();
        Click(dialog, "BtnDisableSelected");
        Assert.Equal(saves + 1, Saves());
        Assert.Contains("Greeting:0", s.DisabledPhraseIds);
        Assert.DoesNotContain("Bark:s:1", s.DisabledPhraseIds);   // only what the list showed

        Click(dialog, "BtnPickDone");
        HeadlessFrame.Publish(dialog);
        Assert.Empty(Ticks());
        Assert.All(Rows(dialog), p => Assert.False(p.IsSelected));
        Assert.True(dialog.FindControl<Grid>("FootBar")!.IsVisible);
    });

    [Fact]
    public Task Removing_the_ticked_ones_asks_first_hides_built_ins_and_deletes_your_own() => WithPhrasesAsync(async dialog =>
    {
        var s = CoreSettings.Current;
        dialog.Open("Greeting");
        Click(dialog, "BtnSelect");
        Click(dialog, "BtnSelectAll");
        Click(dialog, "BtnRemoveSelected");
        await Answer(dialog, yes: false);
        Assert.Equal(4, Rows(dialog).Length);
        Assert.Empty(s.RemovedPhraseIds);

        var saves = Saves();
        Click(dialog, "BtnRemoveSelected");
        var asked = await Answer(dialog, yes: true);
        Assert.Contains(Loc.Get("phr_remove_builtin"), asked);
        Assert.Contains(Loc.Get("phr_remove_own"), asked);
        Assert.Equal(saves + 1, Saves());
        Assert.Equal(new[] { "Greeting:0", "Greeting:1", "Greeting:2" }, s.RemovedPhraseIds.OrderBy(x => x));
        Assert.DoesNotContain(s.CustomCompanionPhrases, c => c.Id == "own1");
        Assert.DoesNotContain(Rail(dialog), x => x.Key == "Greeting");
    });

    [Fact]
    public Task Removing_one_phrase_asks_and_leaves_the_rest_in_place() => WithPhrasesAsync(async dialog =>
    {
        HeadlessFrame.Publish(dialog);
        var list = dialog.FindControl<ListBox>("PhraseList")!;
        var before = Rows(dialog).Select(p => p.Id).ToList();
        Click(RowButton(dialog, "Greeting:1", "RemoveBtn"));
        await Answer(dialog, yes: false);
        Assert.Equal(before, Rows(dialog).Select(p => p.Id));

        var source = list.ItemsSource;
        Click(RowButton(dialog, "Greeting:1", "RemoveBtn"));
        await Answer(dialog, yes: true);
        Assert.Same(source, list.ItemsSource);   // the list did not start over
        Assert.Equal(before.Where(id => id != "Greeting:1"), Rows(dialog).Select(p => p.Id));
        Assert.Equal(new[] { "Greeting:1" }, CoreSettings.Current.RemovedPhraseIds);
        Assert.Equal(3, Rail(dialog).Single(x => x.Key == "Greeting").Total);
        Assert.DoesNotContain(CompanionPhraseEditorDialog.LoadPhrases(), p => p.Id == "Greeting:1");
    });

    // ---------------------------------------------------------------- your own

    [Fact]
    public void Typing_a_phrase_and_Enter_adds_it_where_it_is_said() => WithPhrases(dialog =>
    {
        var s = CoreSettings.Current;
        Click(dialog, "BtnAddPhrase");
        Assert.True(dialog.FindControl<Border>("AddCard")!.IsVisible);
        var line = dialog.FindControl<TextBox>("TxtNewPhrase")!;
        Assert.True(line.IsFocused);
        dialog.KeyTextInput("  My brand new line ");
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        var added = s.CustomCompanionPhrases[^1];
        Assert.Equal(("My brand new line", "RandomFloating", true, (string?)null), (added.Text, added.Category, added.Enabled, added.AudioFileName));
        Assert.Equal(added.Id, Rows(dialog)[0].Id);
        Assert.Equal("", line.Text);
        Assert.True(line.IsFocused);   // ready for the next one

        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);   // an empty line adds nothing
        Assert.Equal(3, s.CustomCompanionPhrases.Count);

        dialog.Open("Gaming");   // from a category, that category is chosen already
        Click(dialog, "BtnAddPhrase");
        line.Text = "While gaming";
        Click(dialog, "BtnAdd");
        Assert.Equal("Gaming", s.CustomCompanionPhrases[^1].Category);
        Assert.Equal("RandomFloating", ((ComboBoxItem)dialog.FindControl<ComboBox>("CmbWhen")!.SelectedItem!).Tag);
    });

    [Fact]
    public void A_sound_comes_along_with_a_new_phrase_and_can_be_changed_and_cleared() => WithPhrases(dialog =>
    {
        var s = CoreSettings.Current;
        var clip = Path.Combine(Path.GetTempPath(), "phr-" + Guid.NewGuid().ToString("N") + ".mp3");
        File.WriteAllText(clip, "sound");
        var made = new List<string>();
        try
        {
            Click(dialog, "BtnAddPhrase");
            dialog.SetNewSound(clip);
            Assert.Equal(Path.GetFileName(clip), Text(dialog, "TxtNewSound"));
            Assert.Equal("VoiceLine", ((ComboBoxItem)dialog.FindControl<ComboBox>("CmbWhen")!.SelectedItem!).Tag);
            dialog.FindControl<TextBox>("TxtNewPhrase")!.Text = "phr test clip";
            Click(dialog, "BtnAdd");
            var added = s.CustomCompanionPhrases[^1];
            made.Add(added.AudioFileName!);
            Assert.Equal("VoiceLine", added.Category);
            Assert.True(File.Exists(Path.Combine(CompanionPhrase.DefaultAudioFolder, added.AudioFileName!)));
            Assert.Equal(Loc.Get("phr_sound_add"), Text(dialog, "TxtNewSound"));
            Assert.True(Row(dialog, added.Id).HasSound);

            // A built-in phrase keeps its sound in the overrides, as before.
            dialog.Open("Greeting");
            dialog.UseSound(Row(dialog, "Greeting:0"), clip);
            made.Add(s.PhraseAudioOverrides["Greeting:0"]);
            HeadlessFrame.Publish(dialog);
            Assert.True(RowButton(dialog, "Greeting:0", "PlayBtn").IsVisible);
            Click(RowButton(dialog, "Greeting:0", "ClearAudioBtn"));
            Assert.Empty(s.PhraseAudioOverrides);
            Assert.False(Row(dialog, "Greeting:0").HasSound);

            // A file that cannot be copied is said, not swallowed.
            dialog.UseSound(Row(dialog, "Greeting:0"), clip + ".gone");
            Assert.Equal(Loc.Get("phr_sound_failed"), Text(dialog, "TxtNotice"));
            Assert.Empty(s.PhraseAudioOverrides);
        }
        finally
        {
            File.Delete(clip);
            foreach (var name in made) File.Delete(Path.Combine(CompanionPhrase.DefaultAudioFolder, name));
        }
    });

    [Fact]
    public void Editing_your_own_keeps_the_words_and_an_emptied_box_changes_nothing() => WithPhrases(dialog =>
    {
        var s = CoreSettings.Current;
        dialog.Open(CompanionPhraseEditorDialog.OwnKey);
        HeadlessFrame.Publish(dialog);
        Click(RowButton(dialog, "own1", "EditBtn"));
        Dispatcher.UIThread.RunJobs();
        Assert.IsType<TextBox>(dialog.FocusManager!.GetFocusedElement());
        dialog.KeyTextInput("hello, rewritten");
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Assert.Equal("hello, rewritten", s.CustomCompanionPhrases.Single(c => c.Id == "own1").Text);
        Assert.False(Row(dialog, "own1").IsEditing);

        Row(dialog, "own1").IsEditing = true;
        Row(dialog, "own1").Draft = "   ";
        dialog.Close();   // closing keeps an open edit, and an empty one is no edit
        Assert.Equal("hello, rewritten", s.CustomCompanionPhrases.Single(c => c.Id == "own1").Text);
    });

    // ---------------------------------------------------------------- the play button

    [Fact]
    public void Play_uses_the_companions_volume_plays_one_clip_and_stops_on_a_second_press_panic_and_close() => WithPhrases(dialog =>
    {
        var s = CoreSettings.Current;
        var (provider, volume, level, muted) = (CoreAudio.PlayStoppableProvider, s.MasterVolume, s.CompanionVoiceLevel, s.AvatarMuted);
        var played = new List<(string Path, float Gain)>();
        var stopped = 0;
        Action? finish = null;
        try
        {
            CoreAudio.PlayStoppableProvider = (path, gain, tag, _, ended) => { played.Add((path, gain)); finish = ended; return () => stopped++; };
            s.AvatarMuted = false; s.MasterVolume = 60; s.CompanionVoiceLinesMuted = false;
            dialog.Open("VoiceLine");
            HeadlessFrame.Publish(dialog);
            var play = RowButton(dialog, "VoiceLine:Alpha", "PlayBtn");
            Assert.True(play.IsVisible);
            Click(play);
            Assert.EndsWith("Alpha.mp3", Assert.Single(played).Path);
            Assert.Equal(ConditioningControlPanel.Services.CompanionVoiceGain.Current(
                ConditioningControlPanel.Services.CompanionVoiceGain.PreviewTrim), played[0].Gain);
            Assert.True(Row(dialog, "VoiceLine:Alpha").IsPlaying);

            Click(RowButton(dialog, "VoiceLine:Beta", "PlayBtn"));   // one at a time
            Assert.Equal(1, stopped);
            Assert.False(Row(dialog, "VoiceLine:Alpha").IsPlaying);
            Click(RowButton(dialog, "VoiceLine:Beta", "PlayBtn"));   // the same button stops it
            Assert.Equal((2, 2), (played.Count, stopped));
            Assert.False(Row(dialog, "VoiceLine:Beta").IsPlaying);

            Click(play);
            finish!();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Row(dialog, "VoiceLine:Alpha").IsPlaying);   // played to its end

            Click(play);
            var before = stopped;
            CompanionEffects.StopAudio();   // what panic calls
            Dispatcher.UIThread.RunJobs();
            Assert.True(stopped > before);
            Assert.False(Row(dialog, "VoiceLine:Alpha").IsPlaying);

            var count = played.Count;
            s.AvatarMuted = true;
            Click(play);
            Assert.Equal(count, played.Count);
            Assert.Equal(Loc.Get("phr_muted"), Text(dialog, "TxtNotice"));
            s.AvatarMuted = false; s.MasterVolume = 0;
            Click(play);
            Assert.Equal(count, played.Count);

            s.MasterVolume = 60;
            Click(play);
            before = stopped;
            dialog.Close();
            Assert.True(stopped > before);
        }
        finally
        {
            (CoreAudio.PlayStoppableProvider, s.MasterVolume, s.CompanionVoiceLevel, s.AvatarMuted) = (provider, volume, level, muted);
        }
    });

    // ---------------------------------------------------------------- keyboard and screen reader

    [Fact]
    public void Arrows_walk_the_phrases_Space_switches_and_Tab_reaches_the_rows_buttons() => WithPhrases(dialog =>
    {
        HeadlessFrame.Publish(dialog);
        var list = dialog.FindControl<ListBox>("PhraseList")!;
        list.ContainerFromItem(Row0(dialog, "own1"))!.Focus(NavigationMethod.Directional);
        void Key_(Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            dialog.KeyPress(key, mods, physical, null); dialog.KeyRelease(key, mods, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
        Key_(Key.Down, PhysicalKey.ArrowDown);   // over the name above the next category
        Assert.Equal("Greeting:0", (list.SelectedItem as PhraseRow)?.Phrase.Id);
        Assert.True(Rows(dialog).Single(p => p.Id == "Greeting:0").IsEnabled);
        Key_(Key.Space, PhysicalKey.Space);
        Assert.Contains("Greeting:0", CoreSettings.Current.DisabledPhraseIds);

        var reached = new List<string?>();
        for (var i = 0; i < 4; i++)
        {
            Key_(Key.Tab, PhysicalKey.Tab);
            var focus = (Control)dialog.FocusManager!.GetFocusedElement()!;
            reached.Add(focus.Name);
        }
        Assert.Equal(new[] { "BrowseBtn", "RemoveBtn", "EnableChk", "BtnAddPhrase" }, reached);   // this row, then out of the list
    });

    [Fact]
    public void Every_button_and_switch_has_a_name() => WithPhrases(dialog =>
    {
        dialog.Open(CompanionPhraseEditorDialog.OwnKey);
        HeadlessFrame.Publish(dialog);
        foreach (var button in dialog.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.TemplatedParent is null))
        {
            var name = ControlAutomationPeer.CreatePeerForElement(button).GetName();
            Assert.False(string.IsNullOrWhiteSpace(name) || name.Contains("Avalonia"), $"{button.Name}: '{name}'");
        }
        var row = dialog.FindControl<ListBox>("PhraseList")!.ContainerFromIndex(0)!;
        Assert.StartsWith("Own voice line", AutomationProperties.GetName(row));
        Assert.Equal("Own voice line", AutomationProperties.GetName(row.GetVisualDescendants().OfType<CheckBox>().Single(c => c.Name == "EnableChk")));
    });

    // ---------------------------------------------------------------- languages

    [Fact]
    public void Every_word_of_the_window_is_in_ten_languages()
    {
        var files = Languages();
        Assert.Equal(10, files.Count);
        var keys = files["en"].Properties().Select(p => p.Name).Where(k => k.StartsWith("phr_")).ToList();
        Assert.True(keys.Count > 150);
        foreach (var (language, words) in files)
            foreach (var key in keys)
            {
                var text = words[key]?.ToString();
                Assert.False(string.IsNullOrWhiteSpace(text), $"{key} is missing in {language}");
                Assert.DoesNotContain('\u2014', text!);
                Assert.Equal(Holes(files["en"][key]!.ToString()), Holes(text!));
            }
        // English left standing in another language: product names only.
        var shared = new[] { "phr_bk_descent", "phr_bk_lockdown", "phr_bk_webcam" };
        foreach (var (language, words) in files.Where(f => f.Key != "en"))
        {
            var same = keys.Except(shared).Where(k => words[k]!.ToString() == files["en"][k]!.ToString()).ToList();
            Assert.True(same.Count <= 6, $"{language}: {string.Join(", ", same)}");
        }
        static string Holes(string text) => string.Join(",", Regex.Matches(text, @"\{\d\}").Select(m => m.Value).Distinct().OrderBy(x => x));
    }

    [Fact]
    public void Every_category_and_every_shipped_kind_of_bark_has_its_own_name()
    {
        var english = Languages()["en"];
        foreach (var category in CompanionPhraseEditorDialog.CategoryNames.Append("Custom").Append("Bark"))
            Assert.True(english[CompanionPhraseEditorDialog.CategoryKey(category)] != null, category);
        var triggers = FullPhrases.AllShippedTriggers();
        Assert.True(triggers.Count > 100);
        var nameless = triggers.Where(t => english[CompanionPhraseEditorDialog.BarkNameKey(t)] == null).ToList();
        Assert.True(nameless.Count == 0, "no name for: " + string.Join(", ", nameless));
        var homeless = triggers.Where(t => CompanionPhraseEditorDialog.BarkGroupOf(t) == "phr_bk_more").ToList();
        Assert.True(homeless.Count == 0, "under More: " + string.Join(", ", homeless));
        Assert.Equal("Squeaky toy pressed", CompanionPhraseEditorDialog.BarkName("SqueakyToyPressed"));   // a creator's own
    }

    // ---------------------------------------------------------------- well over a thousand lines

    [Theory]
    [InlineData("builtin-ccp-default")]
    [InlineData("builtin-bambisleep")]
    [InlineData("builtin-locked")]
    public void The_full_set_opens_and_searches_quickly_with_controls_for_what_is_on_screen(string mod) => FullPhrases.With(mod, open =>
    {
        var clock = Stopwatch.StartNew();
        var dialog = open();
        dialog.Show();
        HeadlessFrame.Publish(dialog);
        var opened = clock.ElapsedMilliseconds;
        try
        {
            var list = dialog.FindControl<ListBox>("PhraseList")!;
            var total = Rows(dialog).Length;
            Assert.True(total > 800, $"{mod} has {total} phrases");
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 40);

            var box = dialog.FindControl<TextBox>("TxtSearch")!;
            var worst = 0L;
            foreach (var term in new[] { "g", "go", "goo", "good", "good ", "good g", "" })
            {
                clock.Restart();
                box.Text = term;
                HeadlessFrame.Publish(dialog);
                worst = Math.Max(worst, clock.ElapsedMilliseconds);
            }
            clock.Restart();
            dialog.Open("Bark");
            HeadlessFrame.Publish(dialog);
            var barks = clock.ElapsedMilliseconds;
            if (Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is { Length: > 0 } shots)
                File.AppendAllText(Path.Combine(Directory.CreateDirectory(shots).FullName, "times.txt"),
                    $"{mod}: {total} phrases, open {opened} ms, slowest letter {worst} ms, barks {barks} ms\n");
            Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 5, 40);
            Assert.True(opened < 6000 && worst < 1500 && barks < 1500, $"open {opened} ms, slowest letter {worst} ms, barks {barks} ms");
        }
        finally { dialog.Close(); }
    });

    [Fact]
    public void Without_a_running_app_the_window_draws_its_sample() => AvaloniaTestDispatcher.Run(() =>
    {
        FullPhrases.Setup();
        var old = FullPhrases.Remember();
        CompanionPhraseEditorDialog? dialog = null;
        try
        {
            CoreSettings.ServiceProvider = null;
            dialog = new CompanionPhraseEditorDialog();
            dialog.Show();
            HeadlessFrame.Publish(dialog);
            Assert.Equal(6, Rows(dialog).Length);
        }
        finally { dialog?.Close(); FullPhrases.Restore(old); }
    });

    // ---------------------------------------------------------------- pictures

    [Fact]
    public void Proof_pictures() => ProofShots.Take();

    // ---------------------------------------------------------------- helpers

    internal static CompanionPhrase[] Rows(CompanionPhraseEditorDialog dialog) =>
        dialog.FindControl<ListBox>("PhraseList")!.Items.OfType<PhraseRow>().Select(r => r.Phrase).ToArray();
    private static PhraseHead[] Heads(CompanionPhraseEditorDialog dialog) =>
        dialog.FindControl<ListBox>("PhraseList")!.Items.OfType<PhraseHead>().ToArray();
    private static PhraseRow Row(CompanionPhraseEditorDialog dialog, string id) =>
        dialog.FindControl<ListBox>("PhraseList")!.Items.OfType<PhraseRow>().Single(r => r.Phrase.Id == id);
    private static PhraseRow Row0(CompanionPhraseEditorDialog dialog, string id) => Row(dialog, id);
    internal static PhraseShelf[] Rail(CompanionPhraseEditorDialog dialog) =>
        dialog.FindControl<ListBox>("RailList")!.Items.OfType<PhraseShelf>().ToArray();
    private static void Pick(CompanionPhraseEditorDialog dialog, PhraseShelf shelf)
    {
        dialog.FindControl<ListBox>("RailList")!.SelectedItem = shelf;
        Dispatcher.UIThread.RunJobs();
    }
    private static string? Text(CompanionPhraseEditorDialog dialog, string name) => dialog.FindControl<TextBlock>(name)!.Text;
    private static void Click(CompanionPhraseEditorDialog dialog, string name) => Click(dialog.FindControl<Button>(name)!);

    /// <summary>A press as a mouse or Space makes it: a tick box flips before its Click.</summary>
    private static void Click(Button button)
    {
        typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static Button RowButton(CompanionPhraseEditorDialog dialog, string id, string name)
    {
        var list = dialog.FindControl<ListBox>("PhraseList")!;
        var row = Row(dialog, id);
        list.ScrollIntoView(row);
        HeadlessFrame.Publish(dialog);
        return list.ContainerFromItem(row)!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);
    }

    private static void Tap(Window window, Control at)
    {
        var point = at.TranslatePoint(new Point(at.Bounds.Width / 2, at.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        HeadlessFrame.Publish(window);
    }

    /// <summary>Answers the question the window asks, and returns its words.</summary>
    private static async Task<string> Answer(Window dialog, bool yes)
    {
        Dispatcher.UIThread.RunJobs();
        var box = Assert.Single(dialog.OwnedWindows.OfType<MessageDialog>());
        var text = box.FindControl<TextBlock>("TxtMessage")!.Text!;
        Click(box.FindControl<Button>(yes ? "BtnOk" : "BtnCancel")!);
        await Task.Yield();
        Dispatcher.UIThread.RunJobs();
        return text;
    }

    private static int Saves() =>
        Convert.ToInt32(typeof(SettingsService).GetField("_saveGeneration", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(CoreSettings.Service));

    internal static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "CCP.Avalonia"))) dir = Path.GetDirectoryName(dir);
        return dir!;
    }

    private static Dictionary<string, JObject> Languages() =>
        Directory.GetFiles(Path.Combine(RepoRoot(), "CCP.Core", "Localization", "Languages"), "*.json")
            .ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => JObject.Parse(File.ReadAllText(f)));

    private static void WithPhrases(Action<CompanionPhraseEditorDialog> test) =>
        WithPhrasesAsync(dialog => { test(dialog); return Task.CompletedTask; }).GetAwaiter().GetResult();

    /// <summary>A small real set: three greetings (one off), one gaming line, two voice lines with a file, two phrases
    /// of your own and three barks of two kinds.</summary>
    private static Task WithPhrasesAsync(Func<CompanionPhraseEditorDialog, Task> test) => AvaloniaTestDispatcher.RunAsync(async () =>
    {
        FullPhrases.Setup();
        var old = FullPhrases.Remember();
        var root = Path.Combine(Path.GetTempPath(), "ccp-phr-" + Guid.NewGuid().ToString("N"));
        var voices = Path.Combine(root, "resources", "sounds", "flashes_audio");
        Directory.CreateDirectory(voices);
        File.WriteAllText(Path.Combine(voices, "Alpha.mp3"), "a");
        File.WriteAllText(Path.Combine(voices, "Beta.mp3"), "b");
        CompanionPhraseEditorDialog? dialog = null;
        SettingsService? service = null;
        try
        {
            service = new SettingsService();   // the CCP_USERDATA_DIR sandbox
            CoreSettings.ServiceProvider = () => service;
            FullPhrases.Clear(service.Current);
            CoreMods.ActiveModIdProvider = () => "phr-test";
            CoreMods.ActiveModPackageProvider = () => new ModPackage(new ModManifest { Id = "phr-test" }, root, false);
            CoreMods.PhrasesProvider = category => category switch
            {
                "Greeting" => new[] { "Hello again", "Welcome back", "There you are" },
                "Gaming" => new[] { "Nice shot" },
                _ => Array.Empty<string>(),
            };
            CoreBark.AllLinesProvider = () => new[]
            {
                new BarkLineInfo("Bark:s:1", "s", "SessionStarted", "Hello, session", null, null),
                new BarkLineInfo("Bark:i:1", "i", "Idle", "Still here", null, null),
                new BarkLineInfo("Bark:i:2", "i", "Idle", "So quiet", null, null),
            };
            service.Current.DisabledPhraseIds.Add("Greeting:2");
            service.Current.CustomCompanionPhrases.Add(new CustomCompanionPhrase { Id = "own1", Text = "Hello from me", Category = "Greeting" });
            service.Current.CustomCompanionPhrases.Add(new CustomCompanionPhrase { Id = "own2", Text = "Own voice line", Category = "VoiceLine" });
            dialog = new CompanionPhraseEditorDialog();
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            await test(dialog);
        }
        finally
        {
            dialog?.Close();
            if (service != null) { FullPhrases.Clear(service.Current); service.SealForReset(); }
            FullPhrases.Restore(old);
            Directory.Delete(root, true);
        }
    });
}

/// <summary>The phrases a member really has: a shipped mod's own pools, its barks and its voice lines.</summary>
internal static class FullPhrases
{
    internal static void Setup()
    {
        var builder = Program.BuildAvaloniaApp();
        if (Application.Current == null)
            builder.UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
        else
            builder.AfterSetupCallback(builder); // a prior suite may have started headless without registering fonts
    }

    internal static void Clear(AppSettings s)
    {
        s.DisabledPhraseIds.Clear(); s.RemovedPhraseIds.Clear(); s.PhraseAudioOverrides.Clear(); s.CustomCompanionPhrases.Clear();
    }

    internal readonly record struct Seams(Func<SettingsService?>? Settings, Func<string?>? Mod, Func<ModPackage?>? Package,
        Func<string, string[]?>? Phrases, Func<IReadOnlyList<BarkLineInfo>>? Barks);

    internal static Seams Remember() => new(CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider,
        CoreMods.PhrasesProvider, CoreBark.AllLinesProvider);

    internal static void Restore(Seams s) => (CoreSettings.ServiceProvider, CoreMods.ActiveModIdProvider, CoreMods.ActiveModPackageProvider,
        CoreMods.PhrasesProvider, CoreBark.AllLinesProvider) = (s.Settings, s.Mod, s.Package, s.Phrases, s.Barks);

    private static string Sounds => Path.Combine(CompanionPhraseManagerTests.RepoRoot(), "Assets", "sounds", "companion_audio");

    private static List<JObject> Rules(string file) => JArray.Parse(File.ReadAllText(file)).OfType<JObject>().ToList();

    internal static HashSet<string> AllShippedTriggers() =>
        Directory.GetFiles(Sounds, "bark_rules.json", SearchOption.AllDirectories).SelectMany(Rules)
            .Select(r => (string?)r["trigger"]).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!).ToHashSet();

    internal static IReadOnlyList<BarkLineInfo> Barks(string mod)
    {
        var rules = Rules(Path.Combine(Sounds, "bark_rules.json")).ToDictionary(r => (string)r["id"]!);
        var own = Path.Combine(Sounds, "mods", mod);
        foreach (var r in Rules(Path.Combine(own, "bark_rules.json")))
        {
            if (r["trigger"] is null && rules.TryGetValue((string)r["id"]!, out var under)) r["trigger"] = under["trigger"];
            rules[(string)r["id"]!] = r;
        }
        return rules.Values.Where(r => r["trigger"] != null).SelectMany(r => (r["variant_pool"] as JArray ?? new JArray())
            .Where(v => !string.IsNullOrWhiteSpace((string?)v["text"]))
            .Select((v, i) => new BarkLineInfo($"Bark:{r["id"]}:{i}", (string)r["id"]!, (string)r["trigger"]!, (string)v["text"]!, (string?)v["audio"], own))).ToList();
    }

    internal static ModManifest Manifest(string mod) => mod switch
    {
        "builtin-bambisleep" => BuiltInMods.BambiSleep,
        "builtin-locked" => BuiltInMods.Locked,
        _ => BuiltInMods.CCPDefault,
    };

    internal static void With(string mod, Action<Func<CompanionPhraseEditorDialog>> test, Action<AppSettings>? seed = null) => AvaloniaTestDispatcher.Run(() =>
    {
        Setup();
        var old = Remember();
        var service = new SettingsService();
        try
        {
            CoreSettings.ServiceProvider = () => service;
            Clear(service.Current);
            var manifest = Manifest(mod);
            CoreMods.ActiveModIdProvider = () => mod;
            CoreMods.ActiveModPackageProvider = () => null;
            CoreMods.PhrasesProvider = category => manifest.Phrases?.GetValueOrDefault(category);
            var barks = Barks(mod);
            CoreBark.AllLinesProvider = () => barks;
            seed?.Invoke(service.Current);
            test(() => new CompanionPhraseEditorDialog());
        }
        finally
        {
            Clear(service.Current);
            service.SealForReset();
            Restore(old);
        }
    });
}

/// <summary>Pictures of the window for a person to look at; nothing without CCP_PROOF_SHOTS.</summary>
internal static class ProofShots
{
    internal static void Take()
    {
        if (Environment.GetEnvironmentVariable("CCP_PROOF_SHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        var language = LocalizationManager.Instance.CurrentLanguage;
        try
        {
            foreach (var (mod, lang, sizes) in new[]
            {
                ("builtin-ccp-default", "en", new[] { (1120, 760), (900, 620) }),
                ("builtin-bambisleep", "en", new[] { (1120, 760) }),
                ("builtin-locked", "en", new[] { (1120, 760) }),
                ("builtin-ccp-default", "de", new[] { (1120, 760), (900, 620) }),
                ("builtin-ccp-default", "ru", new[] { (1120, 760), (900, 620) }),
                ("builtin-ccp-default", "ja", new[] { (1120, 760), (900, 620) }),
            })
                foreach (var (width, height) in sizes)
                {
                    LocalizationManager.Instance.SetLanguage(lang);
                    FullPhrases.With(mod, open =>
                    {
                        var undo = Paint(FullPhrases.Manifest(mod).Theme!);
                        try { Series(open, dir, $"{mod.Replace("builtin-", "")}-{lang}-{width}", width, height); }
                        finally { undo(); }
                    }, Seed);
                }
        }
        finally { LocalizationManager.Instance.SetLanguage(language); }
    }

    /// <summary>The mod's colours as MainShellWindow.RefreshThemeAwareElements puts them on the app.</summary>
    private static Action Paint(ModTheme theme)
    {
        var app = Application.Current!.Resources;
        var before = app.ToDictionary(p => p.Key, p => p.Value);
        static Color Lighten(Color c, double t) => Color.FromRgb((byte)(c.R + (255 - c.R) * t), (byte)(c.G + (255 - c.G) * t), (byte)(c.B + (255 - c.B) * t));
        void Put(string key, Color c) { app[key] = c; app[key + "Brush"] = new SolidColorBrush(c); }
        var (accent, panel) = (Color.Parse(theme.AccentColor!), Color.Parse(theme.PanelColor!));
        Put("DarkerBg", Color.Parse(theme.BackgroundColor!));
        Put("PanelBg", panel);
        Put("SurfaceBg", Color.Parse(theme.SurfaceColor!));
        Put("PanelAccent", Lighten(panel, 0.15));
        Put("PanelAccentHover", Lighten(panel, 0.25));
        Put("DarkPink", Color.Parse(theme.AccentDarkColor!));
        foreach (var (key, alpha) in new[] { ("TransparentPink20", 0x20), ("TransparentPink40", 0x40), ("TransparentPink50", 0x50) })
            Put(key, Color.FromArgb((byte)alpha, accent.R, accent.G, accent.B));
        app["PinkColor"] = accent;
        app["PinkBrush"] = new SolidColorBrush(accent);
        return () =>
        {
            foreach (var key in app.Keys.ToList()) if (!before.ContainsKey(key)) app.Remove(key);
            foreach (var (key, value) in before) app[key] = value;
        };
    }

    private static void Seed(AppSettings s)
    {
        foreach (var id in new[] { "Greeting:1", "Greeting:3", "Gaming:0", "BubblePop:1" }) s.DisabledPhraseIds.Add(id);
        Directory.CreateDirectory(CompanionPhrase.DefaultAudioFolder);
        var clip = Path.Combine(CompanionPhrase.DefaultAudioFolder, "phr-proof.mp3");
        if (!File.Exists(clip)) File.WriteAllText(clip, "proof");
        s.CustomCompanionPhrases.AddRange(new[]
        {
            new CustomCompanionPhrase { Id = "p1", Text = "Drink some water, then back to me.", Category = "Working" },
            new CustomCompanionPhrase { Id = "p2", Text = "You have been so good today that I am keeping you a little longer, so sit down again and let the screen do the thinking for you.", Category = "RandomFloating" },
            new CustomCompanionPhrase { Id = "p3", Text = "Sit up straight", Category = "Gaming", Enabled = false },
            new CustomCompanionPhrase { Id = "p4", Text = "Silent for now", Category = "VoiceLine" },
            new CustomCompanionPhrase { Id = "p5", Text = "Breathe in, and out", Category = "VoiceLine", AudioFileName = "phr-proof.mp3" },
        });
        s.PhraseAudioOverrides["Greeting:0"] = "phr-proof.mp3";
    }

    private static void Series(Func<CompanionPhraseEditorDialog> open, string dir, string name, int width, int height)
    {
        var dialog = open();
        dialog.Width = width; dialog.Height = height;
        dialog.Show();
        try
        {
            var list = dialog.FindControl<ListBox>("PhraseList")!;
            void Shot(string what)
            {
                for (var i = 0; i < 3; i++) HeadlessFrame.Publish(dialog);
                dialog.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"{name}-{what}.png"));
            }
            void Hover(int row)
            {
                HeadlessFrame.Publish(dialog);
                if (list.ContainerFromIndex(row) is not { } item) return;
                dialog.MouseMove(item.TranslatePoint(new Point(item.Bounds.Width / 3, item.Bounds.Height / 2), dialog)!.Value);
            }
            Shot("all");
            dialog.Open("Greeting"); Hover(0); Shot("greetings-hover");
            dialog.Open(CompanionPhraseEditorDialog.OwnKey); Hover(0); Shot("own");
            dialog.MouseMove(new Point(2, 2));
            dialog.Open("Bark"); Shot("barks");
            dialog.FindControl<TextBox>("TxtSearch")!.Text = "good"; Shot("search");
            dialog.FindControl<TextBox>("TxtSearch")!.Text = "zzz"; Shot("search-none");
            dialog.Open("Greeting");
            dialog.FindControl<Button>("BtnSelect")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            foreach (var row in list.Items.OfType<PhraseRow>().Take(3)) row.Phrase.IsSelected = true;
            Shot("select");
            dialog.FindControl<Button>("BtnRemoveSelected")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            foreach (var asked in dialog.OwnedWindows.OfType<MessageDialog>().ToList())
            {
                HeadlessFrame.Publish(asked);
                asked.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"{name}-remove-question.png"));
                asked.Close();
            }
            dialog.FindControl<Button>("BtnPickDone")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        finally { dialog.Close(); }

        CoreSettings.Current.CustomCompanionPhrases.Clear();
        dialog = open();
        dialog.Width = width; dialog.Height = height;
        dialog.Show();
        try
        {
            dialog.Open(CompanionPhraseEditorDialog.OwnKey);
            for (var i = 0; i < 3; i++) HeadlessFrame.Publish(dialog);
            dialog.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"{name}-own-empty.png"));
        }
        finally { dialog.Close(); }
    }
}
