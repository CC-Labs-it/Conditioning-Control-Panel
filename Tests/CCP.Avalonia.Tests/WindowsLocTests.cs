using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CCP.Avalonia.Testing;
using ConditioningControlPanel;
using ConditioningControlPanel.Avalonia.Controls;
using ConditioningControlPanel.Avalonia.Views.Tabs;
using ConditioningControlPanel.Avalonia.Views.Windows;
using ConditioningControlPanel.Localization;
using ConditioningControlPanel.Models;
using ConditioningControlPanel.Services;
using Newtonsoft.Json.Linq;
using Xunit;
using AvApp = ConditioningControlPanel.Avalonia.App;

namespace CCP.Avalonia.Tests;

public sealed class WindowsLocTests
{
    private static string BtnText(Button b) => b.Content is TextBlock t ? t.Text ?? "" : b.Content?.ToString() ?? "";

    private static Task RunIsolated(Action<LocalizationManager> body) => AvaloniaTestDispatcher.RunAsync(() =>
    {
        var loc = LocalizationManager.Instance;
        var previous = loc.CurrentLanguage;
        var oldProvider = CoreSettings.ServiceProvider;
        var path = Path.Combine(Path.GetTempPath(), $"ccp-winloc-{Guid.NewGuid():N}.json");
        var service = new SettingsService(path);
        CoreSettings.ServiceProvider = () => service;
        try { body(loc); }
        finally
        {
            SettingsService.DisarmAllPendingSaves();
            CoreSettings.ServiceProvider = oldProvider;
            loc.SetLanguage(previous);
            Dispatcher.UIThread.RunJobs();
            if (File.Exists(path)) File.Delete(path);
        }
        return Task.CompletedTask;
    });

    /// <summary>WPF Windows/AchievementPopup.xaml:40 shows the literal "ACHIEVEMENT UNLOCKED!"; this head keeps its loc key,
    /// and the English value is WPF's text character for character (the other nine languages are the owner's call).</summary>
    [Fact]
    public void AchievementToastHeaderInEnglishIsWpfsText()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        if (!Directory.Exists(dir)) dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "CCP.Core", "Localization", "Languages"));
        Assert.Equal("ACHIEVEMENT UNLOCKED!", JObject.Parse(File.ReadAllText(Path.Combine(dir, "en.json")))["achievement_unlocked"]?.ToString());
        var axaml = File.ReadAllText(Path.Combine(TestFileDir(), "..", "..", "CCP.Avalonia", "Views", "Windows", "AchievementPopup.axaml"));
        Assert.Contains("x:Name=\"TxtHeaderText\" Text=\"{loc:Str achievement_unlocked}\"", axaml);
    }

    private static string TestFileDir([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;

    [Fact]
    public void PartAKeysExistInAllTenLanguages()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        if (!Directory.Exists(dir)) dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "CCP.Core", "Localization", "Languages"));
        var files = Directory.GetFiles(dir, "*.json");
        Assert.Equal(10, files.Length);
        var dicts = files.ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => JObject.Parse(File.ReadAllText(f)));
        var keys = new[]
        {
            "achievement_unlocked", "btn_done", "btn_close", "btn_got_it", "btn_delete", "btn_add_2", "btn_clear",
            "btn_import", "fr8_wizard_title", "title_audio_layers", "setting_volume", "audio_player_picker_filter",
            "programs_browse_header", "login_welcome", "btn_previous", "btn_next",
            "fr8_wizard_step_of", "toast_legacy_calibration_action", "btn_yes", "btn_no",
            "lb_tooltip_offline", "modpicker_status_done", "leash_step_done", "shop_sheet_to_go", "label_paused",
            "label_badge_earned",
        };
        foreach (var key in keys)
        {
            foreach (var (lang, json) in dicts) Assert.True(json[key] != null, $"Missing key '{key}' in {lang}.json");
            Assert.NotEqual(dicts["en"][key]?.ToString(), dicts[key == "lb_tooltip_offline" ? "fr" : "de"][key]?.ToString());
        }
    }

    [Fact]
    public Task StandaloneWindowsFollowGermanLocalization() => RunIsolated(loc =>
    {
        var wins = new List<Window>();
        T Track<T>(T w) where T : Window { wins.Add(w); return w; }
        try
        {
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("Done", Loc.Get("btn_done"));
            Assert.Equal(Loc.Get("achievement_unlocked"), Track(new AchievementPopup("Test", "Flavor", "")).FindControl<TextBlock>("TxtHeaderText")!.Text);
            Assert.Equal(Loc.Get("btn_done"), BtnText(Track(new CornerGifWindow()).FindControl<Button>("BtnClose")!));
            var intro = Track(new FeatureIntroPopup(FeatureIntros.All["lockdown"]));
            Assert.Equal(Loc.Get("btn_close"), AutomationProperties.GetName(intro.FindControl<Button>("BtnCloseX")!));
            Assert.Equal(Loc.Get("btn_got_it"), BtnText(intro.FindControl<Button>("BtnDismiss")!));
            var settings = new FeatureSettingsPopup();
            Track(new Window { Content = settings }).Show();
            Assert.Equal(Loc.Get("btn_delete"), BtnText(settings.FindControl<Button>("BtnDelete")!));
            Assert.Equal(Loc.Get("btn_done"), BtnText(settings.FindControl<Button>("BtnDone")!));
            settings.LoadEvent(new TimelineEvent { FeatureId = "subliminal", EventType = TimelineEventType.Start }, 60, new List<string>());
            var phraseBtns = settings.FindControl<StackPanel>("SettingsPanel")!.GetVisualDescendants().OfType<Button>().Select(BtnText).ToList();
            Assert.Contains(Loc.Get("btn_add_2"), phraseBtns);
            Assert.Contains(Loc.Get("btn_clear"), phraseBtns);
            Assert.Equal(Loc.Get("fr8_wizard_title"), Track(new FirstRunWizard()).Title);
            CoreSettings.Current.AudioLayers = new List<AudioLayerTrack> { new() { Path = "track.mp3", Volume = 70, Enabled = true } };
            var audio = Track(new LayeredAudioWindow());
            audio.Show();
            Assert.Equal(Loc.Get("title_audio_layers"), audio.Title);
            Assert.Equal(Loc.Get("title_audio_layers"), audio.GetVisualDescendants().OfType<IconLabel>().First().Label.Text);
            Assert.Equal(Loc.Get("btn_done"), BtnText(audio.FindControl<Button>("BtnClose")!));
            Assert.Contains(audio.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("setting_volume"));
            var prog = Track(new ProgramsIntroPopup(null));
            Assert.Equal(Loc.Get("programs_browse_header"), prog.Title);
            Assert.Equal(Loc.Get("btn_got_it"), BtnText(prog.FindControl<Button>("BtnDismiss")!));
            var tutorial = Track(new TutorialOverlay());
            Assert.Equal(Loc.Get("login_welcome"), tutorial.FindControl<TextBlock>("TxtTitle")!.Text);
            Assert.Equal(Loc.Get("btn_previous"), BtnText(tutorial.FindControl<Button>("BtnPrevious")!));
            Assert.Equal(Loc.Get("btn_next"), BtnText(tutorial.FindControl<Button>("BtnNext")!));
            tutorial.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Loc.GetF("fr8_wizard_step_of", 1, 6), tutorial.FindControl<TextBlock>("TxtStepCounter")!.Text);
            var cal = Track(new WebcamCalibrationWindow());
            Assert.Equal(Loc.Get("btn_close"), BtnText(cal.FindControl<Button>("BtnErrorClose")!));
            Assert.Equal(Loc.Get("toast_legacy_calibration_action"), BtnText(cal.FindControl<Button>("BtnVerifyRecalibrate")!));
            Assert.Equal(Loc.Get("webcam_calibration_good_enough"), BtnText(cal.FindControl<Button>("BtnVerifyDone")!));
            Assert.Equal(Loc.Get("btn_close"), BtnText(Track(new WebcamGazeTrackerWindow()).FindControl<Button>("BtnErrorClose")!));
            Assert.Equal(Loc.Get("btn_close"), BtnText(Track(new WebcamQuickRecalWindow()).FindControl<Button>("BtnErrorClose")!));
        }
        finally { foreach (var w in wins) try { w.Close(); } catch (InvalidOperationException) { /* swallow: window already closed */ } }
    });

    [Fact]
    public Task ShellPartialsFollowLocalization() => RunIsolated(loc =>
    {
        var oldSessions = AvApp.Sessions;
        MainShellWindow? shell = null;
        SessionRunner? runner = null;
        try
        {
            shell = new MainShellWindow();
            shell.Show();
            var home = shell.Named<SettingsTabView>("SettingsTab")!;
            var status = home.FindControl<TextBlock>("TxtBrowserStatus")!;
            CoreSettings.Current.OfflineMode = true;
            shell.SyncOfflineModeState();
            loc.SetLanguage("fr");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("Offline", Loc.Get("lb_tooltip_offline"));
            Assert.Equal($"● {Loc.Get("lb_tooltip_offline")}", status.Text);
            Assert.Equal(Loc.Get("tooltip_disabled_in_offline_mode"), ToolTip.GetTip(home.FindControl<RadioButton>("RbHypnoTube")!));
            CoreSettings.Current.OfflineMode = false;
            shell.SyncOfflineModeState();
            loc.SetLanguage("de");
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual("Done", Loc.Get("btn_done"));
            Assert.Equal($"● {Loc.Get("modpicker_status_done")}", status.Text);
            runner = AvApp.Sessions = new SessionRunner(new SessionLogService());
            shell.StartSession(new Session { Id = "loc_pause_test", Name = "Test", DurationMinutes = 1 });
            runner.Pause();
            shell.RemoteOverlayTick();
            Assert.Contains(Loc.Get("label_paused"), shell.Named<TextBlock>("TxtRemoteSessionTime")!.Text);
        }
        finally { runner?.Stop(); AvApp.Sessions = oldSessions; shell?.MarkExitRequestedForTest(); shell?.Close(); }
    });

    [Fact]
    public void PartBKeysExistInAllTenLanguages()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Localization", "Languages");
        if (!Directory.Exists(dir)) dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "CCP.Core", "Localization", "Languages"));
        var files = Directory.GetFiles(dir, "*.json");
        Assert.Equal(10, files.Length);
        var dicts = files.ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => JObject.Parse(File.ReadAllText(f)));
        var newKeys = new[] { "tutorial_visit_support", "tutorial_skip", "tutorial_skip_step", "btn_finish", "title_announcement", "btn_download_mod", "mod_creator_add_phrase", "pink_rush_remaining", "title_command_palette" };
        var allKeys = newKeys.Concat(new[] { "mod_art_title", "mod_emote_title", "leash_pick", "mod_barks_remove", "label_no_file", "mod_event_preview", "btn_browse", "btn_add_trigger", "btn_add_2", "modmgr_label_personality", "setting_slut_mode_personality", "setting_knowledge_base", "setting_output_rules" });
        foreach (var k in allKeys)
        {
            Assert.All(dicts, p => Assert.True(p.Value[k] != null, $"Missing '{k}' in {p.Key}.json"));
            Assert.NotEqual(dicts["en"][k]?.ToString(), dicts["de"][k]?.ToString());
        }
        Assert.All(newKeys, k => Assert.All(dicts.Values.Select(j => j[k]!.ToString()), v => Assert.True(!v.Contains('\u2014') && !v.Contains('\u2013') && !v.Contains('!') && (k != "pink_rush_remaining" || v.Contains("{0}")))));
    }

    [Fact]
    public Task PartBWindowsFollowGermanLocalization() => RunIsolated(loc =>
    {
        var wins = new List<Window>();
        T Track<T>(T w) where T : Window { wins.Add(w); return w; }
        var saved = (CoreTutorial.IsActiveProvider, CoreTutorial.CurrentStepProvider, CoreTutorial.CurrentStepIndexProvider, CoreTutorial.TotalStepsProvider);
        try
        {
            loc.SetLanguage("de"); Dispatcher.UIThread.RunJobs();
            Assert.All(new[] { ("Finish", "btn_finish"), ("Browse", "btn_browse") }, p => Assert.NotEqual(p.Item1, Loc.Get(p.Item2)));
            // WPF keeps the splash and The Descent title as English literals.
            var splash = Track(new SplashScreen());
            Assert.Equal("Starting up...", splash.FindControl<TextBlock>("TxtStatus")!.Text);
            splash.ReassureTick(); Assert.Equal("Still loading... the app is fine and will open on its own.", splash.FindControl<TextBlock>("TxtHint")!.Text);
            var tut = Track(new TutorialOverlay());
            Assert.All(new[] { ("BtnSupport", "tutorial_visit_support"), ("BtnSkip", "tutorial_skip"), ("BtnSkipStep", "tutorial_skip_step") }, p => Assert.Equal(Loc.Get(p.Item2), BtnText(tut.FindControl<Button>(p.Item1)!)));
            (CoreTutorial.IsActiveProvider, CoreTutorial.CurrentStepProvider, CoreTutorial.CurrentStepIndexProvider, CoreTutorial.TotalStepsProvider) =
                (() => true, () => new CoreTutorial.Step { Id = "support", Title = "T", Description = "D", Advance = CoreTutorial.AdvanceTrigger.Manual }, () => 0, () => 1);
            var host = Track(new Window { Width = 600, Height = 400 }); host.Show();
            var liveTut = Track(new TutorialOverlay(host)); liveTut.Show(); Dispatcher.UIThread.RunJobs();
            Assert.All(new[] { "de", "fr", "de" }, lang => { loc.SetLanguage(lang); Dispatcher.UIThread.RunJobs(); Assert.NotEqual("Finish", Loc.Get("btn_finish")); Assert.Equal(Loc.Get("btn_finish"), BtnText(liveTut.FindControl<Button>("BtnNext")!)); });
            var ann = Track(new AnnouncementPopup("id", "T", "M", null, "https://example.com"));
            Assert.Equal(Loc.Get("title_announcement"), ann.Title);
            Assert.Contains(ann.FindControl<Button>("BtnDownload")!.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("btn_download_mod"));
            var rushText = Track(new PinkRushPopup(DateTime.Now.AddSeconds(45.9))).FindControl<TextBlock>("TxtCountdown")!.Text!;
            Assert.Matches(Loc.GetF("pink_rush_remaining", @"\d+").Replace("(", @"\(").Replace(")", @"\)"), rushText);
            Assert.DoesNotContain("remaining", rushText);
            Assert.Equal((Loc.Get("title_command_palette"), "The Descent"), (Track(new SettingsPaletteWindow()).Title, Track(new DescentFuseWindow()).Title));
            var mc = Track(new ModCreatorWindow());
            var btns = mc.GetLogicalDescendants().OfType<Button>().ToList();
            Assert.All(new[] { "mod_art_title", "mod_emote_title", "leash_pick", "btn_browse", "mod_creator_add_phrase", "btn_add_trigger", "btn_add_2" }, k => Assert.Contains(Loc.Get(k), btns.Select(BtnText)));
            Assert.Contains(btns, b => AutomationProperties.GetName(b) == Loc.Get("mod_event_preview"));
            Assert.Contains(mc.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == Loc.Get("label_no_file"));
            btns.First(b => BtnText(b) == "+ Add Custom Avatar Set").RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Contains(mc.GetLogicalDescendants().OfType<IconLabel>(), i => i.Text == Loc.Get("mod_barks_remove"));
            btns.First(b => BtnText(b) == "+ Add Personality").RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var mcTexts = mc.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.All(new[] { "modmgr_label_personality", "setting_slut_mode_personality", "setting_knowledge_base", "setting_output_rules" }, k => Assert.Contains(Loc.Get(k), mcTexts));
        }
        finally
        {
            (CoreTutorial.IsActiveProvider, CoreTutorial.CurrentStepProvider, CoreTutorial.CurrentStepIndexProvider, CoreTutorial.TotalStepsProvider) = saved;
            foreach (var w in wins) try { w.Close(); } catch (InvalidOperationException) { /* swallow: window already closed */ }
        }
    });
}
